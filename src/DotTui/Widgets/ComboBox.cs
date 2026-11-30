// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A text field with a drop-down list of <see cref="Items"/>. Typing filters the list with a case-insensitive subsequence match, best match first; Down or Alt+Down opens
/// it below the field (at most 8 rows), Up and Down move through it, Enter picks the highlighted item and Escape closes it. With <see cref="AllowFreeText"/> off, leaving the field
/// puts back the last picked item's text if what was typed matches no item.</summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed class ComboBox<T> : Control
{
    private const int MaxDropdownRows = 8;
    private readonly ComboInput _input;
    private OverlayHandle? _dropdown;
    private DropdownList? _list;
    private T? _selected;
    private bool _hasSelection;

    /// <summary>Creates an empty combo box.</summary>
    public ComboBox()
    {
        _input = new ComboInput(this);
        Add(_input);
        Accessibility = new AccessibilityInfo { Role = "combobox" };
    }

    /// <summary>The choices offered in the drop-down.</summary>
    public IReadOnlyList<T> Items { get; init; } = [];

    /// <summary>Projects an item to its displayed text; defaults to <see cref="object.ToString"/>.</summary>
    public Func<T, string> Format { get; init; } = item => item?.ToString() ?? string.Empty;

    /// <summary>Whether text that matches no item is accepted. When false, leaving the field (or pressing Enter with nothing highlighted) restores the last picked item's text.</summary>
    public bool AllowFreeText { get; init; } = true;

    /// <summary>The text in the field. Setting it filters the drop-down but does not pick an item.</summary>
    public string Text
    {
        get => _input.Text;
        set { _input.Text = value ?? string.Empty; _input.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_input.Text).Count; Invalidate(); }
    }

    /// <summary>The picked item, or <c>default</c> when none is picked (or the text is free text). Setting it puts the item's text in the field and raises <see cref="SelectionChanged"/>.</summary>
    public T? SelectedItem
    {
        get => _selected;
        set { Select(value, hasItem: value is not null); }
    }

    /// <summary>Raised when the picked item changes, with <c>default</c> when the pick is cleared by free text.</summary>
    public event Action<T?>? SelectionChanged;
    /// <summary>Binds <see cref="SelectedItem"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<ComboBox<T>, T?> SelectedItemProperty = new(static (c, v) => c.SelectedItem = v, static c => c.SelectedItem, static (c, h) => c.SelectionChanged += h, static (c, h) => c.SelectionChanged -= h);

    /// <summary>True while the drop-down is open.</summary>
    public bool IsDropDownOpen => _dropdown is not null;

    private void Select(T? item, bool hasItem)
    {
        var changed = hasItem != _hasSelection || !EqualityComparer<T?>.Default.Equals(item, _selected);
        _selected = item;
        _hasSelection = hasItem;
        if (hasItem) Text = Format(item!);
        if (changed) SelectionChanged?.Invoke(item);
        Invalidate();
    }

    /// <summary>One row for the input and a drop-arrow column, as wide as the parent allows.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 20, 1);

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds) => _input.Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width - 2), Math.Min(1, bounds.Height)));

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width < 2) return;
        frame.Render(new Text(IsDropDownOpen ? " \u25b4" : " \u25be", ThemeStyle(ThemeToken.Accent)), new Rect(Bounds.Right - 2, Bounds.Y, 2, 1));
    }

    /// <summary>A press on the arrow column toggles the drop-down.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        Application.SetFocus(_input);
        if (IsDropDownOpen) CloseDropDown(); else OpenDropDown(showAll: true);
        return true;
    }

    private IReadOnlyList<T> Filtered(bool showAll)
    {
        var query = _input.Text;
        if (showAll && _hasSelection && string.Equals(query, Format(_selected!), StringComparison.Ordinal)) query = string.Empty;
        return Fuzzy.Filter(Items, query, Format);
    }

    private void OpenDropDown(bool showAll)
    {
        var matches = Filtered(showAll);
        if (_dropdown is not null) { _list!.Show(matches); return; }
        if (!IsAttached) return;
        _list = new DropdownList(this, matches);
        _dropdown = Application.ShowOverlay(_list, OverlayPlacement.Anchored(Bounds, AnchorSide.Below), new OverlayOptions { Modal = false, CloseOnEscape = false, CloseOnOutsideClick = true });
        _ = _dropdown.Closed.ContinueWith(_ => { _dropdown = null; _list = null; }, TaskScheduler.Default);
    }

    private void CloseDropDown()
    {
        var handle = _dropdown;
        _dropdown = null;
        _list = null;
        handle?.Close();
        Invalidate();
    }

    private void Commit(T item)
    {
        CloseDropDown();
        Select(item, hasItem: true);
        _input.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_input.Text).Count;
        _input.SelectionAnchor = null;
    }

    private void CommitText()
    {
        var typed = _input.Text;
        for (var i = 0; i < Items.Count; i++)
            if (string.Equals(Format(Items[i]), typed, StringComparison.OrdinalIgnoreCase)) { Commit(Items[i]); return; }
        CloseDropDown();
        if (AllowFreeText) Select(default, hasItem: false);
        else RevertText();
    }

    private void RevertText()
    {
        Text = _hasSelection ? Format(_selected!) : string.Empty;
    }

    private void OnInputBlur()
    {
        if (!IsAttached) return;
        CloseDropDown();
        if (AllowFreeText) return;
        var typed = _input.Text;
        if (!Items.Any(item => string.Equals(Format(item), typed, StringComparison.Ordinal))) RevertText();
    }

    private sealed class ComboInput(ComboBox<T> owner) : TextInput
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Action == KeyAction.Press)
            {
                switch (e.Key)
                {
                    case Key.Down when e.Modifiers.HasFlag(KeyModifiers.Alt) || !owner.IsDropDownOpen:
                        owner.OpenDropDown(showAll: true);
                        return true;
                    case Key.Down:
                        owner._list?.Move(1);
                        return true;
                    case Key.Up when owner.IsDropDownOpen:
                        owner._list?.Move(-1);
                        return true;
                    case Key.Enter:
                        if (owner._list is { HasMatches: true } list) owner.Commit(list.Highlighted!); else owner.CommitText();
                        return true;
                    case Key.Escape when owner.IsDropDownOpen:
                        owner.CloseDropDown();
                        return true;
                }
            }
            var before = Text;
            var handled = base.OnKey(e);
            if (handled && Text != before && owner.Items.Count > 0) owner.OpenDropDown(showAll: false);
            return handled;
        }

        protected internal override void OnFocusLost() => owner.OnInputBlur();
    }

    private sealed class DropdownList : Control
    {
        private readonly ComboBox<T> _owner;
        private IReadOnlyList<T> _matches;
        private int _active;
        private int _scroll;

        public DropdownList(ComboBox<T> owner, IReadOnlyList<T> matches)
        {
            _owner = owner;
            _matches = matches;
            Accessibility = new AccessibilityInfo { Role = "listbox" };
        }

        public T? Highlighted => _matches.Count > 0 ? _matches[_active] : default;
        public bool HasMatches => _matches.Count > 0;

        public void Show(IReadOnlyList<T> matches)
        {
            _matches = matches;
            _active = 0;
            _scroll = 0;
            Invalidate();
        }

        public void Move(int direction)
        {
            if (_matches.Count == 0) return;
            _active = (_active + direction + _matches.Count) % _matches.Count;
            Invalidate();
        }

        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(Math.Max(_owner.Bounds.Width, 6), Math.Max(1, Math.Min(MaxDropdownRows, _matches.Count)) + 2);

        protected override void RenderCore(Frame frame)
        {
            frame.Render(new Block(ThemeStyle(ThemeToken.Border)) { Border = BorderStyle.Plain }, Bounds);
            var rows = Math.Max(0, Bounds.Height - 2);
            if (_active < _scroll) _scroll = _active;
            else if (_active >= _scroll + rows) _scroll = _active - rows + 1;
            if (_matches.Count == 0)
            {
                frame.Render(new Text(" (no matches)", ThemeStyle(ThemeToken.Disabled)), new Rect(Bounds.X + 1, Bounds.Y + 1, Math.Max(0, Bounds.Width - 2), 1));
                return;
            }
            for (var row = 0; row < rows && _scroll + row < _matches.Count; row++)
            {
                var index = _scroll + row;
                var style = index == _active ? ThemeStyle(ThemeToken.Selection) : ThemeStyle(ThemeToken.Text);
                frame.Render(new Text(" " + _owner.Format(_matches[index]), style), new Rect(Bounds.X + 1, Bounds.Y + 1 + row, Math.Max(0, Bounds.Width - 2), 1));
            }
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            var row = e.Position.Y - Bounds.Y - 1;
            var index = _scroll + row;
            if (row < 0 || row >= Bounds.Height - 2 || index >= _matches.Count) return true;
            if (e.Action == MouseAction.Move && index != _active) { _active = index; Invalidate(); }
            else if (e.Action == MouseAction.Press && e.Button == MouseButton.Left) _owner.Commit(_matches[index]);
            return true;
        }
    }
}
