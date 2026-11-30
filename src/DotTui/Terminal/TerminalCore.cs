// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using System.Text;
using DotTui.Terminal;
using DotTui.Styling;

namespace DotTui;

/// <summary>Immediate-mode drawable. <see cref="Render"/> writes into the borrowed <see cref="CellBuffer"/>
/// region for <c>area</c>; the widget retains no state and the buffer reference is invalid once the call
/// returns.</summary>
public interface IWidget
{
    /// <summary>Draws into <paramref name="buffer"/> within <paramref name="area"/>. Called only during a
    /// <see cref="Frame.Render{TWidget}"/> callback.</summary>
    void Render(Rect area, scoped ref CellBuffer buffer);
}
/// <summary>Immediate-mode drawable carrying externally-owned mutable state; the caller keeps
/// <typeparamref name="TState"/> alive across frames and <see cref="Render"/> only borrows a reference to
/// it for the call.</summary>
/// <typeparam name="TState">The externally-owned state type.</typeparam>
public interface IStatefulWidget<TState>
{
    /// <summary>Draws into <paramref name="buffer"/> within <paramref name="area"/> using and updating
    /// <paramref name="state"/>. Called only during a <see cref="Frame.RenderStateful{TWidget,TState}"/> callback.</summary>
    void Render(Rect area, scoped ref CellBuffer buffer, ref TState state);
}
/// <summary>An owned pixel/image payload submitted via <see cref="Frame.SubmitLayer"/> for a registered
/// <see cref="IFrameLayerPresenter"/> to composite. Owned by the session from submission until the frame
/// transaction's disposal, whether or not a matching presenter is registered.</summary>
public interface IFrameLayer : IDisposable
{
    /// <summary>The <see cref="IFrameLayerPresenter.Id"/> of the presenter that should composite this layer.</summary>
    string PresenterId { get; }
    /// <summary>Identifies this layer among others from the same presenter (e.g. for replace-in-place updates).</summary>
    string Key { get; }
    /// <summary>The cell area this layer occupies.</summary>
    Rect Area { get; }
}
/// <summary>Composites layers submitted with a matching <see cref="IFrameLayer.PresenterId"/>, registered
/// via <see cref="TerminalSession.RegisterPresenter"/>. Owned by the session from registration until
/// disposed or replaced.</summary>
public interface IFrameLayerPresenter : IDisposable
{
    /// <summary>The id layers must set as their <see cref="IFrameLayer.PresenterId"/> to reach this presenter.</summary>
    string Id { get; }
    /// <summary>Prepares this frame's <paramref name="layers"/> for commit; valid only during the call,
    /// and may retain only its own uploaded ids/copies - never <paramref name="context"/>, a layer, or a span.</summary>
    void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers);
    /// <summary>Finalizes and emits whatever <see cref="Prepare"/> staged, sharing the session's write
    /// transaction rather than an independent one.</summary>
    void Commit();
    /// <summary>Discards any retained presentation state, forcing the next frame to redraw from scratch.</summary>
    void Invalidate();
}

/// <summary>Marks a presenter that can render ANY submitted layer - regardless of its own
/// <see cref="IFrameLayer.PresenterId"/> - purely as cells via <see cref="FrameLayerContext.PaintFallback"/>/
/// <see cref="FrameLayerContext.Clear"/>, never protocol bytes. Registered via the ordinary
/// <see cref="TerminalSession.RegisterPresenter"/> path; the first registered instance of this interface
/// is where the frame transaction routes every layer caught in a cross-presenter overlap (see
/// <see cref="TerminalSession.RegisterPresenter"/>'s remarks), since no cross-protocol z-order can be
/// assumed for the overlapping region.</summary>
public interface ICellFallbackPresenter : IFrameLayerPresenter
{
}

/// <summary>Scoped cell-view/protocol-writer context passed to <see cref="IFrameLayerPresenter.Prepare"/>.
/// A <c>readonly ref struct</c>: valid only for the duration of that call, never stored or captured.</summary>
public readonly ref struct FrameLayerContext
{
    private readonly CellBuffer _buffer;
    private readonly ArrayBufferWriter<byte>? _prelude;
    private readonly ArrayBufferWriter<byte>? _epilogue;
    /// <summary>Constructs a fallback-paint-only context with no protocol writers: <see cref="WritePrelude"/>
    /// and <see cref="WriteEpilogue"/> throw <see cref="InvalidOperationException"/> if called. Used by
    /// tests that exercise only the universal cell-fallback path (e.g. <c>BlocksPresenter</c>, which never
    /// writes protocol bytes).</summary>
    internal FrameLayerContext(CellBuffer buffer) { _buffer = buffer; _prelude = null; _epilogue = null; }
    /// <summary>Constructs a full transaction context whose <see cref="WritePrelude"/>/<see cref="WriteEpilogue"/>
    /// stage bytes into the frame transaction's own buffers, shared by every presenter prepared this frame.</summary>
    internal FrameLayerContext(CellBuffer buffer, ArrayBufferWriter<byte> prelude, ArrayBufferWriter<byte> epilogue)
    {
        _buffer = buffer;
        _prelude = prelude ?? throw new ArgumentNullException(nameof(prelude));
        _epilogue = epilogue ?? throw new ArgumentNullException(nameof(epilogue));
    }
    /// <summary>The full frame area, in cells.</summary>
    public Rect Area => new(0, 0, _buffer.Width, _buffer.Height);
    /// <summary>Writes <paramref name="text"/> into <paramref name="area"/> of the transaction's fallback
    /// cell buffer - not directly to the transport - for presenters without protocol support on the
    /// current terminal.</summary>
    public void PaintFallback(Rect area, StyledText text) => _buffer.PutText(new Point(area.X, area.Y), text.ToString(), text.Count == 0 ? Style.Default : text[0].Style);
    /// <summary>Fills <paramref name="area"/> of the fallback cell buffer with <paramref name="style"/>.</summary>
    public void Clear(Rect area, Style style = default) => _buffer.Fill(area, Cell.Empty(style));
    /// <summary>Stages <paramref name="bytes"/> to be written to the transport immediately before this
    /// frame's cell diff - the transaction's cleanup/removal slot (e.g. deleting a placement no longer
    /// present this frame). Every presenter's prelude bytes from this frame are concatenated, in the order
    /// their <c>Prepare</c> ran, ahead of the diff.</summary>
    /// <exception cref="InvalidOperationException">This context was constructed without a prelude writer
    /// (e.g. a test exercising only the fallback-paint path).</exception>
    public void WritePrelude(ReadOnlySpan<byte> bytes)
    {
        if (_prelude is null) throw new InvalidOperationException("This FrameLayerContext has no prelude writer; protocol bytes cannot be staged outside a real frame transaction.");
        _prelude.Write(bytes);
    }
    /// <summary>Stages <paramref name="bytes"/> to be written to the transport immediately after this
    /// frame's cell diff - the transaction's upload/placement slot. Every presenter's epilogue bytes from
    /// this frame are concatenated, in the order their <c>Prepare</c> ran, after the diff.</summary>
    /// <exception cref="InvalidOperationException">This context was constructed without an epilogue writer
    /// (e.g. a test exercising only the fallback-paint path).</exception>
    public void WriteEpilogue(ReadOnlySpan<byte> bytes)
    {
        if (_epilogue is null) throw new InvalidOperationException("This FrameLayerContext has no epilogue writer; protocol bytes cannot be staged outside a real frame transaction.");
        _epilogue.Write(bytes);
    }
}

