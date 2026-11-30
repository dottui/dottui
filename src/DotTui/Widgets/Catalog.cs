// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>Shared virtualization math for <see cref="IItemSource{T}"/>-backed widgets (and, for
/// consistency, <see cref="Tree{T}"/>'s pre-flattened rows): the index range a widget should fetch this
/// frame so scrolling by a row or two can paint from an already-fetched cache instead of stalling on a
/// fresh read.</summary>
internal static class Virtualization
{
    /// <summary>Computes [Start, End): the visible window [<paramref name="firstVisible"/>,
    /// <paramref name="firstVisible"/> + <paramref name="visibleRows"/>) padded by
    /// <paramref name="overscan"/> rows above and below, clamped to [0, <paramref name="count"/>]. Only
    /// rows inside the unpadded visible window are painted; the padding rows are fetched and cached but
    /// never drawn.</summary>
    /// <param name="firstVisible">Index of the first row currently scrolled into view.</param>
    /// <param name="visibleRows">Number of rows the viewport can show.</param>
    /// <param name="count">Total number of items in the source.</param>
    /// <param name="overscan">Rows fetched beyond each edge of the visible window; defaults to 2.</param>
    internal static (int Start, int End) VirtualRange(int firstVisible, int visibleRows, int count, int overscan = 2)
    {
        var start = Math.Max(0, firstVisible - overscan);
        var end = Math.Max(start, Math.Min(count, firstVisible + visibleRows + overscan));
        return (start, end);
    }
}


/// <summary>Single-selection list widget: draws one line per item starting from the first item in
/// <see cref="Items"/>, up to the available height, and highlights the row at <see cref="SelectedIndex"/>
/// in reverse video.</summary>
public class Select<T> : IWidget
{
    private T[] _visibleCache = [];
    /// <summary>The virtualized item source backing the list.</summary>
    public IItemSource<T> Items { get; }
    /// <summary>Index of the highlighted row within <see cref="Items"/>, or -1 for no selection.</summary>
    public int SelectedIndex { get; set; } = -1;
    /// <summary>Projects an item to its displayed text; defaults to <see cref="object.ToString"/>.</summary>
    public Func<T, string> Format { get; init; } = x => x?.ToString() ?? string.Empty;
    /// <summary>Wraps an existing virtualized item source directly.</summary>
    public Select(IItemSource<T> items) => Items = items ?? throw new ArgumentNullException(nameof(items));
    /// <summary>Wraps a plain in-memory list via <see cref="ArrayItemSource{T}"/>, keyed by index.</summary>
    public Select(IReadOnlyList<T> items) : this(new ArrayItemSource<T>(items)) { }
    /// <summary>Draws one line per item from the first item onward, up to as many rows as fit in
    /// <paramref name="area"/>; does not scroll to keep <see cref="SelectedIndex"/> in view. Fetches a
    /// two-row overscan beyond the visible window into a reused buffer so a follow-up render for a
    /// one-row scroll change does not re-read every visible item.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var (start, end) = Virtualization.VirtualRange(0, area.Height, Items.Count);
        var fetched = end - start;
        if (_visibleCache.Length < fetched) _visibleCache = new T[fetched];
        for (var i = 0; i < fetched; i++) _visibleCache[i] = Items.GetItem(start + i);
        for (var i = 0; i < area.Height && i < end; i++)
        {
            var selected = i == SelectedIndex;
            var style = selected ? Style.Default with { Decorations = TextDecorations.Reverse } : Style.Default;
            buffer.PutText(new Point(area.X, area.Y + i), (selected ? "> " : "  ") + Format(_visibleCache[i - start]), style);
        }
    }
}


/// <summary>Multi-selection list widget: draws a checkbox mark per row from <see cref="Items"/> and
/// underlines the row at <see cref="ActiveIndex"/>, independently of which rows are checked.</summary>
public class MultiSelect<T> : IWidget
{
    private T[] _visibleCache = [];
    /// <summary>The virtualized item source backing the list.</summary>
    public IItemSource<T> Items { get; }
    /// <summary>Indices within <see cref="Items"/> that are currently checked.</summary>
    public IReadOnlySet<int> Selected { get; init; } = new HashSet<int>();
    /// <summary>Index of the keyboard-focused row, independent of <see cref="Selected"/>.</summary>
    public int ActiveIndex { get; set; } = -1;
    /// <summary>Projects an item to its displayed text; defaults to <see cref="object.ToString"/>.</summary>
    public Func<T, string> Format { get; init; } = x => x?.ToString() ?? string.Empty;
    /// <summary>Wraps an existing virtualized item source directly.</summary>
    public MultiSelect(IItemSource<T> items) => Items = items ?? throw new ArgumentNullException(nameof(items));
    /// <summary>Wraps a plain in-memory list via <see cref="ArrayItemSource{T}"/>, keyed by index.</summary>
    public MultiSelect(IReadOnlyList<T> items) : this(new ArrayItemSource<T>(items)) { }
    /// <summary>Draws one checkbox-marked line per item, up to as many rows as fit in
    /// <paramref name="area"/>. Fetches a two-row overscan beyond the visible window into a reused buffer
    /// so a follow-up render for a one-row scroll change does not re-read every visible item.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var (start, end) = Virtualization.VirtualRange(0, area.Height, Items.Count);
        var fetched = end - start;
        if (_visibleCache.Length < fetched) _visibleCache = new T[fetched];
        for (var i = 0; i < fetched; i++) _visibleCache[i] = Items.GetItem(start + i);
        for (var i = 0; i < area.Height && i < end; i++)
        {
            var mark = Selected.Contains(i) ? "[x] " : "[ ] ";
            var style = i == ActiveIndex ? Style.Default with { Decorations = TextDecorations.Underline } : Style.Default;
            buffer.PutText(new Point(area.X, area.Y + i), mark + Format(_visibleCache[i - start]), style);
        }
    }
}


/// <summary>One column of a <see cref="Table{T}"/>.</summary>
/// <param name="Header">Header text; suffixed with a sort arrow when this column is
/// <see cref="Table{T}.SortColumnIndex"/>.</param>
/// <param name="Selector">Extracts the displayed text for a row's item.</param>
/// <param name="Width">Fixed column width in cells; longer header/cell text is truncated with an
/// ellipsis.</param>
/// <param name="Alignment">How this column's text is aligned.</param>
public sealed record TableColumn<T>(string Header, Func<T, string> Selector, int Width, TextAlignment Alignment = TextAlignment.Start);

/// <summary>Tabular list with fixed-width columns: draws a header row, optionally marked with a sort
/// arrow, followed by one row per item starting at <see cref="ScrollOffset"/>. Sorting the underlying
/// data is the caller's responsibility; Render only draws the arrow.</summary>
public class Table<T> : IWidget
{
    private T[] _rowCache = [];
    /// <summary>The virtualized item source backing the table's rows.</summary>
    public IItemSource<T> Items { get; }
    /// <summary>The table's columns, drawn left to right in order.</summary>
    public IReadOnlyList<TableColumn<T>> Columns { get; init; } = [];
    /// <summary>Index within <see cref="Items"/> of the selected row, or -1 for no selection.</summary>
    public int SelectedRow { get; set; } = -1;
    /// <summary>Index within <see cref="Columns"/> of the selected cell, or -1 to highlight the whole
    /// <see cref="SelectedRow"/>.</summary>
    public int SelectedColumn { get; set; } = -1;
    /// <summary>Index of the first row drawn; rows before it are scrolled out of view.</summary>
    public int ScrollOffset { get; set; }
    /// <summary>Number of leading columns intended to stay pinned while scrolling horizontally.</summary>
    public int FrozenColumnCount { get; init; }
    /// <summary>Index within <see cref="Columns"/> whose header is drawn with a sort arrow, or null for
    /// none.</summary>
    public int? SortColumnIndex { get; init; }
    /// <summary>Direction of the sort arrow drawn next to <see cref="SortColumnIndex"/>'s header.</summary>
    public bool SortDescending { get; init; }

    /// <summary>Wraps an existing virtualized item source directly.</summary>
    public Table(IItemSource<T> items) => Items = items ?? throw new ArgumentNullException(nameof(items));
    /// <summary>Wraps a plain in-memory list via <see cref="ArrayItemSource{T}"/>, keyed by index.</summary>
    public Table(IReadOnlyList<T> items) : this(new ArrayItemSource<T>(items)) { }

    /// <summary>Draws the header row, then up to <paramref name="area"/>'s remaining height in item rows
    /// starting at <see cref="ScrollOffset"/>, truncating each cell's text to its column's width. Fetches
    /// a two-row overscan beyond the visible data rows into a reused buffer so a follow-up render for a
    /// small scroll change does not re-read every visible row.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.IsEmpty || Columns.Count == 0) return;
        var x = area.X;
        for (var c = 0; c < Columns.Count && x < area.Right; c++)
        {
            var col = Columns[c];
            var header = SortColumnIndex == c ? col.Header + (SortDescending ? " ▼" : " ▲") : col.Header;
            buffer.PutText(new Point(x, area.Y), Truncate(header, col.Width), Style.Default with { Decorations = TextDecorations.Bold });
            x += col.Width + 1;
        }
        var visibleDataRows = area.Height - 1;
        var (start, end) = Virtualization.VirtualRange(ScrollOffset, visibleDataRows, Items.Count);
        var fetched = end - start;
        if (_rowCache.Length < fetched) _rowCache = new T[fetched];
        for (var i = 0; i < fetched; i++) _rowCache[i] = Items.GetItem(start + i);
        for (var row = 0; row < visibleDataRows && ScrollOffset + row < end; row++)
        {
            var itemIndex = ScrollOffset + row;
            var item = _rowCache[itemIndex - start];
            x = area.X;
            var y = area.Y + 1 + row;
            for (var c = 0; c < Columns.Count && x < area.Right; c++)
            {
                var col = Columns[c];
                var isSelectedCell = itemIndex == SelectedRow && (SelectedColumn < 0 || c == SelectedColumn);
                var style = isSelectedCell ? Style.Default with { Decorations = TextDecorations.Reverse } : Style.Default;
                buffer.PutText(new Point(x, y), Truncate(col.Selector(item), col.Width), style);
                x += col.Width + 1;
            }
        }
    }
    private static string Truncate(string s, int width) => width <= 0 ? "" : s.Length <= width ? s : (width == 1 ? "…" : s[..(width - 1)] + "…");
}


