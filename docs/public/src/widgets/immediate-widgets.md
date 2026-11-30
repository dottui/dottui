# Immediate-mode widgets

```csharp
public interface IWidget { void Render(Rect area, scoped ref CellBuffer buffer); }
```

Every type in this chapter implements `IWidget` (declared in `Terminal/TerminalCore.cs`): a render description you construct - often inline - and hand to `Frame.Render(widget, area)` inside a `session.Draw(...)` callback. See [Immediate mode: a counter dashboard](../getting-started/immediate-mode.md) for the surrounding loop, and [Rendering model](../concepts/rendering-model.md) for why `Frame` and `CellBuffer` are borrowed `ref struct`s that only live for the duration of that callback.

Most of these widgets are declared in `Widgets/Widgets.cs`. A few - noted individually below - are declared in `Widgets/Catalog.cs` alongside the retained [Controls](retained-controls.md), because they share code with a `Control` in the same family, even though they still render through `IWidget`, not `Control`.

## Text, borders and fills

| Widget | Description | Constructor |
|---|---|---|
| `Text` | A single styled line, drawn at the top-left of its area. | `Text(string value, Style style = default)` |
| `Paragraph` | Multi-run styled text. Each `TextRun` starts on a new line; a run wider than the area wraps per `WrapMode` (`TextWrap`, `init`, default `Word`: break at spaces, splitting only a word wider than the area; `Grapheme`: break anywhere; `None`: clip) and each resulting line is placed per `Alignment` (`TextAlignment`, `init`: `Start`, `Center` or `End`). Drawing stops at the area's bottom edge. See also [Styling and text](../concepts/styling-and-text.md). | `Paragraph(StyledText content)` / `Paragraph(string text, Style style = default)` |
| `Block` | A border box with an optional title (see below). | `Block(Style style = default)` |
| `Separator` | A single horizontal (`─`) or vertical (`│`) rule filling its whole area, on the given `Axis`. | `Separator(Axis axis, Style style = default)` |
| `Padding` | Deflates its area by `Insets` and renders `Child` into what remains. | `Padding(IWidget child, Insets insets)` |
| `Clear` | Fills its area with `Cell.Empty()`. | *(default constructor)* |
| `Fill` | Fills its area with a configurable `Cell` (`init`, default `Cell.Empty()`). | *(default constructor)* |

`Block.Border` (`init`, default `Plain`) selects the corner/edge glyph set:

```csharp
public enum BorderStyle { Plain, Rounded, Double, Thick, Custom }
```

`Rounded` draws `╭╮╰╯─│`, `Double` draws `╔╗╚╝═║`, `Thick` draws `┏┓┗┛━┃`; `Plain` and `Custom` both draw the same `┌┐└┘─│` set: `Custom` is reserved for a caller-supplied glyph set, and there is no hook for one. `Block.Title` (`init`, a `StyledText?`) is drawn two columns in from the top-left corner, in its own first run's `Style` if it has one, otherwise in the block's own `Style`.

## Lists and progress indicators

