// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DotTui.TestInfrastructure;

/// <summary>Managed wrapper around a running <c>pty-launcher</c> process: speaks the launcher's binary
/// envelope protocol (1 byte kind + little-endian uint32 length + payload) over the launcher's own
/// stdin/stdout, exposing input/resize/terminate commands and output/started/child-exit/mode-snapshot/
/// error events. Never talks to the exec'd child directly - all interaction is mediated by the native
/// launcher exactly as a real out-of-process test fixture would.</summary>
public sealed class PtySession : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task _readLoop;
    private readonly Task _stderrDrain;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly List<string> _stderrLines = [];
    private readonly Lock _stderrLock = new();

    // The read loop starts in the constructor, before any caller can subscribe, so every event replays what
    // was already raised to a handler as it attaches. Without that, an early 'started' or first output is lost
    // whenever the launcher is quicker than the test.
    private readonly ReplayingEvent<byte[]> _outputReceived = new();
    private readonly ReplayingEvent<JsonElement> _started = new();
    private readonly ReplayingEvent<int> _childExited = new();
    private readonly ReplayingEvent<PtyModeSnapshot> _modeSnapshotReceived = new();
    private readonly ReplayingEvent<string> _errorReceived = new();

    public event Action<byte[]>? OutputReceived { add => _outputReceived.Add(value); remove => _outputReceived.Remove(value); }
    public event Action<JsonElement>? Started { add => _started.Add(value); remove => _started.Remove(value); }
    public event Action<int>? ChildExited { add => _childExited.Add(value); remove => _childExited.Remove(value); }
    public event Action<PtyModeSnapshot>? ModeSnapshotReceived { add => _modeSnapshotReceived.Add(value); remove => _modeSnapshotReceived.Remove(value); }
    public event Action<string>? ErrorReceived { add => _errorReceived.Add(value); remove => _errorReceived.Remove(value); }

    /// <summary>An event that keeps what it has raised and replays it, in order, to each handler as it attaches.
    /// Raising and attaching are serialised, so a handler sees every value exactly once.</summary>
    private sealed class ReplayingEvent<T>
    {
        private readonly Lock _gate = new();
        private readonly List<T> _history = [];
        private Action<T>? _handlers;

        public void Add(Action<T>? handler)
        {
            if (handler is null) return;
            lock (_gate)
            {
                foreach (var value in _history) handler(value);
                _handlers += handler;
            }
        }

        public void Remove(Action<T>? handler) { lock (_gate) _handlers -= handler; }

        public void Raise(T value)
        {
            lock (_gate)
            {
                _history.Add(value);
                _handlers?.Invoke(value);
            }
        }
    }

    private PtySession(Process process)
    {
        _process = process;
        _readLoop = Task.Run(ReadLoopAsync);
        _stderrDrain = Task.Run(DrainStderrAsync);
    }

    /// <summary>Launcher stderr (its own diagnostics, e.g. compile/exec failures) - separate from the
    /// binary event protocol on stdout, kept for test failure messages.</summary>
    public IReadOnlyList<string> LauncherStderr { get { lock (_stderrLock) return [.. _stderrLines]; } }

    public static async Task<PtySession> StartAsync(
        string program,
        IReadOnlyList<string>? args = null,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var launcherPath = await NativePtyLauncher.EnsureBuiltAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var psi = new ProcessStartInfo(launcherPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(program);
        foreach (var a in args ?? []) psi.ArgumentList.Add(a);
        // DotTui's SystemTerminalTransport falls back to a plain (non-raw) stream transport whenever
        // $TERM is "dumb" or unset - the correct behavior for a genuinely non-interactive host, but
        // wrong here: this process is always attached to a real PTY. Default TERM so the ambient
        // environment (which may itself be "dumb", e.g. under a non-interactive automation harness)
        // never silently downgrades what should be a real raw-mode session; callers may still override it.
        psi.Environment["TERM"] = "xterm-256color";
        if (environment is not null) foreach (var (key, value) in environment) psi.Environment[key] = value;

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"pty-launcher failed to start for program '{program}'.");
        return new PtySession(process);
    }

    private async Task DrainStderrAsync()
    {
        var reader = _process.StandardError;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            lock (_stderrLock) _stderrLines.Add(line);
    }

    private async Task ReadLoopAsync()
    {
        var stdout = _process.StandardOutput.BaseStream;
        var header = new byte[5];
        while (true)
        {
            if (!await ReadExactAsync(stdout, header, 5).ConfigureAwait(false)) return;
            var kind = header[0];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
            var payload = length == 0 ? [] : new byte[length];
            if (length > 0 && !await ReadExactAsync(stdout, payload, (int)length).ConfigureAwait(false)) return;
            Dispatch(kind, payload);
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count)
    {
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset)).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private void Dispatch(byte kind, byte[] payload)
    {
        switch ((PtyEventKind)kind)
        {
            case PtyEventKind.Output: _outputReceived.Raise(payload); break;
            case PtyEventKind.Started: _started.Raise(JsonDocument.Parse(payload.Length == 0 ? "{}"u8.ToArray() : payload).RootElement.Clone()); break;
            case PtyEventKind.ChildExit: _childExited.Raise(BinaryPrimitives.ReadInt32LittleEndian(payload)); break;
            case PtyEventKind.ModeSnapshot: _modeSnapshotReceived.Raise(PtyModeSnapshot.Parse(payload)); break;
            case PtyEventKind.Error: _errorReceived.Raise(Encoding.UTF8.GetString(payload)); break;
            default: break; // forward-compatible: ignore kinds this wrapper does not yet know about
        }
    }

    public Task SendInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        SendAsync((byte)1, bytes, cancellationToken);

    public Task SendInputAsync(string text, CancellationToken cancellationToken = default) =>
        SendInputAsync(Encoding.UTF8.GetBytes(text), cancellationToken);

    public Task ResizeAsync(int rows, int cols, CancellationToken cancellationToken = default)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0), (ushort)rows);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)cols);
        return SendAsync((byte)2, payload, cancellationToken);
    }

    public Task TerminateAsync(CancellationToken cancellationToken = default) =>
        SendAsync((byte)3, ReadOnlyMemory<byte>.Empty, cancellationToken);

    private async Task SendAsync(byte kind, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var header = new byte[5];
            header[0] = kind;
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)payload.Length);
            var stdin = _process.StandardInput.BaseStream;
            await stdin.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            if (payload.Length > 0) await stdin.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Waits for the launcher process itself (not the exec'd child) to exit, then drains
    /// its final event stream. Both waits are bounded by <paramref name="timeout"/>.</summary>
    public async Task<int> WaitForLauncherExitAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        await _readLoop.WaitAsync(cts.Token).ConfigureAwait(false);
        return _process.ExitCode;
    }

    private volatile bool _disposed;

    public bool HasExited => _disposed || _process.HasExited;

    public async ValueTask DisposeAsync()
    {
        try { if (!_process.HasExited) await TerminateAsync().ConfigureAwait(false); } catch { /* best effort */ }
        try { _process.StandardInput.Close(); } catch { /* best effort */ }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { /* best effort */ } }
        try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* best effort */ }
        try { await _stderrDrain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* best effort */ }
        _disposed = true;
        _process.Dispose();
        _writeLock.Dispose();
    }
}