/// <summary>Same rendering as Table, plus an editable-cell flag; distinct type so callers can special-case
/// commit-on-Enter editing without affecting plain Table consumers.</summary>
public class DataGrid<T> : Table<T>
{
    /// <summary>Whether cells may be edited in place; callers commit an edit on Enter.</summary>
    public bool IsEditable { get; init; }
    /// <summary>Wraps an existing virtualized item source directly.</summary>
    public DataGrid(IItemSource<T> items) : base(items) { }
    /// <summary>Wraps a plain in-memory list via <see cref="ArrayItemSource{T}"/>, keyed by index.</summary>
    public DataGrid(IReadOnlyList<T> items) : base(items) { }
}

/// <summary>One node of a <see cref="Tree{T}"/>: an item plus either eagerly-supplied children or an
/// <see cref="IAsyncChildSource{T}"/> that loads them lazily via <see cref="EnsureChildrenLoadedAsync"/>.</summary>
public sealed class TreeNode<T>
{
    private readonly IAsyncChildSource<T>? _childSource;
    /// <summary>The wrapped item.</summary>
    public T Value { get; }
    /// <summary>Whether <see cref="Children"/> are shown; toggling this to true on an unloaded async node
    /// does not by itself trigger loading - call <see cref="EnsureChildrenLoadedAsync"/>.</summary>
    public bool IsExpanded { get; set; }
    /// <summary>Child nodes, or null if not yet loaded from the async source.</summary>
    public IReadOnlyList<TreeNode<T>>? Children { get; private set; }
    /// <summary>True once children are known to exist: either <see cref="Children"/> is populated, or it
    /// is still unloaded but an async source is available to load it.</summary>
    public bool HasChildren => Children is { Count: > 0 } || (Children is null && _childSource is not null);
    /// <summary>Wraps <paramref name="value"/>. Supply <paramref name="children"/> for an eagerly-known
    /// subtree, or <paramref name="childSource"/> to load children lazily on
    /// <see cref="EnsureChildrenLoadedAsync"/>; a node given neither is a leaf.</summary>
    public TreeNode(T value, IAsyncChildSource<T>? childSource = null, IReadOnlyList<TreeNode<T>>? children = null) { Value = value; _childSource = childSource; Children = children; }

    /// <summary>Loads children via the async source once, tagging the request with a generation token so a
    /// stale reply (the node was collapsed/replaced before it returned) is discarded rather than applied.</summary>
    public async ValueTask EnsureChildrenLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (Children is not null || _childSource is null) return;
        var generation = ++_generation;
        var loaded = await _childSource.LoadChildrenAsync(Value, cancellationToken).ConfigureAwait(false);
        if (generation != _generation) return; // superseded by a newer request
        Children = loaded.Select(c => new TreeNode<T>(c, _childSource)).ToArray();
    }
    private int _generation;
}

/// <summary>Hierarchical list: flattens the visible (expanded) rows of <see cref="Roots"/> via
/// <see cref="Flatten"/> and draws one indented line per row, prefixed with an expand/collapse glyph.</summary>
public class Tree<T> : IWidget
{
    /// <summary>The top-level nodes of the tree.</summary>
    public IReadOnlyList<TreeNode<T>> Roots { get; }
    /// <summary>Index of the highlighted row within the flattened (visible) rows from <see cref="Flatten"/>.</summary>
    public int ActiveIndex { get; set; }
    /// <summary>Projects a node's value to its displayed text; defaults to <see cref="object.ToString"/>.</summary>
    public Func<T, string> Format { get; init; } = x => x?.ToString() ?? string.Empty;
    /// <summary>Wraps the given root nodes.</summary>
    public Tree(IReadOnlyList<TreeNode<T>> roots) => Roots = roots ?? throw new ArgumentNullException(nameof(roots));

    /// <summary>Walks <see cref="Roots"/> depth-first, descending into a node's children only while the
    /// node is <see cref="TreeNode{T}.IsExpanded"/>, and returns each visible node paired with its
    /// indentation depth.</summary>
    public IReadOnlyList<(TreeNode<T> Node, int Depth)> Flatten()
    {
        var result = new List<(TreeNode<T>, int)>();
        void Walk(IReadOnlyList<TreeNode<T>> nodes, int depth) { foreach (var n in nodes) { result.Add((n, depth)); if (n.IsExpanded && n.Children is not null) Walk(n.Children, depth + 1); } }
        Walk(Roots, 0);
        return result;
    }

    /// <summary>Draws one indented line per row from <see cref="Flatten"/>, up to as many rows as fit in
    /// <paramref name="area"/>, highlighting <see cref="ActiveIndex"/>. <see cref="Flatten"/> always walks
    /// every currently-expanded node in one eager pass - there is no lazy per-row fetch for a 2-row
    /// overscan to save here, unlike the <see cref="IItemSource{T}"/>-backed widgets above - so
    /// <see cref="Virtualization.VirtualRange"/> is applied only for contract consistency: it bounds how
    /// many of the already-flattened rows are considered, which is identical to <paramref name="area"/>'s
    /// height whenever the tree has at least that many visible rows.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var flat = Flatten();
        var (_, overscanEnd) = Virtualization.VirtualRange(0, area.Height, flat.Count);
        for (var i = 0; i < area.Height && i < overscanEnd; i++)
        {
            var (node, depth) = flat[i];
            var glyph = node.HasChildren ? (node.IsExpanded ? "▾ " : "▸ ") : "  ";
            var style = i == ActiveIndex ? Style.Default with { Decorations = TextDecorations.Reverse } : Style.Default;
            buffer.PutText(new Point(area.X, area.Y + i), new string(' ', depth * 2) + glyph + Format(node.Value), style);
        }
    }
}

/// <summary>A tab strip (one row) plus a single active-content pane; non-active children are arranged to
/// zero size so only the active pane draws/participates in layout.</summary>
public sealed class Tabs : Control
{
    /// <summary>Tab labels, one per pane, drawn as the tab strip.</summary>
    public IReadOnlyList<string> Titles { get; init; } = [];
    /// <summary>Index of the active tab/pane. Raises <see cref="ActiveIndexChanged"/> when it changes.</summary>
    public int ActiveIndex { get => _activeIndex; set { if (_activeIndex == value) return; _activeIndex = value; Invalidate(); ActiveIndexChanged?.Invoke(value); } }
    private int _activeIndex;
    /// <summary>Raised when <see cref="ActiveIndex"/> changes, with the new value.</summary>
    public event Action<int>? ActiveIndexChanged;
    /// <summary>Binds <see cref="ActiveIndex"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<Tabs, int> ActiveIndexProperty = new(static (c, v) => c.ActiveIndex = v, static c => c.ActiveIndex, static (c, h) => c.ActiveIndexChanged += h, static (c, h) => c.ActiveIndexChanged -= h);
    /// <summary>Makes the tab strip a Tab stop, so Left/Right switch panes even when the active pane has no
    /// focusable control of its own.</summary>
    public Tabs() => Focusable = true;
    /// <summary>Reserves one row for the tab strip, plus the active child's desired size when
    /// <see cref="ActiveIndex"/> is in range.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        if (ActiveIndex < 0 || ActiveIndex >= Children.Count) return new DesiredSize(available.MaxWidth ?? 0, 1);
        var content = Children[ActiveIndex].Measure(available);
        return new DesiredSize(content.Width, content.Height + 1);
    }
    /// <summary>Arranges only the active child into the row below the tab strip. Every other child
    /// collapses to zero size and is marked not <see cref="Control.IsVisible"/>, so focus traversal
    /// never lands on a control in a pane that is not shown.</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var contentArea = new Rect(bounds.X, bounds.Y + 1, bounds.Width, Math.Max(0, bounds.Height - 1));
        for (var i = 0; i < Children.Count; i++)
        {
            var active = i == ActiveIndex;
            Children[i].IsVisible = active;
            Children[i].Arrange(active ? contentArea : new Rect(bounds.X, bounds.Y, 0, 0));
        }
    }
    /// <summary>Draws the tab strip, bolding and underlining the active tab's label (in reverse video
    /// while the strip itself has focus).</summary>
    protected override void RenderCore(Frame frame)
    {
        var focused = Application?.FocusedControl == this;
        var x = Bounds.X;
        for (var i = 0; i < Titles.Count && x < Bounds.Right; i++)
        {
            var label = $" {Titles[i]} ";
            var style = ThemeStyle(ThemeToken.Text);
            if (i == ActiveIndex)
            {
                style = ThemeStyle(ThemeToken.Accent);
                style = style with { Decorations = style.Decorations | TextDecorations.Bold | TextDecorations.Underline };
                if (focused) { var focusStyle = ThemeStyle(ThemeToken.Focus, style); style = focusStyle with { Decorations = focusStyle.Decorations | style.Decorations }; }
            }
            frame.Render(new Text(label, style), new Rect(x, Bounds.Y, label.Length, 1));
            x += label.Length;
        }
    }
    /// <summary>Left/Right cycle <see cref="ActiveIndex"/>, wrapping at the ends.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || Titles.Count == 0) return false;
        if (e.Key == Key.Left) { ActiveIndex = (ActiveIndex - 1 + Titles.Count) % Titles.Count; Invalidate(); return true; }
        if (e.Key == Key.Right) { ActiveIndex = (ActiveIndex + 1) % Titles.Count; Invalidate(); return true; }
        return false;
    }
}

