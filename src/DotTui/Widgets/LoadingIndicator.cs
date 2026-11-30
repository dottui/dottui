// SPDX-License-Identifier: MIT

using DotTui.Input;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A set of spinner glyphs and how long each one stays on screen. Used by <see cref="LoadingIndicator.Frames"/>; <see cref="Spinner.Frames"/> takes the glyph list alone.
/// A frame is drawn as text, so it can be wider than one cell. An empty <paramref name="Frames"/> list means "no glyph".</summary>
/// <param name="Frames">The glyphs, shown in order and then repeated.</param>
/// <param name="Interval">How long each glyph is shown. A zero or negative interval stops the animation on the first glyph.</param>
public sealed record SpinnerFrames(IReadOnlyList<string> Frames, TimeSpan Interval)
{
    /// <summary>The ten Braille dots <c>⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏</c>, 80 ms each (pi's default).</summary>
    public static SpinnerFrames Braille { get; } = new(Array.AsReadOnly(["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"]), TimeSpan.FromMilliseconds(80));

    /// <summary>The four ASCII glyphs <c>|</c>, <c>/</c>, <c>-</c> and <c>\</c>, 100 ms each, for terminals and fonts without Braille.</summary>
    public static SpinnerFrames Ascii { get; } = new(Array.AsReadOnly(["|", "/", "-", "\\"]), TimeSpan.FromMilliseconds(100));
}

/// <summary>A one-row "working" indicator: an animated spinner glyph followed by a <see cref="Message"/>, with an optional key that cancels the work.
/// The glyph advances on the <see cref="Application"/> frame clock (<see cref="Application.RegisterAnimation"/>, so it follows <see cref="Application.TimeProvider"/>),
/// starting when the control is attached and stopping when it is detached. With <see cref="ApplicationOptions.ReducedMotion"/> the first glyph is shown without animating.
/// An empty <see cref="Frames"/> list draws the <see cref="Message"/> alone, with no glyph and no gap.</summary>
/// <remarks>The glyph is drawn in <see cref="ThemeToken.Accent"/>. Message runs that carry no style of their own are drawn in <see cref="ThemeToken.TextMuted"/>; a run with its own style keeps it.
/// When <see cref="CancelKey"/> is set the control is focusable, and a press of that key (while it has focus) cancels <see cref="Cancellation"/> and raises <see cref="Canceled"/>, once.</remarks>
public class LoadingIndicator : Control
{
    private readonly CancellationTokenSource _cancellation = new();
    private SpinnerFrames _frames = SpinnerFrames.Braille;
    private StyledText _message = new(Array.Empty<TextRun>());
    private KeyChord? _cancelKey;
    private int _glyphColumns = MeasureGlyphColumns(SpinnerFrames.Braille);
    private int _frameIndex;
    private bool _cancelled;
    private FrameClock? _clock;
    private Application? _clockOwner;

