// SPDX-License-Identifier: MIT

using DotTui.Input;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>One choice in a <see cref="SelectList{T}"/>.</summary>
/// <typeparam name="T">The type of the value a pick reports.</typeparam>
/// <param name="Value">The value reported when the item is picked.</param>
/// <param name="Label">The text of the first column. When empty, <paramref name="Value"/>'s text is shown instead.</param>
/// <param name="Description">Optional text of the second column. Line breaks are shown as single spaces.</param>
/// <param name="FilterKey">The text the list's filter is matched against; <paramref name="Label"/> when null.</param>
public sealed record SelectListItem<T>(T Value, string Label, string? Description = null, string? FilterKey = null);

/// <summary>How <see cref="SelectList{T}.Filter"/> chooses the items to keep.</summary>
public enum ListFilterMode
{
    /// <summary>The filter text is ignored and every item is shown.</summary>
    None,
    /// <summary>An item is kept when its filter text starts with the filter, ignoring case, as pi's command list does. Items keep their order.</summary>
    Prefix,
    /// <summary>An item is kept when it matches the filter as <see cref="Fuzzy.Filter{T}"/> does, best match first.</summary>
    Fuzzy,
}

/// <summary>Style overrides for a <see cref="SelectList{T}"/>. A null patch uses the theme: <see cref="ThemeToken.Selection"/> for <paramref name="Selected"/> and <see cref="ThemeToken.TextMuted"/> for the others. A patch is applied over <see cref="ThemeToken.Text"/>.</summary>
/// <param name="Selected">The selected row: its cursor, label and description.</param>
/// <param name="Description">The description column of the other rows.</param>
/// <param name="ScrollInfo">The <c>(2/20)</c> line.</param>
/// <param name="NoMatch">The message shown when the filter keeps nothing.</param>
public sealed record SelectListStyles(StylePatch? Selected = null, StylePatch? Description = null, StylePatch? ScrollInfo = null, StylePatch? NoMatch = null);

/// <summary>The action ids of <see cref="SelectList{T}"/> (and of the submenu lists built on it) and their default keys, registered with a <see cref="KeybindingRegistry"/> by <see cref="Define(KeybindingRegistry)"/>.
/// An application that wants to rebind list keys calls <see cref="Define(KeybindingRegistry)"/> on its registry, applies the user's overrides, and gives the registry to each list through its <c>Keybindings</c> property.</summary>
public static class ListKeybindings
{
    /// <summary><c>list.up</c>: select the previous row, wrapping from the first to the last. Default <c>up</c>.</summary>
    public const string Up = "list.up";
    /// <summary><c>list.down</c>: select the next row, wrapping from the last to the first. Default <c>down</c>.</summary>
    public const string Down = "list.down";
    /// <summary><c>list.pageUp</c>: select the row one page up, stopping at the first. Default <c>pageUp</c>.</summary>
    public const string PageUp = "list.pageUp";
    /// <summary><c>list.pageDown</c>: select the row one page down, stopping at the last. Default <c>pageDown</c>.</summary>
    public const string PageDown = "list.pageDown";
    /// <summary><c>list.confirm</c>: pick the selected row. Default <c>enter</c>.</summary>
    public const string Confirm = "list.confirm";
    /// <summary><c>list.cancel</c>: leave the list without picking. Default <c>escape</c>.</summary>
    public const string Cancel = "list.cancel";

    private static readonly KeybindingDefinition[] Definitions =
    [
        Define(Up, "Select the previous item", "up"),
        Define(Down, "Select the next item", "down"),
        Define(PageUp, "Select the item one page up", "pageUp"),
        Define(PageDown, "Select the item one page down", "pageDown"),
        Define(Confirm, "Pick the selected item", "enter"),
        Define(Cancel, "Cancel", "escape"),
    ];

    private static KeybindingDefinition Define(string id, string description, params string[] keys) =>
        new(id, keys.Select(KeyChord.Parse).ToArray(), description);

    /// <summary>Registers every list action and its default keys with <paramref name="registry"/>, replacing earlier definitions of the same ids (an override set on the registry keeps applying).</summary>
    /// <param name="registry">The registry to define the ids in.</param>
    public static void Define(KeybindingRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var definition in Definitions) registry.Define(definition);
    }

    internal static KeybindingRegistry CreateRegistry()
    {
        var registry = new KeybindingRegistry([]);
        Define(registry);
        return registry;
    }
}

