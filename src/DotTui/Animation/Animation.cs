// SPDX-License-Identifier: MIT

using System.Numerics;

namespace DotTui;

/// <summary>Lifecycle state of an <see cref="Animation"/>.</summary>
public enum AnimationState
{
    /// <summary>Constructed but not yet started.</summary>
    Idle,
    /// <summary>Advancing on each <see cref="Animation.Tick"/> call.</summary>
    Running,
    /// <summary>Started, then paused; elapsed time is frozen until <see cref="Animation.Resume"/>.</summary>
    Paused,
    /// <summary>Every repeat has been exhausted and <see cref="Animation.Completed"/> has fired.</summary>
    Completed,
    /// <summary>Stopped early via <see cref="Animation.Cancel"/> or <see cref="Animation.Dispose"/>; <see cref="Animation.Completed"/> never fires.</summary>
    Canceled
}

/// <summary>How a child animation is scheduled within a <see cref="Timeline"/>.</summary>
public enum TimelinePlacement
{
    /// <summary>Anchored to the timeline's own start (offset zero), alongside every other Parallel child.</summary>
    Parallel,
    /// <summary>Stacked after every previously-added Sequence child, advancing the timeline's running cumulative offset.</summary>
    Sequence
}

/// <summary>Standard easing curves mapping a normalized time position in [0, 1] to a normalized progress in [0, 1].</summary>
public static class Easing
{
    /// <summary>No easing; progress advances at a constant rate.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>The unmodified <paramref name="x"/>.</returns>
    public static double Linear(double x) => x;
    /// <summary>Accelerates from zero velocity.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double InQuad(double x) => x * x;
    /// <summary>Decelerates to zero velocity.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double OutQuad(double x) => 1 - (1 - x) * (1 - x);
    /// <summary>Accelerates then decelerates, symmetric about the midpoint.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double InOutQuad(double x) => x < .5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;
    /// <summary>Accelerates from zero velocity, more sharply than <see cref="InQuad"/>.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double InCubic(double x) => x * x * x;
    /// <summary>Decelerates to zero velocity, more sharply than <see cref="OutQuad"/>.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double OutCubic(double x) => 1 - Math.Pow(1 - x, 3);
    /// <summary>Accelerates then decelerates, more sharply than <see cref="InOutQuad"/>.</summary>
    /// <param name="x">Normalized time position in [0, 1].</param>
    /// <returns>Normalized progress in [0, 1].</returns>
    public static double InOutCubic(double x) => x < .5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;
}

/// <summary>Base for clock-driven animations. Progress is sampled from <see cref="TimeProvider"/> once
/// per <see cref="Tick"/> call (the Application frame loop calls Tick on every registered animation once
/// per frame - never a per-widget timer, never a busy loop). Delay/RepeatCount/AutoReverse remap elapsed
/// wall-clock time into a bounded [0, Duration] position before <see cref="SeekCore"/> applies it.</summary>
public abstract class Animation : IDisposable
{
    /// <summary>Current lifecycle state; transitions only through <see cref="Start"/>, <see cref="Pause"/>, <see cref="Resume"/>, <see cref="Cancel"/>, <see cref="Complete"/> and <see cref="Dispose"/>.</summary>
    public AnimationState State { get; protected set; } = AnimationState.Idle;
    /// <summary>Total playback length of a single cycle. Zero applies the end value once, on <see cref="Start"/>.</summary>
    public abstract TimeSpan Duration { get; }

    /// <summary>Shifts the start offset; no value is applied (playback is paused at its pre-Start state)
    /// until the delay elapses.</summary>
    public TimeSpan Delay { get; init; } = TimeSpan.Zero;
    /// <summary>Number of playback cycles; -1 means infinite. Default 1 (play once).</summary>
    public int RepeatCount { get; init; } = 1;
    /// <summary>Odd-numbered cycles (0-based) play in reverse when true.</summary>
    public bool AutoReverse { get; init; }
    /// <summary>When true, the animation does not animate: <see cref="Start"/> (or the next <see cref="Tick"/>, if it is
    /// already running) applies its final state once and completes, ignoring <see cref="Delay"/>. The final state is the
    /// end of the last cycle (the start value when <see cref="AutoReverse"/> makes the last cycle play in reverse); an
    /// infinitely repeating animation holds its start value as a static indicator. Set automatically by
    /// <see cref="Application.RegisterAnimation"/> when <see cref="ApplicationOptions.ReducedMotion"/> is true.</summary>
    public bool ReducedMotion { get; set; }
    /// <summary>Raised exactly once when every repeat has been exhausted, on the owning dispatcher thread that called <see cref="Tick"/>. Never raised by <see cref="Cancel"/>, <see cref="Dispose"/> or <see cref="Seek"/>.</summary>
    public event Action? Completed;

