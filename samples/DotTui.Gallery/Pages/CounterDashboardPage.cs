// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Counter/dashboard gallery page: a Tabs strip switches between an "immediate style" pane
/// (a Control that writes cells directly in RenderCore/OnKey, the same pattern samples/DotTui.Immediate
/// uses) and a "retained style" pane (State&lt;int&gt; + Binding + Command, the same pattern
/// samples/DotTui.Retained uses) so both approaches are demonstrated side by side inside the one
/// retained Gallery application.</summary>
public sealed class CounterDashboardPage : Component
{
    protected override Control CreateContent()
    {
        var tabs = new Tabs
        {
            Titles = ["Immediate style", "Retained style"],
            LayoutStyle = new LayoutStyle { Height = 8 },
        };
        tabs.Add(BuildImmediateCounter());
        tabs.Add(BuildRetainedCounter());
        // Wrapped in a Column so the card sizes to the tabs instead of filling the page.
        return new Column([new Card("Counter styles", tabs)]);
    }

    private static Control BuildImmediateCounter()
    {
        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new ImmediateCounterControl());
        column.Add(new Caption("Press '+' to increment, 'r' to reset. This pane writes cells directly."));
        return column;
    }

    private static Control BuildRetainedCounter()
    {
        var count = new State<int>(0);
        var countLabel = new RichLabel();
        var gaugeHost = new GaugeHostControl();

        var increment = new Command("dashboard.increment", _ => { count.Value++; return ValueTask.CompletedTask; }, "Increment (+1)");
        var reset = new Command("dashboard.reset", _ => { count.Value = 0; return ValueTask.CompletedTask; }, "Reset");

        var buttons = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        buttons.Add(new Button("Increment", increment));
        buttons.Add(new Button("Reset", reset));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(countLabel);
        column.Add(buttons);
        column.Add(gaugeHost);
        column.Add(new Caption("Progress towards the next ten-count interval."));

        // CreateContent() runs from Control.Attach, which Application.RunAsync only ever invokes via
        // Dispatcher.InvokeAsync - so Binding.Create's "must run on a dispatcher thread" requirement is
        // already satisfied here without any extra marshaling. Increment/Reset's Button.OnKey already
        // calls Invalidate() right after activating the command, and by then this synchronous callback
        // has already run (Command.Execute here never awaits), so no extra Invalidate() is needed here.
        Binding.Create(count, v => v, v =>
        {
            countLabel.Text = new RoleText([
                new RoleRun("Retained count: ", Theme.Strong),
                new RoleRun(v.ToString(), Theme.Title),
            ]);
            gaugeHost.Ratio = (v % 10) / 10.0;
        });
        return column;
    }

}

/// <summary>Writes cells directly via CellBuffer in RenderCore/OnKey - the "immediate mode" pattern,
/// embedded as one pane of a retained page for direct comparison.</summary>
internal sealed class ImmediateCounterControl : GalleryControl
{
    private int _count;
    public ImmediateCounterControl() => Focusable = true;

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 40, 3);

    protected override void RenderCore(Frame frame)
    {
        var area = Bounds;
        if (area.IsEmpty) return;
        var buffer = frame.Buffer;
        var accent = ToneStyle(Theme.Fg(Theme.Accent, TextDecorations.Bold));
        var track = ToneStyle(Theme.Fg(Theme.Subtle));
        buffer.PutText(new Point(area.X, area.Y), $"Immediate-style count: {_count}", accent);
        var barWidth = area.Width == 0 ? 0 : Math.Clamp(_count % (area.Width + 1), 0, area.Width);
        for (var x = 0; x < area.Width; x++)
            buffer.SetCell(area.X + x, area.Y + 2, new Cell(x < barWidth ? "\u2588" : "\u2591", 1, x < barWidth ? accent : track));
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key != Key.Character) return false;
        switch (e.Text)
        {
            case "+": _count++; Invalidate(); return true;
            case "r": _count = 0; Invalidate(); return true;
            default: return false;
        }
    }
}

internal sealed class GaugeHostControl : Control
{
    public double Ratio { get; set; }
    public GaugeHostControl() => LayoutStyle = new LayoutStyle { Height = 1 };
    protected override void RenderCore(Frame frame) => frame.Render(new Gauge { Value = Ratio }, Bounds);
}
