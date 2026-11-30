// SPDX-License-Identifier: MIT

using DotTui.Input;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>One setting in a <see cref="SettingsList"/>: a label on the left, its current value on the right, and what Enter does to it.</summary>
/// <param name="Id">Identifies the setting in <see cref="SettingsList.Changed"/> and the list's lookups; must be unique in the list.</param>
/// <param name="Label">The text on the left.</param>
/// <param name="Description">Optional text shown, wrapped, below the list while this setting is selected.</param>
/// <param name="CurrentValue">The value shown on the right.</param>
/// <param name="Values">When not empty, Enter or Space cycles <paramref name="CurrentValue"/> through these values, to the first when it is not among them.</param>
/// <param name="Submenu">When set (and it wins over <paramref name="Values"/>), Enter or Space opens the control it returns in place of the list. It receives the current value and a <c>done</c> callback: call it with the new value to
/// change the setting and close the submenu, or with null to close it and leave the setting alone. The control should take keys itself (a <see cref="SelectList{T}"/> is the usual choice).</param>
public sealed record SettingsItem(string Id, string Label, string? Description, string CurrentValue, IReadOnlyList<string>? Values = null, Func<string, Action<string?>, Control>? Submenu = null);

/// <summary>Style overrides for a <see cref="SettingsList"/>. A null patch uses the theme: <see cref="ThemeToken.Selection"/> for <paramref name="Selected"/> and <see cref="ThemeToken.TextMuted"/> for the others.
/// A patch is applied over <see cref="ThemeToken.Text"/>.</summary>
/// <param name="Selected">The selected row: its cursor, label and value.</param>
/// <param name="Value">The value column of the other rows.</param>
/// <param name="Description">The description of the selected setting.</param>
/// <param name="Hint">The <c>(2/20)</c> line, the hint line and the "no settings" messages.</param>
public sealed record SettingsListStyles(StylePatch? Selected = null, StylePatch? Value = null, StylePatch? Description = null, StylePatch? Hint = null);

/// <summary>A list of settings, each with a label and a value, as pi's <c>SettingsList</c>. Enter or Space changes the selected setting: it steps its value through <see cref="SettingsItem.Values"/> or opens its
/// <see cref="SettingsItem.Submenu"/> in place of the list. <see cref="Changed"/> reports every change. With <see cref="Searchable"/> a search row above the list narrows it, as <see cref="Fuzzy.Filter{T}"/> does, to the settings whose label matches.</summary>
/// <remarks>
/// <para>The rows are laid out like <see cref="SelectList{T}"/>'s: at most <see cref="MaxVisible"/> of them, the selected one in the middle, and a <c>(7/12)</c> line when more exist. Labels are padded to the widest label (at most 36 columns) so the values line up.
/// The selected setting's description follows, wrapped, then a hint line (<see cref="Hint"/>). The control asks for the width it is offered (60 columns when unconstrained); its height changes with the selection, as the description does.</para>
/// <para>Keys come from <see cref="ListKeybindings"/> (Up and Down wrap, confirm changes the setting, cancel raises <see cref="Canceled"/>), plus Space to change the setting while there is no search text. With <see cref="Searchable"/> every other key edits the
/// search text, using the keys of the search field's <see cref="TextInput.Keymap"/>. A press selects a row and a release on it changes the setting; the wheel moves the selection; moving the pointer changes nothing, as in <see cref="SelectList{T}"/>.
/// While a submenu is open it gets the list's whole area and the focus; Escape (when the submenu does not use it) closes the submenu as cancelled. When it closes the list has the focus again.</para>
/// <para>All members must be used on the dispatcher thread.</para>
/// </remarks>
public class SettingsList : Control
{
    private const int MaxLabelWidth = 36;
    private const int DefaultWidth = 60;
    private static readonly KeyChord SpaceChord = KeyChord.Parse("space");

    private readonly List<SettingsItem> _items;
    private KeybindingRegistry? _keys;
    private SearchInput? _search;
    private int[]? _view;
    private int _selected;
    private int _maxVisible = 10;
    private Control? _submenu;
    private SubmenuSession? _session;
    private int _pressedIndex = -1;
    private int _pressedRow = -1;

