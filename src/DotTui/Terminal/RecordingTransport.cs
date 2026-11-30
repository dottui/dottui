// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DotTui.Terminal;

/// <summary>Options for <see cref="RecordingTransport"/>.</summary>
public sealed record RecordingOptions
{
    /// <summary>Also record bytes read from the terminal as <c>"i"</c> events. Off by default, since input can contain secrets such as typed passwords.</summary>
    public bool RecordInput { get; init; }
    /// <summary>The clock for the header timestamp and every event time. Defaults to <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    /// <summary>The header's <c>env</c> object. When null it holds only <c>TERM</c>, taken from the environment (<c>xterm-256color</c> if unset).</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }
}

/// <summary>An <see cref="ITerminalTransport"/> decorator that records the session it wraps as an asciinema v2 (<c>.cast</c>) stream. The header line is written when the first <see cref="EnterAsync"/> runs; then every successful write becomes <c>[t,"o",data]</c>, every read becomes <c>[t,"i",data]</c> when <see cref="RecordingOptions.RecordInput"/> is set, and every change of the reported size becomes <c>[t,"r","WxH"]</c>. <c>t</c> is seconds since the header. Byte data is decoded as UTF-8 with replacement; a multi-byte sequence split across two writes is carried over, so the first event holds the text decoded so far and the next one the rest. Each event is flushed to the output as it is recorded; a failure of the output stream propagates to the session. Disposing disposes the inner transport but never the output stream.</summary>
public sealed class RecordingTransport : ITerminalTransport
{
    private static readonly JsonWriterOptions s_writerOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ITerminalTransport _inner;
    private readonly Stream _output;
    private readonly RecordingOptions _options;
    private readonly Lock _gate = new();
    private readonly ArrayBufferWriter<byte> _buffer = new();
    private readonly Utf8JsonWriter _json;
    private readonly Decoder _outputDecoder = Encoding.UTF8.GetDecoder();
    private readonly Decoder _inputDecoder = Encoding.UTF8.GetDecoder();
    private long _start;
    private TerminalSize _lastSize;
    private bool _started, _disposed;

    /// <summary>Wraps <paramref name="inner"/>, recording to <paramref name="output"/>.</summary>
    /// <param name="inner">The transport to record; owned (disposed) by this instance.</param>
    /// <param name="output">A writable stream that receives the cast; never disposed by this instance.</param>
    /// <param name="options">Recording options, or null for the defaults.</param>
    /// <exception cref="ArgumentException"><paramref name="output"/> is not writable.</exception>
    public RecordingTransport(ITerminalTransport inner, Stream output, RecordingOptions? options = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        if (!output.CanWrite) throw new ArgumentException("The output stream must be writable.", nameof(output));
        _options = options ?? new RecordingOptions();
        _json = new Utf8JsonWriter(_buffer, s_writerOptions);
    }

    /// <summary>Forwards to the wrapped transport.</summary>
    public bool IsInteractive => _inner.IsInteractive;

    /// <summary>Returns the wrapped transport's size, recording a resize event when it differs from the last size recorded.</summary>
    public TerminalSize GetSize()
    {
        var size = _inner.GetSize();
        lock (_gate)
        {
            if (_started && !_disposed && size != _lastSize)
            {
                _lastSize = size;
                BeginEvent("r"); _json.WriteStringValue(string.Create(CultureInfo.InvariantCulture, $"{size.Width}x{size.Height}")); EndEvent();
            }
        }
        return size;
    }

    /// <summary>Writes the cast header on the first call, then forwards to the wrapped transport.</summary>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default)
    {
        lock (_gate) EnsureStarted();
        return _inner.EnterAsync(mode, cancellationToken);
    }

    /// <summary>Reads from the wrapped transport, recording the bytes as an input event when <see cref="RecordingOptions.RecordInput"/> is set.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        var count = await _inner.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
        if (count > 0 && _options.RecordInput) Record("i", _inputDecoder, destination.Span[..count]);
        return count;
    }

    /// <summary>Writes to the wrapped transport, then records the bytes as an output event; a failed write is not recorded.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        await _inner.WriteAsync(source, cancellationToken).ConfigureAwait(false);
        Record("o", _outputDecoder, source.Span);
    }

    /// <summary>Forwards to the wrapped transport.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) => _inner.ExitAsync(cancellationToken);

    /// <summary>Disposes the wrapped transport. The output stream is left open. Idempotent.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            _json.Dispose();
        }
        return _inner.DisposeAsync();
    }

    private void Record(string kind, Decoder decoder, ReadOnlySpan<byte> bytes)
    {
        lock (_gate)
        {
            if (_disposed) return;
            EnsureStarted();
            var chars = ArrayPool<char>.Shared.Rent(decoder.GetCharCount(bytes, flush: false));
            try
            {
                var written = decoder.GetChars(bytes, chars, flush: false);
                if (written == 0) return;
                BeginEvent(kind); _json.WriteStringValue(chars.AsSpan(0, written)); EndEvent();
            }
            finally { ArrayPool<char>.Shared.Return(chars); }
        }
    }

    // Caller holds _gate.
    private void EnsureStarted()
    {
        if (_started || _disposed) return;
        _started = true;
        _lastSize = _inner.GetSize();
        _start = _options.TimeProvider.GetTimestamp();
        _json.WriteStartObject();
        _json.WriteNumber("version", 2);
        _json.WriteNumber("width", _lastSize.Width);
        _json.WriteNumber("height", _lastSize.Height);
        _json.WriteNumber("timestamp", _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds());
        _json.WriteStartObject("env");
        if (_options.Env is { } env) foreach (var (key, value) in env) _json.WriteString(key, value);
        else _json.WriteString("TERM", Environment.GetEnvironmentVariable("TERM") is { Length: > 0 } term ? term : "xterm-256color");
        _json.WriteEndObject();
        _json.WriteEndObject();
        Flush();
    }

    // Caller holds _gate. Opens an event array holding its time and kind; the caller writes the data and calls EndEvent.
    private void BeginEvent(string kind)
    {
        var seconds = _options.TimeProvider.GetElapsedTime(_start).TotalSeconds;
        _json.WriteStartArray();
        _json.WriteRawValue(seconds.ToString("F6", CultureInfo.InvariantCulture));
        _json.WriteStringValue(kind);
    }

    private void EndEvent() { _json.WriteEndArray(); Flush(); }

    // Writes the buffered JSON value as one line and flushes it to the output. The writer is reset even when the
    // output fails, so a later event starts from a clean state.
    private void Flush()
    {
        try
        {
            _json.Flush();
            _output.Write(_buffer.WrittenSpan);
            _output.WriteByte((byte)'\n');
            _output.Flush();
        }
        finally
        {
            _buffer.Clear();
            _json.Reset(_buffer);
        }
    }
}