/// <summary>Three-state checkbox: Enter or Space cycles <see cref="IsChecked"/> through checked,
/// unchecked, and indeterminate (null).</summary>
public class CheckBox : Control
{
    /// <summary>Checked, unchecked, or indeterminate (null) state, drawn as x, space, or ~. Raises <see cref="IsCheckedChanged"/> when it changes.</summary>
    public bool? IsChecked { get => _isChecked; set { if (_isChecked == value) return; _isChecked = value; Invalidate(); IsCheckedChanged?.Invoke(value); } }
    private bool? _isChecked;
    /// <summary>Raised when <see cref="IsChecked"/> changes, with the new value.</summary>
    public event Action<bool?>? IsCheckedChanged;
    /// <summary>Binds <see cref="IsChecked"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<CheckBox, bool?> IsCheckedProperty = new(static (c, v) => c.IsChecked = v, static c => c.IsChecked, static (c, h) => c.IsCheckedChanged += h, static (c, h) => c.IsCheckedChanged -= h);
    /// <summary>Label drawn after the checkbox glyph.</summary>
    public string Text { get; set; } = string.Empty;
    /// <summary>Binds <see cref="Text"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly BindableProperty<CheckBox, string> TextProperty = new(static (c, v) => c.Text = v);
    /// <summary>Makes the checkbox focusable.</summary>
    public CheckBox() => Focusable = true;
    /// <summary>Reserves enough width for the glyph plus <see cref="Text"/>.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(Text.Length + 4, 1);
    /// <summary>Draws the checkbox glyph followed by <see cref="Text"/>.</summary>
    protected override void RenderCore(Frame frame) => frame.Render(new Text($"[{(IsChecked is null ? "~" : IsChecked.Value ? "x" : " ")}] {Text}"), Bounds);
    /// <summary>Enter or Space cycles <see cref="IsChecked"/> (null -&gt; true -&gt; false -&gt; null).</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (!IsActivationKey(e)) return false;
        IsChecked = IsChecked switch { null => true, true => false, false => null };
        Invalidate();
        return true;
    }
}
/// <summary>Single-selection list of radio options: Up/Down move <see cref="SelectedIndex"/>, wrapping
/// at the ends.</summary>
public class RadioGroup<T> : Control
{
    /// <summary>The selectable options.</summary>
    public IReadOnlyList<T> Items { get; init; } = [];
    /// <summary>Index of the selected option within <see cref="Items"/>, or -1 for none. Raises <see cref="SelectedIndexChanged"/> when it changes.</summary>
    public int SelectedIndex { get => _selectedIndex; set { if (_selectedIndex == value) return; _selectedIndex = value; Invalidate(); SelectedIndexChanged?.Invoke(value); } }
    private int _selectedIndex = -1;
    /// <summary>Raised when <see cref="SelectedIndex"/> changes, with the new value.</summary>
    public event Action<int>? SelectedIndexChanged;
    /// <summary>Binds <see cref="SelectedIndex"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<RadioGroup<T>, int> SelectedIndexProperty = new(static (c, v) => c.SelectedIndex = v, static c => c.SelectedIndex, static (c, h) => c.SelectedIndexChanged += h, static (c, h) => c.SelectedIndexChanged -= h);
    /// <summary>Projects an item to its displayed text; defaults to <see cref="object.ToString"/>.</summary>
    public Func<T, string> Format { get; init; } = x => x?.ToString() ?? string.Empty;
    /// <summary>Makes the group focusable.</summary>
    public RadioGroup() => Focusable = true;
    /// <summary>Reserves one row per item.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 0, Items.Count);
    /// <summary>Draws each item with a filled/empty bullet, bolding the selected row.</summary>
    protected override void RenderCore(Frame frame)
    {
        for (var i = 0; i < Items.Count && i < Bounds.Height; i++)
        {
            var style = i == SelectedIndex ? ThemeStyle(ThemeToken.Accent) : ThemeStyle(ThemeToken.Text);
            frame.Render(new Text($"({(i == SelectedIndex ? "•" : " ")}) {Format(Items[i])}", style), new Rect(Bounds.X, Bounds.Y + i, Bounds.Width, 1));
        }
    }
    /// <summary>Up/Down move <see cref="SelectedIndex"/>, wrapping at the ends.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || Items.Count == 0) return false;
        if (e.Key == Key.Up) { SelectedIndex = Math.Max(0, SelectedIndex <= 0 ? Items.Count - 1 : SelectedIndex - 1); Invalidate(); return true; }
        if (e.Key == Key.Down) { SelectedIndex = (SelectedIndex + 1) % Items.Count; Invalidate(); return true; }
        return false;
    }
}
/// <summary>On/off switch: a <see cref="CheckBox"/> variant restricted to two states, never
/// indeterminate.</summary>
public class ToggleSwitch : CheckBox
{
    /// <summary>Draws an on/off pill glyph followed by <see cref="CheckBox.Text"/>.</summary>
    protected override void RenderCore(Frame frame) => frame.Render(new Text($"{(IsChecked == true ? "[◉ on ]" : "[ off◯]")} {Text}"), Bounds);
    /// <summary>Enter or Space toggles <see cref="CheckBox.IsChecked"/> between true and false.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (!IsActivationKey(e)) return false;
        IsChecked = IsChecked != true;
        Invalidate();
        return true;
    }
}
/// <summary>Horizontal value slider: Left/Right adjust <see cref="Value"/> by <see cref="Step"/> within
/// [<see cref="Minimum"/>, <see cref="Maximum"/>], drawn as a track with a single handle glyph.</summary>
public class Slider : Control
{
    /// <summary>The current value, clamped to [<see cref="Minimum"/>, <see cref="Maximum"/>]. Raises <see cref="ValueChanged"/> when it changes.</summary>
    public double Value { get => _value; set { if (_value.Equals(value)) return; _value = value; Invalidate(); ValueChanged?.Invoke(value); } }
    private double _value;
    /// <summary>Raised when <see cref="Value"/> changes, with the new value.</summary>
    public event Action<double>? ValueChanged;
    /// <summary>Binds <see cref="Value"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<Slider, double> ValueProperty = new(static (c, v) => c.Value = v, static c => c.Value, static (c, h) => c.ValueChanged += h, static (c, h) => c.ValueChanged -= h);
    /// <summary>Lower bound of <see cref="Value"/>.</summary>
    public double Minimum { get; init; }
    /// <summary>Upper bound of <see cref="Value"/>.</summary>
    public double Maximum { get; init; } = 1;
    /// <summary>Amount <see cref="Value"/> changes per Left/Right key press.</summary>
    public double Step { get; init; } = 0.1;
    /// <summary>Makes the slider focusable.</summary>
    public Slider() => Focusable = true;
    /// <summary>Reserves the available width, or 10 cells if unconstrained, and one row.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 10, 1);
    /// <summary>Draws the track: <c>█</c> in the <see cref="ThemeToken.Accent"/> style up to the value, a reversed cell at
    /// the value (the thumb), then <c>░</c> in the <see cref="ThemeToken.TextMuted"/> style for the rest of the range.</summary>
    protected override void RenderCore(Frame frame)
    {
        var width = Math.Max(1, Bounds.Width);
        var ratio = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
        var handle = (int)Math.Round(ratio * (width - 1));
        var filled = ThemeStyle(ThemeToken.Accent);
        var thumb = filled with { Decorations = filled.Decorations | TextDecorations.Reverse };
        var empty = ThemeStyle(ThemeToken.TextMuted);
        for (var i = 0; i < width; i++)
            frame.Render(new Text(i <= handle ? "█" : "░", i < handle ? filled : i == handle ? thumb : empty), new Rect(Bounds.X + i, Bounds.Y, 1, 1));
    }
    /// <summary>Left/Right decrease/increase <see cref="Value"/> by <see cref="Step"/>, clamped to
    /// [<see cref="Minimum"/>, <see cref="Maximum"/>].</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        if (e.Key == Key.Left) { Value = Math.Clamp(Value - Step, Minimum, Maximum); Invalidate(); return true; }
        if (e.Key == Key.Right) { Value = Math.Clamp(Value + Step, Minimum, Maximum); Invalidate(); return true; }
        return false;
    }
}
/// <summary>A <see cref="TextInput"/> that additionally tracks the entered text as a parsed
/// <see cref="decimal"/>.</summary>
public class NumericInput : TextInput
{
    /// <summary>The parsed numeric value; not derived automatically from <see cref="TextInput.Text"/> -
    /// the owner parses/assigns it (e.g. from a <see cref="Field.Validator"/>).</summary>
    public decimal? Number { get; set; }
}
/// <summary>A labeled input with validation: draws <see cref="Label"/>, then <see cref="Input"/>, then
/// any <see cref="Message"/> from the last <see cref="Validate"/>/<see cref="ValidateAsync"/> call.</summary>
public class Field : Control
{
    /// <summary>Text shown above <see cref="Input"/>, or null to omit the label row.</summary>
    public string? Label { get; init; }
    /// <summary>The control being validated; added as a child on mount.</summary>
    public Control? Input { get; init; }
    /// <summary>Synchronous validation over this field, invoked by <see cref="Validate"/>.</summary>
    public Func<Field, ValidationMessage?>? Validator { get; init; }
    /// <summary>Asynchronous validation over this field, invoked by <see cref="ValidateAsync"/> when set;
    /// otherwise <see cref="ValidateAsync"/> falls back to <see cref="Validate"/>.</summary>
    public AsyncValidator<Field>? AsyncValidator { get; init; }
    /// <summary>Result of the most recent validation, or null if the field is currently valid.</summary>
    public ValidationMessage? Message { get; private set; }
    private int _validationGeneration;

