# Layout

dotTUI has two layout systems that share one underlying algorithm: the immediate-mode `Layout.Split`/`LayoutEngine` constraint splitter, and a retained flex/grid model built on top of it for `Control` containers (`Column`, `Row`, `Grid`, `Dock`, `Overlay`, `ScrollView`). [Immediate mode](../getting-started/immediate-mode.md) showed that you don't have to use either - slicing `Rect`s by hand is fine for a simple layout - but anything with more than two or three regions is usually clearer expressed as a split or a container tree.

## `Layout.Split` and `Constraint`

```csharp
public static class Layout
{
    public static void Split(Rect area, Axis axis, ReadOnlySpan<Constraint> constraints, Span<Rect> destination, SplitOptions options = default);
}
```

`Split` divides `area` along `axis` (`Axis.Horizontal` or `Axis.Vertical`) into `destination.Length` rectangles, one per `constraints` entry - `destination.Length` must equal `constraints.Length` or it throws `ArgumentException`. It is allocation-free for small constraint counts (spans of 128 or fewer elements use `stackalloc`).

`Constraint` is a `readonly record struct` with six factory methods, each validating its input:

| Factory | Meaning | Validation |
|---|---|---|
| `Constraint.Length(int cells)` | Exactly `cells` cells | `cells >= 0` |
| `Constraint.Percentage(double percent)` | `percent`% of the available space | finite, `0 <= percent <= 100` |
| `Constraint.Ratio(int numerator, int denominator)` | `numerator/denominator` of the available space | `numerator >= 0`, `denominator > 0` |
| `Constraint.Min(int cells)` | At least `cells` cells | `cells >= 0` |
| `Constraint.Max(int cells)` | At most `cells` cells | `cells >= 0` |
| `Constraint.Fill(double weight = 1)` | Shares remaining space proportionally to `weight` | finite, `weight >= 0` |

Each throws `ArgumentOutOfRangeException` on an invalid value rather than clamping silently.

### Resolution order

`Split` first deflates `area` by `options.Margin`, then subtracts gap space (`options.Gap * (constraints.Length - 1)`, clamped to the available total). What's left is the space every constraint competes for:

1. `Length`, `Percentage`, `Ratio` and `Min` requests are computed first - `Length`/`Min` take their cell value directly, `Percentage` is `floor(available * percent / 100)`, `Ratio` is `floor(available * numerator / denominator)`. `Fill` and `Max` start at zero.
2. If the total requested exceeds the available space, every size shrinks proportionally (largest-remainder rounding in source order) - a `Min` constraint is a desired minimum, not a guarantee to draw outside a small terminal.
3. Otherwise, the remaining space is distributed by `Fill` weight (and unit weight for `Min`/`Max`, letting a `Max` constraint grow up to its cap and a `Min` grow past its floor) one cell at a time until either the remainder is exhausted or no constraint can still absorb more.
4. Leftover slack after that distribution is placed according to `options.Alignment` (`Start`, `Center`, `End`, `SpaceBetween`, `SpaceAround`, `SpaceEvenly`), and inter-child gaps grow accordingly for the `Space*` alignments.

The canonical worked example: splitting an 11-cell horizontal region into three equal `Fill()` constraints yields `4/4/3` - 11 doesn't divide evenly by three, so the largest-remainder-style distribution gives the first constraints the extra cell rather than leaving it unassigned or handing it arbitrarily to the last one.

```csharp
public readonly record struct SplitOptions
{
    public int Gap { get; init; }
    public Insets Margin { get; init; }
    public Alignment Alignment { get; init; }
}
public enum Axis { Horizontal, Vertical }
public enum Alignment { Start, Center, End, SpaceBetween, SpaceAround, SpaceEvenly }
```

`SplitOptions`'s constructor throws `ArgumentOutOfRangeException` for a negative `Gap`.

### `LayoutEngine`: the cached form

```csharp
public sealed class LayoutEngine
{
    public LayoutEngine(int cacheCapacity = 256);
    public void Clear();
    public void Split(Rect area, Axis axis, ReadOnlySpan<Constraint> constraints, Span<Rect> destination, SplitOptions options = default);
}
```

`Layout.Split` is a stateless, allocation-free convenience API; `LayoutEngine` wraps the same algorithm with a per-application LRU cache (default capacity 256) keyed by `(area, axis, options, constraints)`. A cache hit reuses the previously computed integer sizes and just re-walks them into `destination` - it allocates nothing on a hit. `LayoutEngine` is single-owner: it is not designed for concurrent callers, and `Clear()` should be called when the cache's inputs become stale in a way the key doesn't capture (e.g. a capability change that affects downstream rendering decisions, not the split geometry itself).

