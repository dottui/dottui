// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DotTui.TestInfrastructure;

/// <summary>A parsed newline-delimited JSON control-channel message. <see cref="Raw"/> is the whole
/// decoded object (including the <c>token</c>/<c>type</c> fields every message carries).</summary>
public sealed record ControlMessage(string Type, JsonElement Raw)
{
    public static ControlMessage Parse(string line)
    {
        var root = JsonDocument.Parse(line).RootElement;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        return new ControlMessage(type, root);
    }
}

/// <summary>Loopback-only TCP control channel a spawned TestHost connects back to in order to report readiness/
/// observed-input/state/exiting telemetry. One
/// isolated listener per test: binds 127.0.0.1 on an ephemeral port, mints a random per-session token the
/// client's first message must present, rejects any connection whose first message doesn't match it, and
/// parses newline-delimited JSON with a 64 KiB per-line cap. This is test telemetry only - it is never
/// multiplexed into the PTY's terminal presentation bytes.</summary>
public sealed class TestControlChannel : IAsyncDisposable
{
    private const int MaxLineBytes = 64 * 1024;

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly List<ControlMessage> _history = [];
    private readonly Lock _lock = new();

    public event Action<ControlMessage>? MessageReceived;

    public int Port { get; }
    public string Token { get; }

    public TestControlChannel()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public IReadOnlyList<ControlMessage> History { get { lock (_lock) return [.. _history]; } }

    private async Task AcceptLoopAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            var first = true;
            while (!_cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line is null) break;
                if (Encoding.UTF8.GetByteCount(line) > MaxLineBytes) throw new InvalidOperationException($"control channel line exceeds the {MaxLineBytes}-byte cap");
                var message = ControlMessage.Parse(line);
                if (first)
                {
                    first = false;
                    var presented = message.Raw.TryGetProperty("token", out var tok) ? tok.GetString() : null;
                    if (presented != Token) break; // reject: stop reading from this (unauthenticated) client
                }
                lock (_lock) _history.Add(message);
                MessageReceived?.Invoke(message);
            }
        }
        catch (OperationCanceledException) { /* disposed */ }
        catch (ObjectDisposedException) { /* listener stopped */ }
        catch (SocketException) { /* listener stopped mid-accept */ }
    }

    /// <summary>Waits for a message matching <paramref name="predicate"/>, checking history first so a
    /// message that already arrived before this call is still observed.</summary>
    public async Task<ControlMessage> WaitForAsync(Func<ControlMessage, bool> predicate, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        lock (_lock) { var existing = _history.FirstOrDefault(predicate); if (existing is not null) return existing; }

        var tcs = new TaskCompletionSource<ControlMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(ControlMessage m) { if (predicate(m)) tcs.TrySetResult(m); }
        MessageReceived += OnMessage;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            using var registration = cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"no control message matched within {timeout}; history: [{string.Join(", ", History.Select(m => m.Type))}]")));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally { MessageReceived -= OnMessage; }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* best effort */ }
        _cts.Dispose();
    }
}