/// <summary>Drawing helpers shared by the list controls.</summary>
internal static class ListText
{
    /// <summary>Draws <paramref name="text"/> from column <paramref name="x"/> up to <paramref name="right"/>; runs without a style of their own take <paramref name="baseStyle"/>.</summary>
    /// <returns>The column after the last cell drawn.</returns>
    internal static int Put(CellBuffer buffer, int x, int y, int right, StyledText text, Style baseStyle)
    {
        foreach (var run in text)
        {
            if (x >= right) break;
            buffer.PutTextLine(new Rect(x, y, right - x, 1), run.Text, run.Style == Style.Default ? baseStyle : run.Style);
            x += new TextLayout(run.Text).DisplayWidth;
        }
        return x;
    }

    internal static int Width(string text) => new TextLayout(text).DisplayWidth;

    internal static string SingleLine(string text) => System.Text.RegularExpressions.Regex.Replace(text, "[\r\n]+", " ").Trim();

    /// <summary>The first visible row of a list that shows <paramref name="rows"/> of <paramref name="count"/> rows with <paramref name="selected"/> in the middle, as pi centres it.</summary>
    internal static int Start(int selected, int rows, int count) => Math.Max(0, Math.Min(selected - rows / 2, count - rows));
}

/// <summary>A vertical list of choices with an optional description column, a filter, scroll information and mouse support, as pi's <c>SelectList</c>. It shows at most <see cref="MaxVisible"/> rows, keeping the selected row in the middle of
/// them, and a <c>(3/20)</c> line below when there are more. The selected row starts with <see cref="Cursor"/> and is drawn in <see cref="SelectListStyles.Selected"/>.</summary>
/// <remarks>
/// <para>The first column holds each item's <see cref="SelectListItem{T}.Label"/>; its width is that of the widest label plus two, held between <see cref="PrimaryColumnMinWidth"/> and <see cref="PrimaryColumnMaxWidth"/>, so descriptions line up.
/// A label wider than the column is cut by <see cref="TruncatePrimary"/> (default: at the column edge, no marker). The second column shows each item's description (single line, cut to fit) and only appears when the list is wider than 40 columns
/// and there is room for more than ten columns of description. Sizing the column reads every item once per change to the source or the filter; set <see cref="PrimaryColumnMinWidth"/> equal to <see cref="PrimaryColumnMaxWidth"/> to skip that.
/// Only the rows on screen (plus two either side) are read from the source on each frame, so a large <see cref="IItemSource{T}"/> can back the list.</para>
/// <para>Keys come from <see cref="ListKeybindings"/>; Up and Down wrap around. A press on a row selects it and a release on the same row picks it; the mouse wheel moves the selection one row per notch and stops at the ends. Moving the pointer changes nothing:
/// the visible rows are centred on the selection, so selecting what the pointer rests on would scroll the list under it (pi behaves the same).</para>
/// <para>The events are raised for what the user does. Setting <see cref="SelectedIndex"/> or <see cref="Filter"/> does not raise <see cref="SelectionChanged"/>. All members must be used on the dispatcher thread.</para>
/// </remarks>
/// <typeparam name="T">The type of the item values.</typeparam>
public class SelectList<T> : Control
{
    private const int Gap = 2;
    private const int MinDescriptionWidth = 10;
    private const int DefaultWidth = 60;

    private KeybindingRegistry? _keys;
    private string _filter = string.Empty;
    private int _maxVisible = 10;
    private int _selected;
    private object? _selectedKey;
    private bool _dirty = true;
    private bool _keepSelection = true;
    private int[]? _view;
    private int _widest = -1;
    private int _windowStart;
    private SelectListItem<T>[] _window = [];
    private int _pressedIndex = -1;
    private int _pressedRow = -1;

    /// <summary>Creates a list over a virtualized source.</summary>
    /// <param name="items">The items. The list re-reads them when <see cref="IItemSource{T}.Invalidated"/> is raised, keeping the selected item selected (by <see cref="IItemSource{T}.GetKey"/>) when it is still there.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    public SelectList(IItemSource<SelectListItem<T>> items)
    {
        Items = items ?? throw new ArgumentNullException(nameof(items));
        Focusable = true;
        Accessibility = new AccessibilityInfo { Role = "listbox" };
    }