## The retained container model

Every `Control` (see [The application model](application-model.md)) carries a `LayoutStyle`:

```csharp
public enum Display { Flex, Grid, None }
public enum FlexDirection { Row, Column, RowReverse, ColumnReverse }
public sealed record LayoutStyle
{
    public Display Display { get; init; } = Display.Flex;
    public FlexDirection FlexDirection { get; init; } = FlexDirection.Column;
    public double FlexGrow { get; init; }
    public double FlexShrink { get; init; } = 1;
    public double? Width { get; init; }
    public double? Height { get; init; }
    public Insets Padding { get; init; }
    public Insets Margin { get; init; }
    public int Gap { get; init; }
}
```

The concrete container types below each implement their own `MeasureCore`/`ArrangeCore` rather than a single generic engine that switches on `Display`/`FlexDirection`. Those two properties, and `FlexShrink`, describe the general layout-style surface but no container reads them yet; the fields a given container actually reads are `Width`, `Height`, `FlexGrow` and `Gap` everywhere, plus `Padding` and `Margin` in `Column`, `Row` and `ScrollView`.

### `Column` and `Row`

```csharp
public sealed class Column : Control { /* ArrangeCore(bounds) => FlexArrange.Arrange(this, bounds, Axis.Vertical); */ }
public sealed class Row : Control { /* ArrangeCore(bounds) => FlexArrange.Arrange(this, bounds, Axis.Horizontal); */ }
```

`Column` always arranges its children along `Axis.Vertical`, `Row` always along `Axis.Horizontal` - internally, both delegate to the same `FlexArrange` helper with a fixed axis, and `FlexArrange` itself calls straight into `Layout.Split`, not a reimplementation. For each visible child, `FlexArrange` derives one `Constraint`:

- An explicit `LayoutStyle.Width` (for `Row`) or `LayoutStyle.Height` (for `Column`) becomes `Constraint.Length`.
- Otherwise, a positive `LayoutStyle.FlexGrow` becomes `Constraint.Fill(FlexGrow)`.
- Otherwise, the child's own `Measure` result along the main axis becomes a fixed `Constraint.Length` - CSS-flexbox-style "flex-grow: 0 sizes to content".

`LayoutStyle.Gap` on the container becomes `SplitOptions.Gap` for the split. `LayoutStyle.Padding` on the container shrinks the area the children share, and `LayoutStyle.Margin` on a child is added to its main-axis constraint and then removed from the rectangle it is arranged into, so the margin surrounds the child. `Measure` sums the main-axis size of every visible child (margins included, plus gaps and padding) and takes the max of the cross-axis size. `ScrollView` reads `Padding`, `Margin` and `Gap` too (below); `Grid`, `Dock` and `Overlay` do not, so put the spacing on a `Column` or `Row` around them.

### `Grid`

```csharp
public class Grid : Control
{
    public IReadOnlyList<Constraint> Rows { get; init; } = [Constraint.Fill()];
    public IReadOnlyList<Constraint> Columns { get; init; } = [Constraint.Fill()];
    public void SetPlacement(Control child, int row, int column, int rowSpan = 1, int columnSpan = 1);
}
```

`Rows` and `Columns` are each split independently via `Layout.Split` - a `Grid` track is exactly a `Constraint`, so `Length`/`Percentage`/`Ratio`/`Min`/`Max`/`Fill` all apply to grid tracks the same way they apply to a `Layout.Split` call. `SetPlacement` explicitly places a child at a row/column with an optional span (throwing `ArgumentOutOfRangeException` for a negative row/column or a span below 1), and the builder form `grid.AddAt(child, row, column, rowSpan, columnSpan)` adds and places in one call; a child with no explicit placement auto-flows row-major, wrapping to the next row once the column count is exhausted. A spanning child's arranged rectangle covers from its start track's origin to its end track's far edge, clamped to the grid's actual row/column count.

### `Dock`

```csharp
public enum DockSide { Top, Bottom, Left, Right, Fill }
public class Dock : Control
{
    public void SetSide(Control child, DockSide side);
}
```

