// SPDX-License-Identifier: MIT

using DotTui.Testing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>A one-row control that draws its text.</summary>
internal sealed class Line(string text) : Control
{
    public string Text { get; } = text;

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(Text.Length, 1);

    protected override void RenderCore(Frame frame) => frame.Render(new Text(Text), Bounds);
}

/// <summary>Helpers shared by the ScrollView, Scrollbar and follow-end test classes.</summary>
internal static class ScrollViewTestSupport
{
    /// <summary>Lets queued input run, advances the frame clock far enough to draw, and lets that settle.</summary>
    public static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    public static ValueTask OnDispatcherAsync(TestApplication app, Action action) => app.Application.Dispatcher.PostAsync(action);

    /// <summary>The screen as one string per row, trailing spaces trimmed.</summary>
    public static string[] Screen(TestApplication app)
    {
        var frame = app.CaptureFrame();
        var rows = new string[frame.Size.Height];
        for (var y = 0; y < rows.Length; y++)
        {
            var text = new System.Text.StringBuilder();
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
            rows[y] = text.ToString().TrimEnd();
        }
        return rows;
    }

    public static MouseEvent Wheel(int x, int y, int delta = 1, KeyModifiers modifiers = KeyModifiers.None) =>
        new(MouseAction.Wheel, MouseButton.None, new Point(x, y), modifiers, delta);

    public static void Click(TestApplication app, int x, int y)
    {
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(x, y)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(x, y)));
    }

    public static Line[] Lines(int count, int first = 1) =>
        Enumerable.Range(first, count).Select(i => new Line($"line {i}")).ToArray();

    public static ScrollView Transcript(int lines, Action<ScrollView>? configure = null, ScrollAxes axes = ScrollAxes.Vertical)
    {
        var view = Fill(new ScrollView { Axes = axes, Follow = FollowMode.End, WheelLines = 1 }, lines);
        configure?.Invoke(view);
        return view;
    }

    public static ScrollView Fill(ScrollView view, int lines)
    {
        foreach (var line in Lines(lines)) view.Add(line);
        return view;
    }

    /// <summary>Sends <paramref name="notches"/> wheel events, one per notch (positive scrolls up, negative down), as a terminal does.</summary>
    public static void Notch(TestApplication app, int x, int y, int notches, KeyModifiers modifiers = KeyModifiers.None)
    {
        for (var i = 0; i < Math.Abs(notches); i++) app.Mouse(Wheel(x, y, Math.Sign(notches), modifiers));
    }
}
