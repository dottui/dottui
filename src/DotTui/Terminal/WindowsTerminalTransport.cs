// SPDX-License-Identifier: MIT

using DotTui.Terminal.Native;
using Microsoft.Win32.SafeHandles;

namespace DotTui.Terminal;

/// <summary>Real console I/O for Windows via direct kernel32 P/Invoke. Snapshots both console modes and
/// both code pages on entry, enables VT input/output processing and disables Quick Edit, and restores
/// everything (in reverse order) on exit/suspend/dispose. <c>CONIN$</c>/<c>CONOUT$</c> are owned
/// <see cref="SafeFileHandle"/> instances: <see cref="ExitAsync"/> (suspend) disposes them, and a later
/// <see cref="EnterAsync"/> reacquires fresh ones on resume. A partial failure inside
/// <see cref="EnterAsync"/> restores whichever modes/code pages were already changed and disposes
/// whichever handles were already acquired, in reverse order, before rethrowing. Input uses an owned
/// duplicate CONIN$ handle read on a dedicated thread so cancellation can use CancelIoEx instead of
/// relying on Console.OpenStandardInput's cooperative cancellation, which does not reliably interrupt a
/// blocking console read.</summary>
internal sealed class WindowsTerminalTransport : ITerminalTransport
{
    private enum State { Created, Active, Closed }

    private State _state = State.Created;
    private SafeFileHandle? _inHandle;
    private SafeFileHandle? _outHandle;
    private uint _savedInMode, _savedOutMode;
    private uint _savedInCp, _savedOutCp;
    private bool _hasSaved;
    private Thread? _readThread;
    private System.Collections.Concurrent.BlockingCollection<byte[]> _pending = new();
    private volatile bool _stopRequested;

    /// <summary>Detects interactivity from whether the standard handles are redirected.</summary>
    public WindowsTerminalTransport() => IsInteractive = !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>Set once at construction from the standard handles' redirection state.</summary>
    public bool IsInteractive { get; }

    /// <summary>Reads the console screen buffer's window rectangle, falling back to 80x24 if no console
    /// handle is available or the reported dimensions are non-positive.</summary>
    public TerminalSize GetSize()
    {
        nint handle = _outHandle?.DangerousGetHandle() ?? WindowsNative.GetStdHandle(WindowsNative.StdOutputHandle);
        if (WindowsNative.GetConsoleScreenBufferInfo(handle, out var info))
        {
            var width = info.Window.Right - info.Window.Left + 1;
            var height = info.Window.Bottom - info.Window.Top + 1;
            if (width > 0 && height > 0) return new TerminalSize(width, height);
        }
        return new TerminalSize(80, 24);
    }

