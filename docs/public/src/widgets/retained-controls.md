# Retained-mode controls

```csharp
public abstract class Control
{
    public string? Key { get; init; }
    public AccessibilityInfo? Accessibility { get; set; }
    public IReadOnlyList<MenuItem>? ContextMenuItems { get; set; }
    public Control? Parent { get; }
    public IReadOnlyList<Control> Children { get; }
    public LayoutStyle LayoutStyle { get; set; } = new();
    public StylePatch Style { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public bool IsHitTestVisible { get; set; } = true;
    public bool IsPointerOver { get; }
    public bool Focusable { get; set; }
    public bool WantsKeyRelease { get; init; }
    public int TabIndex { get; set; }           // reserved: focus order currently follows the tree
    public Rect Bounds { get; }

    protected internal virtual bool OnPreviewKey(KeyEvent e);   // root to target, before OnKey
    protected internal virtual bool OnKey(KeyEvent e);          // target to root; true stops it
    protected internal virtual bool OnMouse(MouseEvent e);
    protected internal virtual bool OnPaste(string text);
    protected internal virtual void OnPointerEnter(MouseEvent e);
    protected internal virtual void OnPointerLeave(MouseEvent e);
    protected internal virtual void OnFocusGained();
    protected internal virtual void OnFocusLost();
    protected internal void Invalidate();
    protected void CapturePointer();
    protected void ReleasePointer();

    public void Add(Control child);
    public void Remove(Control child);
    public DesiredSize Measure(MeasureConstraint available);
    public void Arrange(Rect bounds);
    public void Render(Frame frame);
    public Control? HitTest(Point point);
}
```

Every type in this chapter (`Widgets/Catalog.cs`, unless noted) derives from `Control`, declared in `Application/Application.cs`. Unlike the immediate-mode [`IWidget`s](immediate-widgets.md), a `Control` is retained: you build the tree once with `Add`, and it keeps its own state (selection, scroll offset, focus) across frames. `Add` throws `InvalidOperationException` if the child already has a parent, or if a sibling already uses the same `Key` - keys identify items for focus restoration, not styling hooks. `HitTest` walks children in reverse order, so later-added (topmost) children are hit first. See [The application model](../concepts/application-model.md) for `Application`, `Dispatcher`, `State<T>` and `Command`, and [Layout](../concepts/layout.md) for `LayoutStyle`, `Constraint`, `MeasureConstraint`/`DesiredSize` and how `Arrange` positions children.

`IsHitTestVisible = false` removes a control and its subtree from pointer targeting without changing visibility or layout. `IsPointerOver` is true when the pointer's current hit target is the control or one of its descendants; override `OnPointerEnter` and `OnPointerLeave` to respond to transitions. `Application.HoveredControl` exposes the current leaf target. Hover does not change keyboard focus.

