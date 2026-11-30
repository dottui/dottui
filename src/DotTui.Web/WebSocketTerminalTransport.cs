// SPDX-License-Identifier: MIT

using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using DotTui.Terminal;

namespace DotTui.Web;

/// <summary>An <see cref="ITerminalTransport"/> over a connected <see cref="WebSocket"/>, for serving a DotTui
/// application to a browser terminal such as xterm.js. Binary frames carry terminal bytes in both directions;
/// client text frames are JSON control messages, of which only
/// <c>{"type":"resize","cols":N,"rows":M}</c> is acted on (anything else is ignored). A close frame, or the
/// connection dropping, makes <see cref="ReadAsync"/> return 0, which <see cref="TerminalSession"/> reports as a
/// closed terminal.</summary>
/// <remarks>The socket is read by one internal receive loop that runs for the transport's lifetime, because
/// cancelling a <see cref="WebSocket.ReceiveAsync(Memory{byte}, CancellationToken)"/> aborts the whole connection
/// and <see cref="TerminalSession"/> cancels its read every 100 ms to poll for a size change. Received terminal
/// bytes are queued (bounded, so a stalled application applies back-pressure to the client) and
/// <see cref="ReadAsync"/> only ever cancels its wait on that queue.</remarks>
public sealed class WebSocketTerminalTransport : ITerminalTransport
{
    /// <summary>The largest client text (control) message accepted; a longer one closes the socket with status 1009.</summary>
    private const int MaxControlMessageBytes = 4096;
    /// <summary>The largest column or row count a resize message may request; larger or non-positive values are ignored.</summary>
    private const int MaxDimension = 1000;
    private const int ReceiveBufferBytes = 8192;
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Channel<byte[]> _input = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _pump;
    private long _size;
    private byte[] _pending = [];
    private int _pendingOffset;
    private int _disposed;

    /// <summary>Wraps an already-open <paramref name="socket"/> and starts reading from it immediately.</summary>
    /// <param name="socket">The connected socket, client or server side. The transport takes ownership and disposes it.</param>
    /// <param name="initialSize">The size <see cref="GetSize"/> reports until the client sends a resize message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="socket"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialSize"/> has a non-positive dimension.</exception>
    public WebSocketTerminalTransport(WebSocket socket, TerminalSize initialSize)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        if (initialSize.Width <= 0 || initialSize.Height <= 0) throw new ArgumentOutOfRangeException(nameof(initialSize), "The initial size must be positive.");
        _size = Pack(initialSize.Width, initialSize.Height);
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Always true: the far end is a terminal emulator, so the session negotiates capabilities and enters its full-screen modes.</summary>
    public bool IsInteractive => true;

    /// <summary>The size from the most recent valid resize message, or the initial size if none has arrived.</summary>
    public TerminalSize GetSize()
    {
        var packed = Volatile.Read(ref _size);
        return new TerminalSize((int)(packed >> 32), (int)(packed & 0xFFFFFFFFL));
    }

    /// <summary>No-op: a browser terminal has no raw mode to enter.</summary>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <summary>No-op: there is nothing to restore, since <see cref="EnterAsync"/> changed nothing.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <summary>Reads queued client terminal bytes, waiting until some arrive. Cancelling only abandons the wait; the
    /// connection is unaffected. Single reader only.</summary>
    /// <returns>The number of bytes read, or 0 once the client has closed (or lost) the connection and the queue is drained.</returns>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (destination.IsEmpty) return 0;
        if (_pendingOffset >= _pending.Length)
        {
            var reader = _input.Reader;
            byte[]? next;
            while (!reader.TryRead(out next))
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
            }
            _pending = next;
            _pendingOffset = 0;
        }
        var count = Math.Min(destination.Length, _pending.Length - _pendingOffset);
        _pending.AsSpan(_pendingOffset, count).CopyTo(destination.Span);
        _pendingOffset += count;
        return count;
    }

    /// <summary>Sends <paramref name="source"/> as one binary frame. Concurrent writes are serialised.</summary>
    /// <exception cref="ObjectDisposedException">The transport has been disposed.</exception>
    /// <exception cref="IOException">The socket is no longer open.</exception>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (source.IsEmpty) return;
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_socket.State != WebSocketState.Open) throw new IOException("The WebSocket is not open.");
            await _socket.SendAsync(source, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);
        }
        catch (WebSocketException e) { throw new IOException("The WebSocket send failed.", e); }
        finally { _sendLock.Release(); }
    }

    /// <summary>Sends a normal close frame, gives the client a moment to answer it, then drops the connection and
    /// disposes the socket. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closing").ConfigureAwait(false);
        await Task.WhenAny(_pump, Task.Delay(CloseTimeout)).ConfigureAwait(false);
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);
        _socket.Dispose();
        _lifetime.Dispose();
        _input.Writer.TryComplete();
    }

    private async Task PumpAsync()
    {
        var token = _lifetime.Token;
        var buffer = new byte[ReceiveBufferBytes];
        var text = new byte[MaxControlMessageBytes];
        var textLength = 0;
        try
        {
            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null).ConfigureAwait(false);
                    break;
                }
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (result.Count > 0) await _input.Writer.WriteAsync(buffer.AsSpan(0, result.Count).ToArray(), token).ConfigureAwait(false);
                    continue;
                }
                if (textLength + result.Count > MaxControlMessageBytes)
                {
                    await CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "control message too large").ConfigureAwait(false);
                    break;
                }
                buffer.AsSpan(0, result.Count).CopyTo(text.AsSpan(textLength));
                textLength += result.Count;
                if (!result.EndOfMessage) continue;
                if (TryParseResize(text.AsSpan(0, textLength), out var columns, out var rows)) Volatile.Write(ref _size, Pack(columns, rows));
                textLength = 0;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection dropped or the transport is being disposed; either way the input has ended.
        }
        finally { _input.Writer.TryComplete(); }
    }

    private async Task CloseOutputAsync(WebSocketCloseStatus status, string? description)
    {
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await _sendLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await _socket.CloseOutputAsync(status, description, timeout.Token).ConfigureAwait(false);
            }
            finally { _sendLock.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Best effort: the peer may already be gone.
        }
    }

    private static bool TryParseResize(ReadOnlySpan<byte> json, out int columns, out int rows)
    {
        columns = 0;
        rows = 0;
        var isResize = false;
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    isResize = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("resize"u8);
                    reader.Skip();
                }
                else if (reader.ValueTextEquals("cols"u8)) { reader.Read(); columns = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var c) ? c : 0; reader.Skip(); }
                else if (reader.ValueTextEquals("rows"u8)) { reader.Read(); rows = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var r) ? r : 0; reader.Skip(); }
                else { reader.Read(); reader.Skip(); }
            }
        }
        catch (JsonException) { return false; }
        return isResize && columns is > 0 and <= MaxDimension && rows is > 0 and <= MaxDimension;
    }

    private static long Pack(int width, int height) => ((long)width << 32) | (uint)height;
}
