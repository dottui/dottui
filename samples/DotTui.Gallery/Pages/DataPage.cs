// SPDX-License-Identifier: MIT

using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.Gallery.Pages;

/// <summary>Data widgets showcase with a live chart pane and an interactive list and editable grid pane.</summary>
public sealed class DataPage : Component
{
    private readonly CancellationTokenSource _animationCancellation = new();
    private readonly AnimatedChartsControl _charts = new();

    protected override Control CreateContent()
    {
        var tabs = new Tabs
        {
            Titles = ["Charts", "Lists & grid"],
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(CreateChartsPane());
        tabs.Add(CreateListsPane());
        return new Card("Charts / Lists", tabs)
        {
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _ = Application.RunBackground(async token =>
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
                await Application.Dispatcher.InvokeAsync(() =>
                {
                    _charts.Advance();
                    Invalidate();
                    return ValueTask.CompletedTask;
                }, token).ConfigureAwait(false);
            }
        }, _animationCancellation.Token);
    }

    protected override void OnUnmounted()
    {
        _animationCancellation.Cancel();
        base.OnUnmounted();
    }

    private Control CreateChartsPane()
    {
        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1, FlexGrow = 1 } };
        column.Add(new Card("Weekly orders", new BarChartHost())
        {
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        });
        column.Add(new Card("Live metrics · Space pauses", _charts)
        {
            LayoutStyle = new LayoutStyle { Height = 6 },
        });
        return column;
    }

    private static Control CreateListsPane()
    {
        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1, FlexGrow = 1 } };
        column.Add(new Card("Queue · Up/Down selects", new QueueListHost())
        {
            LayoutStyle = new LayoutStyle { Height = 7 },
        });
        column.Add(new Card("Inventory · F3 cell · Enter edits · F2 sorts", new InventoryGridHost())
        {
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        });
        return column;
    }
}

/// <summary>Renders a grouped bar chart of real weekly category totals.</summary>
internal sealed class BarChartHost : GalleryControl
{

    public BarChartHost() => LayoutStyle = new LayoutStyle { FlexGrow = 1 };

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var chart = new BarChart
        {
            Series =
            [
                new ChartSeries("North", [18, 24, 20, 31, 27], ToneStyle(Theme.Accent)),
                new ChartSeries("South", [12, 16, 25, 19, 30], ToneStyle(Theme.Second)),
            ],
        };
        frame.Render(chart, Bounds);
    }
}

/// <summary>Shows a changing sparkline, gauges, progress bar and spinner in one compact control.</summary>
internal sealed class AnimatedChartsControl : GalleryControl
{
    private readonly double[] _samples = [8, 12, 10, 16, 13, 19, 15, 22, 17, 25, 20, 28, 24, 31, 27, 34];
    private int _frame;
    private bool _paused;

    public AnimatedChartsControl()
    {
        Focusable = true;
        LayoutStyle = new LayoutStyle { FlexGrow = 1 };
    }

    public void Advance()
    {
        if (_paused) return;
        _frame++;
        Array.Copy(_samples, 1, _samples, 0, _samples.Length - 1);
        _samples[^1] = 18 + (_frame % 17);
        Invalidate();
    }

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var y = Bounds.Y;
        var sparkline = new Sparkline { Values = _samples };
        frame.Render(sparkline, new Rect(Bounds.X, y, Bounds.Width, 1));
        y++;
        if (y < Bounds.Bottom)
            frame.Render(new LineGauge { Label = "Load", Value = (_frame % 101) / 100d }, new Rect(Bounds.X, y, Bounds.Width, 1));
        y++;
        if (y < Bounds.Bottom)
            frame.Render(new ProgressBar { Value = (_frame % 81) / 80d, FilledStyle = ThemeStyle(ThemeToken.Accent), EmptyStyle = ThemeStyle(ThemeToken.TextMuted) }, new Rect(Bounds.X, y, Bounds.Width, 1));
        y++;
        if (y < Bounds.Bottom)
        {
            frame.Render(new Spinner { Frame = _frame }, new Rect(Bounds.X, y, 1, 1));
            frame.Render(new Text(_paused ? "Paused · Space to resume" : "Updating · Space to pause", ToneStyle(Theme.Caption)), new Rect(Bounds.X + 2, y, Math.Max(0, Bounds.Width - 2), 1));
        }
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key != Key.Space) return false;
        _paused = !_paused;
        Invalidate();
        return true;
    }
}

/// <summary>Provides arrow-key selection for a small sample queue through a real ListWidget.</summary>
internal sealed class QueueListHost : Control
{
    private static readonly string[] Items = ["Order 1042 · packing", "Order 1043 · awaiting stock", "Order 1044 · ready to ship"];
    private ListWidget<string> _list = new(Items) { SelectedIndex = 0 };