    /// <summary>Creates a list over a fixed collection, as <see cref="ArrayItemSource{T}"/> wraps it.</summary>
    /// <param name="items">The items.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    public SelectList(IReadOnlyList<SelectListItem<T>> items) : this(new ArrayItemSource<SelectListItem<T>>(items ?? throw new ArgumentNullException(nameof(items)))) { }

    /// <summary>The items the list shows, before filtering.</summary>
    public IItemSource<SelectListItem<T>> Items { get; }

    /// <summary>The most rows shown at once, not counting the scroll information line. Defaults to 10; a value below 1 shows one row. The list may show fewer when its bounds are shorter.</summary>
    public int MaxVisible
    {
        get => _maxVisible;
        set { if (_maxVisible == value) return; _maxVisible = value; Invalidate(); }
    }

    /// <summary>The narrowest the first column is made, in columns. Defaults to 0, which lets the column shrink to its widest label (plus two). pi pins the column at its maximum unless a minimum is given.</summary>
    public int PrimaryColumnMinWidth { get; init; }

    /// <summary>The widest the first column is made, in columns, including the two-column gap before the descriptions. Defaults to 32. When the minimum is the larger of the two, the two are swapped.</summary>
    public int PrimaryColumnMaxWidth { get; init; } = 32;

    /// <summary>Shortens a label that does not fit the first column: it receives the label and the width available (at least 1) and returns the text to show, which is cut to that width if it is still too wide. Null (the default) cuts at the edge with no marker.
    /// Runs without a style take the row's style.</summary>
    public Func<string, int, StyledText>? TruncatePrimary { get; init; }