    /// <summary>The glyphs and the time each is shown; <see cref="SpinnerFrames.Braille"/> by default. Setting it while the control is attached restarts the animation from the first glyph.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public SpinnerFrames Frames
    {
        get => _frames;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ArgumentNullException.ThrowIfNull(value.Frames);
            if (ReferenceEquals(_frames, value)) return;
            _frames = value;
            _glyphColumns = MeasureGlyphColumns(value);
            if (IsAttached) StartClock(); else _frameIndex = 0;
            Invalidate();
        }
    }

    /// <summary>The text after the glyph; empty by default.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public StyledText Message
    {
        get => _message;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_message, value)) return;
            _message = value;
            Invalidate();
        }
    }

    /// <summary>The key that cancels the work, or null (the default) for an indicator that cannot be cancelled. Setting it makes the control <see cref="Control.Focusable"/>; it acts only while focused.</summary>
    public KeyChord? CancelKey
    {
        get => _cancelKey;
        init { _cancelKey = value; Focusable = value is not null; }
    }

    /// <summary>A token that is cancelled when <see cref="CancelKey"/> is pressed. It is never cancelled by anything else.</summary>
    public CancellationToken Cancellation => _cancellation.Token;

    /// <summary>Raised once, on the dispatcher thread, when <see cref="CancelKey"/> is pressed. <see cref="Cancellation"/> is already cancelled when it runs.</summary>
    public event Action? Canceled;

    // Test hooks: the index of the glyph on screen and the state of the frame animation of the current (or last) attachment.
    internal int FrameIndex => _frameIndex;
    internal AnimationState? ClockState => _clock?.State;

    /// <summary>Starts the frame animation on the application's clock.</summary>
    protected override void OnMounted() => StartClock();

    /// <summary>Cancels the frame animation.</summary>
    protected override void OnUnmounted() => StopClock();

    /// <summary>Requests the glyph column (as wide as the widest frame, so the message does not shift), a space, and the message, on one row.</summary>
    /// <param name="available">The space the parent can offer; the width is capped to it.</param>
    /// <returns>The control's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var messageColumns = MessageColumns();
        var width = _glyphColumns + (_glyphColumns > 0 && messageColumns > 0 ? 1 : 0) + messageColumns;
        return new DesiredSize(Math.Min(width, available.MaxWidth ?? width), 1);
    }

    /// <summary>Draws the current glyph in the accent style, then the message, clipped to <see cref="Control.Bounds"/>.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame)
    {
        var buffer = frame.Buffer;
        var y = Bounds.Y;
        var right = Bounds.Right;
        var x = Bounds.X;
        var messageColumns = MessageColumns();
        if (_frames.Frames.Count > 0)
            buffer.PutTextLine(new Rect(x, y, Math.Max(0, Math.Min(_glyphColumns, right - x)), 1), _frames.Frames[_frameIndex], ThemeStyle(ThemeToken.Accent));
        x += _glyphColumns;
        if (_glyphColumns > 0 && messageColumns > 0) x++;

        var muted = ThemeStyle(ThemeToken.TextMuted);
        foreach (var run in _message)
        {
            if (x >= right) break;
            buffer.PutTextLine(new Rect(x, y, right - x, 1), run.Text, run.Style == Style.Default ? muted : run.Style);
            x += new TextLayout(run.Text).DisplayWidth;
        }
    }

    /// <summary>Cancels <see cref="Cancellation"/> and raises <see cref="Canceled"/> when <see cref="CancelKey"/> is pressed; releases and repeats are ignored.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True when the event was the cancel key.</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (_cancelKey is not { } key || e.Action != KeyAction.Press || !key.Matches(e)) return false;
        if (_cancelled) return true;
        _cancelled = true;
        _cancellation.Cancel();
        Canceled?.Invoke();
        return true;
    }

    private int MessageColumns()
    {
        var columns = 0;
        foreach (var run in _message) columns += new TextLayout(run.Text).DisplayWidth;
        return columns;
    }

    private static int MeasureGlyphColumns(SpinnerFrames frames)
    {
        var widest = 0;
        foreach (var glyph in frames.Frames) widest = Math.Max(widest, new TextLayout(glyph).DisplayWidth);
        return widest;
    }

    private void SetFrameIndex(int index)
    {
        if (index == _frameIndex) return;
        _frameIndex = index;
        Invalidate();
    }

    private void StartClock()
    {
        StopClock();
        _frameIndex = 0;
        if (_frames.Frames.Count == 0) return;
        var app = Application;
        var clock = new FrameClock(this, _frames, app.TimeProvider) { RepeatCount = -1 };
        _clock = clock;
        _clockOwner = app;
        app.RegisterAnimation(clock);
        clock.Start();
    }

    private void StopClock()
    {
        if (_clock is null) return;
        _clock.Cancel();
        _clockOwner?.UnregisterAnimation(_clock);
        _clockOwner = null;
    }

    // One cycle is Interval x Count; the position inside it picks the glyph. Registered with RepeatCount = -1, so it loops until cancelled (reduced motion holds position zero).
    private sealed class FrameClock(LoadingIndicator owner, SpinnerFrames frames, TimeProvider clock) : Animation(clock)
    {
        public override TimeSpan Duration { get; } = frames.Interval * frames.Frames.Count;

        protected override void SeekCore(TimeSpan position)
        {
            var interval = frames.Interval;
            var index = interval <= TimeSpan.Zero ? 0L : position.Ticks / interval.Ticks;
            owner.SetFrameIndex((int)Math.Clamp(index, 0, frames.Frames.Count - 1));
        }
    }
}
