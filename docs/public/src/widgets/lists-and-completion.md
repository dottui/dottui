# Lists and completion

Filtering, ranking and choosing from lists of items: the fuzzy matcher that orders them, and the list and completion controls built on it (`SelectList<T>`, `SettingsList` and `CompletionPopup`). For the controls that take typed text and filter a drop-down (`ComboBox<T>`, `CommandPalette`), see [Retained-mode controls](retained-controls.md).

## Fuzzy matching

```csharp
namespace DotTui;

public readonly record struct FuzzyResult(bool IsMatch, double Score);   // lower is better

public static class Fuzzy
{
    public static FuzzyResult Match(string query, string text);
    public static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> items, string query, Func<T, string> text);
}
```

`Fuzzy` is a port of pi's `fuzzyMatch` and `fuzzyFilter`, so a list in dotTUI orders the same way as the same list in pi. `CommandPalette`, `ComboBox<T>`, `SelectList<T>` (with `ListFilterMode.Fuzzy`) and the search row of `SettingsList` filter with it, and you can use it for any list of your own.

### `Fuzzy.Match`

A text matches when every query character appears in it, in order, not necessarily next to each other. Matching is case-insensitive and works on UTF-16 code units after invariant lower-casing, like JavaScript's `toLowerCase` and `indexOf`. An empty query matches everything with score 0. A non-match has score 0 too, so check `IsMatch` before comparing scores.

The score is a cost: **lower is better**, and good matches are negative. Each matched query character at text index `i` adds:

| Condition | Score |
| --- | --- |
| Directly follows the previous match, or sits at index 0 | `-5 * n`, where `n` counts the follow-on matches in the current run (1 for the first, 2 for the next, and so on; a match at index 0 is the first) |
| Does not follow the previous match | `+2 * gap` for the characters skipped; nothing for the first match |
| Is the first character of the text, or follows whitespace or one of `-` `_` `.` `/` `:` | `-10` |
| Always | `+0.1 * i` |

A query equal to the whole text (ignoring case) subtracts a further 100. For example `fb` against `foo-bar` scores `-18.6`: `f` opens a run (-5) at the start of the text (-10), `b` skips three characters (+6), follows `-` (-10) and sits at index 4 (+0.4). `test` against `test` scores `-159.4`.

When the query is letters followed by digits, or digits followed by letters, and does not match as written, `Match` retries with the two parts swapped and adds 5 to that score. `codex52` finds `gpt-5.2-codex` this way, because `52codex` matches it, and `5gpt` finds `gpt-5`.

### `Fuzzy.Filter`

`Filter` trims the query and splits it at whitespace and `/`. Every token must match the item's text, and the token scores add up. The result holds the matching items ordered by total score, best first, and **items with equal scores keep their input order**. A query with no tokens (empty, whitespace or only `/`) returns `items` itself unchanged.

```csharp
string[] commands = ["Git Status", "Settings: General", "Go To Definition"];
IReadOnlyList<string> hits = Fuzzy.Filter(commands, "gs", c => c);
// Git Status first: both letters start a word.

var models = new[] { (Id: "gpt-5.5", Provider: "openai-codex") };
// "provider/model" queries find reordered text.
Fuzzy.Filter(models, "openai-codex/gpt-5.5", m => $"{m.Id} {m.Provider}");
```

`Filter` returns a new array each call. When the same query runs against a large list many times, cache the result rather than filtering on every frame.

The recorded scores that pin this behaviour to pi are in `tests/DotTui.UnitTests/Fixtures/fuzzy-scores.json` (200 query and text pairs; see the README beside it).

## `SelectList<T>`

