// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Interactive layout showcase for Grid, Dock, Splitter, scrolling and immediate paint widgets.</summary>
public sealed class LayoutPage : Component
{
    protected override Control CreateContent()
    {
        var tabs = new Tabs
        {
            Titles = ["Grid & Dock", "Splitter", "Scrolling", "Painting"],
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(BuildGridDock());
        tabs.Add(BuildSplitter());
        tabs.Add(BuildScrolling());
        tabs.Add(BuildPainting());
        return new Column([new Card("Layout primitives", tabs) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }]);
    }

    private static Control BuildGridDock()
    {
        var grid = new Grid
        {
            Rows = [Constraint.Fill(), Constraint.Fill()],
            Columns = [Constraint.Fill(), Constraint.Fill()],
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        grid.Add(new LayoutCell("Grid 1,1", Theme.Accent));
        grid.Add(new LayoutCell("Grid 1,2", Theme.Success));
        grid.Add(new LayoutCell("Grid 2,1", Theme.Warning));
        grid.Add(new LayoutCell("Grid 2,2", Theme.Second));

        var dock = new Dock { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        var top = new LayoutCell("Dock.Top", Theme.Accent) { LayoutStyle = new LayoutStyle { Height = 2 } };
        var bottom = new LayoutCell("Dock.Bottom", Theme.Warning) { LayoutStyle = new LayoutStyle { Height = 2 } };
        var left = new LayoutCell("Dock.Left", Theme.Success) { LayoutStyle = new LayoutStyle { Width = 14 } };
        var fill = new LayoutCell("Dock.Fill", Theme.Second);
        dock.Add(top);
        dock.SetSide(top, DockSide.Top);
        dock.Add(bottom);
        dock.SetSide(bottom, DockSide.Bottom);
        dock.Add(left);
        dock.SetSide(left, DockSide.Left);
        dock.Add(fill);
        dock.SetSide(fill, DockSide.Fill);
        var row = new Row([grid, dock]) { LayoutStyle = new LayoutStyle { FlexGrow = 1, Gap = 1 } };
        return new Column([new Caption("Grid assigns row/column tracks; Dock consumes edges in child order."), row]);
    }

    private static Control BuildSplitter()
    {
        var splitter = new SplitterPaneControl();
        return new Column([
            new Caption("Drag the divider, or focus this pane and use Left/Right to resize."),
            splitter,
        ]);
    }

    private static Control BuildScrolling()
    {
        var content = new ScrollContentControl { LayoutStyle = new LayoutStyle { Height = 36 } };
        var view = new ScrollView { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        view.Add(content);
        var bar = new Scrollbar { Target = view.State, LayoutStyle = new LayoutStyle { Width = 1, FlexGrow = 1 } };
        return new ScrollPaneControl(view, bar);
    }

    private static Control BuildPainting() => new PaintDemoControl { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
}

/// <summary>A compact coloured cell used to label the Grid and Dock regions.</summary>
internal sealed class LayoutCell : GalleryControl
{
    private readonly string _text;
    private readonly Tone _color;

    public LayoutCell(string text, Tone color)
    {
        _text = text;
        _color = color;
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? _text.Length, available.MaxHeight ?? 1);

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.IsEmpty) return;
        frame.Render(new Block { Border = BorderStyle.Plain, Style = ToneStyle(_color), Title = new StyledText(" " + _text + " ", ToneStyle(Theme.Fg(_color, TextDecorations.Bold))) }, Bounds);
    }
}

/// <summary>Places two labelled panes around a draggable, keyboard-adjustable splitter.</summary>
internal sealed class SplitterPaneControl : Control
{
    private readonly LayoutCell _first = new("Pane A · resize me", Theme.Accent);
    private readonly LayoutCell _second = new("Pane B · follows", Theme.Success);
    private readonly Splitter _splitter = new() { Axis = Axis.Horizontal };
    private int _firstWidth = 24;

    public SplitterPaneControl()
    {
        Focusable = true;
        LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        _splitter.Dragged += delta =>
        {
            _firstWidth = Math.Clamp(_firstWidth + delta, MinimumFirstWidth, MaximumFirstWidth);
            ArrangeCore(Bounds);
            Invalidate();
        };
        Add(_first);
        Add(_splitter);
        Add(_second);
    }

    private int MinimumFirstWidth => Math.Min(4, Math.Max(1, Bounds.Width - 1));
    private int MaximumFirstWidth => Math.Max(MinimumFirstWidth, Bounds.Width - 1);

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 60, available.MaxHeight ?? 8);

    protected override void ArrangeCore(Rect bounds)
    {
        if (bounds.Width <= 1 || bounds.Height <= 0)
        {
            _first.Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width), 0));
            _splitter.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            _second.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            return;
        }
        var firstWidth = Math.Clamp(_firstWidth, MinimumFirstWidth, Math.Min(MaximumFirstWidth, bounds.Width - 1));
        _first.Arrange(new Rect(bounds.X, bounds.Y, firstWidth, bounds.Height));
        _splitter.Arrange(new Rect(bounds.X + firstWidth, bounds.Y, 1, bounds.Height));
        _second.Arrange(new Rect(bounds.X + firstWidth + 1, bounds.Y, Math.Max(0, bounds.Width - firstWidth - 1), bounds.Height));
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        if (e.Key == Key.Left) _firstWidth = Math.Max(MinimumFirstWidth, _firstWidth - 1);
        else if (e.Key == Key.Right) _firstWidth = Math.Min(MaximumFirstWidth, _firstWidth + 1);
        else return false;
        ArrangeCore(Bounds);
        Invalidate();
        return true;
    }
}