    /// <summary>Adds <see cref="Input"/> as a child, if set.</summary>
    protected override void OnMounted() { if (Input is not null) Add(Input); }
    /// <summary>Arranges <see cref="Input"/> below the label row (if any) and above the message row (if
    /// <see cref="Message"/> is set).</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var labelHeight = Label is null ? 0 : 1;
        Input?.Arrange(new Rect(bounds.X, bounds.Y + labelHeight, bounds.Width, Math.Max(0, bounds.Height - labelHeight - (Message is null ? 0 : 1))));
    }
    /// <summary>Draws <see cref="Label"/> (if set) and, below it, <see cref="Message"/> colored by its
    /// <see cref="ValidationSeverity"/>.</summary>
    protected override void RenderCore(Frame frame)
    {
        var y = Bounds.Y;
        if (Label is not null) { frame.Render(new Text(Label, ThemeStyle(ThemeToken.Text)), new Rect(Bounds.X, y, Bounds.Width, 1)); y++; }
        if (Message is { } m)
        {
            var style = m.Severity switch { ValidationSeverity.Error => ThemeStyle(ThemeToken.Error), ValidationSeverity.Warning => ThemeStyle(ThemeToken.Warning), _ => ThemeStyle(ThemeToken.Text) };
            frame.Render(new Text(m.Text, style), new Rect(Bounds.X, Bounds.Bottom - 1, Bounds.Width, 1));
        }
    }

    /// <summary>Runs validation outside Render. Async results are discarded if a
    /// newer Validate call started before they returned (generation-guarded).</summary>
    public void Validate()
    {
        Message = Validator?.Invoke(this);
        Invalidate();
    }
    /// <summary>Runs <see cref="AsyncValidator"/> (or <see cref="Validate"/> if none is set), discarding
    /// the result if a newer <see cref="ValidateAsync"/> call started before this one completed.</summary>
    public async ValueTask ValidateAsync(CancellationToken cancellationToken = default)
    {
        if (AsyncValidator is null) { Validate(); return; }
        var generation = ++_validationGeneration;
        var result = await AsyncValidator(this, cancellationToken).ConfigureAwait(false);
        if (generation != _validationGeneration) return;
        Message = result;
        Invalidate();
    }
}
/// <summary>Groups <see cref="Field"/> children; aggregates their validation via <see cref="ValidateAll"/>
/// and exposes the Submit/Cancel commands a host wires up.</summary>
public class Form : Control
{
    /// <summary>Command a host runs to submit the form.</summary>
    public Command? Submit { get; set; }
    /// <summary>Command a host runs to cancel the form.</summary>
    public Command? Cancel { get; set; }
    /// <summary>The <see cref="Field"/> children currently added to this form.</summary>
    public IEnumerable<Field> Fields => Children.OfType<Field>();
    /// <summary>Validates every Field synchronously and returns the accumulated error summary.</summary>
    public IReadOnlyList<ValidationMessage> ValidateAll()
    {
        var messages = new List<ValidationMessage>();
        foreach (var field in Fields) { field.Validate(); if (field.Message is { } m) messages.Add(m); }
        return messages;
    }
}
/// <summary>Grid layout: places children into <see cref="Rows"/> x <see cref="Columns"/> tracks,
/// explicitly via <see cref="SetPlacement"/> or, for unplaced children, auto-flowed row-major in child
/// order.</summary>
public class Grid : Control
{
    /// <summary>Row track sizes; defaults to a single Fill row.</summary>
    public IReadOnlyList<Constraint> Rows { get; init; } = [Constraint.Fill()];
    /// <summary>Column track sizes; defaults to a single Fill column.</summary>
    public IReadOnlyList<Constraint> Columns { get; init; } = [Constraint.Fill()];
    private readonly Dictionary<Control, (int Row, int Column, int RowSpan, int ColumnSpan)> _placement = [];

    /// <summary>Explicitly places a child at a track/span; unplaced children auto-flow row-major
    /// (wrapping to the next row once the column count is exhausted).</summary>
    public void SetPlacement(Control child, int row, int column, int rowSpan = 1, int columnSpan = 1)
    {
        if (row < 0 || column < 0 || rowSpan < 1 || columnSpan < 1) throw new ArgumentOutOfRangeException();
        _placement[child] = (row, column, rowSpan, columnSpan);
    }

    /// <summary>Splits bounds into <see cref="Rows"/> x <see cref="Columns"/> rectangles, then arranges
    /// each visible child into its placed (via <see cref="SetPlacement"/>) or auto-flowed track span.</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var rowCount = Math.Max(1, Rows.Count);
        var colCount = Math.Max(1, Columns.Count);
        Span<Rect> rowRects = rowCount <= 64 ? stackalloc Rect[rowCount] : new Rect[rowCount];
        Span<Rect> colRects = colCount <= 64 ? stackalloc Rect[colCount] : new Rect[colCount];
        Layout.Split(bounds, Axis.Vertical, Rows.Count > 0 ? [.. Rows] : [Constraint.Fill()], rowRects);
        Layout.Split(bounds, Axis.Horizontal, Columns.Count > 0 ? [.. Columns] : [Constraint.Fill()], colRects);
        var autoRow = 0; var autoCol = 0;
        var children = Children;
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (!child.IsVisible) continue;
            int row, col, rowSpan, colSpan;
            if (_placement.TryGetValue(child, out var p)) (row, col, rowSpan, colSpan) = p;
            else { row = autoRow; col = autoCol; rowSpan = 1; colSpan = 1; autoCol++; if (autoCol >= colCount) { autoCol = 0; autoRow++; } }
            row = Math.Clamp(row, 0, rowCount - 1); col = Math.Clamp(col, 0, colCount - 1);
            var rowEnd = Math.Min(rowCount, row + rowSpan) - 1;
            var colEnd = Math.Min(colCount, col + colSpan) - 1;
            var x = colRects[col].X; var y = rowRects[row].Y;
            var right = colRects[colEnd].X + colRects[colEnd].Width;
            var bottom = rowRects[rowEnd].Y + rowRects[rowEnd].Height;
            child.Arrange(new Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y)));
        }
    }
}

/// <summary>Stacks every visible child over the full bounds; later children paint over earlier ones
/// (Render order) and are hit-tested first (HitTest walks children in reverse), giving insertion-order
/// z-ordering without a separate z-index property.</summary>
public class Overlay : Control
{
    /// <summary>Measures every visible child against the same constraint and returns the largest
    /// width/height, filling the available size on constrained axes.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        double w = 0, h = 0;
        var children = Children;
        for (var i = 0; i < children.Count; i++) { if (!children[i].IsVisible) continue; var d = children[i].Measure(available); w = Math.Max(w, d.Width); h = Math.Max(h, d.Height); }
        return new DesiredSize(available.MaxWidth ?? w, available.MaxHeight ?? h);
    }
    /// <summary>Arranges every visible child over the full bounds.</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var children = Children;
        for (var i = 0; i < children.Count; i++) if (children[i].IsVisible) children[i].Arrange(bounds);
    }
}

/// <summary>Which edge of the remaining rectangle a <see cref="Dock"/> child is docked to.</summary>
public enum DockSide
{
    /// <summary>Docked to the top edge, taking the child's desired height.</summary>
    Top,
    /// <summary>Docked to the bottom edge, taking the child's desired height.</summary>
    Bottom,
    /// <summary>Docked to the left edge, taking the child's desired width.</summary>
    Left,
    /// <summary>Docked to the right edge, taking the child's desired width.</summary>
    Right,
    /// <summary>Receives whatever rectangle remains after every other side is docked.</summary>
    Fill
}

/// <summary>Docks children to an edge in child order, shrinking the remaining rectangle each time; the
/// last (or only explicitly-Fill) child receives whatever rectangle remains.</summary>
public class Dock : Control
{
    private readonly Dictionary<Control, DockSide> _sides = [];
    /// <summary>Assigns which edge <paramref name="child"/> docks to; a child with no assigned side
    /// defaults to <see cref="DockSide.Fill"/>.</summary>
    public void SetSide(Control child, DockSide side) => _sides[child] = side;

    /// <summary>Docks each visible child to its assigned side in child order, shrinking the remaining
    /// rectangle each time, then arranges the fill child (see class summary) into whatever remains.</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var remaining = bounds;
        var children = Children;
        Control? fillChild = null;
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (!child.IsVisible) continue;
            var side = _sides.TryGetValue(child, out var s) ? s : DockSide.Fill;
            if (side == DockSide.Fill) { fillChild = child; continue; }
            var isVertical = side is DockSide.Top or DockSide.Bottom;
            var explicitLength = isVertical ? child.LayoutStyle.Height : child.LayoutStyle.Width;
            var desired = explicitLength is { } len ? new DesiredSize(isVertical ? remaining.Width : len, isVertical ? len : remaining.Height) : child.Measure(new MeasureConstraint(remaining.Width, remaining.Height));
            switch (side)
            {
                case DockSide.Top:
                    var h = (int)Math.Clamp(Math.Ceiling(desired.Height), 0, remaining.Height);
                    child.Arrange(new Rect(remaining.X, remaining.Y, remaining.Width, h));
                    remaining = new Rect(remaining.X, remaining.Y + h, remaining.Width, remaining.Height - h);
                    break;
                case DockSide.Bottom:
                    var hb = (int)Math.Clamp(Math.Ceiling(desired.Height), 0, remaining.Height);
                    child.Arrange(new Rect(remaining.X, remaining.Y + remaining.Height - hb, remaining.Width, hb));
                    remaining = new Rect(remaining.X, remaining.Y, remaining.Width, remaining.Height - hb);
                    break;
                case DockSide.Left:
                    var w = (int)Math.Clamp(Math.Ceiling(desired.Width), 0, remaining.Width);
                    child.Arrange(new Rect(remaining.X, remaining.Y, w, remaining.Height));
                    remaining = new Rect(remaining.X + w, remaining.Y, remaining.Width - w, remaining.Height);
                    break;
                case DockSide.Right:
                    var wr = (int)Math.Clamp(Math.Ceiling(desired.Width), 0, remaining.Width);
                    child.Arrange(new Rect(remaining.X + remaining.Width - wr, remaining.Y, wr, remaining.Height));
                    remaining = new Rect(remaining.X, remaining.Y, remaining.Width - wr, remaining.Height);
                    break;
            }
        }
        fillChild?.Arrange(remaining);
    }
}

/// <summary>A scrollbar for a <see cref="ScrollState"/>: a track (<see cref="ThemeToken.ScrollbarTrack"/>) with a thumb (<see cref="ThemeToken.ScrollbarThumb"/>) whose length is the visible share of the content and whose
/// position follows the offset. Pressing on the thumb holds it where it was grabbed and dragging moves it; pressing on the track jumps the thumb under the pointer and goes on dragging from there. The drag continues
/// wherever the pointer goes until the button is released. A <see cref="ScrollView"/> can draw the same bar itself (<see cref="ScrollView.Scrollbar"/>); this control is for a bar laid out apart from the view.</summary>
public class Scrollbar : Control
{
    private int? _grab;

    /// <summary>The scroll state this scrollbar reflects and controls; a no-op while null.</summary>
    public ScrollState? Target { get; set; }
    /// <summary>Which axis of <see cref="Target"/> this scrollbar tracks.</summary>
    public Axis Axis { get; init; } = Axis.Vertical;
    /// <summary>Reserves a single-cell-thick track spanning the available length on the other axis.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => Axis == Axis.Vertical ? new(1, a.MaxHeight ?? 0) : new(a.MaxWidth ?? 0, 1);

    private ScrollbarGeometry? Geometry()
    {
        var length = Axis == Axis.Vertical ? Bounds.Height : Bounds.Width;
        if (length <= 0 || Target is null) return null;
        var content = Axis == Axis.Vertical ? Target.ContentExtent.Height : Target.ContentExtent.Width;
        var viewport = Axis == Axis.Vertical ? Target.ViewportExtent.Height : Target.ViewportExtent.Width;
        var offset = Axis == Axis.Vertical ? Target.Offset.Y : Target.Offset.X;
        return ScrollbarGeometry.Compute(length, viewport, content, offset);
    }