```csharp
namespace DotTui.Widgets;

public sealed record SelectListItem<T>(T Value, string Label, string? Description = null, string? FilterKey = null);
public enum ListFilterMode { None, Prefix, Fuzzy }
public sealed record SelectListStyles(StylePatch? Selected = null, StylePatch? Description = null, StylePatch? ScrollInfo = null, StylePatch? NoMatch = null);

public class SelectList<T> : Control
{
    public SelectList(IItemSource<SelectListItem<T>> items);
    public SelectList(IReadOnlyList<SelectListItem<T>> items);

    public IItemSource<SelectListItem<T>> Items { get; }
    public int MaxVisible { get; set; }                         // 10
    public int PrimaryColumnMinWidth { get; init; }             // 0: shrink to the widest label
    public int PrimaryColumnMaxWidth { get; init; }             // 32
    public Func<string, int, StyledText>? TruncatePrimary { get; init; }
    public string Filter { get; set; }
    public ListFilterMode FilterMode { get; init; }             // Prefix
    public bool ShowScrollInfo { get; init; }                   // true
    public string NoMatchText { get; init; }                    // "No matching items"
    public string Cursor { get; init; }                         // "→ "
    public SelectListStyles Styles { get; init; }
    public KeybindingRegistry Keybindings { get; init; }

    public int Count { get; }
    public int SelectedIndex { get; set; }
    public SelectListItem<T>? SelectedItem { get; }
    public event Action<T>? Selected;
    public event Action? Canceled;
    public event Action<T>? SelectionChanged;
}
```

`SelectList<T>` is pi's `SelectList`: one row per item, the selected row marked with `Cursor` and drawn in the `Selection` theme token, and a muted `(7/12)` line when more items exist than `MaxVisible` rows. The visible rows are centred on the selection, so the selected row stays in the middle while you move through a long list. The control asks for the width it is offered (60 columns when unconstrained) and `MaxVisible` rows plus the scroll line; in a shorter area it shows fewer rows and gives up one of them for the scroll line.

```csharp
var commands = new SelectList<string>(
[
    new("/compact", "compact", "Summarise the conversation to free context"),
    new("/model", "model", "Switch the model"),
    new("/theme", "theme", "Change the colour theme"),
]);
commands.Selected += value => Run(value);
commands.Canceled += CloseMenu;
commands.Filter = "mo";          // keeps "model"
```

### Columns

