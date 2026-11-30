# Rendering model

dotTUI has exactly one rendering core: a `CellBuffer` of styled, grapheme-aware `Cell`s, written to by widgets that only ever see a borrowed area and a borrowed buffer for the duration of a single call. Immediate mode ([Immediate mode: a counter dashboard](../getting-started/immediate-mode.md)) and retained mode ([Retained mode: a declarative form](../getting-started/retained-mode.md)) are two different ways of driving that same core, not two separate rendering pipelines - a retained `Control` renders itself by calling straight into the same `IWidget`s an immediate-mode program would call directly.

## `IWidget` and `IStatefulWidget<TState>`

The immediate-mode contract is two interfaces, both declared in `Terminal/TerminalCore.cs`:

```csharp
public interface IWidget { void Render(Rect area, scoped ref CellBuffer buffer); }
public interface IStatefulWidget<TState> { void Render(Rect area, scoped ref CellBuffer buffer, ref TState state); }
```

A widget is handed the `Rect` it should draw into and a `scoped ref CellBuffer` - it writes cells for that call and nothing else. `IStatefulWidget<TState>` is the same shape plus a `ref TState` for widgets whose rendering also needs to mutate caller-owned state in place (for example a gauge that clamps its own value while drawing it).

`Frame` - the `readonly ref struct` your `session.Draw` callback receives - is the only place these interfaces are actually invoked:

```csharp
public void Render<TWidget>(TWidget widget, Rect area) where TWidget : IWidget
{ var buffer = _buffer; widget.Render(area, ref buffer); }

public void RenderStateful<TWidget, TState>(TWidget widget, Rect area, ref TState state)
    where TWidget : IStatefulWidget<TState>
{ var buffer = _buffer; widget.Render(area, ref buffer, ref state); }
```

## Borrowed lifetimes

The rule these signatures exist to enforce is borrowed lifetime: `CellBuffer` is a `ref struct` view over the current frame's owned back-buffer storage, and `Frame`, `CellBuffer`, `FrameLayerContext`, and their `ReadOnlySpan<T>`/clip-scope views cannot be stored in fields, captured by lambdas, returned, used by an async method or used after their callback returns. A widget may retain only caller-owned immutable value data or copies into its own storage - never a reference to the buffer or frame it was handed. The `scoped` modifier on `ref CellBuffer` is what makes the compiler enforce this instead of relying on documentation alone: it stops the reference from escaping the call.

This is also why `CellBuffer` and `Cell` are defined the way they are in `src/DotTui/CorePrimitives.cs`:

```csharp
public readonly record struct Cell(string Glyph, int Width, Style Style, bool IsContinuation = false);

public ref struct CellBuffer
{
    private Cell[] _cells;
    // Width, Height, indexer, SetCell, PutText, Fill, Clear, AsSpan, ...
}
```

`Cell` is an ordinary immutable record struct - safe to copy and store. `CellBuffer` is a `ref struct` precisely so it can never be boxed, stored in a class field, captured by a closure, or held across an `await`; the only way to keep cell data around after a frame ends is `CopyCells()`, which allocates a real owned `Cell[]`. Front/back buffers themselves are session-owned and stay stable until the next swap; submitted layers and pixel leases become session-owned after `Frame.SubmitLayer` and are disposed in the frame transaction's `finally` block, so a widget never needs to manage that lifetime itself.

## `Control.RenderCore(Frame)`: the retained-mode equivalent

A retained `Control` doesn't implement `IWidget` - it overrides `RenderCore(Frame)`, which is called once per visible node during `Control.Render` as the application walks the arranged tree. Because `RenderCore` receives the same `Frame` an immediate-mode program draws with, a `Control`'s implementation is typically just a call into an `IWidget`:

```csharp
// StatusBar (src/DotTui/Widgets/Catalog.cs)
public class StatusBar : Control
{
    public IReadOnlyList<string> Segments { get; init; } = [];
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 0, 1);
    protected override void RenderCore(Frame frame) => frame.Render(new Text(string.Join(" │ ", Segments)), Bounds);
}
```

`Text` and `Block` (both used throughout `Widgets/Catalog.cs`) are ordinary `IWidget`s from `Widgets/Widgets.cs` - the same immediate-mode types a bare `TerminalSession` program renders directly. `ToggleSwitch` shows a control choosing which widget to render based on its own retained state:

```csharp
// ToggleSwitch : CheckBox (src/DotTui/Widgets/Catalog.cs)
public class ToggleSwitch : CheckBox
{
    protected override void RenderCore(Frame frame) =>
        frame.Render(new Text($"{(IsChecked == true ? "[◉ on ]" : "[ off◯]")} {Text}"), Bounds);
    protected internal override bool OnKey(KeyEvent e)
    {
        if (!IsActivationKey(e)) return false;
        IsChecked = IsChecked != true;
        Invalidate();
        return true;
    }
}
```