    /// <summary>Draws a full-length track with a thumb sized and positioned from <see cref="Target"/>'s
    /// content and viewport extents.</summary>
    protected override void RenderCore(Frame frame)
    {
        if (Geometry() is not { } geometry) return;
        var track = new Cell("░", 1, ThemeStyle(ThemeToken.ScrollbarTrack));
        var thumb = new Cell("█", 1, ThemeStyle(ThemeToken.ScrollbarThumb));
        var buffer = frame.Buffer;
        for (var i = 0; i < geometry.TrackLength; i++)
            buffer.SetCell(Axis == Axis.Vertical ? Bounds.X : Bounds.X + i, Axis == Axis.Vertical ? Bounds.Y + i : Bounds.Y, geometry.IsOnThumb(i) ? thumb : track);
    }

    private void ScrollToOffset(int offset)
    {
        Target!.ScrollTo(Axis == Axis.Vertical ? new Point(Target.Offset.X, offset) : new Point(offset, Target.Offset.Y));
        Invalidate();
    }

    /// <summary>A left press grabs the thumb (or jumps it under the pointer, from the track); a drag or move while grabbed scrolls <see cref="Target"/> so the grabbed cell follows the pointer; the release lets go.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (Target is null || Geometry() is not { } geometry) return false;
        var position = Axis == Axis.Vertical ? e.Position.Y - Bounds.Y : e.Position.X - Bounds.X;
        if (e.Action == MouseAction.Press && e.Button == MouseButton.Left)
        {
            var grab = geometry.GrabFor(position);
            _grab = grab;
            if (!geometry.IsOnThumb(position)) ScrollToOffset(geometry.OffsetFor(position, grab));
            CapturePointer();
            return true;
        }
        if (_grab is not { } held) return false;
        if (e.Action is MouseAction.Drag or MouseAction.Move) ScrollToOffset(geometry.OffsetFor(position, held));
        else if (e.Action == MouseAction.Release) { _grab = null; ReleasePointer(); }
        return true;
    }
}

/// <summary>Renders itself as a drag bar and reports drag deltas; the owning layout (a Grid/Row/Column
/// composed by the caller) is responsible for turning a delta into a change to existing track state, so the
/// splitter needs no separate geometry system of its own.</summary>
public class Splitter : Control
{
    /// <summary>Orientation of the divided panes: Horizontal draws a vertical bar and reports horizontal
    /// drag deltas; Vertical draws a horizontal bar and reports vertical drag deltas.</summary>
    public Axis Axis { get; init; }
    /// <summary>Raised on each drag with the delta, in cells along <see cref="Axis"/>, since the previous
    /// event; the owning layout applies it to track sizes - this control only reports the gesture.</summary>
    public event Action<int>? Dragged;
    private int _lastDragCoordinate;
    private bool _dragging;
    /// <summary>Reserves a single-cell-thick bar spanning the available length on the other axis.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => Axis == Axis.Horizontal ? new(1, a.MaxHeight ?? 0) : new(a.MaxWidth ?? 0, 1);
    /// <summary>Fills the bar with a vertical or horizontal line glyph matching <see cref="Axis"/>.</summary>
    protected override void RenderCore(Frame frame) => frame.Render(new Fill { Cell = new Cell(Axis == Axis.Horizontal ? "│" : "─", 1, Style.Default) }, Bounds);
    /// <summary>Tracks a press-drag-release gesture along <see cref="Axis"/>, raising <see cref="Dragged"/>
    /// with the delta since the last event.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        var coordinate = Axis == Axis.Horizontal ? e.Position.X : e.Position.Y;
        if (e.Action == MouseAction.Press) { _dragging = true; _lastDragCoordinate = coordinate; return true; }
        if (e.Action == MouseAction.Drag && _dragging) { Dragged?.Invoke(coordinate - _lastDragCoordinate); _lastDragCoordinate = coordinate; return true; }
        if (e.Action == MouseAction.Release) { _dragging = false; return true; }
        return false;
    }
}