| Widget | Description | Constructor |
|---|---|---|
| `ListWidget<T>` | Renders `Items` one per line, prefixing the row at `SelectedIndex` (`init`, default `-1`) with `> ` instead of two spaces. `Format` (`init`) controls the per-item string; default is `ToString()`. | `ListWidget(IReadOnlyList<T> items)` |
| `ProgressBar` | A determinate bar (`Value`, `init`, clamped to `[0,1]`) or, if `Indeterminate` (`init`) is set, a bar fixed at 50% - drawn with `█` for filled cells (`FilledStyle`, `Style?`, `init`; null draws with `Style.Default`) and `░` for the remainder (`EmptyStyle`, `Style?`, `init`; null draws with `Style.Default`); pass `theme.Resolve(ThemeToken.Accent)` and `theme.Resolve(ThemeToken.TextMuted)` to follow the active theme. | *(default constructor)* |
| `Spinner` | One glyph selected by `Frame` (`init`) modulo the number of frames: `\|`, `/`, `-`, `\` by default, or the strings of `Frames` (`IReadOnlyList<string>?`, `init`; for example `SpinnerFrames.Braille.Frames`). An empty `Frames` list draws nothing. It does not animate itself: the caller advances `Frame`. For a spinner that animates itself, use [`LoadingIndicator`](retained-controls.md#status-navigation-and-dates). | *(default constructor)* |
| `Gauge` | A thin wrapper: its `Value` (`init`) is forwarded to a fresh `ProgressBar { Value = Value }` on every render. | *(default constructor)* |
| `LineGauge` | A `Gauge` with an optional `Label` (`init`) drawn to its left, in `Widgets/Catalog.cs`. | *(default constructor)* |

For a retained list control with a description column, a filter and mouse support, see `SelectList<T>` in [Lists and completion](lists-and-completion.md#selectlistt); `Select<T>`, `MultiSelect<T>`, `Table<T>`, `DataGrid<T>` and `Tree<T>` (also immediate-mode widgets) are in [Retained-mode controls](retained-controls.md#selection-and-data-display).

`LineGauge` hides `Gauge.Render` with `new`, not `override`, and `Gauge.Render` is not declared `virtual`. That means the `IWidget.Render` interface slot for `LineGauge` still resolves to `Gauge`'s implementation: calling `frame.Render(lineGauge, area)` - which dispatches through the `IWidget` constraint on `Frame.Render<TWidget>` - draws a plain, unlabelled gauge. Only a directly, statically-typed call (`lineGauge.Render(area, ref buffer)`, with `lineGauge` declared as `LineGauge` rather than `IWidget`) reaches `LineGauge`'s own labelled renderer.

## Sparklines, logs and buttons

| Widget | Description | Constructor |
|---|---|---|
| `Sparkline` | A compact single-row trend line: one `•` per value in `Values` (`init`), scaled between their finite min and max. A degenerate domain (`min == max`) expands by 1 on each side. | *(default constructor)* |
| `LogView` | A bounded ring buffer (`Capacity`, `init`, default `1000`) of appended lines. `Add(string line)` enqueues a line and evicts from the front once `Capacity` is exceeded; `Render` draws the last `area.Height` lines. | *(default constructor)* |
| `ButtonWidget` | Renders `"[" + text + "]"`. A plain immediate-mode label - not to be confused with the retained [`Button` control](retained-controls.md#forms-and-actions), which also handles focus and activation. | `ButtonWidget(string text)` |

`NonFiniteMode` (`init`, a `NonFiniteValueMode`) is declared on `Sparkline` here and on `BarChart` and `Chart` below:

```csharp
public enum NonFiniteValueMode { Gap, Reject }
```

`Gap` is the default. A non-finite (`NaN`/`Infinity`) entry is then excluded from the range calculation and leaves a gap at its own position: `Sparkline` draws no mark in that column and a `Chart` line breaks there, without shifting later points leftward. With `Reject`, `Render` throws an `ArgumentException` naming the series and the index of the first non-finite value.

## Charts: BarChart and Chart

Both chart widgets are declared in `Widgets/Catalog.cs` and plot one or more named series of the same shape:

```csharp
public sealed record ChartSeries(string Name, IReadOnlyList<double> Values, Style Style = default);
```

| Widget | Description | Constructor |
|---|---|---|
| `BarChart` | Grouped vertical bars, one per series per data point, alongside a Y-axis labelled with the largest finite value at the top and `0` at the baseline (bars always start at zero), and a one-line legend joining series names. `Series` (`init`) supplies the data. | *(default constructor)* |
| `Chart` | Axes labelled with the minimum and maximum finite value plus a `•`-per-point plot per series: Bresenham-connected lines by default, or unconnected points if `Scatter` (`init`) is set. | *(default constructor)* |

Both widgets ignore non-finite entries when computing the range shared by all series; an all-non-finite dataset draws nothing. `Chart` expands a degenerate domain (`min == max`) symmetrically by 1 and `BarChart` always scales from zero. Both need at least a 6×3 area to draw.

## Canvas

`Canvas` (`Widgets/Catalog.cs`) plots vector shapes at 2×2 sub-cell resolution using the 16 Unicode quadrant-block glyphs, mapping the logical `[MinX,MaxX]×[MinY,MaxY]` data window onto the cell area:

```csharp
public double MinX { get; init; } public double MaxX { get; init; } = 1;
public double MinY { get; init; } public double MaxY { get; init; } = 1;
public IReadOnlyList<CanvasShape> Shapes { get; init; } = [];
```

`Shapes` holds an abstract base record and five concrete shapes:

| Shape | Constructor |
|---|---|
| `CanvasShape` | *(abstract base record - not constructed directly)* |
| `CanvasPoint` | `CanvasPoint(double X, double Y, Style Style = default)` |
| `CanvasLine` | `CanvasLine(double X1, double Y1, double X2, double Y2, Style Style = default)` |
| `CanvasRectangle` | `CanvasRectangle(double X, double Y, double Width, double Height, bool Filled = false, Style Style = default)` |
| `CanvasCircle` | `CanvasCircle(double CenterX, double CenterY, double Radius, bool Filled = false, Style Style = default)` |
| `CanvasPolyline` | `CanvasPolyline(IReadOnlyList<(double X, double Y)> Points, Style Style = default)` |

`CanvasRectangle` and `CanvasCircle` draw an outline unless `Filled` is set; `CanvasLine` and `CanvasPolyline` are always drawn as Bresenham-connected sub-cell lines. Each cell's glyph is chosen from a 4-bit mask of which of its four sub-pixels any shape touched, so several shapes sharing one cell compose correctly - as long as they don't need distinct styles within that one cell, since the last shape to plot a given sub-pixel supplies the cell's style.