And `Popover` shows a control that renders conditionally on retained state (`IsOpen`) while still going through an ordinary `IWidget`:

```csharp
// Popover : Control (src/DotTui/Widgets/Catalog.cs)
public class Popover : Control
{
    public bool IsOpen { get; set; } = true;
    protected override void RenderCore(Frame frame)
    {
        if (IsOpen) frame.Render(new Block(ThemeStyle(IsFocusWithin ? ThemeToken.BorderFocused : ThemeToken.Border)) { Border = BorderStyle.Plain }, Bounds);
    }
}
```

Your own control looks the same, with one spelling difference: the library's excerpts above override `OnKey` as `protected internal`, which only compiles inside the `DotTui` assembly. In your own assembly the override is `protected` (see [Release events](keyboard-and-keybindings.md#release-events) for an example):

```csharp
public sealed class Meter : Control
{
    private double _value;
    public double Value { get => _value; set { _value = Math.Clamp(value, 0, 1); Invalidate(); } }
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 10, 1);
    protected override void RenderCore(Frame frame) =>
        frame.Render(new Text(new string('█', (int)(Bounds.Width * Value)), ThemeStyle(ThemeToken.Accent)), Bounds);
}
```

`Control.Render(Frame)` itself is what turns a single node's `RenderCore` into a whole-tree walk: it skips invisible or zero-area nodes, calls `RenderCore` for the node itself, and then recurses into each visible child in order - so a parent always draws before its children, and z-order among siblings follows insertion order. Every `RenderCore` override receives the same borrowed `Frame` for the whole tree; nothing above holds on to it past the call.

## Clipping: `Frame.Clipped` and `Control.RenderChildren`

`Control.Render` is two steps: `RenderCore` draws the control itself, then the protected virtual `RenderChildren(Frame)` draws the subtree. The default walks the visible children in order. A container overrides it when it must change how the subtree reaches the screen, for example to draw only the children that intersect a viewport:

```csharp
protected override void RenderChildren(Frame frame)
{
    // Children may be arranged partly (or wholly) outside Bounds; nothing they draw may leak out of it.
    base.RenderChildren(frame.Clipped(Bounds));
}
```

`Frame.Clipped(Rect area)` returns a frame over the same cells whose `Area` is the original area intersected with `area`, and whose cell writes are dropped outside that rectangle. The clip lives in `CellBuffer` itself, so it covers every write path - widgets drawn with `frame.Render`, `PutText`, `PutTextLine`, `Fill`, `Clear` and `SetCell` on `frame.Buffer` - and nothing a clipped child does needs to know about it. The rules:

- Clips nest and only narrow: `outer.Clipped(r)` clips to `outer`'s clip intersected with `r`.
- A wide glyph is written whole or not at all. One that would cross the clip edge (or start left of it) is skipped, so a clip never produces half a glyph.
- Reads are not clipped, and the cursor and layer callbacks are shared with the original frame: `frame.SetCursor` and `frame.SubmitLayer` still take absolute screen positions and are not filtered by the clip. A control that places the cursor or submits a layer inside a scrolled region must check the position against `frame.Area` itself.
- `Frame.Clip(Rect)`, which only returns an intersected rectangle for a widget to honour, is unchanged.

The borrowed-lifetime rule above applies unchanged: a clipped `Frame` is a `ref struct` that borrows the same session-owned cells as the frame it came from. Create it inside `RenderCore` or `RenderChildren`, hand it down, and let it go out of scope when the call returns. Never store a `Frame`, a `CellBuffer` taken from it, or a clip in a field, a closure or an async method - keep the `Rect` if you need to remember where a clip was, and call `Clipped` again next frame. `ScrollView` is the in-box user: it renders its children through `frame.Clipped(viewport)`.

The upshot: choosing immediate mode versus retained mode is a choice about *how you drive drawing* - an explicit loop calling `frame.Render` yourself, versus a `Control` tree whose `RenderCore` methods get called for you - not a choice between two different cell-buffer implementations. See [the application model](application-model.md) for how the retained side drives that walk, and [Immediate-mode widgets](../widgets/immediate-widgets.md) / [Retained-mode controls](../widgets/retained-controls.md) for the full widget and control catalogs.

What happens to the finished frame is the session's job, not the widgets': it diffs the back buffer against the front buffer, reduces colours to the terminal's depth, wraps the write in synchronized-output markers where supported and emits one write per `Draw`. That is covered in [Terminal sessions](terminal-sessions.md#session-modes) and [Colour depth](terminal-sessions.md#colour-depth). Colours and decorations come from a [theme](themes.md) in retained controls and from explicit `Style` values in immediate mode ([Styling and text](styling-and-text.md)).