/// <summary>One entry of a <see cref="MenuBar"/>.</summary>
/// <param name="Text">Label drawn for the entry.</param>
/// <param name="Command">Command run when the entry is activated, if any.</param>
/// <param name="Children">Submenu entries, if any.</param>
public sealed record MenuItem(string Text, Command? Command = null, IReadOnlyList<MenuItem>? Children = null);
/// <summary>Horizontal menu strip: Left/Right move <see cref="ActiveIndex"/>, Enter runs the active
/// item's <see cref="MenuItem.Command"/>.</summary>
public class MenuBar : Control
{
    /// <summary>Top-level menu entries, drawn left to right.</summary>
    public IReadOnlyList<MenuItem> Items { get; init; } = [];
    /// <summary>Index of the highlighted entry within <see cref="Items"/>, or -1 for none.</summary>
    public int ActiveIndex { get; set; } = -1;
    /// <summary>Reserves the available width and one row.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 0, 1);
    /// <summary>Draws each item's label, highlighting <see cref="ActiveIndex"/> in reverse video.</summary>
    protected override void RenderCore(Frame frame)
    {
        var x = Bounds.X;
        for (var i = 0; i < Items.Count && x < Bounds.Right; i++)
        {
            var label = $" {Items[i].Text} ";
            var style = i == ActiveIndex ? ThemeStyle(ThemeToken.Selection) : ThemeStyle(ThemeToken.Text);
            frame.Render(new Text(label, style), new Rect(x, Bounds.Y, label.Length, 1));
            x += label.Length;
        }
    }
    /// <summary>Left/Right move <see cref="ActiveIndex"/>, wrapping at the ends. Enter (or Down) on an entry with <see cref="MenuItem.Children"/> opens them as a
    /// <see cref="ContextMenu"/> below it; Enter on an entry without children runs its command.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || Items.Count == 0) return false;
        if (e.Key == Key.Left) { ActiveIndex = ActiveIndex <= 0 ? Items.Count - 1 : ActiveIndex - 1; Invalidate(); return true; }
        if (e.Key == Key.Right) { ActiveIndex = (ActiveIndex + 1) % Items.Count; Invalidate(); return true; }
        if (e.Key == Key.Enter && ActiveIndex >= 0) { Open(ActiveIndex); return true; }
        if (e.Key == Key.Down && ActiveIndex >= 0 && Items[ActiveIndex].Children is { Count: > 0 }) { Open(ActiveIndex); return true; }
        return false;
    }
    /// <summary>A left press on an entry highlights it and opens its submenu, or runs its command when it has none.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left || e.Position.Y != Bounds.Y) return false;
        var x = Bounds.X;
        for (var i = 0; i < Items.Count; i++)
        {
            var width = Items[i].Text.Length + 2;
            if (e.Position.X >= x && e.Position.X < x + width) { ActiveIndex = i; Invalidate(); Open(i); return true; }
            x += width;
        }
        return false;
    }
    private void Open(int index)
    {
        var item = Items[index];
        if (item.Children is { Count: > 0 })
        {
            var x = Bounds.X;
            for (var i = 0; i < index; i++) x += Items[i].Text.Length + 2;
            ContextMenu.ShowBelow(Application, new Rect(x, Bounds.Y, item.Text.Length + 2, 1), item.Children);
        }
        else _ = item.Command?.TryExecuteAsync();
    }
}
/// <summary>A bordered panel that, when <see cref="IsModal"/>, pushes/pops itself as the application's
/// modal input scope on mount/unmount.</summary>
public class Dialog : Control
{
    /// <summary>When true, input outside this control's subtree is blocked while it is mounted (see
    /// <see cref="Application.PushModalScope"/>).</summary>
    public bool IsModal { get; set; }
    /// <summary>Text shown in the dialog's border.</summary>
    public StyledText? Title { get; init; }
    /// <summary>Pushes this control as the current modal scope, if <see cref="IsModal"/>.</summary>
    protected override void OnMounted() { if (IsModal) Application.PushModalScope(this); }
    /// <summary>Pops the modal scope pushed by <see cref="OnMounted"/>, if <see cref="IsModal"/>.</summary>
    protected override void OnUnmounted() { if (IsModal) Application.PopModalScope(); }
    /// <summary>Draws a rounded-border block titled <see cref="Title"/>.</summary>
    protected override void RenderCore(Frame frame) => frame.Render(new Block(ThemeStyle(IsFocusWithin ? ThemeToken.BorderFocused : ThemeToken.Border)) { Title = Title, Border = BorderStyle.Rounded }, Bounds);
}
/// <summary>An anchored floating panel drawn within its own arranged Bounds (position it via an owning
/// Overlay). Dismiss-on-outside-click is the hosting Overlay/Application's concern (it owns hit-testing
/// across the whole tree), not this control's.</summary>
public class Popover : Control
{
    /// <summary>Whether the popover currently draws; <see cref="RenderCore"/> is a no-op while false.</summary>
    public bool IsOpen { get; set; } = true;
    /// <summary>Draws a plain-bordered panel when <see cref="IsOpen"/>.</summary>
    protected override void RenderCore(Frame frame) { if (IsOpen) frame.Render(new Block(ThemeStyle(IsFocusWithin ? ThemeToken.BorderFocused : ThemeToken.Border)) { Border = BorderStyle.Plain }, Bounds); }
}
/// <summary>A single-line hint shown in reverse video while its target is hovered or focused.</summary>
public class Tooltip : Control
{
    private Application? _owner;
    private bool _manualOpen, _automaticOpen;
    private string _text = string.Empty;
    private TextLayout _layout = new(string.Empty, widths: TextCellMetrics.DefaultWidths);
    /// <summary>The hint text.</summary>
    public string Text
    {
        get => _text;
        set { ArgumentNullException.ThrowIfNull(value); if (_text == value) return; _text = value; _layout = new TextLayout(value, widths: TextCellMetrics.DefaultWidths); Invalidate(); }
    }
    /// <summary>The control whose hover or keyboard-focus state opens this tooltip automatically.</summary>
    public Control? Target { get; init; }
    /// <summary>Whether the tooltip is open manually or because its target is active.</summary>
    public bool IsOpen
    {
        get => _manualOpen || _automaticOpen;
        set { if (_manualOpen == value) return; _manualOpen = value; SynchroniseVisibility(); }
    }
    /// <summary>Creates a passive, non-focusable tooltip which starts closed.</summary>
    public Tooltip() { IsVisible = false; IsHitTestVisible = false; Focusable = false; }
    /// <summary>Subscribes to application interaction changes and computes initial visibility.</summary>
    protected override void OnMounted()
    {
        _owner = Application;
        _owner.InteractionStateChanged += UpdateAutomaticVisibility;
        UpdateAutomaticVisibility();
    }
    /// <summary>Unsubscribes and clears automatic visibility when detached.</summary>
    protected override void OnUnmounted()
    {
        if (_owner is { } owner) owner.InteractionStateChanged -= UpdateAutomaticVisibility;
        _owner = null;
        _automaticOpen = false;
        SynchroniseVisibility();
    }
    private void UpdateAutomaticVisibility()
    {
        var active = false;
        var target = Target;
        var owner = _owner;
        if (target is not null && owner is not null && target.IsAttachedTo(owner) && owner.IsTerminalFocused)
        {
            var valid = true;
            for (Control? current = target; current is not null; current = current.Parent)
            {
                if (!current.IsAttachedTo(owner) || !current.IsVisible || !current.IsEnabled) { valid = false; break; }
            }
            if (valid)
            {
                active = target.IsPointerOver;
                for (var current = owner.FocusedControl; !active && current is not null; current = current.Parent)
                    active = ReferenceEquals(current, target);
            }
        }
        if (_automaticOpen == active) return;
        _automaticOpen = active;
        SynchroniseVisibility();
    }
    private void SynchroniseVisibility()
    {
        var open = IsOpen;
        if (IsVisible != open) IsVisible = open;
    }
    /// <summary>Measures open text in display cells, capped by the available area; a closed tooltip takes no space.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        if (!IsOpen) return new(0, 0);
        var width = _layout.DisplayWidth;
        return new(Math.Min(available.MaxWidth ?? width, width), Math.Min(available.MaxHeight ?? 1, 1));
    }
    /// <summary>Paints the open hint in reverse video, clipped to this control's arranged bounds.</summary>
    protected override void RenderCore(Frame frame)
    {
        if (IsOpen) frame.Buffer.PutTextLine(new Rect(Bounds.X, Bounds.Y, Bounds.Width, Math.Min(1, Bounds.Height)), Text.AsSpan(), ThemeStyle(ThemeToken.Overlay));
    }
}
/// <summary>A single-row strip of <see cref="Segments"/> joined by a vertical-bar separator.</summary>
public class StatusBar : Control
{
    /// <summary>Text segments drawn left to right, separated by " │ ".</summary>
    public IReadOnlyList<string> Segments { get; init; } = [];
    /// <summary>Reserves the available width and one row.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(a.MaxWidth ?? 0, 1);
    /// <summary>Draws <see cref="Segments"/> joined by " │ ".</summary>
    protected override void RenderCore(Frame frame) => frame.Render(new Text(string.Join(" │ ", Segments)), Bounds);
}
/// <summary>A filterable command list; <see cref="Query"/> narrows <see cref="Commands"/> to those whose
/// <see cref="Command.DisplayName"/> matches it with <see cref="Fuzzy.Filter"/> (pi's fuzzy scoring), best match first, as the user types.</summary>
public class CommandPalette : Control
{
    /// <summary>The full, unfiltered command list.</summary>
    public IReadOnlyList<Command> Commands { get; init; } = [];
    /// <summary>Current filter text, matched with <see cref="Fuzzy.Filter"/> against each command's
    /// <see cref="Command.DisplayName"/>: case-insensitive, with whitespace-separated tokens that must all match.</summary>
    public string Query { get; set; } = string.Empty;
    /// <summary>Index of the highlighted command within <see cref="FilteredCommands"/>.</summary>
    public int ActiveIndex { get; set; }
    /// <summary>Commands from <see cref="Commands"/> whose display name matches <see cref="Query"/>, ordered by
    /// <see cref="Fuzzy"/> score (lower is better) then by original <see cref="Commands"/> order on a tie, or all of
    /// <see cref="Commands"/> unfiltered when <see cref="Query"/> is empty. A new list is built on each access.</summary>
    public IReadOnlyList<Command> FilteredCommands => Fuzzy.Filter(Commands, Query, static c => c.DisplayName);
    /// <summary>Draws the query line, then one row per <see cref="FilteredCommands"/> entry, highlighting
    /// <see cref="ActiveIndex"/>.</summary>
    protected override void RenderCore(Frame frame)
    {
        var filtered = FilteredCommands;
        frame.Render(new Text("> " + Query, ThemeStyle(ThemeToken.Text)), new Rect(Bounds.X, Bounds.Y, Bounds.Width, 1));
        for (var i = 0; i < filtered.Count && i + 1 < Bounds.Height; i++)
        {
            var style = i == ActiveIndex ? ThemeStyle(ThemeToken.Selection) : ThemeStyle(ThemeToken.Text);
            frame.Render(new Text(filtered[i].DisplayName, style), new Rect(Bounds.X, Bounds.Y + 1 + i, Bounds.Width, 1));
        }
    }
    /// <summary>Up/Down move <see cref="ActiveIndex"/>, Enter runs the active command, Backspace edits
    /// <see cref="Query"/>, and printable characters append to it; every query edit resets
    /// <see cref="ActiveIndex"/> to 0.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var filtered = FilteredCommands;
        if (e.Key == Key.Down) { ActiveIndex = filtered.Count == 0 ? 0 : (ActiveIndex + 1) % filtered.Count; Invalidate(); return true; }
        if (e.Key == Key.Up) { ActiveIndex = filtered.Count == 0 ? 0 : (ActiveIndex - 1 + filtered.Count) % filtered.Count; Invalidate(); return true; }
        if (e.Key == Key.Enter && ActiveIndex < filtered.Count) { _ = filtered[ActiveIndex].TryExecuteAsync(); return true; }
        if (e.Key == Key.Backspace) { if (Query.Length > 0) Query = Query[..^1]; ActiveIndex = 0; Invalidate(); return true; }
        if (e.Key == Key.Character && e.Text is { Length: > 0 }) { Query += e.Text; ActiveIndex = 0; Invalidate(); return true; }
        return false;
    }
}
/// <summary>A single-row, keyboard and pointer navigable path of <see cref="Segments"/>.</summary>
public class Breadcrumb : Control
{
    private int _activeIndex;
    private int _horizontalOffset;
    /// <summary>Path segments drawn left to right, separated by " › ".</summary>
    public IReadOnlyList<string> Segments { get; init; } = [];
    /// <summary>Index of the selected segment, clamped to the current path, or -1 for an empty path.</summary>
    public int ActiveIndex
    {
        get => Segments.Count == 0 ? -1 : Math.Clamp(_activeIndex, 0, Segments.Count - 1);
        set
        {
            var index = Segments.Count == 0 ? -1 : Math.Clamp(value, 0, Segments.Count - 1);
            if (_activeIndex == index) return;
            _activeIndex = index;
            EnsureActiveVisible(index);
            Invalidate();
        }
    }
    /// <summary>Raised when the selected path segment is activated.</summary>
    public event Action<int>? SegmentInvoked;
    /// <summary>Creates one focus stop for the entire path.</summary>
    public Breadcrumb() => Focusable = true;
    /// <summary>Reserves the available width and one row.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, 1);
    /// <summary>Draws visible path spans in display cells, scrolling the active segment into view.</summary>
    protected override void RenderCore(Frame frame)
    {
        var count = Segments.Count;
        if (count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var active = ActiveIndex;
        EnsureActiveVisible(active);

        var buffer = frame.Buffer;
        var pathColumn = 0;
        for (var i = 0; i < count; i++)
        {
            var label = Segments[i];
            var labelWidth = MeasureLabel(label.AsSpan());
            var start = pathColumn;
            var end = start + labelWidth;
            var visibleStart = Math.Max(start, _horizontalOffset);
            var visibleEnd = Math.Min(end, _horizontalOffset + Bounds.Width);
            if (visibleEnd > visibleStart)
            {
                var style = ThemeStyle(ThemeToken.Text);
                if (i == active)
                {
                    style = ThemeStyle(ThemeToken.Selection);
                    if (IsAttached && ReferenceEquals(Application.FocusedControl, this)) style = style with { Decorations = style.Decorations | TextDecorations.Underline };
                }
                buffer.PutTextLine(new Rect(Bounds.X + visibleStart - _horizontalOffset, Bounds.Y, visibleEnd - visibleStart, 1), label.AsSpan(), style, horizontalOffset: visibleStart - start);
            }
            pathColumn = end;
            if (i + 1 < count)
            {
                var separatorStart = pathColumn;
                var separatorEnd = separatorStart + 3;
                var separatorVisibleStart = Math.Max(separatorStart, _horizontalOffset);
                var separatorVisibleEnd = Math.Min(separatorEnd, _horizontalOffset + Bounds.Width);
                if (separatorVisibleEnd > separatorVisibleStart)
                    buffer.PutTextLine(new Rect(Bounds.X + separatorVisibleStart - _horizontalOffset, Bounds.Y, separatorVisibleEnd - separatorVisibleStart, 1), " › ".AsSpan(), horizontalOffset: separatorVisibleStart - separatorStart);
                pathColumn = separatorEnd;
            }
        }
    }
    /// <summary>Moves the active segment with arrows/Home/End and invokes it on Enter.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        var count = Segments.Count;
        if (count == 0) return false;
        if (e.Action is not (KeyAction.Press or KeyAction.Repeat)) return false;
        var index = ActiveIndex;
        var next = e.Key switch
        {
            Key.Left => Math.Max(0, index - 1),
            Key.Right => Math.Min(count - 1, index + 1),
            Key.Home => 0,
            Key.End => count - 1,
            _ => -1,
        };
        if (next >= 0)
        {
            ActiveIndex = next;
            return true;
        }
        if (e.Action == KeyAction.Press && e.Key == Key.Enter)
        {
            SegmentInvoked?.Invoke(index);
            return true;
        }
        return false;
    }
    /// <summary>Selects and focuses a painted segment on left press, then invokes it on left release.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Release)) return false;
        var index = SegmentAt(e.Position.X - Bounds.X);
        if (index < 0) return false;
        ActiveIndex = index;
        if (IsAttached) Application.SetFocus(this);
        if (e.Action == MouseAction.Release) SegmentInvoked?.Invoke(index);
        return true;
    }
    private int SegmentAt(int viewportX)
    {
        if (Bounds.Width <= 0 || viewportX < 0 || viewportX >= Bounds.Width) return -1;
        var absoluteColumn = viewportX + _horizontalOffset;
        var pathColumn = 0;
        for (var i = 0; i < Segments.Count; i++)
        {
            var label = Segments[i].AsSpan();
            var column = pathColumn;
            foreach (var cluster in GraphemeSegmenter.Segment(label))
            {
                if (cluster == "\n") break;
                var width = cluster == "\t" ? 4 - (column - pathColumn) % 4 : cluster == "\r" ? 0 : TextCellMetrics.DefaultWidths.GetWidth(cluster.AsSpan());
                var clusterEnd = column + width;
                if (width > 0 && absoluteColumn >= column && absoluteColumn < clusterEnd)
                    return column >= _horizontalOffset && clusterEnd <= _horizontalOffset + Bounds.Width ? i : -1;
                column = clusterEnd;
            }
            pathColumn += MeasureLabel(label);
            if (i + 1 < Segments.Count) pathColumn += 3;
        }
        return -1;
    }
    private int GetTotalWidth()
    {
        var width = 0;
        for (var i = 0; i < Segments.Count; i++)
        {
            width += MeasureLabel(Segments[i].AsSpan());
            if (i + 1 < Segments.Count) width += 3;
        }
        return width;
    }
    private void GetLabelSpan(int index, out int start, out int end)
    {
        start = 0;
        for (var i = 0; i < index; i++) start += MeasureLabel(Segments[i].AsSpan()) + 3;
        end = start + MeasureLabel(Segments[index].AsSpan());
    }
    private void EnsureActiveVisible(int active)
    {
        if (Segments.Count == 0 || Bounds.Width <= 0) return;
        var totalWidth = GetTotalWidth();
        GetLabelSpan(active, out var activeStart, out var activeEnd);
        if (totalWidth <= Bounds.Width) _horizontalOffset = 0;
        else if (activeEnd - activeStart > Bounds.Width) _horizontalOffset = activeStart;
        else if (activeStart < _horizontalOffset) _horizontalOffset = activeStart;
        else if (activeEnd > _horizontalOffset + Bounds.Width) _horizontalOffset = activeEnd - Bounds.Width;
    }
    private static int MeasureLabel(ReadOnlySpan<char> label)
    {
        var column = 0;
        foreach (var cluster in GraphemeSegmenter.Segment(label))
        {
            if (cluster == "\n") break;
            if (cluster == "\t") column += 4 - column % 4;
            else if (cluster != "\r") column += TextCellMetrics.DefaultWidths.GetWidth(cluster.AsSpan());
        }
        return column;
    }
}
/// <summary>A <see cref="Gauge"/> with an optional text label drawn before the bar.</summary>
public class LineGauge : Gauge
{
    /// <summary>Text drawn before the bar, or null to draw only the bar (equivalent to the base
    /// <see cref="Gauge"/>).</summary>
    public string? Label { get; init; }
    /// <summary>Draws <see cref="Label"/> (if set) followed by the bar in the remaining width,
    /// delegating to the base <see cref="Gauge.Render"/>.</summary>
    public new void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (Label is not null) { buffer.PutText(new Point(area.X, area.Y), Label); base.Render(new Rect(area.X + Label.Length + 1, area.Y, Math.Max(0, area.Width - Label.Length - 1), area.Height), ref buffer); }
        else base.Render(area, ref buffer);
    }
}
/// <summary>Month calendar: shows the grid for <see cref="SelectedDate"/>'s month and highlights
/// <see cref="SelectedDate"/>; Left/Right/Up/Down move it by day/week.</summary>
public class Calendar : Control
{
    /// <summary>The highlighted date; also selects which month is displayed.</summary>
    public DateTime SelectedDate { get; set; } = DateTime.Today;
    /// <summary>Makes the calendar focusable.</summary>
    public Calendar() => Focusable = true;
    /// <summary>Fixed size: 21 columns by 8 rows.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(21, 8);
    /// <summary>Draws the month/year header, the weekday header, and one cell per day of
    /// <see cref="SelectedDate"/>'s month, highlighting <see cref="SelectedDate"/>.</summary>
    protected override void RenderCore(Frame frame)
    {
        var area = Bounds;
        var first = new DateTime(SelectedDate.Year, SelectedDate.Month, 1);
        frame.Render(new Text($"{first:MMMM yyyy}", ThemeStyle(ThemeToken.Title)), new Rect(area.X, area.Y, area.Width, 1));
        frame.Render(new Text("Su Mo Tu We Th Fr Sa", ThemeStyle(ThemeToken.TextMuted)), new Rect(area.X, area.Y + 1, area.Width, 1));
        var startCol = (int)first.DayOfWeek;
        var days = DateTime.DaysInMonth(SelectedDate.Year, SelectedDate.Month);
        for (var day = 1; day <= days; day++)
        {
            var cellIndex = startCol + day - 1;
            var row = cellIndex / 7; var col = cellIndex % 7;
            if (area.Y + 2 + row >= area.Bottom) break;
            var style = day == SelectedDate.Day ? ThemeStyle(ThemeToken.Selection) : ThemeStyle(ThemeToken.Text);
            frame.Render(new Text(day.ToString().PadLeft(2), style), new Rect(area.X + col * 3, area.Y + 2 + row, 2, 1));
        }
    }
    /// <summary>Left/Right move <see cref="SelectedDate"/> by one day, Up/Down by one week.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var delta = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -7, Key.Down => 7, _ => 0 };
        if (delta == 0) return false;
        SelectedDate = SelectedDate.AddDays(delta);
        Invalidate();
        return true;
    }
}