Key presses reach a control in two passes: `OnPreviewKey` from the root down to the focused control, then `OnKey` from the focused control back up through its ancestors, and the first override to return `true` stops the key. Only then does the application try focus traversal, Shift+F10 and its `Keymap`. A control receives key releases only when it sets `WantsKeyRelease` (see [Release events](../concepts/keyboard-and-keybindings.md#release-events)); named, rebindable keys are the subject of [Keyboard and keybindings](../concepts/keyboard-and-keybindings.md). `OnFocusGained` and `OnFocusLost` tell a control when it becomes or stops being the application's focused control (also when it is detached while focused); `ComboBox<T>` and `DatePicker` use the latter to settle their text.

Controls whose main value changes at run time expose a typed descriptor for bindings as a `public static readonly` field named after the property: `Label.TextProperty`, `Button.TextProperty`, `CheckBox.TextProperty`, `Control.IsVisibleProperty` and `Control.IsEnabledProperty` are one-way, and `TextInput.TextProperty`, `CheckBox.IsCheckedProperty`, `Slider.ValueProperty`, `RadioGroup<T>.SelectedIndexProperty`, `Tabs.ActiveIndexProperty`, `ComboBox<T>.SelectedItemProperty`, `DatePicker.ValueProperty`, `ColorPicker.ValueProperty` and `MaskedInput.RawValueProperty` are two-way (`TwoWayBindableProperty<TOwner, TValue>`), so `BindTwoWay` can also write the control's value back to a `State<T>`. [Retained mode: a declarative form](../getting-started/retained-mode.md) shows `Bind` and `BindTwoWay` in use.

The chapters that follow cover the other controls: [Lists and completion](lists-and-completion.md) (`SelectList<T>`, `SettingsList`, the completion popup and `Fuzzy`), [Transcripts](transcripts.md) (a streaming, follow-end `ScrollView`), [Toasts, wizards and accordions](containers.md), [Input widgets](input-widgets.md) (`DatePicker`, `MaskedInput`, `ColorPicker`, `BigTextView`) and [File tree and file dialogs](file-dialogs.md).

## Selection and data display

`Select<T>`, `MultiSelect<T>`, `Table<T>`, `DataGrid<T>` and `Tree<T>` are declared in `Widgets/Catalog.cs` alongside the rest of this chapter, but they implement `IWidget` directly, not `Control` - they carry mutable selection/scroll state you keep across frames (`SelectedIndex`, `SelectedRow`, `ActiveIndex`, `ScrollOffset`), which makes them the data-driven counterparts to the plain immediate widgets in the [previous chapter](immediate-widgets.md), even though you render them explicitly via `Frame.Render(widget, area)` rather than adding them to a control tree. None of them handles input: your own control or key handling moves the indices. `Select<T>`, `MultiSelect<T>` and `Tree<T>` also take a `Format` (`Func<T, string>`, `init`, `ToString()` by default).

| Widget | Description | Constructor |
|---|---|---|
| `Select<T>` | A single-selection list over an `IItemSource<T>`; the row at `SelectedIndex` (`set`, default `-1`) is drawn reverse-video and marked with `> `. It draws from the first item and does not scroll to keep the selection in view. | `Select(IItemSource<T> items)` / `Select(IReadOnlyList<T> items)` |
| `MultiSelect<T>` | A multi-selection list; rows in `Selected` (`init`, an `IReadOnlySet<int>`) are marked `[x]`, the row at `ActiveIndex` (`set`) is underlined. | `MultiSelect(IItemSource<T> items)` / `MultiSelect(IReadOnlyList<T> items)` |
| `Table<T>` | A column-oriented grid over `Columns` (`init`): a bold header row (with a `▲`/`▼` sort indicator on the column at `SortColumnIndex` when `SortDescending`, both `init`, say so), then one row per item from `ScrollOffset` (`set`). `SelectedRow` (`set`, default `-1`) is drawn reverse-video, across the row or, when `SelectedColumn` (`set`, default `-1`) names a column, in that cell only. Cells truncate with `…` past their column's `Width`. Sorting the data is the caller's job. | `Table(IItemSource<T> items)` / `Table(IReadOnlyList<T> items)` |
| `DataGrid<T>` | "Same rendering as `Table`, plus an editable-cell flag (`IsEditable`, `init`)" - a distinct type so callers can special-case commit-on-Enter editing without affecting plain `Table` consumers. | `DataGrid(IItemSource<T> items)` / `DataGrid(IReadOnlyList<T> items)` |
| `Tree<T>` | An expand/collapse tree over `Roots` (an `IReadOnlyList<TreeNode<T>>`); `Flatten()` walks expanded nodes into a depth-tagged display list, and `Render` draws a `▾`/`▸`/blank glyph per node indented by its depth, with the row at `ActiveIndex` (`set`) reverse-video. | `Tree(IReadOnlyList<TreeNode<T>> roots)` |

`TableColumn<T>` describes one `Table<T>`/`DataGrid<T>` column. `Table<T>.Render` truncates cells but does not apply `Alignment`, and it does not consult `FrozenColumnCount` (`init`):

```csharp
public sealed record TableColumn<T>(string Header, Func<T, string> Selector, int Width, TextAlignment Alignment = TextAlignment.Start);
```

`TreeNode<T>` wraps one tree item and, optionally, an async source for its children:

```csharp
public sealed class TreeNode<T>
{
    public T Value { get; }
    public bool IsExpanded { get; set; }
    public IReadOnlyList<TreeNode<T>>? Children { get; }
    public bool HasChildren { get; }
    public TreeNode(T value, IAsyncChildSource<T>? childSource = null, IReadOnlyList<TreeNode<T>>? children = null);
    public async ValueTask EnsureChildrenLoadedAsync(CancellationToken cancellationToken = default);
}
```

`EnsureChildrenLoadedAsync` tags each load with a generation counter and discards the result if the node's generation moved on (was collapsed/replaced) before the async call returned - see [Data virtualisation](#data-virtualisation) below for the shared contract.

For a retained list control with a description column, a filter and mouse support, see `SelectList<T>` (and, for label and value rows, `SettingsList`) in [Lists and completion](lists-and-completion.md#selectlistt).

## Tabs

```csharp
public sealed class Tabs : Control
{
    public IReadOnlyList<string> Titles { get; init; } = [];
    public int ActiveIndex { get; set; }
    public event Action<int>? ActiveIndexChanged;
}
```

A one-row tab strip plus a single active-content pane. Non-active children are arranged to zero size and marked not visible, so only the active pane draws, participates in layout and takes part in Tab traversal - `Tabs.Children[i]` corresponds to `Titles[i]`. The strip is itself a Tab stop (drawn in reverse video while focused), so `Left`/`Right` cycle `ActiveIndex` (wrapping) even when the active pane holds nothing focusable; the keys also reach it by bubbling from a focused control inside a pane that does not claim them. `ActiveIndexChanged` is raised with the new index whenever `ActiveIndex` changes.

## Forms and actions

| Widget | Description | Constructor |
|---|---|---|
| `CheckBox` | Tri-state: `IsChecked` (`bool?`) cycles `true → false → null → true` on `Enter`/`Space`, drawn as `[x]`/`[ ]`/`[~]` followed by `Text` (`set`); `IsCheckedChanged` (`Action<bool?>`) reports every change. | `CheckBox()` - sets `Focusable = true` |
| `RadioGroup<T>` | Single-selection list of `Items` (`init`), shown through `Format` (`init`); `Up`/`Down` move `SelectedIndex` (`set`, default `-1`), wrapping at the ends, drawn as `(•)`/`( )` per row. `SelectedIndexChanged` (`Action<int>`) reports every change. | `RadioGroup()` - sets `Focusable = true` |
| `ToggleSwitch` | A `CheckBox` subtype rendered as `[◉ on ]`/`[ off◯]`; `Enter`/`Space` flips `IsChecked` between `true` and not-`true` (no indeterminate state). | *(default constructor, inherited from `CheckBox`)* |
| `Slider` | A single-line track (`█` in the accent style up to the value, a reversed `█` thumb at the value, `░` in the muted style for the rest) over `[Minimum, Maximum]` (`init`, defaults `0`/`1`); `Left`/`Right` adjust `Value` (`set`) by `Step` (`init`, default `0.1`), clamped to range. `ValueChanged` (`Action<double>`) reports every change. | `Slider()` - sets `Focusable = true` |
| `NumericInput` | A `TextInput` (`Application/Application.cs`) with an additional `decimal? Number` property; inherits `TextInput`'s grapheme-aware cursor, editing keys and (if `Password` is set) mask rendering. `Number` is plain storage: it is not parsed from `Text` for you, so the owner assigns it (for example from a `Field.Validator`). | *(default constructor, inherited from `TextInput`)* |
| `Field` | Pairs an optional `Label` (`init`) with an `Input` control (`init`) and a validation message row; see below. | *(default constructor)* |
| `Form` | Collects its `Field` children (`Fields`, computed as `Children.OfType<Field>()`) plus `Submit`/`Cancel` commands (`set`). | *(default constructor)* |

`Field` runs validation outside `Render`, matching the contract in [Data virtualisation](#data-virtualisation):

```csharp
public Func<Field, ValidationMessage?>? Validator { get; init; }
public AsyncValidator<Field>? AsyncValidator { get; init; }
public ValidationMessage? Message { get; }

public void Validate();
public async ValueTask ValidateAsync(CancellationToken cancellationToken = default);
```

`Validate()` runs `Validator` synchronously and assigns the result to `Message`. `ValidateAsync` runs `AsyncValidator` instead (falling back to `Validate()` if it's unset), guarding against a stale reply the same way `TreeNode<T>.EnsureChildrenLoadedAsync` does: only the newest call's result is applied. `Message`, when set, is drawn on the field's last row, coloured by `Severity` (`Error`/`Warning` get a foreground colour; `Info` uses the default style).

`Form.ValidateAll()` walks every child `Field`, calls `Validate()` on each, and returns the accumulated `IReadOnlyList<ValidationMessage>` for any field that produced one - a synchronous, whole-form error summary.

### `TextInput` selection and clipboard

`TextInput` carries a selection: `SelectionAnchor` (a grapheme index, or null) and `CursorPosition` bound it, and `SelectedText` returns it.

- **Keyboard:** `Shift`+`Left`/`Right`/`Home`/`End` extend it. Typing, `Backspace` and `Delete` replace or remove it. A plain `Left`/`Right` collapses it to the matching edge. `Ctrl+A` selects all.
- **Clipboard:** `Ctrl+C` copies and `Ctrl+X` cuts through `Application.Clipboard`; `Ctrl+V` pastes (line breaks become spaces). `Ctrl+C` is handled only while text is selected, so the application's own `Ctrl+C` exit fallback keeps working otherwise. Password fields never copy or cut.
- **Mouse:** a press focuses the field and places the cursor, dragging extends the selection (the field captures the pointer, so the drag continues outside its bounds), a double click selects the word under the pointer and a triple click selects everything. A word is a run of letters, digits and underscores; whitespace and punctuation runs are selected as units (a simplification of UAX #29, since the pinned Unicode data has no word-break tables).
- The selection is drawn with `ThemeToken.Selection` (`SelectionInactive` when the field is not focused).

### `TextInput` editing keys

`TextInput` edits through the same engine as `TextEditor`: a private one-line `EditorState` mirrors `Text`, and the keys come from an `EditorKeymap` (`TextInput.Keymap`, `init`; see [Key bindings](../text/text-editing.md#key-bindings)), so a field shares its kill ring, undo and word rules with the multi-line editor. `CursorPosition`, `SelectionAnchor`, `Text` and `TextChanged` keep their meaning (grapheme indexes, settable from outside); the state is pushed from them before each key and read back after it, and replaced (dropping its undo history) when `Text` is set from outside.

- **Words and kills:** `Ctrl+Left`/`Ctrl+Right` (or `Alt`) move by word, `Ctrl+Home`/`Ctrl+End` to the ends, `Ctrl+W`/`Ctrl+Backspace`/`Alt+Backspace` kill the word before the caret, `Alt+D`/`Ctrl+Delete` the word after it, `Ctrl+U` and `Ctrl+K` the text before and after the caret. Kills fill `TextInput.KillRing` (`init`; a new ring per field, or one shared by several fields and editors); consecutive kills accumulate, `Ctrl+Y` yanks and `Alt+Y` rotates. A password field never fills a ring: its kills are plain deletes and `Ctrl+Y` does nothing.
- **Undo:** `Ctrl+Z` undoes and `Ctrl+Shift+Z` redoes, a word of typed text at a time as in pi (each space, delete, kill, yank and paste is a step of its own; a caret move ends the run).
- **Left alone:** Up, Down, PageUp, PageDown, Enter, `Ctrl+F` and `Ctrl+H` mean nothing in one line and are not handled, so they reach the application (a `ComboBox` or `DatePicker` uses Up and Down). Pasted and typed line breaks become spaces.

A control that needs the same behaviour for its own mouse handling can call the protected `CapturePointer()` from a press handler: drags, moves and the release are then delivered to it wherever the pointer is, until the release or the control is detached.


## Layout containers

`Grid`, `Overlay`, `Dock` and `ScrollView` implement layout algorithms described fully in [Layout](../concepts/layout.md); this section covers only their constructors and control-specific members.

| Control | Description | Constructor |
|---|---|---|
| `Grid` | Row/column track layout. `Rows`/`Columns` (`init`, each an `IReadOnlyList<Constraint>`, default a single `Constraint.Fill()`) size the tracks; `SetPlacement(Control child, int row, int column, int rowSpan = 1, int columnSpan = 1)` explicitly places a child (unplaced children auto-flow row-major). | *(default constructor)* |
| `Overlay` | Stacks every visible child over its full bounds; later children paint over earlier ones and are hit-tested first (insertion-order z-ordering, no separate z-index property). | *(default constructor)* |
| `Dock` | Docks children to an edge in child order, shrinking the remaining rectangle each time; `SetSide(Control child, DockSide side)` assigns a side, and the last (or only explicitly `Fill`) child receives whatever rectangle remains. | *(default constructor)* |
| `ScrollView` | A scrollable viewport over its children, clipped to its bounds; see below. | *(default constructor)* |

```csharp
public enum DockSide { Top, Bottom, Left, Right, Fill }
```

### `ScrollView`

`ScrollView` is the scrolling container, from a single tall child to a 10,000-message transcript that follows its end while text streams in. How it measures and places children is in [Layout](../concepts/layout.md); a worked transcript with a docked editor is in [Transcripts](transcripts.md).

```csharp
public class ScrollView : Control
{
    public ScrollState State { get; }
    public ScrollAxes Axes { get; init; } = ScrollAxes.Both;          // Vertical, Horizontal or Both
    public bool Virtualize { get; init; }                             // Vertical only
    public FollowMode Follow { get; set; }                            // None or End
    public bool IsAtEnd { get; }
    public event EventHandler? IsAtEndChanged;
    public bool ShowJumpToLatest { get; init; } = true;
    public string JumpToLatestLabel { get; init; } = "↓ Jump to latest";
    public ScrollbarVisibility Scrollbar { get; init; }               // Hidden, Auto or Always
    public bool IsScrollbarVisible { get; }
    public int WheelLines { get; set; } = 2;
    public Overscroll Overscroll { get; init; } = Overscroll.Contain; // Contain or Chain
    public int PageOverlap { get; init; } = 4;
    public bool IsPrimary { get; init; }
    public void Perform(ScrollAction action);
    public void ScrollIntoView(Control child, ScrollAlignment alignment = ScrollAlignment.Nearest);
}
public enum ScrollAction { LineUp, LineDown, HalfPageUp, HalfPageDown, PageUp, PageDown, Top, Bottom }
public enum ScrollAlignment { Nearest, Start, Center, End }
```

| Member | Behaviour |
|---|---|
| `State` | The offset and the content and viewport extents (`ScrollState`, which clamps the offset to the content). The viewport extent excludes the view's padding and its scrollbar. A `Scrollbar` control can bind to it. |
| `Axes` | `Both` (default) keeps every child at one origin at its unconstrained size, clipped to the view; `Vertical` stacks the children and measures each at the viewport's width, so wrapping text wraps; `Horizontal` is the mirror image. Honours the view's `Padding`, each child's `Margin` and the `Gap`. |
| `Virtualize` | Caches each child's height and gives only the children near the viewport real bounds, so the cost of a frame follows what is on screen. Children that change size must `Invalidate`. |
| `Follow`, `IsAtEnd`, `IsAtEndChanged` | With `FollowMode.End` the view stays at the end as content is added, until a user scroll leaves it; reaching the end again resumes it. |
| `ShowJumpToLatest`, `JumpToLatestLabel` | While a following view is scrolled away from the end, the label is drawn centred on its last row, in the `Overlay` style; a click on it returns to the end. |
| `Scrollbar`, `IsScrollbarVisible` | `Hidden` (default), `Auto` (while the content overflows) or `Always`. The bar takes the last column (last row for `Horizontal`) and the children are laid out in the rest. Drawn with the `ScrollbarTrack` and `ScrollbarThumb` tokens; press on the thumb to drag, on the track to jump and drag. |
| `WheelLines` | Rows per wheel notch (default 2; below 1 means 1). Wheel up scrolls towards the start. Shift+wheel scrolls a `Both` view sideways. |
| `Overscroll` | `Contain` (default) consumes every wheel event over the view; `Chain` leaves a notch that cannot move the view for the enclosing one. |
| `PageOverlap` | Rows of the previous page kept in view by `PageUp`/`PageDown` (default 4). |
| `IsPrimary` | The most recently mounted primary view is `Application.PrimaryScrollView`, the target of `Application.ScrollPrimary(action)` and of a wheel event nothing else consumed. |
| `Perform(action)` | Line, half page, page, top and bottom, along the scroll axis. A focused view maps Up, Down, PageUp, PageDown, Home and End to them (set `Focusable`); an application binds any other keys itself, usually to a command that calls `Application.ScrollPrimary`. |
| `ScrollIntoView(child, alignment)` | Reveals a child (or a descendant of one) using the last arrange's layout. |

`Scrollbar` and `Splitter` are thin companions rather than containers:

| Control | Description | Constructor |
|---|---|---|
| `Scrollbar` | Renders a track (`ThemeToken.ScrollbarTrack`) and a thumb (`ScrollbarThumb`) against a `Target` (`set`, a `ScrollState?`) on the given `Axis` (`init`, default `Vertical`); thumb length and position are proportional to `Target.ViewportExtent`/`ContentExtent`. A press on the thumb holds it where grabbed; a press on the track jumps the thumb under the pointer; both go on dragging wherever the pointer goes until the release. It behaves exactly like the bar a `ScrollView` draws itself. | *(default constructor)* |
| `Splitter` | Renders itself as a drag bar on the given `Axis` (`init`) and raises `Dragged` (an `Action<int>?` event) with the per-frame drag delta. Turning that delta into an actual track/constraint change is left to the owning layout (a `Grid`/`Row`/`Column` you compose) - `Splitter` never touches geometry itself. | *(default constructor)* |

## `MessageBox`

```csharp
public enum MessageBoxButtons { Ok, OkCancel, YesNo, YesNoCancel }
public enum MessageBoxResult { Ok, Cancel, Yes, No }
public static class MessageBox
{
    public static ValueTask<MessageBoxResult> ShowAsync(Application app, string title, string message,
        MessageBoxButtons buttons = MessageBoxButtons.Ok, CancellationToken cancellationToken = default);
}
```

`ShowAsync` opens a centred modal `Dialog` as an [overlay](../concepts/application-model.md#overlays) and completes with the answer. The message is wrapped to at most 60 columns (line breaks are kept). Left and Right (or Tab) move between the buttons, Enter or Space presses the focused one, and the first button has focus. Escape, cancelling the token and the application ending all dismiss it with the same result: `Cancel` when it is offered, otherwise `No` for `YesNo`, otherwise `Ok`. The dialog has `Accessibility` set (role `dialog`, the title as its name; its buttons have role `button`), a property any `Control` can set for accessibility tooling.

Button-like controls (`Button`, `CheckBox`, `ToggleSwitch`) treat Enter, Space and a typed space as activation, because a real terminal delivers Space as text rather than as a key.

## `ComboBox<T>`

```csharp
public sealed class ComboBox<T> : Control
{
    public IReadOnlyList<T> Items { get; init; }
    public Func<T, string> Format { get; init; }
    public string Text { get; set; }
    public T? SelectedItem { get; set; }
    public bool AllowFreeText { get; init; } = true;
    public bool IsDropDownOpen { get; }
    public event Action<T?>? SelectionChanged;
}
```

A single-row field (an embedded `TextInput` plus a drop arrow) with a drop-down overlay anchored below it. Typing filters `Items` with [`Fuzzy.Filter`](lists-and-completion.md#fuzzy-matching) over `Format(item)` (matches only, best first, ties in list order; whitespace-separated tokens must all match) and opens the list. Down or Alt+Down opens it with every item; Down/Up move the highlight (wrapping); Enter picks the highlighted item (setting `Text`, `SelectedItem` and raising `SelectionChanged`); Escape closes it; clicking a row picks it, and clicking the arrow toggles the list. The list shows at most 8 rows and scrolls; with no match it says `(no matches)`. Focus stays in the text field. When the list is closed or has no match, Enter commits text that equals an item (ignoring case) as that item. With `AllowFreeText` (the default) any other text clears `SelectedItem` and raises `SelectionChanged(default)`; with it off, Enter, or leaving the field, restores the last picked item's text if what was typed matches no item. Setting `Text` filters the list but picks nothing; setting `SelectedItem` writes the item's text and raises `SelectionChanged`. The control's `Accessibility` role is `combobox` (and `listbox` for the drop-down).

## `ContextMenu`

```csharp
public sealed class ContextMenu : Control
{
    public IReadOnlyList<MenuItem> Items { get; }
    public int ActiveIndex { get; }
    public static OverlayHandle ShowAt(Application app, Point position, IReadOnlyList<MenuItem> items);
}
// Control: public IReadOnlyList<MenuItem>? ContextMenuItems { get; set; }
```

`ShowAt` opens a menu as a non-modal [overlay](../concepts/application-model.md#overlays) with its top-left corner at `position` (flipped or clamped to stay on screen). Up/Down (and Home/End) move, skipping disabled items; Enter, Space or a left press runs the item's command and closes the whole chain, except on an item with `Children`, which opens them instead; Right opens an item's `Children` as a nested menu to the right; Left or Escape close one level; hovering moves the highlight. An item with no command and no children is disabled. Setting `Control.ContextMenuItems` makes a right-button press over the control (or a descendant that has no menu of its own), or Shift+F10 while it has focus, open its menu. `MenuBar` uses the same control for its submenus.

## Menus and overlays

```csharp
public sealed record MenuItem(string Text, Command? Command = null, IReadOnlyList<MenuItem>? Children = null);
```

| Control | Description | Constructor |
|---|---|---|
| `MenuBar` | A single-row menu strip over `Items` (`init`, `IReadOnlyList<MenuItem>`); `Left`/`Right` cycle `ActiveIndex` (`set`, default `-1`) and wrap. For an entry with `Children`, `Enter`, `Down` or a left press opens them as a [`ContextMenu`](#contextmenu) below the entry; for an entry without, `Enter` or the press runs its `Command`. | *(default constructor)* |
| `Dialog` | A bordered (`BorderStyle.Rounded`) panel with an optional `Title` (`init`). When `IsModal` (`set`) is true, mounting pushes an `Application.PushModalScope(this)` that restricts focus traversal to the dialog's own subtree until it unmounts and pops the scope. | *(default constructor)* |
| `Popover` | "An anchored floating panel drawn within its own arranged `Bounds`" (position it via an owning `Overlay`); draws a plain-bordered block while `IsOpen` (`set`, default `true`). Dismiss-on-outside-click is the hosting `Overlay`/`Application`'s concern, not `Popover`'s. | *(default constructor)* |
| `Tooltip` | A one-line hint (`Text`, `set`) drawn in the `Overlay` theme token (reverse video in the built-in `Dark` and `Light` themes). A manual `IsOpen` (`set`) request works without a target; setting `Target` (`init`) also opens it while that control (or a descendant) has keyboard focus or the pointer is over it, as long as the terminal itself has focus and the target and its ancestors are mounted, visible and enabled. It closes when neither condition holds and takes no space while closed. The Tooltip is passive to hit testing and never focusable. | *(default constructor)* |

## Status, navigation and dates

| Control | Description | Constructor |
|---|---|---|
| `StatusBar` | Renders `Segments` (`init`, `IReadOnlyList<string>`) joined with `" │ "`. | *(default constructor)* |
| `LoadingIndicator` | A one-row working indicator: an animated glyph, a space, then `Message` (`StyledText`, `set`). `Frames` (`SpinnerFrames`, `set`; `SpinnerFrames.Braille`, ten dots at 80 ms, by default, or `SpinnerFrames.Ascii`, `\|/-\` at 100 ms) advances on the application's frame clock, starts when the control is attached, stops when it is detached, and shows the first glyph without animating under `ApplicationOptions.ReducedMotion`. An empty frame list draws the message alone, with no glyph and no gap. The glyph is drawn in `ThemeToken.Accent`; message runs without a style of their own use `ThemeToken.TextMuted`. Setting `CancelKey` (`KeyChord?`, `init`) makes the control focusable: pressing that key while it has focus cancels `Cancellation` (`CancellationToken`) and raises `Canceled`, once. See [Animating properties](../animation.md#a-frame-clock-for-a-spinner). | *(default constructor)* |
| `CommandPalette` | A filterable command list: `Query` (`set`) narrows `Commands` (`init`) with [`Fuzzy.Filter`](lists-and-completion.md#fuzzy-matching) over each `DisplayName` (case-insensitive subsequence match, whitespace-separated tokens must all match), best match first - `FilteredCommands` exposes the narrowed, ordered set. `Up`/`Down` cycle `ActiveIndex` (`set`) over the filtered list, `Enter` runs the active command, `Backspace` trims `Query`, and typed characters append to it. | *(default constructor)* |
| `Breadcrumb` | A single focusable navigation control over `Segments` (`init`). `ActiveIndex` (`set`) selects a segment; arrows select adjacent entries without wrapping, Home/End select the first/last, and Enter or a left-button release raises `SegmentInvoked` (`Action<int>?`) with the selected index. | *(default constructor)* |
| `Calendar` | A fixed 21×8 month view: header (`MMMM yyyy`), weekday row, then a day grid starting at the month's first weekday. `SelectedDate` (`set`, default `DateTime.Today`) is drawn reverse-video; `Left`/`Right` move by a day, `Up`/`Down` by a week. For a date field that drops this calendar down, see [`DatePicker`](input-widgets.md#datepicker). | `Calendar()` - sets `Focusable = true` |

## Data virtualisation

`Select<T>`, `MultiSelect<T>`, `Table<T>` and `DataGrid<T>` all take either a custom `IItemSource<T>` or a plain `IReadOnlyList<T>` (wrapped automatically), so a large or externally-paged dataset never has to be copied into a `List<T>` just to display it:

```csharp
public interface IItemSource<out T>
{
    int Count { get; }
    T GetItem(int index);
    object GetKey(int index);
    event EventHandler? Invalidated;
}
```

Its own doc comment states the contract: "synchronous, stable-for-the-duration-of-each-call item source consumed by virtualized widgets (`Table`/`DataGrid`/`Tree`/`Select`/`MultiSelect`); renders only visible rows plus overscan and preserves selection by `GetKey` identity across source mutation." In the widgets of this chapter the render loops are bounded by the visible area plus two rows of overscan, so `GetItem` is called only for rows at or near the ones on screen; items scrolled far out of view are never materialised. `GetKey` is what a control uses to keep its selection across a change: `SelectList<T>` does (see [Large lists](lists-and-completion.md#large-lists)), while the immediate widgets here keep a plain index and re-read the source every frame, so they need no `Invalidated` subscription.

When you construct one of these widgets from a plain `IReadOnlyList<T>`, it wraps it in the default adapter:

```csharp
public sealed class ArrayItemSource<T>(IReadOnlyList<T> items) : IItemSource<T>
{
    public int Count => items.Count;
    public T GetItem(int index) => items[index];
    public object GetKey(int index) => index;
    public event EventHandler? Invalidated;
    public void RaiseInvalidated();
}
```

`ArrayItemSource<T>` uses each item's index as its key. Its own doc comment is explicit that this is a default, not a general-purpose identity source: "widgets that need real identity-stable keys (e.g. across insert/remove) should implement `IItemSource<T>` directly rather than relying on this default."

`Tree<T>` doesn't take an `IItemSource<T>` - it walks a plain `IReadOnlyList<TreeNode<T>>` of roots directly. Instead, each `TreeNode<T>` optionally owns an `IAsyncChildSource<T>` for lazily loading its children:

```csharp
public interface IAsyncChildSource<T>
{
    ValueTask<IReadOnlyList<T>> LoadChildrenAsync(T item, CancellationToken cancellationToken = default);
}
```

As shown above, `TreeNode<T>.EnsureChildrenLoadedAsync` owns cancellation of each request and discards a reply whose generation no longer matches - the node was collapsed or replaced before the load returned.

`Field`'s validators share the same generation-guarded pattern for a single value rather than a list of children:

```csharp
public enum ValidationSeverity { Info, Warning, Error }
public readonly record struct ValidationMessage(string Code, string Text, ValidationSeverity Severity);
public delegate ValueTask<ValidationMessage?> AsyncValidator<T>(T value, CancellationToken cancellationToken);
```

A synchronous validator is a plain `Func<Field, ValidationMessage?>`; an asynchronous one is an `AsyncValidator<Field>`, invoked with the `Field` itself so it can inspect `Input`. Both report a `Severity`-tagged `ValidationMessage?` (or `null` for "valid"), consumed by `Field.Validate()`/`ValidateAsync()` and aggregated across a whole tree by `Form.ValidateAll()`.