    /// <summary>The clock used to sample elapsed playback time; injected so tests can control time deterministically.</summary>
    protected TimeProvider TimeProvider { get; }
    private long _startTimestamp;
    private TimeSpan _accumulatedPause;
    private long _pauseStartedAt;

    /// <summary>Initializes the base animation with the clock its <see cref="Start"/>/<see cref="Tick"/> timing is measured against.</summary>
    /// <param name="timeProvider">The clock to sample elapsed time from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is null.</exception>
    protected Animation(TimeProvider timeProvider) => TimeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>Begins (or restarts) playback from position zero. A no-op while already <see cref="AnimationState.Running"/>. Completes immediately if both <see cref="Duration"/> and <see cref="Delay"/> are zero. Owner-thread only. With <see cref="ReducedMotion"/> it applies the final state and completes immediately.</summary>
    public virtual void Start()
    {
        if (State == AnimationState.Running) return;
        State = AnimationState.Running;
        _startTimestamp = TimeProvider.GetTimestamp();
        _accumulatedPause = TimeSpan.Zero;
        if (ReducedMotion) { JumpToFinalState(); return; }
        SeekCore(TimeSpan.Zero);
        if (Duration <= TimeSpan.Zero && Delay <= TimeSpan.Zero) Complete();
    }
    /// <summary>Freezes elapsed-time accumulation. A no-op unless <see cref="State"/> is <see cref="AnimationState.Running"/>.</summary>
    public virtual void Pause() { if (State != AnimationState.Running) return; State = AnimationState.Paused; _pauseStartedAt = TimeProvider.GetTimestamp(); }
    /// <summary>Resumes elapsed-time accumulation from where <see cref="Pause"/> froze it. A no-op unless <see cref="State"/> is <see cref="AnimationState.Paused"/>.</summary>
    public virtual void Resume() { if (State != AnimationState.Paused) return; State = AnimationState.Running; _accumulatedPause += TimeProvider.GetElapsedTime(_pauseStartedAt); }
    /// <summary>Stops playback without applying a final value or firing <see cref="Completed"/>. A no-op once already <see cref="AnimationState.Completed"/> or <see cref="AnimationState.Canceled"/>.</summary>
    public virtual void Cancel() { if (State is AnimationState.Completed or AnimationState.Canceled) return; State = AnimationState.Canceled; }

    /// <summary>Advances to "now". A no-op unless State is Running. Applies Delay/RepeatCount/AutoReverse
    /// remapping, calls SeekCore with the resulting bounded position, and fires Completed exactly once
    /// when every repeat has been exhausted. Must only be called from the owning dispatcher (the
    /// Application frame loop's per-frame tick), never from a raw timer callback thread.</summary>
    public void Tick()
    {
        if (State != AnimationState.Running) return;
        if (ReducedMotion) { JumpToFinalState(); return; }
        var elapsed = TimeProvider.GetElapsedTime(_startTimestamp) - _accumulatedPause - Delay;
        if (elapsed < TimeSpan.Zero) return; // still within the delay window; nothing to apply yet
        var (position, finished) = MapRepeat(elapsed);
        SeekCore(position);
        if (finished) Complete();
    }

    private (TimeSpan Position, bool Finished) MapRepeat(TimeSpan elapsed)
    {
        if (Duration <= TimeSpan.Zero) return (TimeSpan.Zero, true);
        var cycles = elapsed.Ticks / Duration.Ticks;
        var remainder = TimeSpan.FromTicks(elapsed.Ticks % Duration.Ticks);
        if (RepeatCount >= 0 && cycles >= RepeatCount)
        {
            return (FinalPosition, true);
        }
        var reversedLeg = AutoReverse && cycles % 2 == 1;
        return (reversedLeg ? Duration - remainder : remainder, false);
    }

    // The position of the last cycle's end: Duration, or zero when AutoReverse makes the last cycle play in
    // reverse. An infinitely repeating animation has no last cycle; reduced motion holds its start value.
    private TimeSpan FinalPosition =>
        RepeatCount < 0 || (AutoReverse && Math.Max(0, RepeatCount - 1) % 2 == 1) ? TimeSpan.Zero : Duration;

    private void JumpToFinalState()
    {
        SeekCore(FinalPosition);
        Complete();
    }


    /// <summary>Scrubs to an arbitrary position without affecting playback timing. A no-op once the
    /// animation is Canceled or Completed: cancellation leaves the current applied value untouched.
    /// Never fires Completed (only natural Tick-driven playback does).</summary>
    public void Seek(TimeSpan position)
    {
        if (State is AnimationState.Canceled or AnimationState.Completed) return;
        SeekCore(position < TimeSpan.Zero ? TimeSpan.Zero : position);
    }