/// <summary>One named series drawn by <see cref="BarChart"/> or <see cref="Chart"/>.</summary>
/// <param name="Name">Series name, shown in the legend.</param>
/// <param name="Values">Data points; non-finite values are skipped as gaps rather than plotted.</param>
/// <param name="Style">Drawing style for this series' bars/line/points.</param>
public sealed record ChartSeries(string Name, IReadOnlyList<double> Values, Style Style = default);

/// <summary>Independent renderer from Sparkline: draws a Y axis with min/max tick labels, an X-axis
/// baseline, one vertical bar per value per series (grouped side by side), and a one-line legend.</summary>
public class BarChart : IWidget
{
    /// <summary>Series drawn as grouped vertical bars, one group per data-point index.</summary>
    public IReadOnlyList<ChartSeries> Series { get; init; } = [];
    /// <summary>How non-finite values in each series are treated.</summary>
    public NonFiniteValueMode NonFiniteMode { get; init; }
    /// <summary>Draws a Y-axis with min/max labels, one bar per series per point (grouped side by side),
    /// and a legend row; does nothing if there is no finite data or the area is smaller than 3x6.</summary>
    /// <exception cref="ArgumentException"><see cref="NonFiniteMode"/> is <see cref="NonFiniteValueMode.Reject"/> and a series in <see cref="Series"/> contains a non-finite value.</exception>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (Series.Count == 0 || area.Height < 3 || area.Width < 6) return;
        for (var s = 0; s < Series.Count; s++)
            ChartValueValidation.RejectNonFinite(NonFiniteMode, Series[s].Values, $"Series '{Series[s].Name}'", nameof(Series));
        var all = Series.SelectMany(s => s.Values).Where(double.IsFinite).ToArray();
        if (all.Length == 0) return;
        var max = Math.Max(1e-9, all.Max());
        var legendRow = area.Bottom - 1;
        var axisLabelWidth = 4;
        var plotArea = new Rect(area.X + axisLabelWidth, area.Y, Math.Max(0, area.Width - axisLabelWidth), Math.Max(0, area.Height - 2));
        buffer.PutText(new Point(area.X, plotArea.Y), max.ToString("F0").PadLeft(3));
        buffer.PutText(new Point(area.X, plotArea.Bottom - 1), "0".PadLeft(3));
        var pointCount = Series.Max(s => s.Values.Count);
        var groupWidth = Math.Max(1, plotArea.Width / Math.Max(1, pointCount));
        for (var p = 0; p < pointCount; p++)
        {
            for (var s = 0; s < Series.Count; s++)
            {
                if (p >= Series[s].Values.Count || !double.IsFinite(Series[s].Values[p])) continue;
                var barWidth = Math.Max(1, groupWidth / Series.Count);
                var x = plotArea.X + p * groupWidth + s * barWidth;
                var barHeight = (int)Math.Round(Series[s].Values[p] / max * plotArea.Height);
                for (var dx = 0; dx < barWidth && x + dx < plotArea.Right; dx++)
                    for (var y = 0; y < barHeight; y++)
                        buffer.SetCell(x + dx, plotArea.Bottom - 1 - y, new Cell("█", 1, Series[s].Style));
            }
        }
        buffer.PutText(new Point(area.X, legendRow), string.Join("  ", Series.Select(s => s.Name)));
    }
}