/// <summary>Renders a tall numbered log-like content body inside a real scroll viewport.</summary>
internal sealed class ScrollContentControl : GalleryControl
{
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 48, 36);

    protected override void RenderCore(Frame frame)
    {
        for (var row = 0; row < Bounds.Height; row++)
        {
            var style = ToneStyle(row % 2 == 0 ? Theme.Accent : Theme.Muted);
            frame.Render(new Text($"Line {row + 1,2}: ScrollView content follows its offset", style), new Rect(Bounds.X, Bounds.Y + row, Bounds.Width, 1));
        }
    }
}

/// <summary>Combines a focusable scroll viewport and its bound vertical scrollbar.</summary>
internal sealed class ScrollPaneControl : Control
{
    private readonly ScrollView _view;
    private readonly Scrollbar _bar;

    public ScrollPaneControl(ScrollView view, Scrollbar bar)
    {
        _view = view;
        _bar = bar;
        Focusable = true;
        LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        Add(view);
        Add(bar);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 50, available.MaxHeight ?? 12);

    protected override void ArrangeCore(Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            _view.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            _bar.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            return;
        }
        _view.Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width - 1), bounds.Height));
        _bar.Arrange(new Rect(bounds.Right - 1, bounds.Y, 1, bounds.Height));
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var step = Math.Max(1, Bounds.Height - 1);
        switch (e.Key)
        {
            case Key.Up: _view.State.ScrollBy(0, -1); break;
            case Key.Down: _view.State.ScrollBy(0, 1); break;
            case Key.PageUp: _view.State.ScrollBy(0, -step); break;
            case Key.PageDown: _view.State.ScrollBy(0, step); break;
            default: return false;
        }
        Invalidate();
        return true;
    }
}

/// <summary>Demonstrates immediate Fill, Clear, Padding and Separator widgets over a painted sample area.</summary>
internal sealed class PaintDemoControl : GalleryControl
{
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 50, available.MaxHeight ?? 9);

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var topHeight = Math.Max(1, Bounds.Height / 2);
        var sample = new Rect(Bounds.X, Bounds.Y, Bounds.Width, topHeight);
        frame.Render(new Fill { Cell = new Cell("#", 1, ToneStyle(Theme.Subtle)) }, sample);
        var holeWidth = Math.Min(10, sample.Width);
        var holeHeight = Math.Min(2, sample.Height);
        if (holeWidth > 0 && holeHeight > 0)
            frame.Render(new Clear(), new Rect(sample.X + (sample.Width - holeWidth) / 2, sample.Y + (sample.Height - holeHeight) / 2, holeWidth, holeHeight));
        frame.Render(new Padding(new Paragraph("Fill pattern with a Clear hole", ToneStyle(Theme.Fg(Theme.Accent, TextDecorations.Bold))), new Insets(0, 1, 0, 1)), sample);

        var separatorY = sample.Bottom;
        if (separatorY < Bounds.Bottom)
            frame.Render(new Separator(Axis.Horizontal, ToneStyle(Theme.Subtle)), new Rect(Bounds.X, separatorY, Bounds.Width, 1));
        if (separatorY + 1 < Bounds.Bottom)
        {
            var demo = new Rect(Bounds.X, separatorY + 1, Bounds.Width, Bounds.Bottom - separatorY - 1);
            frame.Render(new Padding(new Paragraph("Padding insets its child; Separator draws a rule.", ToneStyle(Theme.Muted)), new Insets(1, 2, 0, 2)), demo);
        }
    }
}