`Dock` docks children to an edge in child order, shrinking the remaining rectangle each time a `Top`/`Bottom`/`Left`/`Right` child is placed; a child's docked thickness comes from its explicit `LayoutStyle.Width`/`Height` where set, or its measured desired size otherwise. `dock.AddDocked(child, side)` adds a child and sets its side in one call. Exactly one child should be `DockSide.Fill` (the default for a child with no explicit side) - it receives whatever rectangle is left after every edge-docked sibling has claimed its slice.

### `Overlay`

```csharp
public class Overlay : Control
```

`Overlay` stacks every visible child over its full bounds. Later children paint over earlier ones because `Control.Render` walks children in insertion order, and `HitTest` walks in reverse - so the last child added is both the topmost paint layer and the first hit-tested, giving natural z-ordering by insertion order without a separate z-index property. `Measure` takes the max desired width/height across all children, and on an axis where the parent offers a limit it takes that limit. (This is the `Overlay` layout container; floating popups above the whole application use `Application.ShowOverlay`, see [Overlays](application-model.md#overlays).)

### `ScrollView`

```csharp
public enum ScrollAxes { Vertical, Horizontal, Both }
public class ScrollView : Control
{
    public ScrollState State { get; }
    public ScrollAxes Axes { get; init; } = ScrollAxes.Both;
    public bool Virtualize { get; init; }
    public ScrollbarVisibility Scrollbar { get; init; } = ScrollbarVisibility.Hidden;
    public FollowMode Follow { get; set; }                       // None (default) or End
    public bool ShowJumpToLatest { get; init; } = true;
    public string JumpToLatestLabel { get; init; } = "↓ Jump to latest";
    public Overscroll Overscroll { get; init; } = Overscroll.Contain;
    public int WheelLines { get; set; } = 2;
    public int PageOverlap { get; init; } = 4;
    public bool IsPrimary { get; init; }
    public bool IsAtEnd { get; }
    public event EventHandler? IsAtEndChanged;
    public void Perform(ScrollAction action);
    public void ScrollIntoView(Control child, ScrollAlignment alignment = ScrollAlignment.Nearest);
}
```

`ScrollView` tracks the content extent against the viewport extent in its `ScrollState` and arranges each child offset by `-State.Offset`. `ScrollState.ScrollBy`/`ScrollTo` always clamp the offset so it can never scroll past content bounds on either axis, including after a resize or a content-size change. It honours the same spacing rules as `Column`: its own `LayoutStyle.Padding` insets the viewport (the viewport extent in `State` is the padded area), each child's `Margin` surrounds the child, and `Gap` separates stacked children. Its children are clipped to the viewport with `Frame.Clipped` ([Rendering model](rendering-model.md)), so a child that is scrolled partly or wholly out of view never paints over its neighbours.

`Axes` chooses how the children are measured and placed:

| `Axes` | Layout | Measure |
|---|---|---|
| `Both` (default) | Every child at one origin, offset by `-State.Offset`; the content extent is the largest child. | Every child unconstrained, so wrapping text cannot wrap. |
| `Vertical` | Children stacked top to bottom, separated by `Gap`. | Each child measured with `MeasureConstraint(viewportContentWidth - margin.Horizontal, null)`: the viewport's width less its padding (and, once the scrollbar exists, the scrollbar column) and the child's own margin. Wrapping text wraps at the view's width and reflows when it changes. |
| `Horizontal` | The mirror image: children left to right. | Each child measured with `MeasureConstraint(null, viewportContentHeight - margin.Vertical)`. |

`Virtualize` (`init`, `Vertical` only) makes the cost of a frame follow what is on screen rather than the number of children. Each child's measured height is cached per width, valid while the child's subtree has not changed (`Invalidate` on it or a descendant, a child added or removed beneath it, an `IsVisible` or `LayoutStyle` change) and the application's theme and capabilities are unchanged; the cache keeps the two most recent widths, so the scrollbar appearing does not remeasure everything. Only children within one viewport above and two viewports below the visible rows are arranged with real bounds; the rest get an empty rectangle, so they are neither rendered nor hit-tested, and the view only renders the children that actually intersect the viewport. The content height is still the sum of every child's height, so every child is measured once on the first frame; after that, invalidating one child re-measures exactly that child. A child whose size depends on state it changes must call `Invalidate` when it does (as a control that redraws itself already does); a child that does not keeps its cached height.

`Follow` (`FollowMode.End`) keeps the end of the content in view as it grows: while the view is following, every arrange moves the offset to the new end, so a transcript that is appended to stays at its newest line. A user action that leaves the end (the wheel, the keys and actions below, the scrollbar) stops following, so appended content no longer moves the view; reaching the end again by hand, or scrolling to it explicitly, starts following again, as does content shrinking until the clamped offset is the end. `IsAtEnd` and the `IsAtEndChanged` event report whether the view is at its end; the event can fire from inside layout, so a handler should not change the tree. While a following view is scrolled away from its end it draws `JumpToLatestLabel` (`↓ Jump to latest` by default; `ShowJumpToLatest = false` turns it off) in the `Overlay` style, centred across the view on its last row, and a left click on the label returns to the end. A view without `FollowMode.End` never shows it. `WheelLines` (default 2) is the number of rows one wheel notch scrolls.

Input reaches a `ScrollView` the way it reaches any control: the wheel goes to the control under the pointer and bubbles up through its ancestors, so a child that takes the wheel itself (a nested list, say) wins, and a `ScrollView` inside another scrolls first. `Overscroll` decides what a view does with a notch it cannot use: `Contain` (the default) consumes it, `Chain` leaves a notch that cannot move the view at all for the enclosing view, while a notch that moves it even one row is consumed whole. The wheel scrolls up and down by `WheelLines` rows (up moves towards the start); Shift+wheel scrolls a `Both` view sideways and the plain wheel scrolls a `Horizontal` one. A horizontal wheel or trackpad report (buttons 66 and 67) reaches the application as a wheel event whose `WheelDelta` is 0, which every scrolling control ignores. When the view itself has focus (it is not focusable by default; set `Focusable`), Up, Down, PageUp, PageDown, Home and End perform a line, a page, or the top or bottom; modified keys are left to the application.

`Perform(ScrollAction)` is the same set of actions for code: `LineUp`, `LineDown`, `HalfPageUp`, `HalfPageDown`, `PageUp`, `PageDown`, `Top` and `Bottom`, each amount at least one row. A page is the viewport less `PageOverlap` rows (4, as in pi), a half page half the viewport. Like the wheel, they stop following when they leave the end and `Bottom` starts it again. `ScrollIntoView(child, alignment)` scrolls to a child, or a descendant of one, using the last arrange's layout; `ScrollAlignment.Nearest` moves as little as possible, `Start`, `Center` and `End` place it in the viewport.

One view per application can be primary (`IsPrimary`, the most recently mounted wins). `Application.PrimaryScrollView` returns it and `Application.ScrollPrimary(action)` performs an action on it whatever has focus, which is how a transcript with a docked editor pages while the editor keeps the keyboard. dotTUI binds no keys to it: bind the ones you want through `Keymap` or a keybinding registry. A wheel event nothing under the pointer used (the wheel over the dock) is offered to the primary view.

`Scrollbar` (`ScrollbarVisibility.Hidden`, `Auto` or `Always`) makes the view draw its own bar in its last column (the last row of a `Horizontal` view). The bar takes space from the children, not from the padding: the content width is the view's width less its horizontal padding less one column for the bar, so a `Vertical` view's children are measured with `viewportContentWidth - margin.Horizontal` and wrapped text reflows when the bar appears or disappears. `Auto` decides at the full width first - if the content overflows there, the bar appears and the children are measured again one column narrower, which can only make them taller. The bar runs along the viewport's rows, not the padding's; the jump-to-latest label is centred over the whole width of the view but stops short of the bar column, so the bar never moves it and it never covers the bar.

A `Scrollbar` control renders and drives an external `ScrollState` (set via its `Target` property) as a separate visual track/thumb, so a `ScrollView` and its scrollbar can be laid out independently - for example a `ScrollView` docked as an `Overlay`/`Dock` `Fill` child alongside a `Scrollbar` on an edge. It uses the same thumb maths and the same press-then-drag rule as the view's own bar, and a following view treats an offset moved from outside as a user scroll, so a bar beside a following view behaves like the built-in one.

A complete follow-end transcript with a docked editor, wheel and keyboard paging, nested scrolling and a primary view is built step by step in [Transcripts](../widgets/transcripts.md); the control-specific members of `ScrollView` are in [Retained-mode controls](../widgets/retained-controls.md#scrollview).

## Layout depth

`Control.Arrange` tracks recursion depth with a `[ThreadStatic]` counter and throws `LayoutDepthExceededException` past 256 levels, so a runaway or accidentally self-referential container tree fails with a specific typed exception rather than a stack overflow.
