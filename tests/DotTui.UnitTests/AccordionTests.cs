// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:accordion")]
public sealed class AccordionTests
{
    private sealed class Fixture
    {
        public Label AlphaBody { get; } = new("alpha body");
        public TextInput BetaInput { get; } = new();
        public Button GammaButton { get; } = new("Go");
        public Accordion Accordion { get; }

        public Fixture(bool allowMultiple = false)
        {
            Accordion = new Accordion
            {
                AllowMultipleExpanded = allowMultiple,
                Sections =
                [
                    new AccordionSection("Alpha", AlphaBody),
                    new AccordionSection("Beta", BetaInput),
                    new AccordionSection("Gamma", GammaButton),
                ],
            };
        }
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        app.SendKey(new KeyEvent(key, modifiers));
        await SettleAsync(app);
    }

    private static string[] Rows(TestApplication app)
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

    private static int RowOf(TestApplication app, string text) => Array.FindIndex(Rows(app), r => r.Contains(text, StringComparison.Ordinal));

    private static async Task<(TestApplication App, Fixture Fixture)> OpenAsync(bool allowMultiple = false)
    {
        var fixture = new Fixture(allowMultiple);
        var app = new TestApplication(fixture.Accordion, new Size(40, 14));
        await SettleAsync(app);
        return (app, fixture);
    }

    private static async Task ClickAsync(TestApplication app, Point at)
    {
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, at));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, at));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task EverySectionStartsCollapsedWithARightPointingGlyph()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        CollectionAssert.AreEqual(Array.Empty<int>(), fixture.Accordion.ExpandedIndices.ToArray());
        CollectionAssert.AreEqual(new[] { "\u25b8 Alpha", "\u25b8 Beta", "\u25b8 Gamma" }, Rows(app).Take(3).ToArray());
        Assert.AreEqual(-1, RowOf(app, "alpha body"), "collapsed content is not drawn");
    }

    [TestMethod]
    public async Task EnterAndSpaceToggleTheFocusedHeaderAndShowItsContentBelowIt()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Enter);
        var rows = Rows(app);
        Assert.AreEqual("\u25be Alpha", rows[0]);
        Assert.AreEqual("  alpha body", rows[1], "content sits under its header, indented by two columns");
        Assert.AreEqual("\u25b8 Beta", rows[2], "the following headers move down");
        CollectionAssert.AreEqual(new[] { 0 }, fixture.Accordion.ExpandedIndices.ToArray());

        await PressAsync(app, Key.Space);
        Assert.AreEqual("\u25b8 Alpha", Rows(app)[0]);
        Assert.AreEqual(0, fixture.Accordion.ExpandedIndices.Count);

        app.TypeText(" ");
        await SettleAsync(app);
        Assert.AreEqual("\u25be Alpha", Rows(app)[0], "a space typed as text toggles too, as a real terminal delivers it");
    }

    [TestMethod]
    public async Task AClickOnAHeaderTogglesIt()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await ClickAsync(app, new Point(3, 1));
        CollectionAssert.AreEqual(new[] { 1 }, fixture.Accordion.ExpandedIndices.ToArray());
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 1 }, "a click also focuses the header");
        Assert.AreEqual("\u25be Beta", Rows(app)[1]);
        await ClickAsync(app, new Point(3, 1));
        Assert.AreEqual(0, fixture.Accordion.ExpandedIndices.Count);
    }

    [TestMethod]
    public async Task OpeningASectionClosesTheOthersByDefault()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await ClickAsync(app, new Point(3, 0));
        CollectionAssert.AreEqual(new[] { 0 }, fixture.Accordion.ExpandedIndices.ToArray());
        await ClickAsync(app, new Point(3, 2)); // rows are now Alpha, its body, Beta, Gamma
        CollectionAssert.AreEqual(new[] { 1 }, fixture.Accordion.ExpandedIndices.ToArray(), "Beta opened and Alpha closed");
        Assert.AreEqual(-1, RowOf(app, "alpha body"));
    }

    [TestMethod]
    public async Task SeveralSectionsStayOpenWhenAllowed()
    {
        var (app, fixture) = await OpenAsync(allowMultiple: true);
        await using var _ = app;
        await ClickAsync(app, new Point(3, 0));
        await ClickAsync(app, new Point(3, 2));
        CollectionAssert.AreEqual(new[] { 0, 1 }, fixture.Accordion.ExpandedIndices.ToArray());
        var rows = Rows(app);
        Assert.AreEqual("\u25be Alpha", rows[0]);
        Assert.AreEqual("  alpha body", rows[1]);
        Assert.AreEqual("\u25be Beta", rows[2]);
    }

    [TestMethod]
    public async Task UpAndDownMoveBetweenHeadersAndStopAtTheEnds()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        fixture.Accordion.SetExpanded(0, true);
        await SettleAsync(app);
        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Up);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 0 }, "Up on the first header stays on it");
        await PressAsync(app, Key.Down);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 2 }, "Down skips the open content and lands on Beta's header");
        await PressAsync(app, Key.Down);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 3 });
        await PressAsync(app, Key.Down);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 3 }, "Down on the last header stays on it");
        await PressAsync(app, Key.Up);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 2 });
    }

    [TestMethod]
    public async Task OnlyOpenSectionsControlsTakeFocus()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        var visited = new List<Control>();
        for (var i = 0; i < 4; i++)
        {
            await PressAsync(app, Key.Tab);
            visited.Add(app.FocusedControl!);
        }
        Assert.IsFalse(visited.Contains(fixture.BetaInput) || visited.Contains(fixture.GammaButton), "collapsed content is skipped");

        fixture.Accordion.SetExpanded(1, true);
        await SettleAsync(app);
        visited.Clear();
        for (var i = 0; i < 5; i++)
        {
            await PressAsync(app, Key.Tab);
            visited.Add(app.FocusedControl!);
        }
        Assert.IsTrue(visited.Contains(fixture.BetaInput), "an opened section's control is reachable");
        Assert.IsFalse(visited.Contains(fixture.GammaButton));
    }

    [TestMethod]
    public async Task ClosingASectionWithFocusInsideItMovesFocusToItsHeader()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        fixture.Accordion.SetExpanded(1, true);
        await SettleAsync(app);
        await PressAsync(app, Key.Tab); // Alpha header
        await PressAsync(app, Key.Tab); // Beta header
        await PressAsync(app, Key.Tab); // Beta's input
        Assert.AreSame(fixture.BetaInput, app.FocusedControl);
        fixture.Accordion.SetExpanded(1, false);
        await SettleAsync(app);
        Assert.IsTrue(app.FocusedControl is { Bounds.Y: 1 }, "focus lands on Beta's header rather than being lost");
    }

    [TestMethod]
    public async Task ExpandedContentIsInteractive()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        fixture.Accordion.SetExpanded(1, true);
        await SettleAsync(app);
        await ClickAsync(app, new Point(4, 2));
        Assert.AreSame(fixture.BetaInput, app.FocusedControl);
        app.TypeText("hi");
        await SettleAsync(app);
        Assert.AreEqual("hi", fixture.BetaInput.Text);
        Assert.IsTrue(RowOf(app, "hi") == 2);
    }

    [TestMethod]
    public void SetExpandedRejectsAnIndexOutsideTheSections()
    {
        var fixture = new Fixture();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => fixture.Accordion.SetExpanded(3, true));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => fixture.Accordion.SetExpanded(-1, true));
    }
}