/// <summary>Synchronous view over the session's current back buffer for one <see cref="TerminalSession.Draw"/>
/// callback. A <c>readonly ref struct</c>: cannot be stored in a field, captured by a lambda, returned, or
/// used after the callback returns.</summary>
public readonly ref struct Frame
{
    private readonly CellBuffer _buffer;
    private readonly Rect _area;
    private readonly Action<Point>? _cursor;
    private readonly Action<IFrameLayer>? _submitLayer;
    /// <summary>Constructs a frame borrowing <paramref name="buffer"/> for <paramref name="area"/>, with
    /// <paramref name="cursor"/> and <paramref name="submitLayer"/> callbacks routing back to the owning session.</summary>
    internal Frame(CellBuffer buffer, Rect area, Action<Point>? cursor, Action<IFrameLayer>? submitLayer = null) { _buffer = buffer; _area = area; _cursor = cursor; _submitLayer = submitLayer; }
    /// <summary>The full drawable area, in cells.</summary>
    public Rect Area => _area;
    /// <summary>Renders <paramref name="widget"/> into <paramref name="area"/> of the shared back buffer.</summary>
    public void Render<TWidget>(TWidget widget, Rect area) where TWidget : IWidget { var buffer = _buffer; widget.Render(area, ref buffer); }
    /// <summary>Renders <paramref name="widget"/> into <paramref name="area"/>, threading <paramref name="state"/>
    /// through so the widget can read and update it in place.</summary>
    public void RenderStateful<TWidget, TState>(TWidget widget, Rect area, ref TState state) where TWidget : IStatefulWidget<TState> { var buffer = _buffer; widget.Render(area, ref buffer, ref state); }
    /// <summary>Requests the terminal cursor be placed at <paramref name="position"/> after this frame is
    /// written. Overwritten by any later call within the same frame.</summary>
    public void SetCursor(Point position) => _cursor?.Invoke(position);
    /// <summary>Submits a pixel/image layer (e.g. <c>PixelLease</c>) to be composited by its
    /// <see cref="IFrameLayer.PresenterId"/>-matching presenter after this frame's cell content is
    /// written, sharing the terminal's existing write transaction rather than an independent one.
    /// A layer with no registered presenter for its <see cref="IFrameLayer.PresenterId"/> is dropped
    /// (disposed) - the caller is responsible for choosing an ID a registered presenter actually owns,
    /// typically via <c>ImageProtocolNegotiator</c>.</summary>
    public void SubmitLayer(IFrameLayer layer) => _submitLayer?.Invoke(layer);
    /// <summary>Intersects <paramref name="area"/> with this frame's own area, yielding a scope widgets can
    /// use to bound their drawing without a separate clip stack.</summary>
    public ClipScope Clip(Rect area) => new(_area.Intersect(area));
    /// <summary>A frame over the same cells whose <see cref="Area"/> is this frame's area intersected with <paramref name="area"/> and which writes only inside that rectangle: every <c>CellBuffer</c> write made through the returned frame (widgets rendered with <see cref="Render{TWidget}"/>, anything done to <see cref="Buffer"/>) is dropped outside it, and a wide glyph that would cross its edge is not written. Clips nest: clipping a clipped frame can only narrow it. The cursor and layer callbacks are shared with this frame, so <see cref="SetCursor"/> and <see cref="SubmitLayer"/> are not clipped. Like the frame it came from the result is a borrowed <c>ref struct</c>: use it only inside the callback that supplied the original, and never store it.</summary>
    public Frame Clipped(Rect area)
    {
        var clipped = _area.Intersect(area);
        return new Frame(_buffer.WithClip(clipped), clipped, _cursor, _submitLayer);
    }
    /// <summary>The clipped area produced by <see cref="Clip"/>.</summary>
    public readonly ref struct ClipScope
    {
        /// <summary>The clipped area.</summary>
        public Rect Area { get; }
        internal ClipScope(Rect area) => Area = area;
    }
    /// <summary>The frame's backing cell storage. Mutating methods called on this value (e.g. SetCell)
    /// still write through to the frame's shared underlying array even though this property returns a
    /// copy of the CellBuffer wrapper - CellBuffer's own mutations always go through its wrapped
    /// <c>Cell[]</c> reference, never reassign it.</summary>
    public CellBuffer Buffer => _buffer;
    internal Cell[] CopyCells() => _buffer.CopyCells();
}

/// <summary>Owns one <see cref="ITerminalTransport"/> for the process's lifetime: applies/restores
/// terminal modes, negotiates capabilities, parses input into <see cref="TerminalEvent"/>s, and diffs and
/// writes each drawn frame. Only one session may hold the terminal at a time; a second concurrent
/// <see cref="OpenAsync(TerminalOptions,CancellationToken)"/> throws <see cref="TerminalOwnershipException"/>.</summary>
public sealed class TerminalSession : IAsyncDisposable
{
    private static int s_owner;
    private ITerminalTransport _transport; private readonly TerminalOptions _options; private Cell[] _front = []; private Cell[] _backCells = []; private int _backWidth; private int _backHeight; private bool _drawing; private bool _closed; private bool _invalid = true; private Point? _cursor;
    private bool _mouseEncodingAttempted;
    private bool _mouseTrackingAttempted;
    private bool _focusReportingAttempted;
    private bool _altScreenAttempted;
    private bool _cursorHideAttempted;
    private bool _wrapDisableAttempted;
    private bool _pasteAttempted;
    private bool _cursorShown;
    private bool _ownsTerminal;
    private bool _inlineReserved;
    private bool _inlineResetPending;
    private Point _parked;
    private readonly Terminal.InputParser _parser;
    private readonly Terminal.CapabilityNegotiator _capabilities;
    private readonly Queue<TerminalEvent> _pending = new();
    private readonly byte[] _readBuffer = new byte[4096];
    private int _reading;
    private bool _releaseEventsPushed;
    private readonly Dictionary<string, IFrameLayerPresenter> _presenters = [];
    private readonly List<string> _presenterOrder = [];
    private readonly List<IFrameLayer> _submittedLayers = [];
    private readonly ArrayBufferWriter<byte> _preludeBuffer = new();
    private readonly ArrayBufferWriter<byte> _epilogueBuffer = new();
    private static readonly TimeSpan ResizePollInterval = TimeSpan.FromMilliseconds(100);

    private TerminalSession(ITerminalTransport transport, TerminalOptions options, TerminalSize size)
    {
        _transport = transport; _options = options; InitBackBuffer(EffectiveSize(size).ToSize()); _front = (Cell[])_backCells.Clone();
        _capabilities = new Terminal.CapabilityNegotiator(new TerminalCapabilities { Terminal = Terminal.TerminalEnvironment.DetectKind() });
        _parser = new Terminal.InputParser { TimeProvider = options.TimeProvider, EscapeTimeout = options.EscapeTimeout };
        _parser.TimedOut += e => _pending.Enqueue(e);
        _parser.CapabilityReplyReceived += r =>
        {
            if (r.Kind == Terminal.CapabilityReplyKind.ClipboardContents) { CompleteClipboardRead(r.RawParams); return; }
            if (r.Kind == Terminal.CapabilityReplyKind.ColorSchemeReport) Interlocked.Or(ref _pendingModes, (int)Modes.Osc11Query);
            var before = _capabilities.Capabilities;
            if (!_capabilities.OnReply(r)) return;
            var caps = _capabilities.Complete();
            Interlocked.Or(ref _pendingModes, (int)(EligibleModes(caps) & ~EligibleModes(before)));
            _pending.Enqueue(new CapabilitiesChangedEvent(caps));
            UpdateEffectiveColorMode();
        };
        EffectiveColorMode = ResolveColorMode();
    }

    /// <summary>The color depth frames are encoded at. An explicit <see cref="TerminalOptions.ColorMode"/> wins; otherwise
    /// <c>NO_COLOR</c>, negotiated true color, <c>COLORTERM</c>, the identified terminal, the OS and <c>TERM</c> decide, in that order.
    /// Recomputed whenever capabilities change.</summary>
    public ColorMode EffectiveColorMode { get; private set; }

    internal bool IsInteractive => _transport.IsInteractive;

    private TaskCompletionSource<string?>? _clipboardRead;