    /// <summary>The filter text; empty (the default) keeps every item. Setting it re-filters the list and selects the first row without raising <see cref="SelectionChanged"/>. How it matches is up to <see cref="FilterMode"/>.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public string Filter
    {
        get => _filter;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (string.Equals(_filter, value, StringComparison.Ordinal)) return;
            _filter = value;
            MarkDirty(keepSelection: false);
            Invalidate();
        }
    }

    /// <summary>How <see cref="Filter"/> is applied: <see cref="ListFilterMode.Prefix"/> by default. Items are matched against <see cref="SelectListItem{T}.FilterKey"/>, or their label when that is null.</summary>
    public ListFilterMode FilterMode { get; init; } = ListFilterMode.Prefix;

    /// <summary>Whether a <c>(3/20)</c> line follows the rows when some are scrolled out of view. Defaults to true.</summary>
    public bool ShowScrollInfo { get; init; } = true;

    /// <summary>The text shown, indented two columns, when the filter keeps no item. Defaults to <c>No matching items</c>.</summary>
    public string NoMatchText { get; init; } = "No matching items";

    /// <summary>The text before the selected row; the other rows get as many spaces. Defaults to <c>→ </c>.</summary>
    public string Cursor { get; init; } = "→ ";

    /// <summary>Style overrides; a null patch uses the theme (see <see cref="SelectListStyles"/>).</summary>
    public SelectListStyles Styles { get; init; } = new();

    /// <summary>The actions and keys the list responds to (<see cref="ListKeybindings"/>). Each list gets a private registry with the default keys unless you pass a shared one on which <see cref="ListKeybindings.Define(KeybindingRegistry)"/> has been called. Must be set when the list is created.</summary>
    public KeybindingRegistry Keybindings
    {
        get => _keys ??= ListKeybindings.CreateRegistry();
        init => _keys = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The number of rows the filter keeps.</summary>
    public int Count
    {
        get { Ensure(); return _view?.Length ?? Items.Count; }
    }

    /// <summary>The selected row, counted among the rows the filter keeps. Setting it clamps to the rows that exist (0 for an empty list) and does not raise <see cref="SelectionChanged"/>.</summary>
    public int SelectedIndex
    {
        get { Ensure(); return _selected; }
        set
        {
            Ensure();
            var clamped = Math.Clamp(value, 0, Math.Max(0, CountNow - 1));
            if (clamped == _selected) return;
            Select(clamped);
            Invalidate();
        }
    }

    /// <summary>The selected item, or null when the filter keeps none.</summary>
    public SelectListItem<T>? SelectedItem
    {
        get { Ensure(); return CountNow == 0 ? null : ItemAt(_selected); }
    }

    /// <summary>Raised with the item's value when the user picks the selected item (the confirm key, or a click).</summary>
    public event Action<T>? Selected;

    /// <summary>Raised when the user presses the cancel key.</summary>
    public event Action? Canceled;

    /// <summary>Raised with the item's value when the user moves the selection: by key, wheel or click. Not raised for <see cref="SelectedIndex"/> or <see cref="Filter"/> changes.</summary>
    public event Action<T>? SelectionChanged;

    private int CountNow => _view?.Length ?? Items.Count;

    /// <summary>Starts watching the source for changes.</summary>
    protected override void OnMounted()
    {
        Items.Invalidated += OnSourceInvalidated;
        MarkDirty(keepSelection: true);
    }

    /// <summary>Stops watching the source.</summary>
    protected override void OnUnmounted() => Items.Invalidated -= OnSourceInvalidated;

    private void OnSourceInvalidated(object? sender, EventArgs e)
    {
        MarkDirty(keepSelection: true);
        Invalidate();
    }

    private void MarkDirty(bool keepSelection)
    {
        _keepSelection = _dirty ? _keepSelection && keepSelection : keepSelection;
        _dirty = true;
    }

    private static string DisplayOf(SelectListItem<T> item) => item.Label.Length > 0 ? item.Label : item.Value?.ToString() ?? string.Empty;

    private string FilterText(int sourceIndex)
    {
        var item = Items.GetItem(sourceIndex);
        return item.FilterKey ?? item.Label;
    }

    private void Ensure()
    {
        if (!_dirty) return;
        _dirty = false;
        var keep = _keepSelection;
        _keepSelection = true;
        _widest = -1;
        _window = [];

        var count = Items.Count;
        int[]? view = null;
        if (FilterMode != ListFilterMode.None && _filter.Length > 0)
        {
            if (FilterMode == ListFilterMode.Prefix)
            {
                var kept = new List<int>();
                for (var i = 0; i < count; i++)
                    if (FilterText(i).StartsWith(_filter, StringComparison.OrdinalIgnoreCase)) kept.Add(i);
                view = [.. kept];
            }
            else
            {
                var all = new int[count];
                for (var i = 0; i < count; i++) all[i] = i;
                var ranked = Fuzzy.Filter(all, _filter, FilterText);
                view = ReferenceEquals(ranked, all) ? null : [.. ranked];
            }
        }
        _view = view;

        var visible = view?.Length ?? count;
        var index = 0;
        if (keep && _selectedKey is not null)
        {
            index = -1;
            for (var i = 0; i < visible; i++)
                if (Equals(Items.GetKey(view is null ? i : view[i]), _selectedKey)) { index = i; break; }
            if (index < 0) index = Math.Min(_selected, Math.Max(0, visible - 1));
        }
        Select(index);
    }

    private void Select(int index)
    {
        _selected = index;
        var count = CountNow;
        _selectedKey = index < count ? Items.GetKey(_view is null ? index : _view[index]) : null;
    }

    private SelectListItem<T> ItemAt(int viewIndex) => Items.GetItem(_view is null ? viewIndex : _view[viewIndex]);

    // Reads [start, end) padded by the overscan from the source into a small cache, so a frame (and the mouse handling after it) does not re-read rows that have not changed.
    private SelectListItem<T> Cached(int viewIndex, int start, int rows)
    {
        var count = CountNow;
        var (from, to) = Virtualization.VirtualRange(start, rows, count);
        if (viewIndex < _windowStart || viewIndex >= _windowStart + _window.Length || _window.Length == 0)
        {
            _windowStart = from;
            _window = new SelectListItem<T>[to - from];
            for (var i = from; i < to; i++) _window[i - from] = ItemAt(i);
        }
        return _window[viewIndex - _windowStart];
    }

    private (int Min, int Max) ColumnBounds()
    {
        var low = PrimaryColumnMinWidth > 0 ? PrimaryColumnMinWidth : 0;
        var high = PrimaryColumnMaxWidth;
        return (Math.Max(1, Math.Min(low, high)), Math.Max(1, Math.Max(low, high)));
    }

    private int PrimaryColumnWidth()
    {
        var (min, max) = ColumnBounds();
        if (min == max) return min;
        if (_widest < 0)
        {
            var widest = 0;
            var count = CountNow;
            for (var i = 0; i < count; i++) widest = Math.Max(widest, ListText.Width(DisplayOf(ItemAt(i))) + Gap);
            _widest = widest;
        }
        return Math.Clamp(_widest, min, max);
    }

    // How many item rows fit in `height`, whether the scroll line follows, and the first visible row.
    private (int Rows, bool Info, int Start) View(int height)
    {
        var count = CountNow;
        var rows = Math.Min(Math.Min(Math.Max(1, _maxVisible), count), Math.Max(0, height));
        var info = ShowScrollInfo && rows < count;
        if (info && rows == height && rows > 1) rows--;
        info = info && rows + 1 <= height;
        return (rows, info, ListText.Start(_selected, rows, count));
    }

    /// <summary>Requests the offered width (60 columns when unconstrained) and a row for each visible item plus the scroll line; one row when the filter keeps nothing.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The control's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        Ensure();
        var count = CountNow;
        var width = available.MaxWidth ?? DefaultWidth;
        if (count == 0) return new DesiredSize(width, Math.Min(1, available.MaxHeight ?? 1));
        var rows = Math.Min(Math.Max(1, _maxVisible), count);
        var height = rows + (ShowScrollInfo && rows < count ? 1 : 0);
        return new DesiredSize(width, Math.Min(height, available.MaxHeight ?? height));
    }

    /// <summary>Draws the visible rows, then the scroll information line.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame)
    {
        Ensure();
        var buffer = frame.Buffer;
        var text = ThemeStyle(ThemeToken.Text);
        var right = Bounds.Right;
        if (CountNow == 0)
        {
            ListText.Put(buffer, Bounds.X, Bounds.Y, right, new StyledText("  " + NoMatchText), Resolve(Styles.NoMatch, ThemeToken.TextMuted));
            return;
        }
        var count = CountNow;
        var (rows, info, start) = View(Bounds.Height);
        var selectedStyle = Resolve(Styles.Selected, ThemeToken.Selection);
        var descriptionStyle = Resolve(Styles.Description, ThemeToken.TextMuted);
        var column = PrimaryColumnWidth();
        for (var row = 0; row < rows; row++)
        {
            var index = start + row;
            var selected = index == _selected;
            var rowArea = new Rect(Bounds.X, Bounds.Y + row, Bounds.Width, 1);
            if (selected) buffer.Fill(rowArea, Cell.Empty(selectedStyle));
            RenderRow(buffer, rowArea, Cached(index, start, rows), selected, selected ? selectedStyle : text, selected ? selectedStyle : descriptionStyle, column);
        }
        if (info)
        {
            var line = new StyledText($"  ({_selected + 1}/{count})").Truncate(Bounds.Width - 2, "");
            ListText.Put(buffer, Bounds.X, Bounds.Y + rows, right, line, Resolve(Styles.ScrollInfo, ThemeToken.TextMuted));
        }
    }

    private void RenderRow(CellBuffer buffer, Rect area, SelectListItem<T> item, bool selected, Style rowStyle, Style descriptionStyle, int column)
    {
        var width = area.Width;
        var prefix = selected ? Cursor : new string(' ', ListText.Width(Cursor));
        var prefixWidth = ListText.Width(prefix);
        var x = ListText.Put(buffer, area.X, area.Y, area.Right, new StyledText(prefix), rowStyle);
        var description = string.IsNullOrEmpty(item.Description) ? null : ListText.SingleLine(item.Description);
        if (!string.IsNullOrEmpty(description) && width > 40)
        {
            var effective = Math.Max(1, Math.Min(column, width - prefixWidth - 4));
            var primary = Primary(item, Math.Max(1, effective - Gap));
            var primaryWidth = primary.DisplayWidth();
            var spacing = Math.Max(1, effective - primaryWidth);
            var remaining = width - (prefixWidth + primaryWidth + spacing) - 2;
            if (remaining > MinDescriptionWidth)
            {
                x = ListText.Put(buffer, x, area.Y, area.Right, primary, rowStyle);
                var tail = new StyledText(new string(' ', spacing) + description).Truncate(spacing + remaining, "");
                ListText.Put(buffer, x, area.Y, area.Right, tail, descriptionStyle);
                return;
            }
        }
        ListText.Put(buffer, x, area.Y, area.Right, Primary(item, Math.Max(0, width - prefixWidth - 2)), rowStyle);
    }

    private StyledText Primary(SelectListItem<T> item, int maxWidth)
    {
        var display = DisplayOf(item);
        var shown = TruncatePrimary?.Invoke(display, maxWidth) ?? new StyledText(display);
        return shown.Truncate(maxWidth, "");
    }

    private Style Resolve(StylePatch? custom, ThemeToken token) =>
        custom is { } patch ? patch.Apply(ThemeStyle(ThemeToken.Text)) : ThemeStyle(token);

    /// <summary>Handles the keys of <see cref="ListKeybindings"/>: Up and Down (wrapping), PageUp and PageDown, confirm and cancel. Releases are ignored.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True when the key was used. Confirm is used only when an item is selected, cancel only when <see cref="Canceled"/> has a subscriber.</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action == KeyAction.Release) return false;
        Ensure();
        var count = CountNow;
        var keys = Keybindings;
        if (keys.Matches(e, ListKeybindings.Up)) return count > 0 && MoveTo(_selected == 0 ? count - 1 : _selected - 1);
        if (keys.Matches(e, ListKeybindings.Down)) return count > 0 && MoveTo(_selected == count - 1 ? 0 : _selected + 1);
        if (keys.Matches(e, ListKeybindings.PageUp)) return count > 0 && MoveTo(Math.Max(0, _selected - PageSize()));
        if (keys.Matches(e, ListKeybindings.PageDown)) return count > 0 && MoveTo(Math.Min(count - 1, _selected + PageSize()));
        if (keys.Matches(e, ListKeybindings.Confirm))
        {
            if (count == 0) return false;
            Selected?.Invoke(ItemAt(_selected).Value);
            return true;
        }
        if (keys.Matches(e, ListKeybindings.Cancel))
        {
            if (Canceled is null) return false;
            Canceled.Invoke();
            return true;
        }
        return false;
    }

    private int PageSize() => Math.Max(1, Math.Min(Math.Max(1, _maxVisible), Bounds.Height > 0 ? Bounds.Height : _maxVisible));

    // Moves the selection as the user asked: always handled (so the key never leaks), and reported when the row changed.
    private bool MoveTo(int index)
    {
        if (index == _selected) return true;
        Select(index);
        Invalidate();
        SelectionChanged?.Invoke(ItemAt(index).Value);
        return true;
    }

    /// <summary>Handles the wheel (one row per notch, no wrapping) and the left button: a press selects the row under the pointer (and focuses the list, unless <see cref="Control.Focusable"/> has been turned off), and a release on the same row picks it.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True when the event was used.</returns>
    protected internal override bool OnMouse(MouseEvent e)
    {
        Ensure();
        var count = CountNow;
        if (count == 0) return false;
        if (e.Action == MouseAction.Wheel)
        {
            if (e.WheelDelta == 0) return false;
            MoveTo(Math.Clamp(_selected + (e.WheelDelta > 0 ? -1 : 1), 0, count - 1));
            return true;
        }
        if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Release)) return false;
        var (rows, _, start) = View(Bounds.Height);
        var row = e.Position.Y - Bounds.Y;
        if (row < 0 || row >= rows) return false;
        if (e.Action == MouseAction.Press)
        {
            _pressedRow = row;
            if (Focusable) Application.SetFocus(this);
            _pressedIndex = start + row;
            MoveTo(_pressedIndex);
            return true;
        }
        if (_pressedIndex < 0) return false;
        var pressedRow = _pressedRow;
        var picked = _pressedIndex;
        _pressedIndex = _pressedRow = -1;
        if (pressedRow != row) return true;
        MoveTo(picked);
        Selected?.Invoke(ItemAt(picked).Value);
        return true;
    }
}