    /// <summary>Creates a list of settings.</summary>
    /// <param name="items">The settings, in display order. The list keeps its own copy; read the current values from <see cref="Items"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    public SettingsList(IReadOnlyList<SettingsItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
        Focusable = true;
        Accessibility = new AccessibilityInfo { Role = "list" };
    }

    /// <summary>The settings with their current values, in display order (not narrowed by the search).</summary>
    public IReadOnlyList<SettingsItem> Items => _items;

    /// <summary>The most setting rows shown at once. Defaults to 10; a value below 1 shows one row.</summary>
    public int MaxVisible
    {
        get => _maxVisible;
        set { if (_maxVisible == value) return; _maxVisible = value; Invalidate(); }
    }

    /// <summary>Whether a search row sits above the list. Defaults to false. Must be set when the list is created.</summary>
    public bool Searchable
    {
        get => _search is not null;
        init
        {
            if (!value || _search is not null) return;
            _search = new SearchInput();
            _search.TextChanged += _ => ApplySearch();
            Add(_search);
        }
    }

    /// <summary>The text of the line below the list. Null (the default) builds one from the keys of <see cref="Keybindings"/>, for example <c>Enter/Space to change · Esc to cancel</c>, with <c>Type to search ·</c> in front when
    /// <see cref="Searchable"/>; an empty string shows no hint line.</summary>
    public string? Hint { get; init; }

    /// <summary>The text before the selected row; the other rows get as many spaces. Defaults to <c>→ </c>.</summary>
    public string Cursor { get; init; } = "→ ";

    /// <summary>Style overrides; a null patch uses the theme (see <see cref="SettingsListStyles"/>).</summary>
    public SettingsListStyles Styles { get; init; } = new();

    /// <summary>The actions and keys the list responds to (<see cref="ListKeybindings"/>). Each list gets a private registry with the default keys unless you pass a shared one on which <see cref="ListKeybindings.Define(KeybindingRegistry)"/>
    /// has been called. Must be set when the list is created.</summary>
    public KeybindingRegistry Keybindings
    {
        get => _keys ??= ListKeybindings.CreateRegistry();
        init => _keys = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The selected row, counted among the settings the search keeps. Setting it clamps to the rows that exist.</summary>
    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, DisplayCount - 1));
            if (clamped == _selected) return;
            _selected = clamped;
            Invalidate();
        }
    }

    /// <summary>The selected setting, or null when there is none (no settings, or none match the search).</summary>
    public SettingsItem? SelectedItem => DisplayCount == 0 ? null : ItemAt(_selected);

    /// <summary>True while a submenu is open.</summary>
    public bool IsSubmenuOpen => _submenu is not null;

    /// <summary>Raised, with the setting's id and its new value, when the user changes a setting: by cycling its values, or by finishing its submenu with a value. <see cref="UpdateValue"/> does not raise it.</summary>
    public event Action<string, string>? Changed;

    /// <summary>Raised when the user presses the cancel key in the list (not in a submenu).</summary>
    public event Action? Canceled;

    /// <summary>Sets the current value of a setting without raising <see cref="Changed"/>, for when the application changes it.</summary>
    /// <param name="id">The setting's id; nothing happens when no setting has it.</param>
    /// <param name="value">The new value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public void UpdateValue(string id, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (SetValue(id, value)) Invalidate();
    }

    /// <summary>Selects the setting with <paramref name="id"/> among the settings the search keeps.</summary>
    /// <param name="id">The setting's id.</param>
    /// <returns>True when it was found; the selection is unchanged when not.</returns>
    public bool SelectItem(string id)
    {
        for (var i = 0; i < DisplayCount; i++)
        {
            if (!string.Equals(ItemAt(i).Id, id, StringComparison.Ordinal)) continue;
            _selected = i;
            Invalidate();
            return true;
        }
        return false;
    }

    private int DisplayCount => _view?.Length ?? _items.Count;

    private SettingsItem ItemAt(int displayIndex) => _items[_view is null ? displayIndex : _view[displayIndex]];

    private bool SetValue(string id, string value)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (!string.Equals(_items[i].Id, id, StringComparison.Ordinal)) continue;
            _items[i] = _items[i] with { CurrentValue = value };
            return true;
        }
        return false;
    }

    private void ApplySearch()
    {
        var all = new int[_items.Count];
        for (var i = 0; i < all.Length; i++) all[i] = i;
        var ranked = Fuzzy.Filter(all, _search!.Text, i => _items[i].Label);
        _view = ReferenceEquals(ranked, all) ? null : [.. ranked];
        _selected = 0;
        Invalidate();
    }

    // ---- Layout -----------------------------------------------------------------------------------------------------------------------------

    private readonly record struct Plan(int Top, string? Message, int Rows, int Start, bool Info, IReadOnlyList<StyledText> Description, string? Hint, int Height);

    // Works out what the list shows at `width`, limited to `maxHeight` rows when that is given: the search row, the setting rows, the scroll line, the description and the hint.
    private Plan PlanFor(int width, int? maxHeight)
    {
        var top = Searchable ? 2 : 0;
        var count = DisplayCount;
        var hint = HintText();
        var message = _items.Count == 0 ? "  No settings available" : count == 0 ? "  No matching settings" : null;
        if (message is not null)
        {
            var shown = Searchable || _items.Count > 0 ? hint : null;
            return new Plan(top, message, 0, 0, false, [], shown, top + 1 + (shown is null ? 0 : 2));
        }

        var rows = Math.Min(Math.Max(1, _maxVisible), count);
        if (maxHeight is { } h && top + rows > h) rows = Math.Max(1, h - top);
        var info = rows < count;
        if (info && maxHeight is { } limit && top + rows + 1 > limit && rows > 1) rows--;

        var description = ItemAt(Math.Clamp(_selected, 0, count - 1)).Description;
        IReadOnlyList<StyledText> lines = string.IsNullOrEmpty(description) ? [] : new StyledText(description).Wrap(Math.Max(1, width - 4));
        var height = top + rows + (info ? 1 : 0) + (lines.Count > 0 ? 1 + lines.Count : 0) + (hint is null ? 0 : 2);
        return new Plan(top, null, rows, ListText.Start(_selected, rows, count), info, lines, hint, height);
    }

    private string? HintText()
    {
        if (Hint is { } custom) return custom.Length == 0 ? null : custom;
        return (Searchable ? "  Type to search · " : "  ") + $"{KeyLabel(ListKeybindings.Confirm)}/Space to change · {KeyLabel(ListKeybindings.Cancel)} to cancel";
    }

    private string KeyLabel(string id)
    {
        var keys = Keybindings.GetKeys(id);
        return keys.Count == 0 ? "(unbound)" : keys[0].ToDisplayString();
    }

    private int LabelColumn()
    {
        var widest = 0;
        foreach (var item in _items) widest = Math.Max(widest, ListText.Width(item.Label));
        return Math.Min(MaxLabelWidth, widest);
    }

    /// <summary>Requests the offered width (60 columns when unconstrained) and the height of the rows, the description and the hint; with a submenu open, the submenu's own height.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The control's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = available.MaxWidth ?? DefaultWidth;
        if (_submenu is not null) return new DesiredSize(width, _submenu.Measure(available).Height);
        var height = PlanFor((int)width, available.MaxHeight is { } max ? (int)max : null).Height;
        return new DesiredSize(width, Math.Min(height, available.MaxHeight ?? height));
    }

    /// <summary>Gives the submenu, when one is open, the whole area, and the search row the first row.</summary>
    /// <param name="bounds">The rectangle this control occupies.</param>
    protected override void ArrangeCore(Rect bounds)
    {
        _submenu?.Arrange(bounds);
        _search?.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, Math.Min(1, bounds.Height)));
    }

    // ---- Drawing ----------------------------------------------------------------------------------------------------------------------------

    private Style Resolve(StylePatch? custom, ThemeToken token) =>
        custom is { } patch ? patch.Apply(ThemeStyle(ThemeToken.Text)) : ThemeStyle(token);

    /// <summary>Draws the rows, the scroll line, the description and the hint (the search row and a submenu are children).</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame)
    {
        if (_submenu is not null) return;
        var buffer = frame.Buffer;
        var plan = PlanFor(Bounds.Width, Bounds.Height);
        var right = Bounds.Right;
        var bottom = Bounds.Bottom;
        var y = Bounds.Y + plan.Top;
        var text = ThemeStyle(ThemeToken.Text);
        var hint = Resolve(Styles.Hint, ThemeToken.TextMuted);

        if (plan.Message is not null)
        {
            if (y < bottom) ListText.Put(buffer, Bounds.X, y, right, new StyledText(plan.Message).Truncate(Bounds.Width, ""), hint);
            y++;
        }
        else
        {
            var selectedStyle = Resolve(Styles.Selected, ThemeToken.Selection);
            var valueStyle = Resolve(Styles.Value, ThemeToken.TextMuted);
            var labelColumn = LabelColumn();
            var prefixWidth = ListText.Width(Cursor);
            var valueRoom = Math.Max(0, Bounds.Width - (prefixWidth + labelColumn + 2) - 2);
            for (var row = 0; row < plan.Rows && y < bottom; row++, y++)
            {
                var index = plan.Start + row;
                var item = ItemAt(index);
                var selected = index == _selected;
                var rowStyle = selected ? selectedStyle : text;
                if (selected) buffer.Fill(new Rect(Bounds.X, y, Bounds.Width, 1), Cell.Empty(selectedStyle));
                var label = new StyledText(item.Label).Truncate(labelColumn, "");
                var x = ListText.Put(buffer, Bounds.X, y, right, new StyledText(selected ? Cursor : new string(' ', prefixWidth)), rowStyle);
                x = ListText.Put(buffer, x, y, right, label, rowStyle);
                x = ListText.Put(buffer, x + (labelColumn - label.DisplayWidth()) + 2, y, right, new StyledText(item.CurrentValue).Truncate(valueRoom, ""), selected ? selectedStyle : valueStyle);
            }
            if (plan.Info && y < bottom)
            {
                ListText.Put(buffer, Bounds.X, y, right, new StyledText($"  ({_selected + 1}/{DisplayCount})").Truncate(Bounds.Width - 2, ""), hint);
                y++;
            }
            if (plan.Description.Count > 0)
            {
                y++;
                var description = Resolve(Styles.Description, ThemeToken.TextMuted);
                foreach (var line in plan.Description)
                {
                    if (y < bottom) ListText.Put(buffer, Bounds.X, y, right, StyledText.Concat(new StyledText("  "), line), description);
                    y++;
                }
            }
        }
        if (plan.Hint is not null && y + 1 < bottom)
            ListText.Put(buffer, Bounds.X, y + 1, right, new StyledText(plan.Hint).Truncate(Bounds.Width, ""), hint);
    }

    /// <summary>Renders the search row and the submenu, then puts the terminal cursor in the search text while the list has the focus.</summary>
    /// <param name="frame">The frame to render children into.</param>
    protected override void RenderChildren(Frame frame)
    {
        base.RenderChildren(frame);
        if (_search is not { IsVisible: true } search || _submenu is not null || !IsAttached || !ReferenceEquals(Application.FocusedControl, this) || Bounds.Width <= 0) return;
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(search.Text);
        var caret = Math.Clamp(search.CursorPosition, 0, graphemes.Count);
        var column = ListText.Width(string.Concat(graphemes.Take(caret)));
        frame.SetCursor(new Point(Bounds.X + Math.Min(column, Bounds.Width - 1), Bounds.Y));
    }

    // ---- Input ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Handles the keys of <see cref="ListKeybindings"/>, Space, and (with <see cref="Searchable"/>) text editing of the search row. With a submenu open only cancel is used, to close it. Releases are ignored.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True when the key was used. Cancel is used only when <see cref="Canceled"/> has a subscriber (or a submenu is open).</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action == KeyAction.Release) return false;
        var keys = Keybindings;
        if (_submenu is not null)
        {
            if (!keys.Matches(e, ListKeybindings.Cancel)) return false;
            CloseSubmenu();
            return true;
        }

        var count = DisplayCount;
        if (keys.Matches(e, ListKeybindings.Up)) return count > 0 && Move(_selected == 0 ? count - 1 : _selected - 1);
        if (keys.Matches(e, ListKeybindings.Down)) return count > 0 && Move(_selected == count - 1 ? 0 : _selected + 1);
        if (keys.Matches(e, ListKeybindings.PageUp)) return count > 0 && Move(Math.Max(0, _selected - Math.Max(1, _maxVisible)));
        if (keys.Matches(e, ListKeybindings.PageDown)) return count > 0 && Move(Math.Min(count - 1, _selected + Math.Max(1, _maxVisible)));
        if (keys.Matches(e, ListKeybindings.Confirm) || (SpaceChord.Matches(e) && (_search is null || _search.Text.Length == 0)))
        {
            if (count == 0) return false;
            Activate();
            return true;
        }
        if (keys.Matches(e, ListKeybindings.Cancel))
        {
            if (Canceled is null) return false;
            Canceled.Invoke();
            return true;
        }
        return _search?.OnKey(e) ?? false;
    }

    private bool Move(int index)
    {
        if (index != _selected) { _selected = index; Invalidate(); }
        return true;
    }

    /// <summary>Handles the wheel (one row per notch), a press (select the row, or place the caret in the search text) and a release on the pressed row (change the setting). Events over an open submenu belong to it.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True when the event was used.</returns>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (_submenu is not null) return false;
        var row = e.Position.Y - Bounds.Y;
        if (_search is not null)
        {
            if (row == 0)
            {
                if (e.Button != MouseButton.Left || e.Action != MouseAction.Press) return false;
                Application.SetFocus(this);
                _search.CursorPosition = IndexAtColumn(_search.Text, e.Position.X - Bounds.X);
                _search.SelectionAnchor = null;
                Invalidate();
                return true;
            }
            if (row == 1) return false;
        }

        var count = DisplayCount;
        if (count == 0) return false;
        if (e.Action == MouseAction.Wheel)
        {
            if (e.WheelDelta == 0) return false;
            return Move(Math.Clamp(_selected + (e.WheelDelta > 0 ? -1 : 1), 0, count - 1));
        }
        if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Release)) return false;
        var plan = PlanFor(Bounds.Width, Bounds.Height);
        var listRow = row - plan.Top;
        if (listRow < 0 || listRow >= plan.Rows) return false;
        if (e.Action == MouseAction.Press)
        {
            Application.SetFocus(this);
            _pressedRow = listRow;
            _pressedIndex = plan.Start + listRow;
            return Move(_pressedIndex);
        }
        if (_pressedIndex < 0) return false;
        var picked = _pressedIndex;
        var sameRow = _pressedRow == listRow;
        _pressedIndex = _pressedRow = -1;
        if (!sameRow) return true;
        Move(picked);
        Activate();
        return true;
    }

    private static int IndexAtColumn(string text, int column)
    {
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(text);
        var x = 0;
        for (var i = 0; i < graphemes.Count; i++)
        {
            x += ListText.Width(graphemes[i]);
            if (column < x) return i;
        }
        return graphemes.Count;
    }

    // ---- Changing a setting -----------------------------------------------------------------------------------------------------------------

    private void Activate()
    {
        var item = ItemAt(_selected);
        if (item.Submenu is { } factory)
        {
            OpenSubmenu(item, factory);
            return;
        }
        if (item.Values is not { Count: > 0 } values) return;
        var next = 0;
        for (var i = 0; i < values.Count; i++)
            if (string.Equals(values[i], item.CurrentValue, StringComparison.Ordinal)) { next = (i + 1) % values.Count; break; }
        SetValue(item.Id, values[next]);
        Invalidate();
        Changed?.Invoke(item.Id, values[next]);
    }

    private sealed class SubmenuSession { public bool Done; }

    private void OpenSubmenu(SettingsItem item, Func<string, Action<string?>, Control> factory)
    {
        var session = new SubmenuSession();
        _session = session;
        void Done(string? value)
        {
            if (session.Done) return;
            session.Done = true;
            if (value is not null)
            {
                SetValue(item.Id, value);
                Invalidate();
                Changed?.Invoke(item.Id, value);
            }
            if (ReferenceEquals(_session, session)) CloseSubmenu();
        }

        Control submenu;
        try { submenu = factory(item.CurrentValue, Done); }
        catch { _session = null; throw; }
        if (session.Done) return;

        _submenu = submenu;
        Add(submenu);
        if (_search is not null) _search.IsVisible = false;
        Invalidate();
        if (IsAttached) Application.SetFocus(FirstFocusable(submenu) ?? this);
    }

    private void CloseSubmenu()
    {
        var submenu = _submenu;
        _submenu = null;
        _session = null;
        if (submenu is null) return;
        Remove(submenu);
        if (_search is not null) _search.IsVisible = true;
        Invalidate();
        if (IsAttached) Application.SetFocus(this);
    }

    private static Control? FirstFocusable(Control node)
    {
        if (!node.IsVisible) return null;
        if (node.Focusable && node.IsEnabled) return node;
        foreach (var child in node.Children)
            if (FirstFocusable(child) is { } found) return found;
        return null;
    }

    // The search row's editing engine. It never takes the focus or the pointer: the list does, and passes it keys.
    private sealed class SearchInput : TextInput
    {
        public SearchInput()
        {
            Focusable = false;
            IsHitTestVisible = false;
        }
    }
}
