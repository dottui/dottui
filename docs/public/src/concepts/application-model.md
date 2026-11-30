# The application model

Retained mode is built on four pieces from `src/DotTui/Application/Application.cs`: `Application` (owns the terminal session and the render/input loop), `Dispatcher` (the single thread everything retained-mode runs on), the `Control`/`Component` base classes your control tree is made of, and the small data/command types (`State<T>`, `Binding`, `Command`) that connect the two. [Retained mode: a declarative form](../getting-started/retained-mode.md) already walks a complete program built from these pieces; this chapter explains the contracts behind it rather than repeating the walkthrough.

## `Application`

```csharp
public sealed partial class Application : IAsyncDisposable
{
    public Application(ApplicationOptions? options = null);
    public Dispatcher Dispatcher { get; }
    public Keymap Keymap { get; }
    public TimeProvider TimeProvider { get; }
    public TerminalCapabilities? Capabilities { get; }
    public Theme Theme { get; }
    public void SetTheme(Theme? theme);
    public IClipboard Clipboard { get; }
    public string? Title { get; set; }
    public Task<int> RunAsync(Control root, CancellationToken cancellationToken = default);
    public void RequestExit(int exitCode = 0);
    public void Invalidate();
    public Control? FocusedControl { get; }
    public Control? HoveredControl { get; }
    public void SetFocus(Control? control);
    public void FocusNext(bool backward = false);
    public ValueTask RunBackground(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);
    public ValueTask SuspendAsync(Func<CancellationToken, ValueTask> action, CancellationToken cancellationToken = default);
    public ValueTask<bool> SuspendProcessAsync(CancellationToken cancellationToken = default);
    public OverlayHandle ShowOverlay(Control content, OverlayPlacement placement, OverlayOptions? options = null);
    public void ShowToast(string message, ToastKind kind = ToastKind.Info, TimeSpan? duration = null);
    public ValueTask WriteAboveAsync(StyledText text, CancellationToken cancellationToken = default);
    public ValueTask<bool> NotifyAsync(string title, string body, CancellationToken cancellationToken = default);
    public ValueTask<bool> SetProgressAsync(TerminalProgressState state, int percent = 0, CancellationToken cancellationToken = default);
    public ValueTask<string> CaptureSvgAsync(SvgExportOptions? options = null, CancellationToken cancellationToken = default);
    public event InputPreviewHandler? PreviewInput;
    public ScrollView? PrimaryScrollView { get; }
    public bool ScrollPrimary(ScrollAction action);
    public ValueTask DisposeAsync();
}
```

The constructor starts the dispatcher thread immediately, before `RunAsync` is ever called, which is why the retained-mode sample can call `app.Dispatcher.InvokeAsync` to set the initial focus before attaching a control tree.

`RunAsync` is single-use (a second call throws `InvalidOperationException`). It opens a `TerminalSession`, attaches `root` on the dispatcher via `root.Attach(this, null)`, then runs the event loop until `RequestExit` fires or an unhandled exception propagates. The loop (`RunLoopAsync`) races the next `TerminalSession.ReadEventAsync()` against a frame-due timer derived from `ApplicationOptions.MaxFramesPerSecond` (default 60), sharing the application's `TimeProvider` so tests can drive it with a manual clock; a frame is only actually drawn when something invalidated the tree since the last draw, never on an unconditional busy loop. Every terminal event and every animation tick is dispatched through `Dispatcher.InvokeAsync`, so all of `HandleEvent`, `DispatchKey`, `TickAnimations`, and drawing itself run on the dispatcher thread.

`RequestExit(exitCode)` is thread-safe, idempotent, and wakes a blocked run loop - the first requested exit code wins (`Interlocked.CompareExchange`), matching the retained sample's `quitCommand`, which just calls `app.RequestExit()` from inside a `Command`. `Invalidate()` marks the tree dirty for the next frame-due tick; it never triggers an immediate synchronous redraw.

`RunBackground` admits one owned worker task and returns once it's registered, not once it completes; `RunAsync` awaits every worker (with a five-second grace period) before it returns. An unhandled exception from the worker is reported once to `ApplicationOptions.ReportException` (on the dispatcher) and then calls `RequestExit(1)`, so a failed worker ends the application with exit code 1.

## `ApplicationOptions`