    /// <summary>Applies the animated value at a position already clamped to [0, <see cref="Duration"/>]. Called by <see cref="Tick"/> with the repeat/reverse-mapped position and by <see cref="Seek"/> with the raw requested position.</summary>
    /// <param name="position">The bounded position to apply.</param>
    protected abstract void SeekCore(TimeSpan position);

    /// <summary>Transitions to <see cref="AnimationState.Completed"/> and raises <see cref="Completed"/>. A no-op once already <see cref="AnimationState.Completed"/> or <see cref="AnimationState.Canceled"/>, so it is safe to call more than once per finished cycle.</summary>
    protected void Complete()
    {
        if (State is AnimationState.Completed or AnimationState.Canceled) return;
        State = AnimationState.Completed;
        Completed?.Invoke();
    }

    /// <summary>Cancels playback if it has not already finished, without firing <see cref="Completed"/>.</summary>
    public virtual void Dispose() { if (State is not (AnimationState.Completed or AnimationState.Canceled)) State = AnimationState.Canceled; }
}

/// <summary>Animates a single value from one endpoint to another over a fixed duration and applies each sampled value via a callback. Only <see cref="double"/>, <see cref="Color"/>, <see cref="Vector2"/>, <see cref="Vector3"/> and <see cref="Vector4"/> have built-in interpolation; any other type is rejected at construction. Does not own the target the callback writes to.</summary>
public sealed class Tween<T> : Animation
{
    private readonly T _from;
    private readonly T _to;
    private readonly Action<T> _apply;
    private readonly Func<double, double> _easing;
    private readonly Func<T, T, double, T> _interpolate;
    /// <summary>Total playback length, as given to the constructor.</summary>
    public override TimeSpan Duration { get; }

    /// <summary>Creates a 250ms tween using linear easing by default.</summary>
    /// <param name="from">The value at position zero.</param>
    /// <param name="to">The value at the end of <see cref="Duration"/>.</param>
    /// <param name="apply">Invoked with each interpolated value; runs on the owning dispatcher, never on a timer callback.</param>
    /// <param name="easing">Maps normalized time to normalized progress; defaults to <see cref="Easing.Linear"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="apply"/> is null.</exception>
    /// <exception cref="ArgumentException">T is not one of the interpolatable types.</exception>
    public Tween(T from, T to, Action<T> apply, Func<double, double>? easing = null)
        : this(from, to, TimeSpan.FromMilliseconds(250), apply, easing) { }

    /// <summary>Creates a tween with an explicit duration and clock.</summary>
    /// <param name="from">The value at position zero.</param>
    /// <param name="to">The value at the end of <paramref name="duration"/>.</param>
    /// <param name="duration">Total playback length; must not be negative.</param>
    /// <param name="apply">Invoked with each interpolated value; runs on the owning dispatcher, never on a timer callback.</param>
    /// <param name="easing">Maps normalized time to normalized progress; defaults to <see cref="Easing.Linear"/>.</param>
    /// <param name="timeProvider">The clock to sample elapsed time from; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is negative.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="apply"/> is null.</exception>
    /// <exception cref="ArgumentException">T is not one of the interpolatable types.</exception>
    public Tween(T from, T to, TimeSpan duration, Action<T> apply, Func<double, double>? easing = null, TimeProvider? timeProvider = null)
        : base(timeProvider ?? TimeProvider.System)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        _from = from; _to = to;
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _easing = easing ?? Easing.Linear;
        Duration = duration;
        _interpolate = ResolveInterpolator(); // resolved once at construction; rejects unsupported T here, not per-tick
    }

    /// <summary>Clamps <paramref name="position"/> into [0, <see cref="Duration"/>], eases it, interpolates between the endpoints and invokes the apply callback.</summary>
    /// <param name="position">The position to apply, not yet clamped.</param>
    protected override void SeekCore(TimeSpan position)
    {
        var p = Duration <= TimeSpan.Zero ? 1.0 : Math.Clamp(position.TotalSeconds / Duration.TotalSeconds, 0, 1);
        _apply(_interpolate(_from, _to, _easing(p)));
    }

    // Only double, Color, Vector2, Vector3 and Vector4 have built-in interpolation; every other T is
    // rejected here at construction. The cast pattern below is a genuine runtime type check (valid
    // because, within this Tween<T> instantiation, T really is the closed type being checked against) -
    // it resolves to a properly-typed, non-boxing delegate invoked on every Tick/Seek instead of the
    // old per-call `object`-boxed dispatch.
    private static Func<T, T, double, T> ResolveInterpolator()
    {
        if (typeof(T) == typeof(double)) return (Func<T, T, double, T>)(object)(Func<double, double, double, double>)((a, b, t) => a + (b - a) * t);
        if (typeof(T) == typeof(Color)) return (Func<T, T, double, T>)(object)(Func<Color, Color, double, Color>)MixColor;
        if (typeof(T) == typeof(Vector2)) return (Func<T, T, double, T>)(object)(Func<Vector2, Vector2, double, Vector2>)((a, b, t) => Vector2.Lerp(a, b, (float)t));
        if (typeof(T) == typeof(Vector3)) return (Func<T, T, double, T>)(object)(Func<Vector3, Vector3, double, Vector3>)((a, b, t) => Vector3.Lerp(a, b, (float)t));
        if (typeof(T) == typeof(Vector4)) return (Func<T, T, double, T>)(object)(Func<Vector4, Vector4, double, Vector4>)((a, b, t) => Vector4.Lerp(a, b, (float)t));
        throw new ArgumentException($"Tween<{typeof(T).Name}> is not supported; only double, Color, Vector2, Vector3 and Vector4 have built-in interpolation.");
    }

    private static Color MixColor(Color a, Color b, double t) =>
        a.Kind == ColorKind.Rgb && b.Kind == ColorKind.Rgb
            ? Color.Rgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t))
            : t < .5 ? a : b;
}

