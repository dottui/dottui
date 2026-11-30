// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using System.Text;

namespace DotTui.Terminal;

/// <summary>Low-level byte-oriented terminal I/O. Implemented by <see cref="SystemTerminalTransport"/>'s
/// native per-OS transports, <see cref="StreamTerminalTransport"/> for a caller-supplied stream, and
/// <c>DotTui.Testing.TestTerminal</c>. <see cref="TerminalSession"/> owns exactly one transport instance
/// and is the sole intended caller of these members.</summary>
public interface ITerminalTransport : IAsyncDisposable
{
    /// <summary>True when both standard input and standard output are real terminal devices, not redirected.</summary>
    bool IsInteractive { get; }
    /// <summary>Reads the current terminal size directly from the OS; never cached.</summary>
    TerminalSize GetSize();
    /// <summary>Takes over the terminal for <paramref name="mode"/> (e.g. raw input), recording enough
    /// prior state that <see cref="ExitAsync"/> can restore it.</summary>
    ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default);
    /// <summary>Reads whatever bytes are currently available into <paramref name="destination"/>,
    /// completing once at least one byte has arrived, cancellation is requested, or the terminal has
    /// closed (a result of 0).</summary>
    ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default);
    /// <summary>Writes <paramref name="source"/> to the terminal, completing only once the bytes are flushed.</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default);
    /// <summary>Restores every mode applied by <see cref="EnterAsync"/>, in reverse order, without
    /// disposing the transport - used for suspension as well as final shutdown.</summary>
    ValueTask ExitAsync(CancellationToken cancellationToken = default);
}

/// <summary>Adapts an already-connected byte <see cref="Stream"/> - e.g. a test PTY pair, or the
/// plain-mode <see cref="Console.OpenStandardOutput()"/> stream <see cref="SystemTerminalTransport"/>
/// falls back to when output is redirected - into an <see cref="ITerminalTransport"/>. Size is fixed or
/// supplied by a callback; there is no OS raw-mode or resize integration, since the wrapped stream need
/// not be a real terminal device.</summary>
public sealed class StreamTerminalTransport : ITerminalTransport
{
    private readonly Stream _stream; private readonly bool _leaveOpen; private readonly Func<TerminalSize>? _size;
    /// <summary>Wraps <paramref name="stream"/> with a fixed <paramref name="size"/> that never changes.</summary>
    public StreamTerminalTransport(Stream stream, TerminalSize size, bool leaveOpen = false, bool isInteractive = true) : this(stream, () => size, leaveOpen, isInteractive) { }
    /// <summary>Wraps <paramref name="stream"/>, invoking <paramref name="size"/> on every <see cref="GetSize"/> call.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="size"/> is null.</exception>
    public StreamTerminalTransport(Stream stream, Func<TerminalSize> size, bool leaveOpen = false, bool isInteractive = true) { _stream = stream ?? throw new ArgumentNullException(nameof(stream)); _size = size ?? throw new ArgumentNullException(nameof(size)); _leaveOpen = leaveOpen; IsInteractive = isInteractive; }
    /// <summary>The value supplied at construction; this transport has no way to detect it itself.</summary>
    public bool IsInteractive { get; }
    /// <summary>Returns the fixed size, or invokes the size callback, depending on which constructor was used.</summary>
    public TerminalSize GetSize() => _size!();
    /// <summary>No-op: a caller-provided stream has no terminal modes to apply.</summary>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    /// <summary>Reads from the wrapped stream. A write-only stream (<c>CanRead</c> false, as with the
    /// plain-mode standard-output stream) blocks until canceled instead of throwing, so the session's
    /// periodic resize-poll cancellation drives this the same way it drives a real transport's idle read.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        // Plain-mode sessions wrap a write-only stream (Console.OpenStandardOutput()) with no real input
        // source; block until canceled instead of throwing NotSupportedException, so the caller's
        // periodic-poll cancellation (TerminalSession's 100ms resize/idle tick) drives this cleanly rather
        // than the session mistaking "cannot read" for "terminal closed".
        if (!_stream.CanRead) { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false); return 0; }
        return await _stream.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
    }
    /// <summary>Writes <paramref name="source"/> then flushes the stream.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default) { await _stream.WriteAsync(source, cancellationToken).ConfigureAwait(false); await _stream.FlushAsync(cancellationToken).ConfigureAwait(false); }
    /// <summary>No-op: mirrors <see cref="EnterAsync"/>, since no modes were applied to restore.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    /// <summary>Disposes the wrapped stream unless <c>leaveOpen</c> was requested at construction.</summary>
    public async ValueTask DisposeAsync() { if (!_leaveOpen) await _stream.DisposeAsync().ConfigureAwait(false); }
}

/// <summary>Selects and wraps the right transport for the current process: an OS-native transport
/// (<see cref="LinuxTerminalTransport"/>, <see cref="DarwinTerminalTransport"/> or
/// <see cref="WindowsTerminalTransport"/>) for an interactive console, or a plain
/// <see cref="StreamTerminalTransport"/> over standard output when redirected or explicitly requested.
/// Every <see cref="ITerminalTransport"/> member simply delegates to the selected inner transport.</summary>
public sealed class SystemTerminalTransport : ITerminalTransport
{
    private readonly ITerminalTransport _inner;
    private SystemTerminalTransport(ITerminalTransport inner) => _inner = inner;
    /// <summary>Chooses a transport based on <see cref="TerminalOptions.OutputMode"/> and whether the
    /// standard handles are redirected: an explicit <see cref="OutputMode.Interactive"/> request on a
    /// non-interactive process throws; <see cref="OutputMode.Plain"/> (or <see cref="OutputMode.Auto"/>
    /// on a non-interactive process or <c>TERM=dumb</c>) selects a <see cref="StreamTerminalTransport"/>
    /// over standard output; otherwise selects the OS-appropriate native transport.</summary>
    /// <exception cref="TerminalUnavailableException"><see cref="OutputMode.Interactive"/> was requested
    /// but the standard handles are redirected.</exception>
    public static SystemTerminalTransport Open(TerminalOptions options)
    {
        var interactive = !Console.IsOutputRedirected && !Console.IsInputRedirected;
        if (options.OutputMode == OutputMode.Interactive && !interactive) throw new TerminalUnavailableException("NotInteractive", "The standard handles are redirected.");
        var wantsPlain = options.OutputMode == OutputMode.Plain || (options.OutputMode == OutputMode.Auto && (!interactive || Environment.GetEnvironmentVariable("TERM") == "dumb"));
        if (wantsPlain)
            return new(new StreamTerminalTransport(Console.OpenStandardOutput(), new TerminalSize(options.PlainSize.Width, options.PlainSize.Height), false, false));
        ITerminalTransport native =
            System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ? new WindowsTerminalTransport() :
            System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? new DarwinTerminalTransport() :
            new LinuxTerminalTransport();
        return new(native);
    }
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public bool IsInteractive => _inner.IsInteractive;
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public TerminalSize GetSize() => _inner.GetSize();
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => _inner.EnterAsync(mode, cancellationToken);
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default) => _inner.ReadAsync(destination, cancellationToken);
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default) => _inner.WriteAsync(source, cancellationToken);
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) => _inner.ExitAsync(cancellationToken);
    /// <summary>Delegates to the transport selected by <see cref="Open"/>.</summary>
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

/// <summary>Callback passed to <see cref="TerminalSession.Draw"/> to populate one frame; receives a
/// <see cref="Frame"/> borrowing the session's back buffer for exactly the duration of the call.</summary>
public delegate void FrameRenderer(Frame frame);
