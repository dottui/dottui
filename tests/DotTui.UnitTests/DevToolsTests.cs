// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:devtools")]
public sealed class DevToolsTests
{
    private sealed class KeyProbe : Control
    {
        public List<Key> Keys { get; } = [];
        public KeyProbe() => Focusable = true;
        protected internal override bool OnKey(KeyEvent e) { if (e.Action == KeyAction.Press) Keys.Add(e.Key); return true; }
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task<TestApplication> StartAsync(Control root, int width = 100, int height = 24, bool devTools = true)
    {
        var app = new TestApplication(root, new Size(width, height), options: new ApplicationOptions { DevTools = devTools });
        await SettleAsync(app);
        return app;
    }

    private static string Screen(TestApplication app)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < frame.Size.Height; y++)
        {
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
            text.Append('\n');
        }
        return text.ToString();
    }

    private static async Task PressAsync(TestApplication app, Key key)
    {
        app.SendKey(new KeyEvent(key));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task F12IsLeftToTheAppWhileDevToolsIsOff()
    {
        var probe = new KeyProbe();
        await using var app = await StartAsync(probe, devTools: false);
        app.Application.SetFocus(probe);
        await PressAsync(app, Key.F12);
        await PressAsync(app, Key.F11);
        CollectionAssert.AreEqual(new[] { Key.F12, Key.F11 }, probe.Keys);
        Assert.DoesNotContain("DevTools", Screen(app));
    }

    [TestMethod]
    public async Task F12TogglesThePanelAndIsConsumedBeforeTheFocusedControl()
    {
        var probe = new KeyProbe();
        await using var app = await StartAsync(probe);
        app.Application.SetFocus(probe);

        await PressAsync(app, Key.F12);
        Assert.Contains("DevTools", Screen(app));
        Assert.IsTrue(app.Application.IsDevToolsVisible);
        Assert.AreEqual(0, probe.Keys.Count, "F12 never reaches the control when DevTools is on");

        await PressAsync(app, Key.F12);
        Assert.DoesNotContain("DevTools", Screen(app));
    }

    [TestMethod]
    public async Task ThePanelIsFortyColumnsOnWideTerminalsAndFullWidthOnNarrowOnes()
    {
        await using var wide = await StartAsync(new Label("x"), width: 100);
        await PressAsync(wide, Key.F12);
        var frame = wide.CaptureFrame();
        Assert.AreEqual("\u2502", frame[60, 3].Glyph, "the panel's left edge is at column 100 - 40");
        Assert.AreNotEqual("\u2502", frame[59, 3].Glyph);

        await using var narrow = await StartAsync(new Label("x"), width: 60);
        await PressAsync(narrow, Key.F12);
        Assert.AreEqual("\u2502", narrow.CaptureFrame()[0, 3].Glyph, "under 80 columns the panel takes the whole width");
    }

    [TestMethod]
    public async Task FrameStatisticsAdvanceWithEveryFrame()
    {
        await using var app = await StartAsync(new Label("x"));
        await PressAsync(app, Key.F12);
        var first = FrameNumber(Screen(app));
        app.Application.Invalidate();
        await SettleAsync(app);
        app.Application.Invalidate();
        await SettleAsync(app);
        var later = FrameNumber(Screen(app));
        Assert.IsTrue(later > first, $"frame number went from {first} to {later}");
        Assert.IsTrue(first >= 1);
    }

    private static long FrameNumber(string screen)
    {
        var index = screen.IndexOf("Frame #", StringComparison.Ordinal);
        Assert.IsTrue(index >= 0, "the panel shows the frame number");
        var digits = new string(screen[(index + 7)..].TakeWhile(char.IsDigit).ToArray());
        return long.Parse(digits);
    }

    [TestMethod]
    public async Task TheHoveredControlIsDescribedAndMarkedInTheTree()
    {
        var button = new Button("Go") { Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = "Go" } };
        var root = new Column([new Label("title"), button]);
        await using var app = await StartAsync(root);
        await PressAsync(app, Key.F12);

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 1)));
        await SettleAsync(app);
        var screen = Screen(app);
        Assert.Contains("Button", screen);
        Assert.Contains($"bounds {button.Bounds.X},{button.Bounds.Y} {button.Bounds.Width}x{button.Bounds.Height}", screen);
        Assert.Contains("a11y button \"Go\"", screen);
        Assert.Contains("focusable yes", screen);
        Assert.Contains(">  Button", screen, "the hovered control is marked in the tree");
        Assert.Contains("Column", screen);
    }

    [TestMethod]
    public async Task TheFocusPathRunsFromTheRootToTheFocusedControl()
    {
        var input = new TextInput();
        var root = new Column([new Row([input])]);
        await using var app = await StartAsync(root);
        app.Application.SetFocus(input);
        await PressAsync(app, Key.F12);
        Assert.Contains("Column > Row > TextInput", Screen(app));
    }

    [TestMethod]
    public async Task ThePanelNeverBlocksInputToControlsBeneathIt()
    {
        var pressed = 0;
        var button = new Button("Under", new Command("under", _ => { pressed++; return ValueTask.CompletedTask; }));
        var root = new Dock();
        root.Add(button);
        await using var app = await StartAsync(root, width: 100);
        await PressAsync(app, Key.F12);

        var x = Math.Min(button.Bounds.X + 1, 99);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(x, button.Bounds.Y)));
        await SettleAsync(app);
        Assert.AreEqual(1, pressed);
    }

    [TestMethod]
    public async Task F11OutlinesEveryControlsBounds()
    {
        var root = new Column([new Label("top"), new Row([new Panel2(), new Panel2()])]);
        await using var app = await StartAsync(root, width: 100, height: 12);
        var before = app.CaptureFrame();
        await PressAsync(app, Key.F11);
        Assert.IsTrue(app.Application.AreDevToolsOutlinesVisible);
        var after = app.CaptureFrame();
        var changed = 0;
        for (var y = 0; y < after.Size.Height; y++)
            for (var x = 0; x < after.Size.Width; x++)
                if (after[x, y].Glyph != before[x, y].Glyph) changed++;
        Assert.IsTrue(changed > 0, "outline box-drawing characters appeared");
        await PressAsync(app, Key.F11);
        Assert.IsFalse(app.Application.AreDevToolsOutlinesVisible);
    }

    private sealed class Panel2 : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(10, 4);
    }
}