The first column shows `Label` (or the value's text when the label is empty). Its width is the widest label plus a two-column gap, held between `PrimaryColumnMinWidth` and `PrimaryColumnMaxWidth`; descriptions start in the column after it, so they line up. A label wider than the column is passed to `TruncatePrimary` with the width left for it (the column less the gap, at least 1); the default cuts at the edge and draws no marker, and whatever a custom function returns is cut to that width again. The second column holds `Description` with line breaks turned into spaces, cut to fit, and only appears when the list is wider than 40 columns and more than ten columns remain for it. Otherwise the row shows the label alone.

Unlike pi, which pins the column at its maximum when no minimum is given, a list with no `PrimaryColumnMinWidth` shrinks the column to its widest label, so a short list is compact. Set the minimum equal to the maximum for a fixed column.

### Filtering

`Filter` narrows the list to the items whose `FilterKey` (or, when that is null, `Label`) matches; `FilterMode` chooses how. `Prefix` (the default) keeps items that start with the filter, ignoring case, as pi's command list does. `Fuzzy` keeps and orders them with [`Fuzzy.Filter`](#fuzzy-matching), best match first. `None` ignores the text. Setting `Filter` selects the first row; it raises no event, as no one asked for that row. When nothing matches, the list shows `NoMatchText` (indented two columns) and no key or click does anything. `Count` is the number of rows kept.

### Keys and mouse

Keys come from action ids in a [`KeybindingRegistry`](../concepts/keyboard-and-keybindings.md#keybinding-registry):

| Id | Default | Effect |
| --- | --- | --- |
| `list.up` | `up` | Select the previous row; from the first, wrap to the last |
| `list.down` | `down` | Select the next row; from the last, wrap to the first |
| `list.pageUp` | `pageUp` | Select the row one page up (a page is the rows shown), stopping at the first |
| `list.pageDown` | `pageDown` | Select the row one page down, stopping at the last |
| `list.confirm` | `enter` | Raise `Selected` with the value of the selected item |
| `list.cancel` | `escape` | Raise `Canceled` |

`ListKeybindings` holds the ids as constants and `ListKeybindings.Define(registry)` registers the defaults. A list gets a private registry with the defaults unless you pass a shared one through `Keybindings`, so an application can rebind the keys of every list (and of `SettingsList`) in one place: define the ids on the application's registry, apply the user's overrides, and give it to each list. Confirm is used only when an item is selected, and cancel only when `Canceled` has a subscriber, so an unused Escape still reaches the control's parents (and closes an overlay). Key releases are ignored.

With the mouse, a press selects the row under the pointer and focuses the list, and releasing on the same row raises `Selected`. The wheel moves the selection by one row per notch and stops at the ends (no wrapping). **Moving the pointer changes nothing**: the visible rows are centred on the selection, so selecting what the pointer rests on would scroll the list under it. pi behaves the same, and the tests ported from pi pin it.

`SelectionChanged` is raised for what the user does (keys, the wheel, a press), with the new item's value. Setting `SelectedIndex` (which clamps to the rows that exist) or `Filter` does not raise it.

### Large lists

`SelectList<T>` reads its items through an `IItemSource<SelectListItem<T>>` and, on each frame, only the rows on screen plus two on each side (`Virtualization.VirtualRange`), so a source with 100,000 items costs a dozen reads per frame. Two things read every item, once per change to the source or the filter rather than per frame: filtering, and sizing the first column. Give the list equal `PrimaryColumnMinWidth` and `PrimaryColumnMaxWidth` to skip the second. When the source raises `Invalidated` the list re-reads it and keeps the selected item selected, matching on `GetKey`; if that item is gone the selection stays on the same row number, within range. The list subscribes while it is mounted. A source must raise `Invalidated` on the dispatcher thread.

### Styles

`Styles` overrides the theme per part. A null patch uses the theme (`Selection` for the selected row, `TextMuted` for descriptions, the scroll line and the no-match message); a non-null patch is applied over `Text`. The selected row is filled across the whole width.

## `SettingsList`

```csharp
namespace DotTui.Widgets;

public sealed record SettingsItem(string Id, string Label, string? Description, string CurrentValue,
    IReadOnlyList<string>? Values = null, Func<string, Action<string?>, Control>? Submenu = null);
public sealed record SettingsListStyles(StylePatch? Selected = null, StylePatch? Value = null, StylePatch? Description = null, StylePatch? Hint = null);

public class SettingsList : Control
{
    public SettingsList(IReadOnlyList<SettingsItem> items);

    public IReadOnlyList<SettingsItem> Items { get; }            // with current values
    public int MaxVisible { get; set; }                          // 10
    public bool Searchable { get; init; }
    public string? Hint { get; init; }
    public string Cursor { get; init; }                          // "→ "
    public SettingsListStyles Styles { get; init; }
    public KeybindingRegistry Keybindings { get; init; }

    public int SelectedIndex { get; set; }
    public SettingsItem? SelectedItem { get; }
    public bool IsSubmenuOpen { get; }
    public void UpdateValue(string id, string value);
    public bool SelectItem(string id);
    public event Action<string, string>? Changed;                // id, new value
    public event Action? Canceled;
}
```

`SettingsList` is pi's `SettingsList`: a column of settings with the label on the left and the current value on the right, the labels padded (to the widest, at most 36 columns) so the values line up. It shows `MaxVisible` rows at a time with the selected one in the middle and a `(7/12)` line below when there are more, then the selected setting's description (wrapped at the width less four) and a hint line. The selected row is drawn in the `Selection` token across the full width. The control asks for the width it is offered (60 columns when unconstrained); its height changes with the selection, because the description does.

```csharp
var settings = new SettingsList(
[
    new("thinking", "Thinking level", "How much the model reasons before it answers.", "off", ["off", "low", "high"]),
    new("theme", "Theme", null, "dark", Submenu: (current, done) =>
    {
        var themes = new SelectList<string>([new("dark", "dark"), new("light", "light")]);
        themes.Selected += done;           // pick: change the setting and close the submenu
        themes.Canceled += () => done(null);   // cancel: close it and leave the setting alone
        return themes;
    }),
]) { Searchable = true };
settings.Changed += (id, value) => Save(id, value);
```

### Changing a setting

Enter (`list.confirm`) or Space changes the selected setting, and a left click does too: a press selects the row and releasing on it changes it.

- With `Values`, the setting steps to the next value, wrapping from the last to the first (a current value that is not in the list steps to the first). `Changed` is raised with the id and the new value.
- With a `Submenu`, the factory is called with the current value and a `done` callback, and the control it returns replaces the list: it gets the list's whole area, and the first focusable control inside it gets the focus. `done(value)` changes the setting (raising `Changed`) and closes the submenu; `done(null)` closes it and leaves the setting alone. Only the first call to `done` counts, and one made before the factory returns closes the submenu before it ever opens. When the submenu closes the list has the focus again, with the same row selected. If the submenu does not use Escape, the list closes it for the user as if cancelled, so a control with no cancel handling cannot trap the keyboard. A `Submenu` wins over `Values`; a setting with neither does nothing.
- `UpdateValue(id, value)` changes a displayed value from application code and raises nothing. `SelectItem(id)` selects a setting by id (among those the search keeps) and returns whether it found it.

Space is a change key only while there is no search text; once the search holds text it is typed into it (pi's rule).

### Search

With `Searchable` a one-line search field sits above the list, with a blank row under it. The list keeps the focus and passes every key it does not use to the field, so the field's editor keys (word moves, kills, undo, see [Key bindings](../text/text-editing.md#key-bindings)) work, and the caret is shown in it. As the text changes the list narrows to the settings whose label matches with [`Fuzzy.Filter`](#fuzzy-matching), best match first, and selects the first. A click on the search row places the caret. With no match the list says `No matching settings`; with no settings at all, `No settings available`. `Searchable` must be set when the list is created.

### Keys and mouse

The keys are those of `ListKeybindings` (see [`SelectList<T>`](#selectlistt)): Up and Down wrap around, PageUp and PageDown move by `MaxVisible`, and cancel raises `Canceled` when it has a subscriber (so an unused Escape still reaches the parents). Pass a shared `KeybindingRegistry` through `Keybindings` to rebind them. The wheel moves the selection by one row per notch and stops at the ends, and moving the pointer changes nothing, as in `SelectList<T>`. The default hint names the keys the registry holds, for example `Type to search · Enter/Space to change · Esc to cancel`; set `Hint` to replace it, or to `""` to show none.

### Styles

`Styles` overrides the theme per part; a null patch uses the theme (`Selection` for the selected row, `TextMuted` for the values of the other rows, the description, the hint and the scroll line) and a non-null patch is applied over `Text`.

## `CompletionPopup`

```csharp
namespace DotTui.Widgets;   // CompletionPresentation itself is in DotTui.Editing

public enum CompletionPresentation { Inline, Overlay }

public sealed class CompletionPopup : Control
{
    public CompletionPopup(CompletionPresentation presentation = CompletionPresentation.Inline, SelectListStyles? styles = null);
    public CompletionPresentation Presentation { get; }
    public int MaxWidth { get; init; }                       // 60, overlay only
    public int MaxVisible { get; set; }                      // 5
    public IReadOnlyList<CompletionItem> Items { get; }
    public int SelectedIndex { get; set; }
    public CompletionItem? SelectedItem { get; }
    public void SetItems(IReadOnlyList<CompletionItem> items, int selectedIndex = 0);
    public void MoveSelection(int delta);                    // wraps
    public event Action<CompletionItem>? ItemPicked;         // a click
    public event Action? Dismissed;                          // an overlay taken down by the application
}
```

The list that a [`CompletionController`](../text/text-editing.md#completion) shows. It wraps a [`SelectList<T>`](#selectlistt) of `CompletionItem`s with no filter (the provider has already narrowed the suggestions): the label in the first column, the description in the second, the selected row filled and a `(3/12)` line when more than `MaxVisible` rows exist. It never takes keyboard focus. The editor keeps it and the controller moves the selection, so Up, Down, Tab and Enter work while you keep typing. The mouse wheel moves the selection, and a press on a row selects it and a release on the same row raises `ItemPicked`, which the controller turns into applying the item.

The width depends on `Presentation`. Inline, the popup takes the width it is offered (the editor's). As an overlay it is as wide as its content needs: the widest label plus the cursor and two spare columns, at least 20, at most `MaxWidth`, and at least 50 when any item has a description so that the second column has room (the description column needs more than 40). The overlay is placed by the controller; use `CompletionController.Presentation` rather than showing a popup yourself unless you are building your own completion flow, in which case `Dismissed` tells you when the application closed it.

`CompletionController` and `ICompletionProvider` are described under [Completion](../text/text-editing.md#completion).