`ApplicationOptions` is an immutable record, passed to the constructor:

| Property | Default | Controls |
| --- | --- | --- |
| `TerminalOptions` | `new()` | The [`TerminalOptions`](terminal-sessions.md#opening-and-owning-a-session) the session is opened with. `RunAsync` replaces its `TimeProvider` with the application's, so negotiation, input timeouts and animation share one clock |
| `TimeProvider` | `TimeProvider.System` | The clock for the frame loop, animations and the `Keymap` chord timeout; a test passes a manual clock |
| `TransportFactory` | `null` | Overrides how the `ITerminalTransport` is obtained; `null` uses `SystemTerminalTransport.Open`. Tests and recordings substitute their own (see [Testing your app](../testing.md)) |
| `MaxFramesPerSecond` | `60` | The upper bound on redraw rate; a frame is drawn only when something invalidated the tree |
| `ReportException` | `null` | Called once, on the dispatcher, when an unhandled exception ends `RunAsync` or a `RunBackground` worker; observational only |
| `ReducedMotion` | `false` | `RegisterAnimation` sets `Animation.ReducedMotion` on every animation, so it jumps to its final state (see [Animating properties](../animation.md)) |
| `DevTools` | `false` | The F11/F12 inspector ([DevTools](devtools.md)) |
| `AccessibilityMode` | `Standard` | `Standard` renders the visual tree; `Linear` produces plain-text semantic snapshots |
| `Theme` | `null` | An explicit [theme](themes.md); `null` follows the terminal's colour scheme |
| `Clipboard` | `null` | Replaces the default `TerminalClipboard` ([Clipboard](terminal-sessions.md#clipboard)) |
| `AllowClipboardRead` | `false` | Lets the default clipboard read the host terminal's clipboard with an OSC 52 query |

## `Dispatcher`: thread affinity

```csharp
public sealed class Dispatcher : IAsyncDisposable
{
    public static Dispatcher? Current { get; }
    public bool CheckAccess();
    public void Invoke(Action action);
    public void Post(Action action);
    public ValueTask PostAsync(Action action, CancellationToken cancellationToken = default);
    public ValueTask InvokeAsync(Func<ValueTask> action, CancellationToken cancellationToken = default);
    public ValueTask<T> InvokeAsync<T>(Func<ValueTask<T>> function, CancellationToken cancellationToken = default);
    public event Action<Exception>? UnhandledException;
}
```

Every `Application` owns exactly one `Dispatcher`, backed by one dedicated background thread (`DotTui.Dispatcher`) that the constructor starts and blocks on until it has taken ownership. `CheckAccess()` reports whether the *calling* thread is that owning thread, by comparing `Environment.CurrentManagedThreadId` against the thread the dispatcher recorded when it started running.

The ways to get work onto the dispatcher have different affinity rules:

- **`Post(Action)`** works from any thread and returns at once. It never blocks and never runs the action inline: called on the dispatcher thread, the action runs after the current callback returns. Actions posted from one thread run in the order posted. Nothing reports completion, so an exception the action throws is raised through `UnhandledException`; `Application` handles that by calling `ApplicationOptions.ReportException` and requesting exit with code 1. Posting to a disposed dispatcher throws `ObjectDisposedException`, and an action still queued at shutdown does not run. This is the one to reach for from a timer or a background thread: `app.Dispatcher.Post(() => status.Value = "done")`.
- **`PostAsync(Action)`** always enqueues, regardless of caller thread, onto a bounded channel of 1,024 items (`BoundedChannelFullMode.Wait`) - a full queue applies real backpressure to the caller rather than dropping or growing unbounded. Await it to learn when the action has run, or to receive its exception.
- **`InvokeAsync(Func<ValueTask>)`** checks `CheckAccess()` itself: on the owner thread it runs the callback inline via `ExecuteInline` and returns its eventual result; off the owner thread it enqueues exactly like `PostAsync`.
- **`InvokeAsync<T>(Func<ValueTask<T>>)`** does the same and hands back a value, which is how another thread reads state the dispatcher owns: `var count = await app.Dispatcher.InvokeAsync(() => ValueTask.FromResult(items.Count));`.
- **`Invoke(Action)`** is owner-only: it runs the action inline, synchronously, on the calling thread. Called off-owner, it throws `InvalidOperationException` rather than silently hopping threads - this makes reentrancy on the owner thread intentional and documented, not an accident of a hidden queue.

`Dispatcher.Current` is a `[ThreadStatic]` field set only inside the pump loop (`Run`), so it is non-null only while executing on a dispatcher's own thread - `Binding.Create` uses it below to discover "the dispatcher that owns this call" without a parameter. Cancelling a queued (not yet started) callback removes it from admission and completes it with `OperationCanceledException`; cancellation never aborts a callback that has already started executing. No callback runs after the dispatcher has been disposed - anything still queued at that point completes with `ObjectDisposedException`. A callback's own exception completes its returned `ValueTask`/`Task` with that exception and is otherwise routed once to the application's error policy. Because of the borrowed-lifetime rules, a dispatcher callback must never retain a `Frame`, `CellBuffer`, or other borrowed-frame value past its own execution.

The retained-mode sample relies on exactly this for its focus setup: `app.Dispatcher.InvokeAsync(() => { app.SetFocus(nameInput); return ValueTask.CompletedTask; })` runs before `RunAsync` starts and before any control is attached, which is fine because the dispatcher thread already exists once the `Application` constructor has returned: `InvokeAsync` just enqueues the callback and awaits it like any other off-owner call. Its bindings need no such wrapper, because they are created when the tree mounts (see [Declarative bindings](#declarative-bindings)).

## `Control` and `Component`

`Control` (`src/DotTui/Application/Application.cs`) is the abstract base every retained widget derives from - `Column`, `Row`, `Label`, `Button`, `TextInput`, and every type in the widget/control catalog. Its public shape:

```csharp
public abstract class Control
{
    public string? Key { get; init; }
    public AccessibilityInfo? Accessibility { get; set; }
    public IReadOnlyList<MenuItem>? ContextMenuItems { get; set; }
    public Control? Parent { get; }
    public IReadOnlyList<Control> Children { get; }
    public LayoutStyle LayoutStyle { get; set; }
    public StylePatch Style { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public bool IsHitTestVisible { get; set; } = true;
    public bool Focusable { get; set; }
    public bool WantsKeyRelease { get; init; }
    public int TabIndex { get; set; }           // reserved: focus traversal currently walks tree order
    public Rect Bounds { get; }
    public bool IsPointerOver { get; }

    public void Add(Control child);
    public void Remove(Control child);
    public DesiredSize Measure(MeasureConstraint available);
    public void Arrange(Rect bounds);
    public void Render(Frame frame);
    public Control? HitTest(Point point);

    protected internal void Invalidate();
    protected internal virtual bool OnPreviewKey(KeyEvent e) => false;
    protected internal virtual bool OnKey(KeyEvent e) => false;
    protected internal virtual bool OnMouse(MouseEvent e) => false;
    protected internal virtual bool OnPaste(string text) => false;
    protected internal virtual void OnPointerEnter(MouseEvent e) { }
    protected internal virtual void OnPointerLeave(MouseEvent e) { }
    protected internal virtual void OnFocusGained() { }
    protected internal virtual void OnFocusLost() { }
    protected virtual DesiredSize MeasureCore(MeasureConstraint available);
    protected virtual void ArrangeCore(Rect bounds);
    protected virtual void RenderCore(Frame frame) { }
    protected virtual void RenderChildren(Frame frame);
    protected virtual void OnMounted() { }
    protected virtual void OnUnmounted() { }
    protected Application Application { get; }  // throws while the control is not mounted
    protected bool IsFocusWithin { get; }
    protected Style ThemeStyle(ThemeToken token);
    protected StylePatch ThemePatch(ThemeToken token);
    protected void CapturePointer();
    protected void ReleasePointer();
}
```

`Add` enforces a single-parent, unique-sibling-key tree (throwing `InvalidOperationException` on either violation) and, if the parent is already attached to a running `Application`, immediately attaches the new child too - which is exactly how `Component.OnMounted` (below) can call `Add` on its generated content and have it wired up without extra ceremony. `Render(Frame)` is the whole-tree walk described in [the rendering model](rendering-model.md): it skips invisible or zero-area nodes, calls the node's own `RenderCore`, then recurses into visible children in order. Key input dispatch is two-pass - `OnPreviewKey` tunnels root-to-target and can stop dispatch outright; `OnKey` then bubbles target-to-root, and any handler returning `false` lets the event continue toward `Parent`. Key releases (`KeyAction.Release`, reported with the Kitty `ReportEventTypes` flag) take a narrower path: both passes visit only the controls on the focus chain whose `WantsKeyRelease` is set, and no application fallback (Tab traversal, context menu, Escape closing an overlay, `Keymap`) runs for them, so a control that never asked for releases behaves exactly as it did before they were switched on. See [Keyboard and keybindings](keyboard-and-keybindings.md#release-events). `Invalidate()` just marks the owning `Application` dirty for the next frame-due tick.

Pointer input is hit-tested in reverse paint order and bubbles from the hit control to the root through `OnMouse`. A `MouseEvent` for a press carries `ClickCount`: 1, 2 or 3 for consecutive presses of the same button on the same cell no more than 500 ms apart (measured on the application's `TimeProvider`), then back to 1. Every other action reports 1. Controls use it for double-click word selection and triple-click line selection.

Typed text reaches controls as key events too: `TextInputEvent` is turned into one `Key.Character` `KeyEvent` per grapheme cluster (`Text` holds the grapheme) and goes through the same dispatch. A bracketed paste is offered first to the focused control and its ancestors through `OnPaste`; a control that wants the paste as one block (a terminal forwarding it to a child process) returns `true`, and when none does the paste is delivered as typed text.

`Component` is the thin base for building a control out of other controls without hand-rolling `Add`/`Remove` bookkeeping:

```csharp
public abstract class Component : Control
{
    protected abstract Control CreateContent();
    protected T Own<T>(T resource) where T : IDisposable;
    // OnMounted: creates content via CreateContent() and Adds it.
    // OnUnmounted: disposes every Own()-registered resource (in reverse order), then detaches content.
}
```

`CreateContent()` is called once, from `OnMounted`, to build the single child the component delegates its actual rendering to; `Own(resource)` registers any `IDisposable` (a subscription from `Binding.Create`, for instance) so it's disposed automatically, in reverse registration order, when the component unmounts - the same pattern a class-based UI framework's "dispose on unmount" lifecycle gives you, without a separate framework-level lifecycle type.

## `State<T>`, `Computed<T>`, `Binding`, and `Command`

```csharp
public sealed class State<T>
{
    public State(T value = default!);
    public T Value { get; set; } // throws off-owner once attached to a dispatcher
}

public sealed class Computed<T> : IDisposable
{
    public Computed(Func<T> compute, IEqualityComparer<T>? comparer = null);
    public T Value { get; } // lazy; throws off-owner once bound
    public void Dispose();
}

public static class Binding
{
    public static IDisposable Create<TSource, TValue>(State<TSource> source, Func<TSource, TValue> map, Action<TValue> apply);
    public static IDisposable Create<TSource, TValue>(Computed<TSource> source, Func<TSource, TValue> map, Action<TValue> apply);
}

public sealed class Command
{
    public Command(string id, Func<CancellationToken, ValueTask> execute, string? displayName = null, Func<bool>? canExecute = null);
    public string Id { get; }
    public string DisplayName { get; }
    public async ValueTask<bool> TryExecuteAsync(CancellationToken token = default);
}
```

`State<T>` is a plain observable cell: setting `Value` is a no-op if the new value equals the old one (via `EqualityComparer<T>.Default`), and otherwise raises an internal `Changed` event after storing the new value. A `State<T>` is unowned until something attaches it to a dispatcher; once attached, assigning `Value` from any other thread throws `InvalidOperationException("State mutation must run on its owning dispatcher.")` - the same thread-affinity discipline as `Dispatcher.Post`, applied to data instead of callbacks.

`Binding.Create` is what performs that attachment. It requires `Dispatcher.Current` to be non-null, i.e. it must itself run on a dispatcher thread, and throws `InvalidOperationException("Binding.Create must run on a dispatcher thread.")` otherwise. Application code rarely calls it directly: the `Bind` and `BindTwoWay` builders below create their bindings when the control mounts, which happens on the dispatcher. Once created, a binding immediately applies the current value (`apply(map(source.Value))`) and then applies again on every future change, until the returned `IDisposable` is disposed (typically via `Component.Own`, so it unsubscribes automatically on unmount).

`Computed<T>` derives a value from other `State<T>` and `Computed<T>` values without declaring what it depends on. The first read of `Value` runs the compute function with a per-thread tracker active, and every `State<T>.Value` or `Computed<T>.Value` read during that run is recorded as a dependency. The set is re-diffed on every recompute, so a branch such as `flag.Value ? a.Value : b.Value` subscribes to `a` or `b`, never both, and drops the stale subscription as soon as the branch switches. When a dependency changes, the computed value is refreshed once the change has finished propagating: dirtied values are refreshed lowest dependency level first, so a diamond (`source` feeding `left` and `right`, both feeding `join`) recomputes `join` once per change and never sees `left` and `right` out of step. Subscribers are notified only if the new value differs from the old one per the comparer (`EqualityComparer<T>.Default` unless one is passed). A compute function that reads its own value, directly or through other computed values, throws `InvalidOperationException("Computed dependency cycle detected.")`; a compute function that throws leaves the value stale and is retried on the next read or dependency change. A `Computed<T>` keeps its dependency subscriptions until `Dispose()`, so give it the lifetime of the component that uses it (`Component.Own`). `Binding.Create(Computed<T>, ...)` follows the same rules as the `State<T>` overload and also attaches the computed value and its dependencies to the dispatcher: from then on `Value` must be read on that dispatcher (`InvalidOperationException("Computed access must run on its owning dispatcher.")`), and the dependencies obey the `State<T>` mutation rule above. Keep compute functions free of side effects.

`Command` wraps an async action behind a stable `Id`/`DisplayName` plus an optional `CanExecute` predicate. `TryExecuteAsync` checks `CanExecute` first, then uses `Interlocked.Exchange` to guarantee only one execution of a given command runs at a time - a second call while the first is still running returns `false` immediately rather than queuing or running concurrently. `Button.ActivateAsync` and `CommandPalette`'s `Enter` handling both call `TryExecuteAsync` this way; a `Command`'s `execute` delegate runs on the dispatcher (since it's invoked from a dispatcher-thread event handler), so it's safe for it to await and then assign back into a `State<T>.Value`, exactly as the sample's `submitCommand` does.

### Declarative bindings

`ControlBuilder` holds the extension methods the walkthrough uses to declare a tree: `AddChildren`, `Bind`, `BindTwoWay`, `WithLayout`, `AddAt` (for a `Grid`) and `AddDocked` (for a `Dock`). Each returns the control it was called on.

- A **bindable property** is a typed descriptor exposed as a static field named after the property: `Label.TextProperty`, `Control.IsVisibleProperty`, `TextInput.TextProperty`. `BindableProperty<TOwner, TValue>` is one-way (state to control); `TwoWayBindableProperty<TOwner, TValue>` also knows how to read the value back and subscribe to the control's change event. There are no property-name strings and no reflection.
- `control.Bind(Label.TextProperty, state)` (or `computed`, optionally with a `map` function, or with an `Action<TControl, TSource>` for a property with no descriptor) pushes state into the control and requests a repaint after each value.
- `control.BindTwoWay(TextInput.TextProperty, state)` also writes the control's value back into the state. On mount the state wins; a value the control coerces (a date clamped to its maximum) raises its change event and is written back.

Bindings are registered without touching the dispatcher, so they can be declared before the tree is mounted. They are created after `OnMounted` when the control attaches to a running application (and again on every remount) and disposed when it detaches, before `OnUnmounted`. A binding added to a control that is already mounted is created at once, and that call must then be on the dispatcher thread. [Retained mode: a declarative form](../getting-started/retained-mode.md#observable-state-and-bindings) shows them in use.

## Overlays

`Application.ShowOverlay(Control content, OverlayPlacement placement, OverlayOptions? options = null)` shows a control above the whole application and returns an `OverlayHandle` (`Close()`, `Dispose()` and a `Task Closed`). Call it on the dispatcher.

- **Placement.** `OverlayPlacement.Centered(Size? size = null)`; `Anchored(Rect anchor, AnchorSide preferred = Below)`, which opens on the preferred side when it fits, otherwise flips to the opposite side, then a perpendicular one, and finally clamps into the screen; `Corner(ScreenCorner corner, int margin = 1)`.
- **Options.** `OverlayOptions(Modal = false, CloseOnEscape = true, CloseOnOutsideClick = true)`. A modal overlay pushes a modal scope (a `Dialog` with `IsModal` keeps pushing its own), hides everything beneath it from hit-testing and consumes outside clicks. A non-modal overlay closed by an outside click lets that click continue to what is underneath.
- **Lifecycle.** The content is attached to the application like any other control, so `OnMounted` and focus work normally. Overlays are arranged after the root, drawn after it in insertion order (each over a cleared rectangle) and hit-tested in reverse order before it. Focus moves to the first focusable control in the content, if any, and returns to the control that had it when the overlay closes. An unhandled Escape and outside clicks close the topmost overlay that allows it, and every overlay is closed when the application ends so awaiting `Closed` never hangs.

## `Keymap`

`Application.Keymap` binds `Command`s to key chords. `Keymap.Bind(Command, KeyChord first, KeyChord? second = null)` takes the key ids described in [Keyboard and keybindings](keyboard-and-keybindings.md#key-ids): `app.Keymap.Bind(save, KeyChord.Parse("ctrl+s"))`, or two chords for a sequence (`ctrl+k` then `ctrl+s` within `ChordTimeout`, 750 ms by default). The older `Bind(command, (Key.F5, KeyModifiers.None))` form still works and converts to the same chords, so both go through `KeyChord.Matches`; a pair naming `Key.Character` is rejected because it names no character, so bind a letter with `KeyChord.Parse` instead. `Unbind` removes a binding by the same arguments, and binding the same chord(s) again replaces the earlier command.

`Application` consults the keymap last: after the focused control's `OnPreviewKey` and `OnKey`, focus traversal, Shift+F10 and Escape-closes-overlay have all passed on the key. Only presses reach it; a repeat or release never fires a binding. To give the user rebindable keys, name actions in a [`KeybindingRegistry`](keyboard-and-keybindings.md#keybinding-registry) and bind the commands to `registry.GetKeys(id)`, re-binding when `Changed` is raised.

## Suspending

```csharp
public ValueTask SuspendAsync(Func<CancellationToken, ValueTask> action, CancellationToken cancellationToken = default);
public ValueTask<bool> SuspendProcessAsync(CancellationToken cancellationToken = default);
```

`SuspendAsync` hands the terminal to `action` and takes it back. It runs on the dispatcher: the event loop stops reading input and drawing, the session unwinds its modes in reverse order and leaves raw mode (see [Terminal sessions](terminal-sessions.md#session-modes)), `action` runs, and then raw mode and every mode are re-entered and the whole screen is repainted. The restore and the repaint happen when `action` throws or is canceled too, and the exception then reaches the caller. Use it to run `$EDITOR`, a pager or a subshell:

```csharp
await app.SuspendAsync(async ct =>
{
    using var editor = Process.Start("vim", path)!;
    await editor.WaitForExitAsync(ct);
});
```

Nothing reads the terminal while `action` runs, so the child owns the keyboard; bytes typed meanwhile and not consumed by it are read once the application resumes. `action` runs on the dispatcher thread, so await rather than block. Suspending a second time while suspended, or an application that is not running, throws `InvalidOperationException`.

Raw mode clears `ISIG`, so Ctrl+Z reaches an application as a key and nothing stops the process unless the application asks. `SuspendProcessAsync` does that the way a shell job is stopped: it suspends as above and, with the terminal released, sends `SIGSTOP` to the process group (`kill(0, SIGSTOP)`). The shell reports a stopped job, and `fg` continues it; the call returns `true` once the process has been continued, modes restored and screen repainted. On Windows, which has no process groups, it returns `false` and does nothing. DotTui binds no key to it; choose one:

```csharp
app.Keymap.Bind(new Command("suspend", async _ => await app.SuspendProcessAsync()), KeyChord.Parse("ctrl+z"));
```

`SIGSTOP` and not `SIGTSTP`: the POSIX transports catch `SIGTSTP` and re-enter raw mode on their read thread, which would race the session's own restore. `SIGSTOP` cannot be caught, stops every thread at once, and the transport's `SIGCONT` handling and the session's restore both re-apply raw mode, harmlessly, when the shell continues the job. In tests, `TestApplication` replaces the signal with a counter, `ProcessStopCount`, so a test never stops the test host.

## Terminal and theme services

`Application` fronts the session's terminal features, so retained code never needs the `TerminalSession`:

- **Title.** `Title` sets the window title; the session saves the terminal's own title the first time and restores it on exit. Safe from any thread (see [Window title, notifications and progress](terminal-sessions.md#window-title-notifications-and-progress)).
- **Notifications and progress.** `NotifyAsync(title, body)` and `SetProgressAsync(state, percent)` return `true` when the identified terminal supports them and `false` otherwise, or when no session is open.
- **Scrollback.** `WriteAboveAsync(text)` inserts lines above an inline viewport and redraws; it throws `InvalidOperationException` when the application is not running or its viewport is not `ViewportMode.Inline` ([Inline viewport](terminal-sessions.md#inline-viewport)).
- **Theme.** `Theme` is the theme controls resolve against and `SetTheme(theme)` changes it at run time; `null` returns to Auto ([Themes](themes.md#choosing-a-theme)).
- **Clipboard.** `Clipboard` is the `IClipboard` controls copy to and paste from ([Clipboard](terminal-sessions.md#clipboard)).
- **Toasts.** `ShowToast(message, kind, duration)` shows a transient message ([Toasts](../widgets/containers.md#toasts)).
- **Primary scroll view.** `PrimaryScrollView` and `ScrollPrimary(action)` page a transcript whatever has focus ([Layout](layout.md#scrollview), [Transcripts](../widgets/transcripts.md)).
- **Capture.** `CaptureSvgAsync()` renders the screen the terminal currently shows as an SVG document ([Testing your app](../testing.md#exporting-a-frame-as-svg)).

## Previewing input

```csharp
public event InputPreviewHandler? PreviewInput;
public delegate InputPreviewResult InputPreviewHandler(TerminalEvent e);
public readonly record struct InputPreviewResult(InputPreviewAction Action, IReadOnlyList<TerminalEvent>? Replacement = null)
{
    public static InputPreviewResult Pass { get; }
    public static InputPreviewResult Consume { get; }
    public static InputPreviewResult Replace(params TerminalEvent[] events);
}
public enum InputPreviewAction { Pass, Consume, Replace }
```

`PreviewInput` is the application-level hook that sees input before anything else: before DevTools, before `OnPreviewKey`/`OnKey` and focus dispatch, before overlays and before the `Keymap`. Handlers run on the dispatcher, in subscription order, for every `KeyEvent`, `TextInputEvent`, `PasteEvent`, `MouseEvent` and `FocusEvent`. The first handler that returns `Consume` (the event goes nowhere) or `Replace` (the given events are dispatched in its place) decides the event; later handlers do not run. `Pass`, which is also `default`, leaves it to the next handler and finally to normal dispatch. Replacement events are dispatched without being previewed again, so a handler that rewrites an event into one it would match itself cannot loop. Resize, capability and close events are not previewed. An exception from a handler is not caught: it ends the run like any other dispatcher exception.

```csharp
// Shift+Enter inserts a newline instead of submitting; Ctrl+L is swallowed everywhere.
app.PreviewInput += e => e switch
{
    KeyEvent { Key: Key.Enter, Modifiers: KeyModifiers.Shift } => InputPreviewResult.Replace(new TextInputEvent("\n")),
    KeyEvent { Key: Key.Character, Text: "l", Modifiers: KeyModifiers.Control } => InputPreviewResult.Consume,
    _ => InputPreviewResult.Pass,
};
```

Handlers see typed events, not raw bytes. An escape sequence the input parser has decoded arrives as one event, so a handler that would have rewritten escape sequences in a byte stream rewrites events here instead: it returns the event it wants dispatched. Plain typed characters arrive as `TextInputEvent` (not as a duplicate `KeyEvent`); a key combination arrives as a `KeyEvent`.

## Putting it together

The retained-mode sample ([Retained mode: a declarative form](../getting-started/retained-mode.md)) composes exactly these pieces: an `Application`, a `State<string>` bound to a `Label` with `Bind`, a `Column` built with `AddChildren`, and two `Command`s wired to `Button`s. Everything that touches shared state (binding activation, command execution, focus changes, `RequestExit` aside) happens on the one dispatcher thread the `Application` constructor started, which is what lets `State<T>`, `Binding`, and the whole `Control` tree get away with no locking of their own.