    /// <summary>Opens dedicated <c>CONIN$</c>/<c>CONOUT$</c> handles, snapshots the console modes and code
    /// pages on first entry, switches both code pages to UTF-8, and - for <see cref="TerminalMode.Raw"/> -
    /// enables virtual-terminal input/output processing and mouse/window input while disabling Quick Edit.
    /// Starts the dedicated console-input read thread. If any step after acquiring a handle fails, this
    /// method restores whichever modes/code pages were already changed and disposes whichever handles
    /// were already acquired, in reverse order, before rethrowing.</summary>
    /// <exception cref="ObjectDisposedException">The transport has already been disposed.</exception>
    /// <exception cref="TerminalUnavailableException">The process has no console, the UTF-8 code page could
    /// not be set, or this console does not support virtual-terminal processing.</exception>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default)
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(WindowsTerminalTransport));

        var inHandle = WindowsNative.CreateFileW("CONIN$", WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, 0, WindowsNative.OpenExisting, 0, 0);
        _inHandle = inHandle;
        if (inHandle.IsInvalid)
        {
            inHandle.Dispose();
            _inHandle = null;
            throw new TerminalUnavailableException("NoConsole", "CONIN$/CONOUT$ could not be opened; this process has no console.");
        }

        try
        {
            var outHandle = WindowsNative.CreateFileW("CONOUT$", WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, 0, WindowsNative.OpenExisting, 0, 0);
            _outHandle = outHandle;
            if (outHandle.IsInvalid)
                throw new TerminalUnavailableException("NoConsole", "CONIN$/CONOUT$ could not be opened; this process has no console.");

            if (!_hasSaved)
            {
                WindowsNative.GetConsoleMode(inHandle, out _savedInMode);
                WindowsNative.GetConsoleMode(outHandle, out _savedOutMode);
                _savedInCp = WindowsNative.GetConsoleCP();
                _savedOutCp = WindowsNative.GetConsoleOutputCP();
                _hasSaved = true;
            }

            if (!WindowsNative.SetConsoleCP(WindowsNative.CpUtf8) || !WindowsNative.SetConsoleOutputCP(WindowsNative.CpUtf8))
                throw new TerminalUnavailableException("Utf8CodePageFailed", "SetConsoleCP/SetConsoleOutputCP(65001) failed.");

            if (mode == TerminalMode.Raw)
            {
                var inModeValue = (_savedInMode & ~(WindowsNative.EnableLineInput | WindowsNative.EnableEchoInput | WindowsNative.EnableProcessedInput | WindowsNative.EnableQuickEditMode))
                             | WindowsNative.EnableWindowInput | WindowsNative.EnableMouseInput | WindowsNative.EnableExtendedFlags | WindowsNative.EnableVirtualTerminalInput;
                var outModeValue = _savedOutMode | WindowsNative.EnableVirtualTerminalProcessing | WindowsNative.EnableProcessedOutput;
                if (!WindowsNative.SetConsoleMode(inHandle, inModeValue) || !WindowsNative.SetConsoleMode(outHandle, outModeValue))
                    throw new TerminalUnavailableException("VtModeUnavailable", "This console does not support ENABLE_VIRTUAL_TERMINAL_PROCESSING.");
            }
        }
        catch
        {
            // Unwind: restore whichever modes/code pages were already changed (RestoreModes is a no-op
            // via its own _hasSaved guard if none were touched yet), then dispose the handles acquired
            // above in reverse order of acquisition (output, then input) before rethrowing.
            RestoreModes();
            _outHandle?.Dispose();
            _outHandle = null;
            _inHandle?.Dispose();
            _inHandle = null;
            throw;
        }

        // Each read thread owns its queue; a new queue is needed after ExitAsync completes the old one.
        _pending = new System.Collections.Concurrent.BlockingCollection<byte[]>();
        StartReadThread();
        _state = State.Active;
        return ValueTask.CompletedTask;
    }

    private void StartReadThread()
    {
        _stopRequested = false;
        var inHandle = _inHandle!;
        var pending = _pending;
        _readThread = new Thread(() => ReadLoop(inHandle, pending)) { IsBackground = true, Name = "DotTui.ConsoleInput" };
        _readThread.Start();
    }

    private unsafe void ReadLoop(SafeFileHandle inHandle, System.Collections.Concurrent.BlockingCollection<byte[]> pending)
    {
        Span<WindowsNative.InputRecord> buffer = stackalloc WindowsNative.InputRecord[1];
        while (!_stopRequested)
        {
            bool ok;
            uint read;
            fixed (WindowsNative.InputRecord* p = buffer) ok = WindowsNative.ReadConsoleInputW(inHandle, p, 1, out read);
            if (!ok || _stopRequested) break;
            if (read == 0) continue;
            var record = buffer[0];
            if (record.EventType == WindowsNative.KeyEvent && record.KeyEvent.BKeyDown != 0 && record.KeyEvent.UnicodeChar != '\0')
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(new string(record.KeyEvent.UnicodeChar, 1));
                pending.Add(bytes);
            }
        }
        try { pending.CompleteAdding(); } catch (InvalidOperationException) { }
    }

    /// <summary>Takes the next chunk of UTF-8 bytes produced by the console-input read thread into
    /// <paramref name="destination"/>, returning 0 once that thread completes (EOF) or the call is canceled.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (_state != State.Active) return 0;
        var pending = _pending;
        try
        {
            var bytes = await Task.Run(() => pending.TryTake(out var b, Timeout.Infinite, cancellationToken) ? b : null, cancellationToken).ConfigureAwait(false);
            if (bytes is null) return 0;
            bytes.CopyTo(destination);
            return bytes.Length;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (InvalidOperationException)
        {
            return 0; // pending collection completed (EOF)
        }
    }

    /// <summary>Writes <paramref name="source"/> as UTF-8 text to the console's standard output and flushes it.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        var text = System.Text.Encoding.UTF8.GetString(source.Span);
        Console.Out.Write(text);
        Console.Out.Flush();
        return ValueTask.CompletedTask;
    }

    /// <summary>Restores the saved console modes/code pages (in reverse of entry order) and stops the
    /// console-input read thread. Disposes the owned input/output handles and nulls the fields, so a
    /// later <see cref="EnterAsync"/> call (resume after suspend) reacquires fresh CONIN$/CONOUT$
    /// handles.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default)
    {
        RestoreModes();
        StopReadThread();
        _inHandle?.Dispose();
        _inHandle = null;
        _outHandle?.Dispose();
        _outHandle = null;
        return ValueTask.CompletedTask;
    }

    /// <summary>Restores console state (as <see cref="ExitAsync"/> does) and disposes the owned
    /// input/output handles if still open. Idempotent; calling multiple times is safe.</summary>
    public ValueTask DisposeAsync()
    {
        if (_state == State.Closed) return ValueTask.CompletedTask;
        RestoreModes();
        StopReadThread();
        _inHandle?.Dispose();
        _inHandle = null;
        _outHandle?.Dispose();
        _outHandle = null;
        _state = State.Closed;
        return ValueTask.CompletedTask;
    }

    private void StopReadThread()
    {
        if (_readThread is null) return;
        _stopRequested = true;
        if (_inHandle is not null) WindowsNative.CancelIoEx(_inHandle, 0);
        _readThread.Join(TimeSpan.FromSeconds(1));
        _readThread = null;
    }

    private void RestoreModes()
    {
        if (!_hasSaved) return;
        // Reverse of the entry order in EnterAsync: GetConsoleMode(in), GetConsoleMode(out),
        // GetConsoleCP(), GetConsoleOutputCP() were captured in that order, so undo last-first.
        WindowsNative.SetConsoleOutputCP(_savedOutCp);
        WindowsNative.SetConsoleCP(_savedInCp);
        if (_outHandle is not null) WindowsNative.SetConsoleMode(_outHandle, _savedOutMode);
        if (_inHandle is not null) WindowsNative.SetConsoleMode(_inHandle, _savedInMode);
    }
}