/// <summary>Composes child animations under Parallel (all anchored to the timeline's own start, offset 0)
/// or Sequence (stacked one after another via a running cumulative offset that only Sequence children
/// advance) placement. Duration is the max end time across every child. Timeline owns added animations
/// and disposes them.</summary>
public sealed class Timeline : Animation
{
    private readonly List<(Animation Animation, TimelinePlacement Placement)> _children = [];
    /// <summary>Creates an empty timeline driven by the given clock.</summary>
    /// <param name="timeProvider">The clock to sample elapsed time from.</param>
    public Timeline(TimeProvider timeProvider) : base(timeProvider) { }

    /// <summary>The latest end time across every child: a Parallel child ends at its own duration, a Sequence child ends at the running cumulative offset plus its own duration.</summary>
    public override TimeSpan Duration
    {
        get
        {
            if (_children.Count == 0) return TimeSpan.Zero;
            var cumulativeSequence = TimeSpan.Zero;
            var maxEnd = TimeSpan.Zero;
            foreach (var (animation, placement) in _children)
            {
                var startOffset = placement == TimelinePlacement.Parallel ? TimeSpan.Zero : cumulativeSequence;
                var end = startOffset + animation.Duration;
                if (end > maxEnd) maxEnd = end;
                if (placement == TimelinePlacement.Sequence) cumulativeSequence += animation.Duration;
            }
            return maxEnd;
        }
    }

    /// <summary>Adds a child animation under the given placement. The timeline owns <paramref name="child"/> and disposes it with itself.</summary>
    /// <param name="child">The animation to add.</param>
    /// <param name="placement">Whether the child runs alongside its siblings or after them.</param>
    /// <exception cref="ArgumentNullException"><paramref name="child"/> is null.</exception>
    public void Add(Animation child, TimelinePlacement placement)
    {
        ArgumentNullException.ThrowIfNull(child);
        _children.Add((child, placement));
    }

    /// <summary>Starts the timeline, then starts every child so each measures its own elapsed time from the same instant. With <see cref="Animation.ReducedMotion"/>, every child is sought to its final value and the timeline completes without starting any child.</summary>
    public override void Start()
    {
        base.Start();
        if (ReducedMotion) return; // base.Start already sought every child to its final position and completed the timeline
        foreach (var (animation, _) in _children) animation.Start();
    }

    /// <summary>Seeks every child to its position relative to the timeline's own position, honoring each child's Parallel/Sequence offset.</summary>
    /// <param name="position">The timeline-relative position to apply.</param>
    protected override void SeekCore(TimeSpan position)
    {
        var cumulativeSequence = TimeSpan.Zero;
        foreach (var (animation, placement) in _children)
        {
            var startOffset = placement == TimelinePlacement.Parallel ? TimeSpan.Zero : cumulativeSequence;
            var childPosition = position - startOffset;
            animation.Seek(childPosition < TimeSpan.Zero ? TimeSpan.Zero : childPosition);
            if (placement == TimelinePlacement.Sequence) cumulativeSequence += animation.Duration;
        }
    }

    /// <summary>Disposes every added child, then disposes the timeline itself.</summary>
    public override void Dispose()
    {
        foreach (var (animation, _) in _children) animation.Dispose();
        base.Dispose();
    }
}