/// <summary>Independent renderer from Sparkline: axes with min/max ticks and a braille-density line/scatter
/// plot connecting consecutive finite points per series.</summary>
public class Chart : IWidget
{
    /// <summary>Series drawn as connected lines, or as isolated points when <see cref="Scatter"/> is
    /// true.</summary>
    public IReadOnlyList<ChartSeries> Series { get; init; } = [];
    /// <summary>When true, draws isolated points instead of connecting consecutive values with
    /// lines.</summary>
    public bool Scatter { get; init; }
    /// <summary>How non-finite values in each series are treated.</summary>
    public NonFiniteValueMode NonFiniteMode { get; init; }
    /// <summary>Draws a Y-axis with min/max labels, each series' points/lines, and a legend row; does
    /// nothing if there is no finite data or the area is smaller than 3x6. A non-finite value breaks the
    /// line at that point without shifting later points leftward.</summary>
    /// <exception cref="ArgumentException"><see cref="NonFiniteMode"/> is <see cref="NonFiniteValueMode.Reject"/> and a series in <see cref="Series"/> contains a non-finite value.</exception>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (Series.Count == 0 || area.Height < 3 || area.Width < 6) return;
        foreach (var s in Series)
            ChartValueValidation.RejectNonFinite(NonFiniteMode, s.Values, $"Series '{s.Name}'", nameof(Series));
        var all = Series.SelectMany(s => s.Values).Where(double.IsFinite).ToArray();
        if (all.Length == 0) return;
        var min = all.Min(); var max = all.Max();
        if (min == max) { min -= 1; max += 1; }
        var axisLabelWidth = 4;
        var plotArea = new Rect(area.X + axisLabelWidth, area.Y, Math.Max(0, area.Width - axisLabelWidth), Math.Max(0, area.Height - 2));
        buffer.PutText(new Point(area.X, plotArea.Y), max.ToString("F1").PadLeft(3));
        buffer.PutText(new Point(area.X, plotArea.Bottom - 1), min.ToString("F1").PadLeft(3));
        foreach (var series in Series)
        {
            int? prevX = null, prevY = null;
            for (var i = 0; i < series.Values.Count && i < plotArea.Width; i++)
            {
                if (!double.IsFinite(series.Values[i])) { prevX = prevY = null; continue; }
                var x = plotArea.X + i;
                var y = plotArea.Bottom - 1 - (int)Math.Round((series.Values[i] - min) / (max - min) * Math.Max(0, plotArea.Height - 1));
                if (!Scatter && prevX is { } px && prevY is { } py) DrawLine(ref buffer, px, py, x, y, series.Style);
                else buffer.SetCell(x, y, new Cell("•", 1, series.Style));
                prevX = x; prevY = y;
            }
        }
        buffer.PutText(new Point(area.X, area.Bottom - 1), string.Join("  ", Series.Select(s => s.Name)));
    }
    private static void DrawLine(ref CellBuffer buffer, int x0, int y0, int x1, int y1, Style style)
    {
        var dx = Math.Abs(x1 - x0); var sx = x0 < x1 ? 1 : -1;
        var dy = -Math.Abs(y1 - y0); var sy = y0 < y1 ? 1 : -1;
        var err = dx + dy;
        while (true)
        {
            buffer.SetCell(x0, y0, new Cell("•", 1, style));
            if (x0 == x1 && y0 == y1) break;
            var e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }
}

/// <summary>Base type for a shape drawn by <see cref="Canvas"/>.</summary>
public abstract record CanvasShape;
/// <summary>A single plotted point.</summary>
/// <param name="X">X coordinate in the canvas' data window.</param>
/// <param name="Y">Y coordinate in the canvas' data window.</param>
/// <param name="Style">Drawing style.</param>
public sealed record CanvasPoint(double X, double Y, Style Style = default) : CanvasShape;
/// <summary>A straight line segment.</summary>
/// <param name="X1">X coordinate of the start point.</param>
/// <param name="Y1">Y coordinate of the start point.</param>
/// <param name="X2">X coordinate of the end point.</param>
/// <param name="Y2">Y coordinate of the end point.</param>
/// <param name="Style">Drawing style.</param>
public sealed record CanvasLine(double X1, double Y1, double X2, double Y2, Style Style = default) : CanvasShape;
/// <summary>An axis-aligned rectangle, outlined or filled.</summary>
/// <param name="X">X coordinate of the top-left corner.</param>
/// <param name="Y">Y coordinate of the top-left corner.</param>
/// <param name="Width">Width in data-window units.</param>
/// <param name="Height">Height in data-window units.</param>
/// <param name="Filled">Whether the rectangle is filled rather than outlined.</param>
/// <param name="Style">Drawing style.</param>
public sealed record CanvasRectangle(double X, double Y, double Width, double Height, bool Filled = false, Style Style = default) : CanvasShape;
/// <summary>A circle, outlined or filled.</summary>
/// <param name="CenterX">X coordinate of the center.</param>
/// <param name="CenterY">Y coordinate of the center.</param>
/// <param name="Radius">Radius in data-window units.</param>
/// <param name="Filled">Whether the circle is filled rather than outlined.</param>
/// <param name="Style">Drawing style.</param>
public sealed record CanvasCircle(double CenterX, double CenterY, double Radius, bool Filled = false, Style Style = default) : CanvasShape;
/// <summary>A multi-segment line through consecutive points.</summary>
/// <param name="Points">Vertices connected in order; not closed back to the first point.</param>
/// <param name="Style">Drawing style.</param>
public sealed record CanvasPolyline(IReadOnlyList<(double X, double Y)> Points, Style Style = default) : CanvasShape;

/// <summary>Plots vector shapes at 2x2 sub-cell resolution using the 16 Unicode quadrant-block glyphs
/// (one of the half-block/quadrant/braille marker sets), mapping the logical
/// [MinX,MaxX]x[MinY,MaxY] data window onto the cell area.</summary>
public sealed class Canvas : IWidget
{
    private static readonly string[] QuadrantGlyphs = [" ", "▘", "▝", "▀", "▖", "▌", "▞", "▛", "▗", "▚", "▐", "▜", "▄", "▙", "▟", "█"];
    /// <summary>Left edge of the data window, mapped onto the cell area's left edge.</summary>
    public double MinX { get; init; }
    /// <summary>Right edge of the data window, mapped onto the cell area's right edge.</summary>
    public double MaxX { get; init; } = 1;
    /// <summary>Bottom edge of the data window, mapped onto the cell area's bottom edge.</summary>
    public double MinY { get; init; }
    /// <summary>Top edge of the data window, mapped onto the cell area's top edge.</summary>
    public double MaxY { get; init; } = 1;
    /// <summary>Shapes plotted onto the data window, in draw order.</summary>
    public IReadOnlyList<CanvasShape> Shapes { get; init; } = [];

    /// <summary>Plots each shape at 2x2 sub-cell resolution into a quadrant-glyph mask, then draws one
    /// glyph per cell covering its plotted sub-cells; does nothing if <see cref="Shapes"/> is empty or
    /// <paramref name="area"/> is empty.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.IsEmpty || Shapes.Count == 0) return;
        var subWidth = area.Width * 2; var subHeight = area.Height * 2;
        var mask = new byte[area.Width * area.Height];
        var cellStyle = new Style?[area.Width * area.Height];
        void Plot(int sx, int sy, Style style)
        {
            if ((uint)sx >= (uint)subWidth || (uint)sy >= (uint)subHeight) return;
            var cx = sx / 2; var cy = sy / 2;
            var bit = (sx % 2 == 0 ? 1 : 2) << (sy % 2 == 0 ? 0 : 2);
            var idx = cy * area.Width + cx;
            mask[idx] |= (byte)bit;
            cellStyle[idx] = style;
        }
        (int, int) ToSub(double x, double y)
        {
            var nx = MaxX > MinX ? (x - MinX) / (MaxX - MinX) : 0;
            var ny = MaxY > MinY ? (y - MinY) / (MaxY - MinY) : 0;
            return ((int)Math.Round(nx * (subWidth - 1)), (int)Math.Round((1 - ny) * (subHeight - 1)));
        }
        void PlotLine(int x0, int y0, int x1, int y1, Style style)
        {
            var dx = Math.Abs(x1 - x0); var sx = x0 < x1 ? 1 : -1;
            var dy = -Math.Abs(y1 - y0); var sy = y0 < y1 ? 1 : -1;
            var err = dx + dy;
            while (true) { Plot(x0, y0, style); if (x0 == x1 && y0 == y1) break; var e2 = 2 * err; if (e2 >= dy) { err += dy; x0 += sx; } if (e2 <= dx) { err += dx; y0 += sy; } }
        }
        foreach (var shape in Shapes)
        {
            switch (shape)
            {
                case CanvasPoint p: { var (sx, sy) = ToSub(p.X, p.Y); Plot(sx, sy, p.Style); break; }
                case CanvasLine l: { var (x0, y0) = ToSub(l.X1, l.Y1); var (x1, y1) = ToSub(l.X2, l.Y2); PlotLine(x0, y0, x1, y1, l.Style); break; }
                case CanvasRectangle r:
                    {
                        var (x0, y0) = ToSub(r.X, r.Y); var (x1, y1) = ToSub(r.X + r.Width, r.Y + r.Height);
                        if (r.Filled) for (var y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++) PlotLine(Math.Min(x0, x1), y, Math.Max(x0, x1), y, r.Style);
                        else { PlotLine(x0, y0, x1, y0, r.Style); PlotLine(x0, y1, x1, y1, r.Style); PlotLine(x0, y0, x0, y1, r.Style); PlotLine(x1, y0, x1, y1, r.Style); }
                        break;
                    }
                case CanvasCircle c:
                    {
                        var (cx, cy) = ToSub(c.CenterX, c.CenterY);
                        var (rx, _) = ToSub(c.CenterX + c.Radius, c.CenterY);
                        var radius = Math.Max(0, rx - cx);
                        var x = radius; var y = 0; var err = 0;
                        while (x >= y)
                        {
                            if (c.Filled) { PlotLine(cx - x, cy + y, cx + x, cy + y, c.Style); PlotLine(cx - x, cy - y, cx + x, cy - y, c.Style); PlotLine(cx - y, cy + x, cx + y, cy + x, c.Style); PlotLine(cx - y, cy - x, cx + y, cy - x, c.Style); }
                            else { Plot(cx + x, cy + y, c.Style); Plot(cx - x, cy + y, c.Style); Plot(cx + x, cy - y, c.Style); Plot(cx - x, cy - y, c.Style); Plot(cx + y, cy + x, c.Style); Plot(cx - y, cy + x, c.Style); Plot(cx + y, cy - x, c.Style); Plot(cx - y, cy - x, c.Style); }
                            y++; if (err <= 0) err += 2 * y + 1; if (err > 0) { x--; err -= 2 * x + 1; }
                        }
                        break;
                    }
                case CanvasPolyline poly:
                    for (var i = 1; i < poly.Points.Count; i++) { var (x0, y0) = ToSub(poly.Points[i - 1].X, poly.Points[i - 1].Y); var (x1, y1) = ToSub(poly.Points[i].X, poly.Points[i].Y); PlotLine(x0, y0, x1, y1, poly.Style); }
                    break;
            }
        }
        for (var cy = 0; cy < area.Height; cy++)
            for (var cx = 0; cx < area.Width; cx++)
            {
                var idx = cy * area.Width + cx;
                if (mask[idx] == 0) continue;
                buffer.SetCell(area.X + cx, area.Y + cy, new Cell(QuadrantGlyphs[mask[idx]], 1, cellStyle[idx] ?? Style.Default));
            }
    }
}