    public QueueListHost()
    {
        Focusable = true;
        LayoutStyle = new LayoutStyle { FlexGrow = 1 };
    }

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
            frame.Render(_list, Bounds);
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var next = e.Key switch
        {
            Key.Up => Math.Max(0, _list.SelectedIndex - 1),
            Key.Down => Math.Min(Items.Length - 1, _list.SelectedIndex + 1),
            Key.Home => 0,
            Key.End => Items.Length - 1,
            _ => -1,
        };
        if (next < 0) return false;
        _list = new ListWidget<string>(Items) { SelectedIndex = next };
        Invalidate();
        return true;
    }
}

/// <summary>Small mutable inventory rows used by the selectable, editable and sortable grid.</summary>
internal sealed class InventoryRow(string sku, string item, int stock, bool active)
{
    public string Sku { get; } = sku;
    public string Item { get; } = item;
    public int Stock { get; } = stock;
    public bool Active { get; set; } = active;
}

/// <summary>Provides keyboard navigation, a committed cell edit and real in-memory sorting.</summary>
internal sealed class InventoryGridHost : Control
{
    private readonly List<InventoryRow> _rows =
    [
        new("A-104", "Desk lamp", 18, true),
        new("B-207", "Notebook set", 42, true),
        new("C-311", "Ceramic mug", 7, false),
        new("D-408", "Canvas tote", 26, true),
        new("E-512", "Pen bundle", 13, false),
    ];
    private DataGrid<InventoryRow> _grid;
    private int _sortColumn = -1;
    private int _selectedRow;
    private int _selectedColumn;

    public InventoryGridHost()
    {
        Focusable = true;
        LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        _grid = CreateGrid();
    }

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
            frame.Render(_grid, Bounds);
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var lastRow = _rows.Count - 1;
        var visibleRows = Math.Max(1, Bounds.Height - 1);
        switch (e.Key)
        {
            case Key.Up:
                _grid.SelectedRow = Math.Max(0, _grid.SelectedRow - 1);
                break;
            case Key.Down:
                _grid.SelectedRow = Math.Min(lastRow, _grid.SelectedRow + 1);
                break;
            case Key.Home:
                _grid.SelectedRow = 0;
                break;
            case Key.End:
                _grid.SelectedRow = lastRow;
                break;
            case Key.PageUp:
                _grid.SelectedRow = Math.Max(0, _grid.SelectedRow - visibleRows);
                break;
            case Key.PageDown:
                _grid.SelectedRow = Math.Min(lastRow, _grid.SelectedRow + visibleRows);
                break;
            case Key.F3:
                _grid.SelectedColumn = (_grid.SelectedColumn + 1) % 4;
                break;
            case Key.F2:
                _sortColumn = (_sortColumn + 1) % 4;
                SortRows();
                _grid = CreateGrid();
                break;
            case Key.Space:
            case Key.Enter:
                if (_grid.SelectedColumn == 3)
                    _rows[_grid.SelectedRow].Active = !_rows[_grid.SelectedRow].Active;
                else
                    return false;
                break;
            default:
                return false;
        }

        if (_grid.SelectedRow < _grid.ScrollOffset)
            _grid.ScrollOffset = _grid.SelectedRow;
        else if (_grid.SelectedRow >= _grid.ScrollOffset + visibleRows)
            _grid.ScrollOffset = _grid.SelectedRow - visibleRows + 1;
        _selectedRow = _grid.SelectedRow;
        _selectedColumn = _grid.SelectedColumn;
        Invalidate();
        return true;
    }

    private DataGrid<InventoryRow> CreateGrid() => new(_rows)
    {
        Columns =
        [
            new TableColumn<InventoryRow>("SKU", row => row.Sku, 7),
            new TableColumn<InventoryRow>("Item", row => row.Item, 15),
            new TableColumn<InventoryRow>("Stock", row => row.Stock.ToString(), 6, TextAlignment.End),
            new TableColumn<InventoryRow>("Active", row => row.Active ? "Yes" : "No", 6),
        ],
        IsEditable = true,
        SelectedRow = Math.Clamp(_selectedRow, 0, _rows.Count - 1),
        SelectedColumn = Math.Clamp(_selectedColumn, 0, 3),
        SortColumnIndex = _sortColumn >= 0 ? _sortColumn : null,
        SortDescending = false,
    };

    private void SortRows()
    {
        _rows.Sort((left, right) =>
        {
            var result = _sortColumn switch
            {
                0 => string.Compare(left.Sku, right.Sku, StringComparison.Ordinal),
                1 => string.Compare(left.Item, right.Item, StringComparison.Ordinal),
                2 => left.Stock.CompareTo(right.Stock),
                _ => left.Active.CompareTo(right.Active),
            };
            return result;
        });
    }
}