    /// <summary>Writes a control sequence (for example an OSC 52 clipboard write) as its own transaction. Dispatcher thread only, like <see cref="Draw"/>.</summary>
    internal async ValueTask WriteControlAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("A control sequence cannot be written from inside Draw.");
        await _transport.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the host terminal for its clipboard (OSC 52) and waits for the reply. A reply that arrives while no request is outstanding is ignored.</summary>
    /// <exception cref="TimeoutException">No reply arrived within <paramref name="timeout"/>.</exception>
    internal async ValueTask<string?> ReadClipboardAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _clipboardRead, pending, null) is not null) return null; // a read is already outstanding
        try
        {
            await WriteControlAsync("\x1b]52;c;?\x1b\\"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            return await pending.Task.WaitAsync(timeout, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref _clipboardRead, null, pending); }
    }

    private void CompleteClipboardRead(string base64)
    {
        if (base64 == "?") return; // the terminal echoing the query, not contents
        var pending = Interlocked.Exchange(ref _clipboardRead, null);
        if (pending is null) return;
        try { pending.TrySetResult(Encoding.UTF8.GetString(Convert.FromBase64String(base64))); }
        catch (FormatException) { pending.TrySetResult(null); }
    }

    private void UpdateEffectiveColorMode()
    {
        var mode = ResolveColorMode();
        if (mode == EffectiveColorMode) return;
        EffectiveColorMode = mode;
        _invalid = true;
    }

    private ColorMode ResolveColorMode()
    {
        if (_options.ColorMode != ColorMode.Auto) return _options.ColorMode;
        if (Terminal.TerminalEnvironment.Get("NO_COLOR") is not null) return ColorMode.None;
        var caps = _capabilities.Capabilities;
        if (caps.TrueColor == CapabilityState.Supported) return ColorMode.TrueColor;
        if (Terminal.TerminalEnvironment.Get("COLORTERM") is "truecolor" or "24bit") return ColorMode.TrueColor;
        if (caps.Terminal is TerminalKind.Kitty or TerminalKind.WezTerm or TerminalKind.Ghostty or TerminalKind.ITerm2 or TerminalKind.WindowsTerminal or TerminalKind.Foot or TerminalKind.Alacritty or TerminalKind.VsCode or TerminalKind.XtermJs) return ColorMode.TrueColor;
        if (OperatingSystem.IsWindows()) return ColorMode.TrueColor;
        if (Terminal.TerminalEnvironment.Get("TERM") is { } term && term.Contains("256color", StringComparison.Ordinal)) return ColorMode.Ansi256;
        return ColorMode.Ansi16;
    }

    /// <summary>Opens a session over the OS-selected native or plain transport (see
    /// <see cref="SystemTerminalTransport.Open"/>).</summary>
    /// <exception cref="TerminalOwnershipException">A session already owns the terminal.</exception>
    public static ValueTask<TerminalSession> OpenAsync(TerminalOptions options, CancellationToken cancellationToken = default) { var transport = SystemTerminalTransport.Open(options); return OpenAsync(transport, options, cancellationToken); }
    /// <summary>Opens a session over a caller-supplied <paramref name="transport"/>, transferring its
    /// ownership to the session - including disposal if the open fails. Sends the capability-negotiation
    /// queries (see <see cref="Terminal.CapabilityNegotiator.BuildQueries"/>) when <paramref name="transport"/>
    /// is interactive.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="transport"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="TerminalOwnershipException">A session already owns the terminal.</exception>
    public static async ValueTask<TerminalSession> OpenAsync(ITerminalTransport transport, TerminalOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport); ArgumentNullException.ThrowIfNull(options);
        var ownsTerminal = transport is SystemTerminalTransport;
        if (ownsTerminal && Interlocked.CompareExchange(ref s_owner, 1, 0) != 0) { await transport.DisposeAsync(); throw new TerminalOwnershipException(); }
        TerminalSession? session = null;
        try
        {
            session = new TerminalSession(transport, options, transport.GetSize()) { _ownsTerminal = ownsTerminal };
            await session._transport.EnterAsync(TerminalMode.Raw, cancellationToken);
            await session.EnableReportingModesAsync(cancellationToken);
            if (transport.IsInteractive) { foreach (var query in Terminal.CapabilityNegotiator.BuildQueries()) await transport.WriteAsync(query, cancellationToken); }
            return session;
        }
        catch
        {
            try
            {
                if (session is not null && session.HasAttemptedReportingModes)
                {
                    try { await session.DisableReportingModesAsync(CancellationToken.None); } catch { }
                    try { await transport.ExitAsync(CancellationToken.None); } catch { }
                }
            }
            finally
            {
                try { await transport.DisposeAsync(); }
                catch { }
                if (session is not null && session._ownsTerminal) Interlocked.Exchange(ref s_owner, 0);
            }
            throw;
        }
    }
    private bool HasAttemptedReportingModes => _altScreenAttempted || _cursorHideAttempted || _wrapDisableAttempted || _mouseEncodingAttempted || _mouseTrackingAttempted || _focusReportingAttempted || _pasteAttempted || _inlineReserved;

    private async ValueTask EnableReportingModesAsync(CancellationToken cancellationToken)
    {
        if (!_transport.IsInteractive) return;
        _cursorShown = false;
        if (_options.ViewportMode == ViewportMode.Fullscreen)
        {
            _altScreenAttempted = true;
            await _transport.WriteAsync("\x1b[?1049h\x1b[2J"u8.ToArray(), cancellationToken);
        }
        _cursorHideAttempted = true;
        await _transport.WriteAsync("\x1b[?25l"u8.ToArray(), cancellationToken);
        _wrapDisableAttempted = true;
        await _transport.WriteAsync("\x1b[?7l"u8.ToArray(), cancellationToken);
        if (_options.EnableMouse)
        {
            _mouseEncodingAttempted = true;
            await _transport.WriteAsync("\x1b[?1006h"u8.ToArray(), cancellationToken);
            _mouseTrackingAttempted = true;
            await _transport.WriteAsync("\x1b[?1003h"u8.ToArray(), cancellationToken);
        }
        if (_options.EnableFocusEvents)
        {
            _focusReportingAttempted = true;
            await _transport.WriteAsync("\x1b[?1004h"u8.ToArray(), cancellationToken);
        }
        if (_options.EnableBracketedPaste)
        {
            _pasteAttempted = true;
            await _transport.WriteAsync("\x1b[?2004h"u8.ToArray(), cancellationToken);
        }
        if (IsInline)
        {
            _inlineReserved = true;
            _parked = default;
            _inlineResetPending = false;
            await _transport.WriteAsync(InlineReserveBytes(), cancellationToken);
        }
        if (_title is not null)
        {
            await _transport.WriteAsync(TitleBytes(), cancellationToken);
            _titleSet = true;
        }
    }

    private bool IsInline => _options.ViewportMode == ViewportMode.Inline && _transport.IsInteractive;

    private TerminalSize EffectiveSize(TerminalSize live) => IsInline ? new TerminalSize(live.Width, Math.Min(Math.Max(_options.InlineHeight, 1), live.Height)) : live;

    /// <summary>Claims the inline region at the cursor: a carriage return, then enough line feeds to scroll
    /// the screen so the region's rows exist, then back up to its top row.</summary>
    private byte[] InlineReserveBytes()
    {
        var h = _backHeight;
        var text = new StringBuilder("\r");
        if (h > 1) text.Append('\n', h - 1).Append("\x1b[").Append(h - 1).Append('A');
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>Erases the region (cursor to its top row, then clear to the end of screen) and claims it again.</summary>
    private byte[] InlineResetBytes()
    {
        var text = new StringBuilder("\r");
        if (_parked.Y > 0) text.Append("\x1b[").Append(_parked.Y).Append('A');
        text.Append("\x1b[J");
        return [.. Encoding.ASCII.GetBytes(text.ToString()), .. InlineReserveBytes()];
    }

    /// <summary>Leaves the cursor on the line below the region so the shell prompt follows the last frame.</summary>
    private byte[] InlineReleaseBytes()
    {
        var text = new StringBuilder();
        var down = _backHeight - 1 - _parked.Y;
        if (down > 0) text.Append("\x1b[").Append(down).Append('B');
        text.Append("\r\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private async ValueTask DisableReportingModesAsync(CancellationToken cancellationToken)
    {
        Exception? first = null;
        if (_progressSet) { _progressSet = false; await TryWriteModeAsync("\x1b]9;4;0;0\x1b\\"u8.ToArray(), cancellationToken, exception => first ??= exception); }
        if (_titleSet) { _titleSet = false; await TryWriteModeAsync("\x1b[23;0t"u8.ToArray(), cancellationToken, exception => first ??= exception); }
        if (_inlineReserved) { _inlineReserved = false; await TryWriteModeAsync(InlineReleaseBytes(), cancellationToken, exception => first ??= exception); }
        // Modes enabled after a probe answer unwind first, newest capability last in, first out.
        _parser.PixelMouseCell = null;
        if (((Modes)_enabledModes).HasFlag(Modes.PixelMouse)) await TryWriteModeAsync("\x1b[?1016l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (((Modes)_enabledModes).HasFlag(Modes.ThemeReports)) await TryWriteModeAsync("\x1b[?2031l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (((Modes)_enabledModes).HasFlag(Modes.Grapheme)) await TryWriteModeAsync("\x1b[?2027l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        // modifyOtherKeys is only ever enabled where Kitty is not, so it unwinds before Kitty's pop.
        if (((Modes)_enabledModes).HasFlag(Modes.ModifyOtherKeys)) await TryWriteModeAsync("\x1b[>4;0m"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (((Modes)_enabledModes).HasFlag(Modes.Kitty)) await TryWriteModeAsync("\x1b[<u"u8.ToArray(), cancellationToken, exception => first ??= exception);
        Volatile.Write(ref _enabledModes, 0);
        Volatile.Write(ref _pendingModes, 0);
        if (_pasteAttempted) await TryWriteModeAsync("\x1b[?2004l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_focusReportingAttempted) await TryWriteModeAsync("\x1b[?1004l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_mouseTrackingAttempted) await TryWriteModeAsync("\x1b[?1003l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_mouseEncodingAttempted) await TryWriteModeAsync("\x1b[?1006l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_wrapDisableAttempted) await TryWriteModeAsync("\x1b[?7h"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_cursorHideAttempted) await TryWriteModeAsync("\x1b[?25h"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (_altScreenAttempted) await TryWriteModeAsync("\x1b[?1049l"u8.ToArray(), cancellationToken, exception => first ??= exception);
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }

    private async ValueTask TryWriteModeAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken, Action<Exception> capture)
    {
        try { await _transport.WriteAsync(bytes, cancellationToken); }
        catch (Exception exception) { capture(exception); }
    }
    /// <summary>The current back/front buffer size, updated on the next <see cref="ReadEventAsync"/> that
    /// observes a live size change.</summary>
    public TerminalSize Size => new(_backWidth, _backHeight);
    /// <summary>The capabilities negotiated so far; unresolved capabilities read as
    /// <see cref="CapabilityState.Unknown"/> until negotiation completes.</summary>
    public TerminalCapabilities Capabilities => _capabilities.Capabilities;

    /// <summary>Registers a presenter to receive layers submitted via <see cref="Frame.SubmitLayer"/>
    /// whose <see cref="IFrameLayer.PresenterId"/> matches <see cref="IFrameLayerPresenter.Id"/>. The
    /// session owns the presenter's lifetime from this point (disposed on session Dispose or replacement).
    /// Every registered presenter is prepared once per frame, even when no layer targets it (see
    /// <see cref="Draw"/>). When two layers from different registered presenters occupy overlapping cell
    /// areas in the same frame, both are withheld from their own presenter and routed instead to the first
    /// presenter registered here that implements <see cref="ICellFallbackPresenter"/> - registering one
    /// (e.g. <c>BlocksPresenter</c>) is how an application guarantees an overlapping image always renders
    /// as something rather than nothing; with none registered, an overlapping layer's area renders as
    /// nothing.</summary>
    public void RegisterPresenter(IFrameLayerPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        if (_presenters.Remove(presenter.Id, out var previous)) previous.Dispose();
        else _presenterOrder.Add(presenter.Id);
        _presenters[presenter.Id] = presenter;
    }
    /// <summary>Unregisters and disposes the presenter with the given <paramref name="id"/>, if any.</summary>
    /// <returns>True if a presenter was found and removed.</returns>
    public bool UnregisterPresenter(string id)
    {
        if (!_presenters.Remove(id, out var presenter)) return false;
        _presenterOrder.Remove(id);
        presenter.Dispose();
        return true;
    }

    /// <summary>Resizes the back/front buffers to match a live size change and forces the next Draw to
    /// be a full redraw. Never called concurrently with Draw: both run on the dispatcher thread.</summary>
    private void Resize(TerminalSize size)
    {
        if (size.Width == _backWidth && size.Height == _backHeight) return;
        InitBackBuffer(size.ToSize());
        if (IsInline) _inlineResetPending = true;
        _front = (Cell[])_backCells.Clone();
        _invalid = true;
        InvalidatePresenters();
        _cursor = null;
    }
    private void InitBackBuffer(Size size)
    {
        _backWidth = size.Width; _backHeight = size.Height;
        _backCells = new Cell[size.Area];
        Array.Fill(_backCells, Cell.Empty());
    }
    /// <summary>Reconstructs a <see cref="CellBuffer"/> view over this session's back-buffer storage.
    /// Cheap (four-field struct, no allocation); CellBuffer's mutating methods always write through its
    /// wrapped array reference, so any number of views reconstructed this way observe/apply the same
    /// edits as if a single persistent instance were held - which a ref struct cannot be, as a field.</summary>
    private CellBuffer Back => new(_backCells, _backWidth, _backHeight, Style.Default);

    /// <summary>Waits for and returns the next input, resize, or lifecycle event. Polls the transport's
    /// live size every 100ms (see <see cref="ResizePollInterval"/>) alongside reading bytes, so a resize is
    /// observed even on platforms without a reliable resize signal. A read returning 0 bytes surfaces a
    /// <see cref="TerminalClosedEvent"/>.</summary>
    /// <exception cref="InvalidOperationException">A call is already outstanding; only one consumer is permitted at a time.</exception>
    public async ValueTask<TerminalEvent> ReadEventAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _reading, 1) != 0) throw new InvalidOperationException("ReadEventAsync permits only one outstanding consumer.");
        try
        {
            while (true)
            {
                if (_pending.TryDequeue(out var queued)) return queued;

                var liveSize = EffectiveSize(_transport.GetSize());
                if (liveSize.Width != _backWidth || liveSize.Height != _backHeight) { Resize(liveSize); return new ResizeEvent(liveSize); }

                using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                pollCts.CancelAfter(ResizePollInterval);
                int count;
                try { count = await _transport.ReadAsync(_readBuffer, pollCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; } // 100ms tick: recheck size, no data
                cancellationToken.ThrowIfCancellationRequested();
                if (count == 0) return new TerminalClosedEvent();

                foreach (var evt in _parser.Parse(_readBuffer.AsSpan(0, count))) _pending.Enqueue(evt);
                if (_pending.Count == 0) continue; // mid-sequence; wait for more bytes
            }
        }
        finally { Volatile.Write(ref _reading, 0); }
    }
    private long _frameNumber;

    /// <summary>What the most recent successful <see cref="Draw"/> did: its number, how long rendering and encoding took, how many bytes it wrote and how many cells changed. All zero before the first frame. Read it on the dispatcher thread.</summary>
    public FrameStatistics LastFrameStatistics { get; private set; }

    /// <summary>Renders one frame as a single serialized transaction: clears the back buffer, runs
    /// <paramref name="render"/> against it, then prepares every registered presenter's share of the
    /// layers it submitted - before the cell diff is encoded, so fallback cells and staged protocol bytes
    /// are part of the very content that gets diffed and written. The whole transaction (any staged cleanup
    /// bytes, then the cell diff, then any staged upload bytes) is written to the transport in exactly one
    /// call. On success every registered presenter's <see cref="IFrameLayerPresenter.Commit"/> runs. On a
    /// failure during or after the write the front buffer is marked invalid and every registered presenter's
    /// <see cref="IFrameLayerPresenter.Invalidate"/> runs, so the next successful <see cref="Draw"/> performs
    /// a full redraw and every presenter resends its state from scratch; a failure before the write (in
    /// <paramref name="render"/> or a presenter's <c>Prepare</c>) leaves committed state untouched, since
    /// nothing reached the terminal. Either way the exception is rethrown. Every layer submitted to this call - whether or not a presenter prepared it - is disposed
    /// before this method returns, including on failure.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="render"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The session has already been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called reentrantly from within another <see cref="Draw"/> call.</exception>
    public void Draw(FrameRenderer render)
    {
        ArgumentNullException.ThrowIfNull(render); if (_closed) throw new ObjectDisposedException(nameof(TerminalSession)); if (_drawing) throw new InvalidOperationException("Drawing is not reentrant.");
        _drawing = true;
        var frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var writeAttempted = false;
        var syncOpened = false;
        var taken = Modes.None;
        try
        {
            _preludeBuffer.ResetWrittenCount();
            _epilogueBuffer.ResetWrittenCount();
            _cursor = null;
            var back = Back;
            back.Clear();
            var frame = new Frame(back, new Rect(0, 0, back.Width, back.Height), p => _cursor = p, layer => _submittedLayers.Add(layer));
            render(frame);
            PrepareLayers(back);
            var renderDone = System.Diagnostics.Stopwatch.GetTimestamp();
            // Epilogue bytes (e.g. a Sixel raster's own cursor move) run after the diff, so the app's cursor
            // placement must follow them or the visible caret is left wherever the last image was drawn.
            var inline = IsInline;
            var cursorAfterEpilogue = !inline && _epilogueBuffer.WrittenCount > 0;
            Point? inlineCursor = inline && _cursor is Point rawCursor ? new Point(Math.Clamp(rawCursor.X, 0, Math.Max(0, back.Width - 1)), Math.Clamp(rawCursor.Y, 0, Math.Max(0, back.Height - 1))) : null;
            var options = new EncodeOptions(_invalid || (inline && _inlineResetPending), inline ? inlineCursor : cursorAfterEpilogue ? null : _cursor, EffectiveColorMode, inline ? _inlineResetPending ? default(Point) : _parked : null);
            var diff = AnsiEncoder.Encode(_front, back.AsSpan(), back.Width, options);
            if (inline && _inlineResetPending) diff = [.. InlineResetBytes(), .. diff];
            var bytes = CombineTransactionBytes(_preludeBuffer, diff, _epilogueBuffer, cursorAfterEpilogue ? _cursor : null);
            bytes = DecorateFrame(bytes, out taken, out var cursorShownAfter, out syncOpened);
            var encodeDone = System.Diagnostics.Stopwatch.GetTimestamp();
            var changedCells = 0;
            if (_invalid || (inline && _inlineResetPending)) changedCells = back.Width * back.Height;
            else { var previous = _front; var current = back.AsSpan(); for (var i = 0; i < current.Length && i < previous.Length; i++) if (previous[i] != current[i]) changedCells++; }
            writeAttempted = true;
            _transport.WriteAsync(bytes).AsTask().GetAwaiter().GetResult();
            Interlocked.Or(ref _enabledModes, (int)(taken & PersistentModes));
            // Kitty replaced modifyOtherKeys in this frame (the frame also wrote its CSI > 4 ; 0 m): it is no longer enabled.
            if (taken.HasFlag(Modes.Kitty)) Interlocked.And(ref _enabledModes, ~(int)Modes.ModifyOtherKeys);
            if (taken.HasFlag(Modes.Kitty) && _options.KittyKeyboardFlags.HasFlag(KittyKeyboardFlags.ReportEventTypes)) _releaseEventsPushed = true;
            LastFrameStatistics = new FrameStatistics(++_frameNumber, System.Diagnostics.Stopwatch.GetElapsedTime(frameStart, renderDone), System.Diagnostics.Stopwatch.GetElapsedTime(renderDone, encodeDone), bytes.Length, changedCells);
            if (taken.HasFlag(Modes.PixelMouse)) _parser.PixelMouseCell = (_capabilities.Capabilities.CellPixelWidth, _capabilities.Capabilities.CellPixelHeight);
            _cursorShown = cursorShownAfter;
            if (inline) { _parked = inlineCursor ?? default; _inlineResetPending = false; }
            _front = back.CopyCells();
            _invalid = false;
            foreach (var presenter in _presenters.Values) presenter.Commit();
        }
        catch
        {
            // Before the write nothing reached the terminal: the front buffer and every presenter's committed
            // state are still accurate, and each presenter discards its own staging at its next Prepare.
            if (writeAttempted)
            {
                _invalid = true;
                InvalidatePresenters();
                // A failed write may have left a synchronized-output transaction open (contract: always end it).
                if (syncOpened) { try { _transport.WriteAsync("\x1b[?2026l"u8.ToArray()).AsTask().GetAwaiter().GetResult(); } catch { } }
                if (taken != Modes.None) Interlocked.Or(ref _pendingModes, (int)taken);
            }
            throw;
        }
        finally
        {
            foreach (var layer in _submittedLayers) layer.Dispose();
            _submittedLayers.Clear();
            _drawing = false;
        }
    }
    /// <summary>Session modes that can only be enabled once the terminal has answered a probe. They are written at the start of the
    /// next frame, never mid-frame, and unwound on disposal and suspension.</summary>
    [Flags]
    private enum Modes
    {
        None = 0,
        Kitty = 1,
        Grapheme = 2,
        ThemeReports = 4,
        PixelMouse = 8,
        // One-shot: re-ask for the default colours after a colour-scheme report. Never enabled, so never unwound.
        Osc11Query = 16,
        // xterm modifyOtherKeys level 2 (CSI > 4 ; 2 m), the fallback where the Kitty keyboard protocol is not available.
        ModifyOtherKeys = 32,
    }

    private const Modes PersistentModes = Modes.Kitty | Modes.Grapheme | Modes.ThemeReports | Modes.PixelMouse | Modes.ModifyOtherKeys;
    private int _pendingModes;
    private int _enabledModes;

    private Modes EligibleModes(TerminalCapabilities caps)
    {
        var modes = Modes.None;
        if (caps.KittyKeyboard == CapabilityState.Supported && _options.KittyKeyboardFlags != KittyKeyboardFlags.None) modes |= Modes.Kitty;
        if (_options.ModifyOtherKeysFallback && caps.ModifyOtherKeys == CapabilityState.Supported && caps.KittyKeyboard != CapabilityState.Supported) modes |= Modes.ModifyOtherKeys;
        if (caps.GraphemeClustering == CapabilityState.Supported) modes |= Modes.Grapheme;
        if (caps.ThemeReports == CapabilityState.Supported) modes |= Modes.ThemeReports;
        if (_options.EnablePixelMouse && _options.EnableMouse && caps.PixelMouse == CapabilityState.Supported && caps.CellPixelWidth > 0 && caps.CellPixelHeight > 0) modes |= Modes.PixelMouse;
        return modes;
    }

    private void RearmPendingModes() => Interlocked.Or(ref _pendingModes, (int)EligibleModes(_capabilities.Capabilities));

    /// <summary>Adds the session-mode bytes a frame carries: any newly enabled modes (first), the cursor
    /// visibility toggle (last), and the synchronized-output wrapper when the terminal supports mode 2026 and
    /// the frame writes anything. Returns <paramref name="bytes"/> itself, unchanged, when there is nothing to add.</summary>
    private byte[] DecorateFrame(byte[] bytes, out Modes taken, out bool cursorShownAfter, out bool syncOpened)
    {
        taken = Modes.None; syncOpened = false; cursorShownAfter = _cursorShown;
        if (!_transport.IsInteractive) return bytes;
        var pending = (Modes)Interlocked.Exchange(ref _pendingModes, 0);
        var enabled = (Modes)Volatile.Read(ref _enabledModes);
        taken = pending & ~enabled;
        // Kitty supersedes modifyOtherKeys: a Kitty push replaces a queued or active one, and an active one is switched off first.
        var retireModifyOtherKeys = taken.HasFlag(Modes.Kitty) && enabled.HasFlag(Modes.ModifyOtherKeys);
        if (taken.HasFlag(Modes.Kitty)) taken &= ~Modes.ModifyOtherKeys;
        byte[] modeBytes = [];
        if (taken != Modes.None)
        {
            var text = new StringBuilder();
            if (retireModifyOtherKeys) text.Append("\x1b[>4;0m");
            if (taken.HasFlag(Modes.Kitty)) text.Append("\x1b[>").Append((int)_options.KittyKeyboardFlags).Append('u');
            if (taken.HasFlag(Modes.ModifyOtherKeys)) text.Append("\x1b[>4;2m");
            if (taken.HasFlag(Modes.Grapheme)) text.Append("\x1b[?2027h");
            if (taken.HasFlag(Modes.ThemeReports)) text.Append("\x1b[?2031h");
            if (taken.HasFlag(Modes.PixelMouse)) text.Append("\x1b[?1016h");
            if (taken.HasFlag(Modes.Osc11Query)) text.Append("\x1b]11;?\x1b\\");
            modeBytes = Encoding.ASCII.GetBytes(text.ToString());
        }
        ReadOnlySpan<byte> cursorToggle = [];
        if (_cursorHideAttempted)
        {
            var wantShown = _cursor.HasValue;
            if (wantShown != _cursorShown) { cursorToggle = wantShown ? "\x1b[?25h"u8 : "\x1b[?25l"u8; cursorShownAfter = wantShown; }
        }
        var sync = bytes.Length + cursorToggle.Length > 0 && _capabilities.Capabilities.SynchronizedOutput == CapabilityState.Supported;
        if (modeBytes.Length == 0 && cursorToggle.Length == 0 && !sync) return bytes;
        ReadOnlySpan<byte> begin = sync ? "\x1b[?2026h"u8 : [];
        ReadOnlySpan<byte> end = sync ? "\x1b[?2026l"u8 : [];
        var result = new byte[modeBytes.Length + begin.Length + bytes.Length + cursorToggle.Length + end.Length];
        var span = result.AsSpan();
        modeBytes.CopyTo(span); span = span[modeBytes.Length..];
        begin.CopyTo(span); span = span[begin.Length..];
        bytes.CopyTo(span); span = span[bytes.Length..];
        cursorToggle.CopyTo(span); span = span[cursorToggle.Length..];
        end.CopyTo(span);
        syncOpened = sync;
        return result;
    }
    private string? _title;
    private bool _titleSet;
    private bool _progressSet;

    /// <summary>Removes control characters (so text can never inject terminal sequences) and caps the result at <paramref name="maxLength"/> UTF-16 units without splitting a surrogate pair.</summary>
    internal static string SanitiseControlText(string text, int maxLength = int.MaxValue)
    {
        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var ch in text)
        {
            if (ch < 0x20 || ch == 0x7f || (ch >= 0x80 && ch <= 0x9f)) continue;
            if (sb.Length >= maxLength) break;
            sb.Append(ch);
        }
        if (sb.Length > 0 && sb.Length == maxLength && char.IsHighSurrogate(sb[^1])) sb.Length--;
        return sb.ToString();
    }

    private byte[] TitleBytes()
    {
        var sequence = new StringBuilder();
        if (!_titleSet) sequence.Append("\x1b[22;0t");
        sequence.Append("\x1b]2;").Append(_title).Append("\x1b\\");
        return Encoding.UTF8.GetBytes(sequence.ToString());
    }

    /// <summary>Sets the terminal window title. The first call saves the current title (<c>CSI 22;0 t</c>) so disposal can restore it (<c>CSI 23;0 t</c>). Control characters are removed and the title is capped at 256 UTF-16 units; null sets an empty title. Does nothing on a non-interactive transport. Dispatcher thread only, not from inside <see cref="Draw"/>.</summary>
    /// <param name="title">The new title, or null to clear it.</param>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from inside <see cref="Draw"/>.</exception>
    public void SetTitle(string? title)
    {
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("SetTitle cannot be called from inside Draw.");
        _title = SanitiseControlText(title ?? string.Empty, 256);
        if (!_transport.IsInteractive) return;
        _transport.WriteAsync(TitleBytes()).AsTask().GetAwaiter().GetResult();
        _titleSet = true;
    }

    /// <summary>Asks the terminal for its ANSI colours 0-15 (<c>OSC 4 ; N ; ?</c> for each N). Replies arrive as input and raise <see cref="CapabilitiesChangedEvent"/> one by one, each filling one entry of <see cref="TerminalCapabilities.Palette"/>; a terminal that does not answer simply never changes it, so a caller that needs a fallback waits for the event for as long as it is willing to. Nothing is sent on a non-interactive transport. Dispatcher thread only, not from inside <see cref="Draw"/>.</summary>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from inside <see cref="Draw"/>.</exception>
    public void QueryPalette()
    {
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("QueryPalette cannot be called from inside Draw.");
        if (!_transport.IsInteractive) return;
        var query = new StringBuilder();
        for (var index = 0; index < Terminal.CapabilityNegotiator.PaletteSize; index++) query.Append("\x1b]4;").Append(index).Append(";?\x1b\\");
        _transport.WriteAsync(Encoding.ASCII.GetBytes(query.ToString())).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Asks the terminal for a desktop notification, using the protocol the identified terminal speaks: kitty (OSC 99), foot, Ghostty and WezTerm (OSC 777), iTerm2, Windows Terminal and ConEmu (OSC 9). Control characters are removed. Nothing is sent for any other terminal or on a non-interactive transport.</summary>
    /// <param name="title">The notification title.</param>
    /// <param name="body">The notification body.</param>
    /// <returns>True if a notification sequence was sent.</returns>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from inside <see cref="Draw"/>.</exception>
    public bool Notify(string title, string body)
    {
        ArgumentNullException.ThrowIfNull(title); ArgumentNullException.ThrowIfNull(body);
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("Notify cannot be called from inside Draw.");
        if (!_transport.IsInteractive) return false;
        title = SanitiseControlText(title); body = SanitiseControlText(body);
        string sequence;
        switch (Capabilities.Terminal)
        {
            case TerminalKind.Kitty:
                sequence = $"\x1b]99;i=1:d=0;{title}\x1b\\\x1b]99;i=1:d=1:p=body;{body}\x1b\\";
                break;
            case TerminalKind.Foot or TerminalKind.Ghostty or TerminalKind.WezTerm:
                sequence = $"\x1b]777;notify;{title.Replace(';', ',')};{body.Replace(';', ',')}\x1b\\";
                break;
            case TerminalKind.ITerm2 or TerminalKind.WindowsTerminal or TerminalKind.ConEmu:
                sequence = $"\x1b]9;{title}: {body}\x1b\\";
                break;
            default:
                return false;
        }
        _transport.WriteAsync(Encoding.UTF8.GetBytes(sequence)).AsTask().GetAwaiter().GetResult();
        return true;
    }

    /// <summary>Shows progress in the terminal's tab or taskbar (<c>OSC 9;4</c>) on Windows Terminal, ConEmu, Ghostty, WezTerm and iTerm2; disposal clears it. Nothing is sent for other terminals or on a non-interactive transport.</summary>
    /// <param name="state">The progress state; <see cref="TerminalProgressState.None"/> clears it.</param>
    /// <param name="percent">The completion, 0 to 100 (clamped); ignored for <see cref="TerminalProgressState.None"/> and <see cref="TerminalProgressState.Indeterminate"/>.</param>
    /// <returns>True if a progress sequence was sent.</returns>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from inside <see cref="Draw"/>.</exception>
    public bool SetProgress(TerminalProgressState state, int percent = 0)
    {
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("SetProgress cannot be called from inside Draw.");
        if (!_transport.IsInteractive || Capabilities.Terminal is not (TerminalKind.WindowsTerminal or TerminalKind.ConEmu or TerminalKind.Ghostty or TerminalKind.WezTerm or TerminalKind.ITerm2)) return false;
        percent = state is TerminalProgressState.None or TerminalProgressState.Indeterminate ? 0 : Math.Clamp(percent, 0, 100);
        _transport.WriteAsync(Encoding.ASCII.GetBytes($"\x1b]9;4;{(int)state};{percent}\x1b\\")).AsTask().GetAwaiter().GetResult();
        _progressSet = state != TerminalProgressState.None;
        return true;
    }
    /// <summary>Inserts <paramref name="text"/> into the scrollback above an inline region, then redraws the
    /// region below it. Call from the dispatcher thread, never from inside <see cref="Draw"/>. The write is one
    /// transaction (synchronized-output wrapped when supported). Newlines in <paramref name="text"/> start new
    /// lines; a final line break is always added. Over a non-interactive (plain) transport the text is written
    /// followed by a newline, with no escape sequences.</summary>
    /// <param name="text">The styled text to write; control characters other than tab and newline are dropped.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from inside <see cref="Draw"/>, or the viewport is not <see cref="ViewportMode.Inline"/>.</exception>
    public void WriteAbove(StyledText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_closed) throw new ObjectDisposedException(nameof(TerminalSession));
        if (_drawing) throw new InvalidOperationException("WriteAbove cannot be called from inside Draw.");
        if (!_transport.IsInteractive)
        {
            _transport.WriteAsync(Encoding.UTF8.GetBytes(text + "\n")).AsTask().GetAwaiter().GetResult();
            return;
        }
        if (_options.ViewportMode != ViewportMode.Inline) throw new InvalidOperationException("WriteAbove requires ViewportMode.Inline");
        var writer = new ArrayBufferWriter<byte>();
        AnsiEncoder.WriteAscii(writer, "\r");
        if (_parked.Y > 0) AnsiEncoder.WriteAscii(writer, $"\x1b[{_parked.Y}A");
        AnsiEncoder.WriteAscii(writer, "\x1b[J\x1b[?7h");
        AnsiEncoder.WriteStyledText(writer, text, EffectiveColorMode);
        AnsiEncoder.WriteAscii(writer, "\r\n\x1b[?7l");
        writer.Write(InlineReserveBytes());
        var sync = _capabilities.Capabilities.SynchronizedOutput == CapabilityState.Supported;
        var bytes = sync ? [.. "\x1b[?2026h"u8, .. writer.WrittenSpan, .. "\x1b[?2026l"u8] : writer.WrittenSpan.ToArray();
        _parked = default;
        _invalid = true;
        InvalidatePresenters();
        try { _transport.WriteAsync(bytes).AsTask().GetAwaiter().GetResult(); }
        catch
        {
            if (sync) { try { _transport.WriteAsync("\x1b[?2026l"u8.ToArray()).AsTask().GetAwaiter().GetResult(); } catch { } }
            throw;
        }
    }
    /// <summary>Combines a frame's staged cleanup/upload bytes with its cell diff into the single buffer the
    /// transaction writes to the transport in one call: <paramref name="prelude"/> (cleanup, e.g. deleted
    /// placements) first, then <paramref name="diff"/> (the cell content itself), then
    /// <paramref name="epilogue"/> (uploads/placements), then <paramref name="trailingCursor"/>'s placement when
    /// given. Returns <paramref name="diff"/> itself, unchanged
    /// and with no extra allocation, when neither writer staged anything this frame - the common case for a
    /// session with no image layers.</summary>
    private static byte[] CombineTransactionBytes(ArrayBufferWriter<byte> prelude, byte[] diff, ArrayBufferWriter<byte> epilogue, Point? trailingCursor = null)
    {
        var cursor = trailingCursor is Point p ? Encoding.ASCII.GetBytes($"\x1b[{p.Y + 1};{p.X + 1}H") : [];
        if (prelude.WrittenCount == 0 && epilogue.WrittenCount == 0 && cursor.Length == 0) return diff;
        var combined = new byte[prelude.WrittenCount + diff.Length + epilogue.WrittenCount + cursor.Length];
        var span = combined.AsSpan();
        prelude.WrittenSpan.CopyTo(span);
        diff.CopyTo(span[prelude.WrittenCount..]);
        epilogue.WrittenSpan.CopyTo(span[(prelude.WrittenCount + diff.Length)..]);
        cursor.CopyTo(span[(prelude.WrittenCount + diff.Length + epilogue.WrittenCount)..]);
        return combined;
    }
    /// <summary>Prepares every registered presenter's share of this frame's submitted layers before the cell
    /// diff is encoded, so cleanup/upload bytes staged via <see cref="FrameLayerContext.WritePrelude"/>/
    /// <see cref="FrameLayerContext.WriteEpilogue"/> and any fallback cells painted via
    /// <see cref="FrameLayerContext.PaintFallback"/>/<see cref="FrameLayerContext.Clear"/> land in the same
    /// transaction as the content that provoked them. Every registered presenter is prepared exactly once,
    /// even with an empty layer span - the mechanism by which a placement a widget stopped submitting is
    /// removed. A layer whose area intersects another layer targeting a *different* registered presenter is
    /// withheld from its own presenter and routed instead, in submission order, to the first presenter
    /// registered that implements <see cref="ICellFallbackPresenter"/>, since no cross-protocol z-order can
    /// be assumed; with no such presenter registered, those layers are prepared by nobody (Draw's own
    /// <c>finally</c> still disposes them). A layer whose <see cref="IFrameLayer.PresenterId"/> has no
    /// registered presenter never participates in overlap detection and is never prepared by anyone.</summary>
    private void PrepareLayers(CellBuffer back)
    {
        if (_presenters.Count == 0) return;
        var context = new FrameLayerContext(back, _preludeBuffer, _epilogueBuffer);

        if (_submittedLayers.Count == 0)
        {
            foreach (var presenter in _presenters.Values) presenter.Prepare(context, []);
            return;
        }

        var candidates = new List<int>(_submittedLayers.Count);
        for (var i = 0; i < _submittedLayers.Count; i++)
            if (_presenters.ContainsKey(_submittedLayers[i].PresenterId)) candidates.Add(i);

        var parent = new int[candidates.Count];
        for (var a = 0; a < parent.Length; a++) parent[a] = a;
        for (var a = 0; a < candidates.Count; a++)
        {
            var la = _submittedLayers[candidates[a]];
            for (var b = a + 1; b < candidates.Count; b++)
            {
                var lb = _submittedLayers[candidates[b]];
                if (!la.Area.Intersect(lb.Area).IsEmpty) Union(parent, a, b);
            }
        }

        var idsByRoot = new Dictionary<int, HashSet<string>>();
        for (var a = 0; a < candidates.Count; a++)
        {
            var root = Find(parent, a);
            if (!idsByRoot.TryGetValue(root, out var ids)) idsByRoot[root] = ids = [];
            ids.Add(_submittedLayers[candidates[a]].PresenterId);
        }
        var overlappingRoots = new HashSet<int>();
        foreach (var (root, ids) in idsByRoot) if (ids.Count > 1) overlappingRoots.Add(root);

        string? fallbackId = null;
        if (overlappingRoots.Count > 0)
            foreach (var id in _presenterOrder)
                if (_presenters[id] is ICellFallbackPresenter) { fallbackId = id; break; }

        var byPresenter = new Dictionary<string, List<IFrameLayer>>();
        for (var a = 0; a < candidates.Count; a++)
        {
            var layer = _submittedLayers[candidates[a]];
            var targetId = overlappingRoots.Contains(Find(parent, a)) ? fallbackId : layer.PresenterId;
            if (targetId is null) continue;
            if (!byPresenter.TryGetValue(targetId, out var list)) byPresenter[targetId] = list = [];
            list.Add(layer);
        }

        foreach (var presenter in _presenters.Values)
        {
            var layers = byPresenter.TryGetValue(presenter.Id, out var list) ? list.ToArray() : [];
            presenter.Prepare(context, layers);
        }
    }
    private static int Find(int[] parent, int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
    private static void Union(int[] parent, int a, int b) { var ra = Find(parent, a); var rb = Find(parent, b); if (ra != rb) parent[ra] = rb; }
    /// <summary>Forces the next <see cref="Draw"/> to perform a full redraw instead of a diff (e.g. after a
    /// capability or theme change that invalidates previously written state).</summary>
    public void Invalidate()
    {
        _invalid = true;
        InvalidatePresenters();
    }
    /// <summary>A full redraw repaints every cell, including those under raster images, so every presenter
    /// must also resend its state rather than skip layers it believes are already on screen.</summary>
    private void InvalidatePresenters()
    {
        foreach (var presenter in _presenters.Values) presenter.Invalidate();
    }
    /// <summary>Captures the currently displayed cell content and cursor position, i.e. exactly what the most
    /// recent real <see cref="Draw"/> call wrote to the terminal - never a synthetic out-of-band render.
    /// The result is an owned copy and stays valid after later frames. Dispatcher thread only.</summary>
    /// <returns>The captured front buffer.</returns>
    public FrameCapture CaptureFront() => new((Cell[])_front.Clone(), Size.ToSize(), _cursor);
    /// <summary>Relinquishes the terminal to <paramref name="action"/> (exiting raw mode first) and
    /// re-enters it - forcing a full repaint - once <paramref name="action"/> completes, even if it throws.</summary>
    public async ValueTask SuspendAsync(Func<CancellationToken, ValueTask> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        Exception? transitionFailure = null;
        try
        {
            await DisableReportingModesAsync(CancellationToken.None);
            await _transport.ExitAsync(CancellationToken.None);
            await action(cancellationToken);
        }
        catch (Exception exception) { transitionFailure = exception; }

        Exception? restorationFailure = null;
        try
        {
            await _transport.EnterAsync(TerminalMode.Raw, CancellationToken.None);
            await EnableReportingModesAsync(CancellationToken.None);
            Invalidate();
            RearmPendingModes();
        }
        catch (Exception exception) { restorationFailure = exception; }

        if (transitionFailure is not null && restorationFailure is not null)
            throw new AggregateException(transitionFailure, restorationFailure);
        if (restorationFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(restorationFailure);
        if (transitionFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(transitionFailure);
    }
    /// <summary>Restores and disposes the transport, disposes any submitted layers and registered
    /// presenters, and releases terminal ownership. Idempotent. Before terminal mode restoration, runs the
    /// orderly teardown transaction (<see cref="TeardownPresentersAsync"/>) so every registered presenter
    /// gets one last chance to remove whatever it placed on the real terminal, through the same Prepare/
    /// Commit cycle as an ordinary frame rather than writing bytes from its own <c>Dispose</c>. After the modes are unwound and before raw mode ends, discards in-flight input
    /// as <see cref="TerminalOptions.ExitInputDrain"/> says, so Kitty key-release reports never reach the shell.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        Exception? first = null;
        try { await TeardownPresentersAsync().ConfigureAwait(false); }
        catch (Exception exception) { first ??= exception; }
        try { DisposePresenters(); }
        catch (Exception exception) { first ??= exception; }
        try { await DisableReportingModesAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception) { first ??= exception; }
        try { await DrainInputAsync().ConfigureAwait(false); }
        catch (Exception exception) { first ??= exception; }
        try { await _transport.ExitAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception) { first ??= exception; }
        try { await _transport.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception) { first ??= exception; }
        foreach (var layer in _submittedLayers)
        {
            try { layer.Dispose(); }
            catch (Exception exception) { first ??= exception; }
        }
        _submittedLayers.Clear();
        if (_ownsTerminal) Interlocked.Exchange(ref s_owner, 0);
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }
    /// <summary>Reads and discards input until the terminal has been quiet for <see cref="ExitInputDrain.Idle"/> or <see cref="ExitInputDrain.Max"/> has passed, both measured on
    /// <see cref="TerminalOptions.TimeProvider"/>. Runs after the Kitty flags are popped and before raw mode ends, so release reports that were already on their way are
    /// swallowed here instead of being typed into the shell. Does nothing when the options say so, on a non-interactive transport, or when the transport closes or fails.</summary>
    private async ValueTask DrainInputAsync()
    {
        var drain = _options.ExitInputDrain;
        if (!_transport.IsInteractive || drain.Max <= TimeSpan.Zero) return;
        if (drain.OnlyWhenReleaseEventsEnabled && !_releaseEventsPushed) return;
        // A ReadEventAsync the owner abandoned when it shut down may still be unwinding; two readers on one transport would split the bytes between them.
        for (var i = 0; i < 100 && Volatile.Read(ref _reading) != 0; i++) await Task.Delay(10).ConfigureAwait(false);
        var clock = _options.TimeProvider;
        var start = clock.GetTimestamp();
        var discard = new byte[256];
        while (true)
        {
            var remaining = drain.Max - clock.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) return;
            using var quiet = new CancellationTokenSource(remaining < drain.Idle ? remaining : drain.Idle, clock);
            try { if (await _transport.ReadAsync(discard, quiet.Token).ConfigureAwait(false) == 0) return; }
            catch (OperationCanceledException) { return; }
        }
    }
    /// <summary>Disposes every registered presenter, continuing past failures, then rethrows the first.</summary>
    private void DisposePresenters()
    {
        Exception? first = null;
        foreach (var presenter in _presenters.Values)
        {
            try { presenter.Dispose(); }
            catch (Exception exception) { first ??= exception; }
        }
        _presenters.Clear();
        _presenterOrder.Clear();
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }
    /// <summary>Runs the contract's orderly-teardown transaction: every registered presenter's <c>Prepare</c>
    /// is called once with an empty layer span - so each stages only whatever removal bytes it needs to take
    /// down its own previously-placed state, never a cell diff or a new upload - and those bytes (if any) are
    /// written to the transport as a single call, sharing the same staging buffers an ordinary <see cref="Draw"/>
    /// uses. On success every presenter's <c>Commit</c> finalizes the removal; on a broken transport,
    /// <c>Invalidate</c> discards local state instead, since the bytes cannot be assumed to have reached the
    /// terminal. Never throws: a broken transport during teardown must not prevent the rest of disposal
    /// (mode restoration, ownership release) from completing.</summary>
    private async ValueTask TeardownPresentersAsync()
    {
        if (_presenters.Count == 0) return;
        var (bytes, prepared) = StageTeardown();
        try
        {
            if (bytes.Length > 0) await _transport.WriteAsync(bytes).ConfigureAwait(false);
            foreach (var presenter in prepared) presenter.Commit();
        }
        catch
        {
            foreach (var presenter in _presenters.Values)
            {
                try { presenter.Invalidate(); }
                catch { /* best effort: local state is discarded by Dispose regardless */ }
            }
        }
    }
    /// <summary>Synchronous half of <see cref="TeardownPresentersAsync"/>: the borrowed
    /// <see cref="FrameLayerContext"/> and back buffer must not outlive the call, so they live only inside
    /// this non-async method. A presenter whose <c>Prepare</c> throws is skipped so the others still tear down.</summary>
    private (byte[] Bytes, List<IFrameLayerPresenter> Prepared) StageTeardown()
    {
        _preludeBuffer.ResetWrittenCount();
        _epilogueBuffer.ResetWrittenCount();
        var context = new FrameLayerContext(Back, _preludeBuffer, _epilogueBuffer);
        var prepared = new List<IFrameLayerPresenter>(_presenters.Count);
        foreach (var presenter in _presenters.Values)
        {
            try { presenter.Prepare(context, []); prepared.Add(presenter); }
            catch { /* best effort: one presenter's failure must not block the others' removal bytes */ }
        }
        return (CombineTransactionBytes(_preludeBuffer, [], _epilogueBuffer), prepared);
    }
}

/// <summary>Cell-level diffing between the previously written front buffer and the newly drawn back
/// buffer, used by <see cref="AnsiEncoder.Encode"/> to emit only the changed runs.</summary>
internal static class BufferDiffer
{
    /// <summary>True if any cell differs between <paramref name="before"/> and <paramref name="after"/>.</summary>
    public static bool HasChanges(ReadOnlySpan<Cell> before, ReadOnlySpan<Cell> after) => !before.SequenceEqual(after);
    /// <summary>Finds contiguous runs of cells that differ between <paramref name="before"/> and
    /// <paramref name="after"/>, treating any index beyond <paramref name="before"/>'s length as changed.</summary>
    /// <returns>Each run as a (start index, length) pair, in ascending order.</returns>
    public static IReadOnlyList<(int Start, int Length)> ChangedRuns(ReadOnlySpan<Cell> before, ReadOnlySpan<Cell> after)
    {
        var result = new List<(int, int)>(); var start = -1;
        for (var i = 0; i < after.Length; i++) { var changed = i >= before.Length || before[i] != after[i]; if (changed && start < 0) start = i; if ((!changed || i == after.Length - 1) && start >= 0) { var end = changed && i == after.Length - 1 ? i + 1 : i; result.Add((start, end - start)); start = -1; } }
        return result;
    }
}
/// <summary>Options for <see cref="AnsiEncoder.Encode"/>.</summary>
/// <param name="FullRedraw">Repaint every cell instead of only the changed runs.</param>
/// <param name="Cursor">Where to leave the cursor after the frame, or null to leave it where the last run ended.</param>
/// <param name="ColorMode">The color depth to emit; colors are reduced to it.</param>
/// <param name="RelativeOrigin">When set, addresses cells with CR/CUU/CUD/CUF relative to the region's top-left instead of absolute CUP, starting from this cursor position (inline viewports). The frame ends at <paramref name="Cursor"/>, or at (0, 0) when none is given.</param>
internal readonly record struct EncodeOptions(bool FullRedraw = false, Point? Cursor = null, ColorMode ColorMode = ColorMode.TrueColor, Point? RelativeOrigin = null);

/// <summary>Encodes a cell buffer diff (or full redraw) into the ANSI/VT escape bytes
/// <see cref="TerminalSession.Draw"/> writes to the transport.</summary>
internal static class AnsiEncoder
{
    /// <summary>Encodes the changed cells between <paramref name="before"/> and <paramref name="after"/>
    /// (or, when <see cref="EncodeOptions.FullRedraw"/> is set, every cell) as cursor-positioned, SGR-styled runs,
    /// split at row boundaries, followed by a final cursor placement if <see cref="EncodeOptions.Cursor"/> is given.
    /// Colors are reduced to <see cref="EncodeOptions.ColorMode"/> first.</summary>
    /// <returns>The complete write for one frame, ready to send to the transport.</returns>
    public static byte[] Encode(ReadOnlySpan<Cell> before, ReadOnlySpan<Cell> after, int width, in EncodeOptions options)
    {
        if (width <= 0) width = 1;
        var writer = new ArrayBufferWriter<byte>();
        var runs = options.FullRedraw ? FullRedrawRuns(after.Length, width) : SplitAtRowBoundaries(BufferDiffer.ChangedRuns(before, after), width);
        var relative = options.RelativeOrigin is not null;
        var curX = options.RelativeOrigin?.X ?? -1; var curY = options.RelativeOrigin?.Y ?? 0;
        foreach (var (start, length) in runs)
        {
            var y = start / width; var x = start % width;
            if (relative) MoveRelative(writer, x, y, ref curX, ref curY);
            else WriteAscii(writer, $"\x1b[{y + 1};{x + 1}H");
            Style? style = null;
            var linkOpen = false;
            for (var i = start; i < start + length && i < after.Length; i++)
            {
                var c = after[i];
                if (c.IsContinuation) continue;
                if (style != c.Style) { WriteSgr(writer, c.Style, options.ColorMode, ref linkOpen); style = c.Style; }
                // The buffer strips control characters as cells are written; this is the last check before the wire, for a cell that got in some other way.
                WriteUtf8(writer, TerminalText.HasControl(c.Glyph) ? TerminalText.StripControls(c.Glyph) : c.Glyph);
            }
            if (linkOpen) WriteAscii(writer, "\x1b]8;;\x1b\\");
            WriteAscii(writer, "\x1b[0m");
            curX = -1; // the column after a run is not tracked
        }
        if (relative) { var target = options.Cursor ?? default; MoveRelative(writer, target.X, target.Y, ref curX, ref curY); }
        else if (options.Cursor is Point p) WriteAscii(writer, $"\x1b[{p.Y + 1};{p.X + 1}H");
        return writer.WrittenSpan.ToArray();
    }

    // Addresses (x, y) relative to the region top-left with CR, CUU/CUD and CUF only; emits nothing when the
    // tracked cursor is already there.
    private static void MoveRelative(IBufferWriter<byte> writer, int x, int y, ref int curX, ref int curY)
    {
        if (curX == x && curY == y) return;
        WriteAscii(writer, "\r");
        var dy = y - curY;
        if (dy > 0) WriteAscii(writer, $"\x1b[{dy}B");
        else if (dy < 0) WriteAscii(writer, $"\x1b[{-dy}A");
        if (x > 0) WriteAscii(writer, $"\x1b[{x}C");
        curX = x; curY = y;
    }

    private static IEnumerable<(int Start, int Length)> FullRedrawRuns(int cellCount, int width)
    {
        for (var rowStart = 0; rowStart < cellCount; rowStart += width)
            yield return (rowStart, Math.Min(width, cellCount - rowStart));
    }

    private static IEnumerable<(int Start, int Length)> SplitAtRowBoundaries(IReadOnlyList<(int Start, int Length)> runs, int width)
    {
        foreach (var (start, length) in runs)
        {
            var pos = start; var remaining = length;
            while (remaining > 0)
            {
                var rowEnd = (pos / width + 1) * width;
                var take = Math.Min(remaining, rowEnd - pos);
                yield return (pos, take);
                pos += take; remaining -= take;
            }
        }
    }

    internal static void WriteAscii(IBufferWriter<byte> w, string text) { var span = w.GetSpan(text.Length); Encoding.ASCII.GetBytes(text, span); w.Advance(text.Length); }
    private static void WriteUtf8(IBufferWriter<byte> w, string text) { var n = Encoding.UTF8.GetByteCount(text); var span = w.GetSpan(n); Encoding.UTF8.GetBytes(text, span); w.Advance(n); }

    /// <summary>Writes <paramref name="text"/> with each run's style quantized to <paramref name="colorMode"/>. Control
    /// characters other than tab and newline are dropped so styled text can never inject terminal sequences;
    /// each newline becomes CR LF.</summary>
    internal static void WriteStyledText(IBufferWriter<byte> w, StyledText text, ColorMode colorMode)
    {
        foreach (var run in text)
        {
            var linkOpen = false;
            WriteSgr(w, run.Style, colorMode, ref linkOpen);
            var plain = new StringBuilder(run.Text.Length);
            foreach (var ch in run.Text)
            {
                if (ch == '\n') plain.Append("\r\n");
                else if (ch == '\t' || (ch >= 0x20 && ch != 0x7f && !(ch >= 0x80 && ch <= 0x9f))) plain.Append(ch);
            }
            WriteUtf8(w, plain.ToString());
            if (linkOpen) WriteAscii(w, "\x1b]8;;\x1b\\");
            WriteAscii(w, "\x1b[0m");
        }
    }

    private static void WriteSgr(IBufferWriter<byte> w, Style style, ColorMode colorMode, ref bool linkOpen)
    {
        if (linkOpen) { WriteAscii(w, "\x1b]8;;\x1b\\"); linkOpen = false; }
        WriteAscii(w, "\x1b[0m");
        var codes = new List<string>();
        if (style.Decorations.HasFlag(TextDecorations.Bold)) codes.Add("1");
        if (style.Decorations.HasFlag(TextDecorations.Dim)) codes.Add("2");
        if (style.Decorations.HasFlag(TextDecorations.Italic)) codes.Add("3");
        if (style.Decorations.HasFlag(TextDecorations.Underline))
            codes.Add("4:" + style.Underline switch { UnderlineStyle.Double => "2", UnderlineStyle.Curly => "3", UnderlineStyle.Dotted => "4", UnderlineStyle.Dashed => "5", _ => "1" });
        if (style.Decorations.HasFlag(TextDecorations.Reverse)) codes.Add("7");
        if (style.Decorations.HasFlag(TextDecorations.Hidden)) codes.Add("8");
        if (style.Decorations.HasFlag(TextDecorations.Strike)) codes.Add("9");
        if (style.Decorations.HasFlag(TextDecorations.Overline)) codes.Add("53");
        AppendColorCodes(codes, ColorQuantizer.Quantize(style.Foreground, colorMode), isBackground: false, colorMode);
        AppendColorCodes(codes, ColorQuantizer.Quantize(style.Background, colorMode), isBackground: true, colorMode);
        if (codes.Count > 0) WriteAscii(w, "\x1b[" + string.Join(';', codes) + "m");
        if (!string.IsNullOrEmpty(style.Link)) { WriteAscii(w, $"\x1b]8;;{style.Link}\x1b\\"); linkOpen = true; }
    }

    private static void AppendColorCodes(List<string> codes, Color color, bool isBackground, ColorMode colorMode)
    {
        switch (color.Kind)
        {
            case ColorKind.Indexed when colorMode == ColorMode.Ansi16:
                // Quantization guarantees index 0-15: the dedicated 30-37/90-97 and 40-47/100-107 forms.
                codes.Add(((color.Index < 8 ? (isBackground ? 40 : 30) : (isBackground ? 100 : 90)) + (color.Index & 7)).ToString());
                break;
            case ColorKind.Indexed: codes.Add(isBackground ? "48" : "38"); codes.Add("5"); codes.Add(color.Index.ToString()); break;
            case ColorKind.Rgb: codes.Add(isBackground ? "48" : "38"); codes.Add("2"); codes.Add(color.R.ToString()); codes.Add(color.G.ToString()); codes.Add(color.B.ToString()); break;
        }
    }
}
