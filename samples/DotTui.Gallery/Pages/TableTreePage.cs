// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Virtualized table/tree gallery page. The table's <see cref="IItemSource{T}"/> computes each
/// row on demand (100,000 "rows" with no backing array at all) and <see cref="Table{T}"/> only ever
/// touches the rows within the current scroll window, proving real virtualization rather than an
/// in-memory list large enough to look virtualized. The tree lazily loads children via
/// <see cref="IAsyncChildSource{T}"/>.</summary>
public sealed class TableTreePage : Component
{
    protected override Control CreateContent()
    {
        var tabs = new Tabs
        {
            Titles = ["Table (100,000 rows)", "Tree (lazy async children)"],
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(new TableHost());
        tabs.Add(new TreeHost());

        return new Card("Table and tree", tabs)
        {
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
    }
}

internal readonly record struct SyntheticRow(int Id, string Name, double Value);

/// <summary>Computes each row from its index with no backing storage - <see cref="Count"/> is 100,000 but
/// nothing beyond the currently-visible window is ever materialized.</summary>
internal sealed class SyntheticRowSource : IItemSource<SyntheticRow>
{
    public int Count => 100_000;
    public SyntheticRow GetItem(int index) => new(index, $"item-{index:D6}", Math.Round(Math.Sin(index * 0.01) * 100, 2));
    public object GetKey(int index) => index;
    public event EventHandler? Invalidated { add { } remove { } }
}

internal sealed class TableHost : Control
{
    private readonly Table<SyntheticRow> _table;

    public TableHost()
    {
        Focusable = true;
        _table = new Table<SyntheticRow>(new SyntheticRowSource())
        {
            Columns =
            [
                new TableColumn<SyntheticRow>("Id", r => r.Id.ToString(), 8),
                new TableColumn<SyntheticRow>("Name", r => r.Name, 14),
                new TableColumn<SyntheticRow>("Value", r => r.Value.ToString("F2"), 10, TextAlignment.End),
            ],
            SelectedRow = 0,
        };
    }

    protected override void RenderCore(Frame frame) => frame.Render(_table, Bounds);

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var page = Math.Max(1, Bounds.Height - 1);
        var last = _table.Items.Count - 1;
        switch (e.Key)
        {
            case Key.Down: _table.SelectedRow = Math.Min(last, Math.Max(0, _table.SelectedRow) + 1); break;
            case Key.Up: _table.SelectedRow = Math.Max(0, _table.SelectedRow - 1); break;
            case Key.PageDown: _table.SelectedRow = Math.Min(last, Math.Max(0, _table.SelectedRow) + page); break;
            case Key.PageUp: _table.SelectedRow = Math.Max(0, _table.SelectedRow - page); break;
            case Key.Home: _table.SelectedRow = 0; break;
            case Key.End: _table.SelectedRow = last; break;
            default: return false;
        }
        if (_table.SelectedRow < _table.ScrollOffset) _table.ScrollOffset = _table.SelectedRow;
        else if (_table.SelectedRow >= _table.ScrollOffset + page) _table.ScrollOffset = _table.SelectedRow - page + 1;
        Invalidate();
        return true;
    }
}

/// <summary>Generates child names on demand with a real (if short) async delay, exercising
/// TreeNode&lt;T&gt;.EnsureChildrenLoadedAsync's generation-guarded lazy load.</summary>
internal sealed class SyntheticChildSource : IAsyncChildSource<string>
{
    public async ValueTask<IReadOnlyList<string>> LoadChildrenAsync(string item, CancellationToken cancellationToken = default)
    {
        await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        var depth = item.Count(c => c == '/');
        if (depth >= 3) return [];
        return Enumerable.Range(0, 4).Select(i => $"{item}/child-{i}").ToArray();
    }
}

internal sealed class TreeHost : Control
{
    private readonly Tree<string> _tree;

    public TreeHost()
    {
        Focusable = true;
        var source = new SyntheticChildSource();
        var roots = Enumerable.Range(0, 3).Select(i => new TreeNode<string>($"root-{i}", source)).ToArray();
        _tree = new Tree<string>(roots);
    }

    protected override void RenderCore(Frame frame) => frame.Render(_tree, Bounds);

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var flat = _tree.Flatten();
        switch (e.Key)
        {
            case Key.Down:
                _tree.ActiveIndex = flat.Count == 0 ? 0 : Math.Min(flat.Count - 1, _tree.ActiveIndex + 1);
                break;
            case Key.Up:
                _tree.ActiveIndex = Math.Max(0, _tree.ActiveIndex - 1);
                break;
            case Key.Right or Key.Enter when _tree.ActiveIndex < flat.Count:
                {
                    var node = flat[_tree.ActiveIndex].Node;
                    if (node.HasChildren && !node.IsExpanded)
                    {
                        node.IsExpanded = true;
                        _ = LoadThenInvalidate(node);
                    }
                    break;
                }
            case Key.Left when _tree.ActiveIndex < flat.Count:
                flat[_tree.ActiveIndex].Node.IsExpanded = false;
                break;
            default:
                return false;
        }
        Invalidate();
        return true;
    }

    private async Task LoadThenInvalidate(TreeNode<string> node)
    {
        await node.EnsureChildrenLoadedAsync().ConfigureAwait(false);
        Invalidate();
    }
}
