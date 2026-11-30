# Animating properties

`Animation`, `Tween<T>` and `Timeline` (all in the `DotTui` namespace, `src/DotTui/Animation/Animation.cs`) let both immediate-mode and retained-mode code drive a value from one state to another over time, with easing, delays, repeats and composition. They work the same way regardless of which rendering model you're using, because both models share one [rendering core](concepts/rendering-model.md).

## Clock-driven, not polled

Animations do not run on a background timer or thread. Every `Animation` is sampled from a `TimeProvider` exactly once per call to `Tick()`, and the only caller of `Tick()` is the [`Application`](concepts/application-model.md) frame loop, which ticks every *registered* animation once per frame as part of the same dispatcher-thread work that redraws the screen:

```csharp
public void RegisterAnimation(Animation animation)
{
    ArgumentNullException.ThrowIfNull(animation);
    if (_options.ReducedMotion) animation.ReducedMotion = true;
    _animations.Add(animation);
    Invalidate();
}
public void UnregisterAnimation(Animation animation) => _animations.Remove(animation);
```

An animation you construct but never pass to `RegisterAnimation` will never advance - nothing polls it implicitly. Once registered, `Application` keeps calling `Invalidate()` (forcing a redraw) for as long as at least one registered animation is still running, and it automatically removes an animation from its list the moment that animation's `State` becomes `Completed` or `Canceled` (including via `Dispose()`), so you don't need to unregister it yourself when it finishes naturally.

`Tween<T>` defaults to `TimeProvider.System` if you don't supply one, and a bare `Timeline` constructor call requires one explicitly. If you want an animation to advance on exactly the same clock the frame loop itself ticks against - which matters for tests driving a `ManualTimeProvider` - construct it with `app.TimeProvider` rather than leaving it on the default:

```csharp
var fade = new Tween<double>(0, 1, TimeSpan.FromMilliseconds(200), v => opacity = v, timeProvider: app.TimeProvider);
```

`Application.TimeProvider` forwards `ApplicationOptions.TimeProvider`; it's the same clock used for terminal session negotiation and input timeouts, so animations, input and [tests](testing.md) all agree on what time it is.

## The `Animation` base class

`Animation` is an abstract `IDisposable` base with a small state machine:

| `AnimationState` | Meaning |
|---|---|
| `Idle` | Constructed but `Start()` has not been called yet. |
| `Running` | Advancing on every `Tick()`. |
| `Paused` | Wall-clock time elapsed while paused does not count towards position. |
| `Completed` | Finished naturally; the `Completed` event has fired exactly once. |
| `Canceled` | Stopped early via `Cancel()` or `Dispose()`; the last applied value is left as-is. |

```csharp
public AnimationState State { get; protected set; } = AnimationState.Idle;
public abstract TimeSpan Duration { get; }

public TimeSpan Delay { get; init; } = TimeSpan.Zero;
public int RepeatCount { get; init; } = 1;
public bool AutoReverse { get; init; }
public bool ReducedMotion { get; set; }
public event Action? Completed;
```

- **`Duration`** is abstract - `Tween<T>` fixes it at the value passed to its constructor; `Timeline` computes it from its children (see below).
- **`Delay`** shifts the start offset. No value is applied at all until the delay has elapsed - playback sits at whatever state it was in before `Start()` was called.
- **`RepeatCount`** is the number of playback cycles; the default is `1` (play once), and `-1` means loop forever.
- **`AutoReverse`** makes odd-numbered cycles (counting from `0`) play backwards, so with `RepeatCount = 2` and `AutoReverse = true` the animation plays forward, then back to its start.
- **`ReducedMotion`**, when true, makes the animation skip playback: `Start()` (or the next `Tick()`, if it is already running) applies the final state once and completes, ignoring `Delay`. The final state is the end of the last cycle, or the start value when `AutoReverse` makes the last cycle play backwards; an animation that repeats forever has no last cycle, so it holds its start value. `Application.RegisterAnimation` sets it on every animation it is given when `ApplicationOptions.ReducedMotion` is true. A `Timeline` seeks every child to its final value and completes without starting them.
- **`Completed`** fires exactly once, only when every repeat has been exhausted through natural `Tick()`-driven playback - never from `Seek`.

Lifecycle members:

- **`Start()`** is a no-op if already `Running`. Otherwise it moves to `Running`, records the current timestamp, resets any accumulated pause time, and immediately snaps to position zero. If `Duration` and `Delay` are both zero, it completes immediately - a zero-duration animation still applies its end value exactly once rather than never applying anything.
- **`Pause()`** is a no-op unless `Running`; it records when the pause began.
- **`Resume()`** is a no-op unless `Paused`; it adds the time spent paused back into an internal offset so paused wall-clock time is excluded from the animation's position.
- **`Cancel()`** is a no-op if already `Completed` or `Canceled`; otherwise it moves straight to `Canceled` without touching the last-applied value.
- **`Seek(TimeSpan position)`** scrubs to an arbitrary position without affecting playback timing, and is a no-op once the animation is `Canceled` or `Completed`. It never fires `Completed` - only `Tick()`-driven playback does.
- **`Dispose()`** cancels the animation (moves it to `Canceled`) unless it has already finished one way or the other.

`Start`, `Pause`, `Resume` and `Cancel` are idempotent no-ops outside their applicable source state, so calling any of them redundantly (pausing an already-paused animation, for instance) is harmless.

## `Tween<T>` - interpolating a single value

`Tween<T>` is the concrete `Animation` you'll use most: it drives one value from `from` to `to` over a duration and calls an `apply` delegate with the interpolated value on every tick.

```csharp
public Tween(T from, T to, Action<T> apply, Func<double, double>? easing = null);

public Tween(T from, T to, TimeSpan duration, Action<T> apply,
    Func<double, double>? easing = null, TimeProvider? timeProvider = null);
```

The short overload defaults `duration` to 250ms and the clock to `TimeProvider.System`. `easing` defaults to `Easing.Linear`. The constructor throws `ArgumentOutOfRangeException` for a negative `duration` and `ArgumentNullException` for a null `apply`.

**Only `double`, `Color`, `Vector2`, `Vector3` and `Vector4` have built-in interpolation.** `Tween<T>` resolves its interpolator once, at construction - not on every tick - by checking the closed type `T` against that fixed list; anything else throws an `ArgumentException` immediately, naming the supported types, rather than failing lazily on the first tick:

```csharp
private static Func<T, T, double, T> ResolveInterpolator()
{
    if (typeof(T) == typeof(double)) return /* a + (b - a) * t */;
    if (typeof(T) == typeof(Color)) return /* channel-wise RGB blend */;
    if (typeof(T) == typeof(Vector2)) return /* Vector2.Lerp */;
    if (typeof(T) == typeof(Vector3)) return /* Vector3.Lerp */;
    if (typeof(T) == typeof(Vector4)) return /* Vector4.Lerp */;
    throw new ArgumentException($"Tween<{typeof(T).Name}> is not supported; only double, Color, Vector2, Vector3 and Vector4 have built-in interpolation.");
}
```

`Color` interpolation only blends channels when both endpoints are `ColorKind.Rgb`; if either endpoint is `Color.Default` or an indexed palette colour (see [Styling and text](concepts/styling-and-text.md)), the tween can't blend and instead snaps from `from` to `to` at the midpoint (`t < 0.5 ? a : b`). `Vector2`/`Vector3`/`Vector4` use `System.Numerics`'s own `Lerp`.

On every tick, `Tween<T>`'s `SeekCore` clamps the current position into `[0, 1]`, runs it through the easing function, and calls `apply` with the interpolated value:

```csharp
protected override void SeekCore(TimeSpan position)
{
    var p = Duration <= TimeSpan.Zero ? 1.0 : Math.Clamp(position.TotalSeconds / Duration.TotalSeconds, 0, 1);
    _apply(_interpolate(_from, _to, _easing(p)));
}
```

## `Easing`

`Easing` is a static class of pure `double → double` functions, each mapping normalised progress `[0, 1]` to eased progress `[0, 1]`. Pass one as the `easing` argument to `Tween<T>`, or write your own - the parameter is just a `Func<double, double>`.

| Function | Shape |
|---|---|
| `Linear` | Constant rate: `x` |
| `InQuad` | Accelerates from zero: `x²` |
| `OutQuad` | Decelerates to zero: `1 - (1-x)²` |
| `InOutQuad` | Accelerates then decelerates, quadratic |
| `InCubic` | Accelerates from zero, more sharply: `x³` |
| `OutCubic` | Decelerates to zero, more sharply: `1 - (1-x)³` |
| `InOutCubic` | Accelerates then decelerates, cubic |

## `Timeline` - composing animations

`Timeline` is itself an `Animation` that composes other animations, so it has its own `Duration`, `Delay`, `RepeatCount`, `AutoReverse`, `Start`/`Pause`/`Resume`/`Cancel`/`Seek`/`Dispose` - a `RepeatCount = -1` `Timeline` loops its entire composed sequence, not just one child.

```csharp
public Timeline(TimeProvider timeProvider);
public void Add(Animation child, TimelinePlacement placement);
```

`TimelinePlacement` has two members:

- **`Parallel`** - the child is anchored to the timeline's own start, at offset zero.
- **`Sequence`** - the child is stacked after the *cumulative duration of every previously-added `Sequence` child* (a `Parallel` child interleaved between two `Sequence` children doesn't push the second one back - only `Sequence` children advance the running offset).

`Timeline.Duration` is the maximum end time across every child, computed from their placements rather than stored:

```csharp
foreach (var (animation, placement) in _children)
{
    var startOffset = placement == TimelinePlacement.Parallel ? TimeSpan.Zero : cumulativeSequence;
    var end = startOffset + animation.Duration;
    if (end > maxEnd) maxEnd = end;
    if (placement == TimelinePlacement.Sequence) cumulativeSequence += animation.Duration;
}
```

`Timeline.Start()` calls `base.Start()` and then `Start()` on every child; from then on, each tick of the `Timeline` computes its own position and calls `Seek` on every child at that child's offset position (clamped to non-negative), so children never tick independently against the shared clock - the `Timeline` is the single source of truth for their positions. **`Timeline` owns every animation added to it and disposes them** when it is itself disposed; `Tween<T>` does not own whatever object its `apply` callback mutates.

## A frame clock for a spinner

An `Animation` does not have to produce a number: `SeekCore` can pick one of several frames. `LoadingIndicator` (see [Retained-mode controls](widgets/retained-controls.md#status-navigation-and-dates)) does exactly this. It owns a private `Animation` whose `Duration` is `Interval × Frames.Count` and whose `RepeatCount` is `-1`. `SeekCore` turns the position within that cycle into a frame index, so the glyph depends only on the clock and never on how many frames were drawn:

```csharp
sealed class FrameClock(Action<int> showFrame, SpinnerFrames frames, TimeProvider clock) : Animation(clock)
{
    public override TimeSpan Duration { get; } = frames.Interval * frames.Frames.Count;

    protected override void SeekCore(TimeSpan position) =>
        showFrame((int)Math.Min(position.Ticks / frames.Interval.Ticks, frames.Frames.Count - 1));
}

var frameClock = new FrameClock(i => glyph = SpinnerFrames.Braille.Frames[i], SpinnerFrames.Braille, app.TimeProvider) { RepeatCount = -1 };
app.RegisterAnimation(frameClock);
frameClock.Start();
```

Three things make this safe for a control:

- **Start and stop with the control.** `LoadingIndicator` registers and starts the clock in `OnMounted` and calls `Cancel()` and `UnregisterAnimation` in `OnUnmounted`, so a detached indicator costs nothing and a re-attached one starts again from the first frame.
- **Reduced motion.** `RegisterAnimation` sets `Animation.ReducedMotion` when `ApplicationOptions.ReducedMotion` is true, and an infinitely repeating animation then holds position zero: the indicator shows its first glyph and stays still.
- **Tests.** Because the clock is `app.TimeProvider`, a test advances the spinner with `TestApplication.Advance`. A frame is drawn at most once per `ApplicationOptions.MaxFramesPerSecond` interval of that clock, so advance by at least one frame interval (about 17 ms at the default 60 fps) between checks.

## Putting it together

This example flashes a highlight colour up then back down (two `Sequence` steps) while an indent offset pulses across the whole duration (one `Parallel` step alongside both):

```csharp
Color background = Color.Rgb(30, 30, 30);
double indent = 0;

var flashUp = new Tween<Color>(
    background, Color.Rgb(255, 200, 0), TimeSpan.FromMilliseconds(120),
    value => background = value, Easing.OutQuad);

var flashDown = new Tween<Color>(
    Color.Rgb(255, 200, 0), Color.Rgb(30, 30, 30), TimeSpan.FromMilliseconds(180),
    value => background = value, Easing.InQuad);

var indentPulse = new Tween<double>(
    0, 2, TimeSpan.FromMilliseconds(300),
    value => indent = value, Easing.InOutQuad);

var flash = new Timeline(app.TimeProvider);
flash.Add(flashUp, TimelinePlacement.Sequence);     // 0ms   – 120ms
flash.Add(flashDown, TimelinePlacement.Sequence);   // 120ms – 300ms
flash.Add(indentPulse, TimelinePlacement.Parallel); // 0ms   – 300ms, alongside both

app.RegisterAnimation(flash);
flash.Start();
```

`flash.Duration` works out to 300ms: the two `Sequence` steps stack to `120ms + 180ms`, and the `Parallel` `indentPulse` spans the same total from offset zero. Once registered, `Application`'s frame loop ticks `flash` once per frame until it completes, at which point it's removed from the registered-animation list automatically - nothing further to clean up.
