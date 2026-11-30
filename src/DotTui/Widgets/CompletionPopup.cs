// SPDX-License-Identifier: MIT

using DotTui.Editing;

namespace DotTui.Widgets;

/// <summary>The list a <see cref="CompletionController"/> shows: a <see cref="SelectList{T}"/> of <see cref="CompletionItem"/>s with the label in the first column and the description in the second. It never takes keyboard focus (the editor keeps it and the controller moves the selection);
/// the mouse wheel moves the selection and a click on a row raises <see cref="ItemPicked"/>, which the controller turns into applying the item.</summary>
/// <remarks>As an inline popup it fills the width it is given. As an overlay it is as wide as its content needs, between 20 columns and <see cref="MaxWidth"/>, and at least 50 when any item has a description so the second column has room.</remarks>
public sealed class CompletionPopup : Control
{
    private const int MinOverlayWidth = 20;
    private const int DescribedWidth = 50;
    private const int InlineDefaultWidth = 60;

    private readonly Source _source = new();
    private readonly SelectList<CompletionItem> _list;
    private IReadOnlyList<CompletionItem> _items = [];

    /// <summary>Creates an empty popup.</summary>
    /// <param name="presentation">Whether it is drawn inside an editor or as an overlay; this decides how wide it asks to be.</param>
    /// <param name="styles">Style overrides for the rows; null uses the theme.</param>
    public CompletionPopup(CompletionPresentation presentation = CompletionPresentation.Inline, SelectListStyles? styles = null)
    {
        Presentation = presentation;
        _list = new SelectList<CompletionItem>(_source)
        {
            FilterMode = ListFilterMode.None,
            MaxVisible = 5,
            Styles = styles ?? new SelectListStyles(),
            Focusable = false,
        };
        _list.Selected += item => ItemPicked?.Invoke(item);
        Add(_list);
        Accessibility = new AccessibilityInfo { Role = "listbox" };
    }

    /// <summary>Whether the popup is drawn inside an editor or as an overlay.</summary>
    public CompletionPresentation Presentation { get; }

    /// <summary>The widest an overlay popup asks to be, in columns. Defaults to 60. Ignored when inline.</summary>
    public int MaxWidth { get; init; } = 60;

    /// <summary>The most rows shown at once, not counting the <c>(3/20)</c> line below them. Defaults to 5.</summary>
    public int MaxVisible
    {
        get => _list.MaxVisible;
        set => _list.MaxVisible = value;
    }

    /// <summary>The suggestions on show.</summary>
    public IReadOnlyList<CompletionItem> Items => _items;

    /// <summary>The selected row, clamped to the rows that exist (0 when there are none). Setting it does not raise anything.</summary>
    public int SelectedIndex
    {
        get => _list.SelectedIndex;
        set => _list.SelectedIndex = value;
    }

    /// <summary>The selected suggestion, or null when there are none.</summary>
    public CompletionItem? SelectedItem => _list.SelectedItem?.Value;

    /// <summary>Raised when the user clicks a suggestion.</summary>
    public event Action<CompletionItem>? ItemPicked;

    /// <summary>Raised when an overlay popup is taken down by the application (an outside click, say) rather than by whoever showed it. Never raised for an inline popup.</summary>
    public event Action? Dismissed;

    /// <summary>Replaces the suggestions and selects one.</summary>
    /// <param name="items">The suggestions, best first.</param>
    /// <param name="selectedIndex">The row to select; clamped to the rows that exist.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    public void SetItems(IReadOnlyList<CompletionItem> items, int selectedIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items;
        _source.Replace(items);
        _list.SelectedIndex = selectedIndex;
        Invalidate();
    }

    /// <summary>Moves the selection by <paramref name="delta"/> rows, wrapping around at either end.</summary>
    /// <param name="delta">The number of rows to move; negative moves up.</param>
    public void MoveSelection(int delta)
    {
        var count = _list.Count;
        if (count == 0) return;
        _list.SelectedIndex = ((_list.SelectedIndex + delta) % count + count) % count;
        Invalidate();
    }

    /// <summary>Asks for the list's rows at the width this popup wants.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var offered = available.MaxWidth is { } w ? (int)Math.Floor(w) : (int?)null;
        var width = Presentation == CompletionPresentation.Inline
            ? offered ?? InlineDefaultWidth
            : Math.Min(offered ?? int.MaxValue, Math.Max(MinOverlayWidth, Math.Min(ContentWidth(), MaxWidth)));
        var size = _list.Measure(new MeasureConstraint(width, available.MaxHeight));
        return new DesiredSize(width, size.Height);
    }

    // The columns the rows need: cursor, label, gap, and room for a description when any item has one.
    private int ContentWidth()
    {
        var label = 0;
        var described = false;
        var count = Math.Min(_items.Count, 200);
        for (var i = 0; i < count; i++)
        {
            var item = _items[i];
            label = Math.Max(label, ListText.Width(item.Label.Length > 0 ? item.Label : item.Value));
            described |= !string.IsNullOrEmpty(item.Description);
        }
        var width = 2 + label + 2;
        return described ? Math.Max(width, DescribedWidth) : width;
    }

    /// <summary>Tells whoever showed an overlay popup that the application took it down.</summary>
    protected override void OnUnmounted()
    {
        if (Presentation == CompletionPresentation.Overlay) Dismissed?.Invoke();
    }

    private sealed class Source : IItemSource<SelectListItem<CompletionItem>>
    {
        private SelectListItem<CompletionItem>[] _rows = [];

        public int Count => _rows.Length;

        public SelectListItem<CompletionItem> GetItem(int index) => _rows[index];

        public object GetKey(int index) => index;

        public event EventHandler? Invalidated;

        public void Replace(IReadOnlyList<CompletionItem> items)
        {
            var rows = new SelectListItem<CompletionItem>[items.Count];
            for (var i = 0; i < rows.Length; i++) rows[i] = new SelectListItem<CompletionItem>(items[i], items[i].Label, items[i].Description);
            _rows = rows;
            Invalidated?.Invoke(this, EventArgs.Empty);
        }
    }
}
