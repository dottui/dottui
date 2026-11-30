// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-chaining")]
public sealed class ScrollbarTests
{
    private static async Task<TestApplication> StartAsync(Control root, int width, int height)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        return app;
    }

    private static void Mouse(TestApplication app, MouseAction action, int x, int y) =>
        app.Mouse(new MouseEvent(action, MouseButton.Left, new Point(x, y)));

    private static ScrollView Tall(ScrollbarVisibility bar, int lines = 50, Action<ScrollView>? configure = null)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Scrollbar = bar, WheelLines = 1 };
        for (var i = 1; i <= lines; i++) view.Add(new Line($"line {i}"));
        configure?.Invoke(view);
        return view;
    }

    private sealed class Sized(int width, int height) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(width, height);
    }

    private static string Column(TestApplication app, int x)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < frame.Size.Height; y++) text.Append(frame[x, y].Glyph);
        return text.ToString();
    }

    // ---- Visibility ---------------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnAutoBarAppearsOnlyWhileTheContentOverflowsAndTheChildrenWrapInTheNarrowerWidth()
    {
        var text = new ScrollViewVirtualizationTests.WrapText(new string('a', 30));
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Scrollbar = ScrollbarVisibility.Auto };
        view.Add(text);
        await using var app = await StartAsync(view, 10, 4);
        Assert.IsFalse(view.IsScrollbarVisible, "three rows fit in four.");
        Assert.AreEqual(10, text.Bounds.Width);

        await OnDispatcherAsync(app, () => { text.Text = new string('a', 50); text.Invalidate(); });
        await SettleAsync(app);
        Assert.IsTrue(view.IsScrollbarVisible, "five rows at width ten overflow four.");
        Assert.AreEqual(9, text.Bounds.Width, "the bar takes the last column.");
        Assert.AreEqual(6, view.State.ContentExtent.Height, "and wrapping at nine makes six rows.");
        Assert.AreEqual(9, view.State.ContentExtent.Width);
        Assert.AreEqual("███", Column(app, 9).Replace("░", ""), "a three-row thumb over a four-row track: six rows of content, four visible.");

        await OnDispatcherAsync(app, () => { text.Text = new string('a', 20); text.Invalidate(); });
        await SettleAsync(app);
        Assert.IsFalse(view.IsScrollbarVisible);
        Assert.AreEqual(10, text.Bounds.Width, "the column is given back and the text reflows.");
    }

    [TestMethod]
    public async Task AnAlwaysBarShowsEvenWhenTheContentFitsAndHiddenReservesNothing()
    {
        var always = Tall(ScrollbarVisibility.Always, 2);
        await using var appAlways = await StartAsync(always, 10, 4);
        Assert.IsTrue(always.IsScrollbarVisible);
        Assert.AreEqual("████", Column(appAlways, 9), "the thumb fills the track when everything is visible.");

        var hidden = Tall(ScrollbarVisibility.Hidden, 50);
        await using var appHidden = await StartAsync(hidden, 10, 4);
        Assert.IsFalse(hidden.IsScrollbarVisible);
        Assert.AreEqual(10, hidden.State.ViewportExtent.Width);
        Assert.IsFalse(Column(appHidden, 9).Contains('█') || Column(appHidden, 9).Contains('░'));
        Assert.AreEqual(ScrollbarVisibility.Hidden, new ScrollView().Scrollbar);
    }

    [TestMethod]
    public async Task TheBarIsDrawnWithTheScrollbarTokens()
    {
        var view = Tall(ScrollbarVisibility.Always);
        await using var app = await StartAsync(view, 10, 10);
        var theme = Theme.LoadJson("""{"name":"t","base":"dark","tokens":{"scrollbarTrack":{"fg":"#112233"},"scrollbarThumb":{"fg":"#445566"}}}"""u8.ToArray());
        await OnDispatcherAsync(app, () => app.Application.SetTheme(theme));
        await SettleAsync(app);

        var frame = app.CaptureFrame();
        Assert.AreEqual("█", frame[9, 0].Glyph);
        Assert.AreEqual(Color.Rgb(0x44, 0x55, 0x66), frame[9, 0].Style.Foreground, "the thumb takes scrollbarThumb.");
        Assert.AreEqual("░", frame[9, 5].Glyph);
        Assert.AreEqual(Color.Rgb(0x11, 0x22, 0x33), frame[9, 5].Style.Foreground, "the track takes scrollbarTrack.");
    }

    // ---- Press and drag (the view's own bar) ---------------------------------------------------------------------------------------------

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > jumps to a scrollbar track position and continues dragging from there
    [TestMethod]
    public async Task APressOnTheTrackJumpsThereAndTheDragContinuesFromThatPoint()
    {
        var view = Tall(ScrollbarVisibility.Always);
        await using var app = await StartAsync(view, 10, 10);
        Assert.AreEqual(0, view.State.Offset.Y);

        Mouse(app, MouseAction.Press, 9, 5);
        await SettleAsync(app);
        Assert.AreEqual(20, view.State.Offset.Y);

        Mouse(app, MouseAction.Drag, 9, 9);
        await SettleAsync(app);
        Assert.AreEqual(40, view.State.Offset.Y);

        Mouse(app, MouseAction.Release, 9, 9);
        await SettleAsync(app);
        Assert.AreEqual(40, view.State.Offset.Y);
        Assert.AreEqual("line 41", Screen(app)[0].TrimEnd('░', '█', ' '));
    }

    [TestMethod]
    public async Task APressOnTheThumbHoldsItWhereGrabbedInsteadOfJumping()
    {
        var view = Tall(ScrollbarVisibility.Always);
        await using var app = await StartAsync(view, 10, 10);

        Mouse(app, MouseAction.Press, 9, 1);
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "row 1 is on the two-row thumb: no jump.");

        Mouse(app, MouseAction.Drag, 9, 5);
        await SettleAsync(app);
        Assert.AreEqual(20, view.State.Offset.Y, "the thumb's second cell follows the pointer to row 5: the thumb starts at row 4.");
    }

    [TestMethod]
    public async Task TheDragContinuesWhereverThePointerGoesUntilRelease()
    {
        var view = Tall(ScrollbarVisibility.Always);
        await using var app = await StartAsync(view, 10, 10);

        Mouse(app, MouseAction.Press, 9, 5);
        Mouse(app, MouseAction.Drag, 2, 9);
        await SettleAsync(app);
        Assert.AreEqual(40, view.State.Offset.Y, "the pointer left the bar's column but the drag goes on.");

        Mouse(app, MouseAction.Release, 2, 9);
        Mouse(app, MouseAction.Drag, 2, 0);
        await SettleAsync(app);
        Assert.AreEqual(40, view.State.Offset.Y, "after the release a drag no longer moves the view.");
    }

    [TestMethod]
    public async Task APressOnTheBarNeverReachesAChild()
    {
        var clicks = 0;
        var view = Tall(ScrollbarVisibility.Always, 3, v => v.Add(new ClickCounter(() => clicks++)));
        await using var app = await StartAsync(view, 10, 10);

        Mouse(app, MouseAction.Press, 9, 3);
        Mouse(app, MouseAction.Release, 9, 3);
        await SettleAsync(app);

        Assert.AreEqual(0, clicks, "the bar's column is not a child's.");
        Mouse(app, MouseAction.Press, 2, 3);
        Mouse(app, MouseAction.Release, 2, 3);
        await SettleAsync(app);
        Assert.AreEqual(1, clicks, "while the same row elsewhere is.");
    }

    private sealed class ClickCounter(Action clicked) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, 1);
        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Action != MouseAction.Press) return false;
            clicked();
            return true;
        }
    }

    // ---- The jump label and the bar --------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > keeps the jump-to-end indicator centered as the auto scrollbar hides and reappears
    // differs from pi: there is no hover reveal or hide timer; the three visibilities stand in for the bar hiding and reappearing.
    [TestMethod]
    [DataRow(ScrollbarVisibility.Hidden)]
    [DataRow(ScrollbarVisibility.Auto)]
    [DataRow(ScrollbarVisibility.Always)]
    public async Task TheJumpLabelStaysCentredWhateverTheScrollbarDoes(ScrollbarVisibility visibility)
    {
        const string label = " ↓ Jump to latest message · End ";
        var configured = Fill(new ScrollView { Axes = ScrollAxes.Vertical, Scrollbar = visibility, Follow = FollowMode.End, WheelLines = 1, JumpToLatestLabel = label }, 20);
        await using var app = await StartAsync(configured, 80, 6);

        app.Mouse(Wheel(79, 0));
        await SettleAsync(app);

        Assert.IsFalse(configured.IsAtEnd);
        Assert.AreEqual(24, Screen(app)[5].IndexOf(label.TrimEnd(), StringComparison.Ordinal), $"{visibility}: (80 - 32) / 2");
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > leaves the scrollbar visible and clickable when the jump-to-end indicator spans the transcript
    [TestMethod]
    public async Task ALabelAsWideAsTheViewLeavesTheBarColumnAlone()
    {
        var configured = Fill(new ScrollView { Axes = ScrollAxes.Vertical, Scrollbar = ScrollbarVisibility.Always, Follow = FollowMode.End, WheelLines = 1, JumpToLatestLabel = new string('↓', 30), LayoutStyle = new LayoutStyle { FlexGrow = 1 } }, 12);
        var dock = new Column([new Label("editor"), new Label("footer")]);
        await using var app = await StartAsync(new Column([configured, dock]), 30, 6);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.IsFalse(configured.IsAtEnd);
        Assert.AreEqual(new string('↓', 29) + "█", Screen(app)[3], "the label stops short of the bar.");

        Mouse(app, MouseAction.Press, 29, 3);
        Mouse(app, MouseAction.Release, 29, 3);
        await SettleAsync(app);
        Assert.IsFalse(configured.IsAtEnd, "the press landed on the bar's thumb, not on the label.");
    }

    // ---- Padding, margins and the other axes ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task PaddingKeepsTheBarOnTheLastColumnAndTheViewportRows()
    {
        var view = Tall(ScrollbarVisibility.Always, 12, v => v.LayoutStyle = new LayoutStyle { Padding = new Insets(1, 2, 1, 0) });
        await using var app = await StartAsync(view, 20, 8);

        Assert.AreEqual(new Size(17, 6), view.State.ViewportExtent, "20 columns less 2 of padding and 1 of bar; 8 rows less 2 of padding.");
        var column = Column(app, 19);
        Assert.AreEqual(" ", column[0].ToString(), "the top padding row has no bar.");
        Assert.AreEqual(" ", column[7].ToString(), "nor has the bottom one.");
        Assert.IsTrue(column[1..7].All(c => c is '█' or '░'));
        Assert.AreEqual("line 1", Screen(app)[1][..17].TrimEnd(), "the children keep clear of the padding and the bar.");
    }

    [TestMethod]
    public async Task MarginsAreMeasuredInsideTheNarrowedWidth()
    {
        var wrap = new ScrollViewVirtualizationTests.WrapText(new string('a', 24)) { LayoutStyle = new LayoutStyle { Margin = new Insets(0, 1, 0, 1) } };
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Scrollbar = ScrollbarVisibility.Always };
        view.Add(wrap);
        await using var app = await StartAsync(view, 12, 4);

        Assert.AreEqual(new Rect(1, 0, 9, 3), wrap.Bounds, "twelve columns less the bar, a margin each side: nine, and 24 characters take three rows.");
    }

    [TestMethod]
    public async Task AHorizontalViewDrawsItsBarOnTheLastRow()
    {
        var view = new ScrollView { Axes = ScrollAxes.Horizontal, Scrollbar = ScrollbarVisibility.Auto };
        view.Add(new Line(new string('a', 20)));
        view.Add(new Line(new string('b', 20)));
        await using var app = await StartAsync(view, 10, 3);

        Assert.IsTrue(view.IsScrollbarVisible);
        Assert.AreEqual(new Size(10, 2), view.State.ViewportExtent, "the bar takes the last row.");
        var rows = Screen(app);
        Assert.IsTrue(rows[2].All(c => c is '█' or '░'), "the last row is the bar.");
        Assert.AreEqual(10, rows[2].Length);

        Mouse(app, MouseAction.Press, 9, 2);
        await SettleAsync(app);
        Assert.AreEqual(30, view.State.Offset.X, "a press at the far end of the track scrolls to the end (40 columns of content, 10 visible).");
    }

    [TestMethod]
    public async Task ABothAxesViewDrawsAVerticalBarWhenTheContentIsTallerThanTheViewport()
    {
        var view = new ScrollView { Scrollbar = ScrollbarVisibility.Auto };
        view.Add(new Sized(40, 10));
        await using var app = await StartAsync(view, 10, 4);

        Assert.IsTrue(view.IsScrollbarVisible);
        Assert.AreEqual(9, view.State.ViewportExtent.Width);
        Assert.IsTrue(Column(app, 9).All(c => c is '█' or '░'));
    }

    // ---- The standalone Scrollbar control ---------------------------------------------------------------------------------------------

    private static (ScrollView View, Scrollbar Bar, Row Root) Beside(FollowMode follow = FollowMode.None)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, WheelLines = 1, Follow = follow, ShowJumpToLatest = false, LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        for (var i = 1; i <= 50; i++) view.Add(new Line($"line {i}"));
        var bar = new Scrollbar { Target = view.State, LayoutStyle = new LayoutStyle { Width = 1 } };
        return (view, bar, new Row([view, bar]));
    }

    [TestMethod]
    public async Task TheScrollbarControlPressesAndDragsLikeTheViewsOwnBar()
    {
        var (view, _, root) = Beside();
        await using var app = await StartAsync(root, 10, 10);

        Mouse(app, MouseAction.Press, 9, 5);
        await SettleAsync(app);
        Assert.AreEqual(20, view.State.Offset.Y);
        Mouse(app, MouseAction.Drag, 9, 9);
        await SettleAsync(app);
        Assert.AreEqual(40, view.State.Offset.Y);
        Mouse(app, MouseAction.Release, 9, 9);
        await SettleAsync(app);

        Mouse(app, MouseAction.Press, 9, 1);
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "the thumb is at rows 8-9, so row 1 is on the track: the thumb jumps to put its middle there, which is the top.");
    }

    [TestMethod]
    public async Task TheScrollbarControlUsesTheScrollbarTokens()
    {
        var (_, _, root) = Beside();
        await using var app = await StartAsync(root, 10, 10);
        var theme = Theme.LoadJson("""{"name":"t","base":"dark","tokens":{"scrollbarTrack":{"fg":"#112233"},"scrollbarThumb":{"fg":"#445566"}}}"""u8.ToArray());
        await OnDispatcherAsync(app, () => app.Application.SetTheme(theme));
        await SettleAsync(app);

        var frame = app.CaptureFrame();
        Assert.AreEqual(Color.Rgb(0x44, 0x55, 0x66), frame[9, 0].Style.Foreground);
        Assert.AreEqual(Color.Rgb(0x11, 0x22, 0x33), frame[9, 9].Style.Foreground);
    }

    [TestMethod]
    public async Task APressOnABarBesideAFollowingViewStopsItFollowing()
    {
        var (view, _, root) = Beside(FollowMode.End);
        await using var app = await StartAsync(root, 10, 10);
        Assert.AreEqual(40, view.State.Offset.Y);

        Mouse(app, MouseAction.Press, 9, 0);
        Mouse(app, MouseAction.Release, 9, 0);
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y);

        await OnDispatcherAsync(app, () => view.Add(new Line("line 51")));
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "the view did not drag the offset back to the end.");

        Mouse(app, MouseAction.Press, 9, 9);
        Mouse(app, MouseAction.Release, 9, 9);
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd);
        await OnDispatcherAsync(app, () => view.Add(new Line("line 52")));
        await SettleAsync(app);
        Assert.AreEqual(42, view.State.Offset.Y, "a bar press that reaches the end makes the view follow again.");
    }

    [TestMethod]
    public void TheGeometryPutsTheThumbInProportion()
    {
        var geometry = ScrollbarGeometry.Compute(10, 10, 50, 0);
        Assert.AreEqual(2, geometry.ThumbLength);
        Assert.AreEqual(0, geometry.ThumbStart);
        Assert.AreEqual(8, ScrollbarGeometry.Compute(10, 10, 50, 40).ThumbStart);
        Assert.AreEqual(10, ScrollbarGeometry.Compute(10, 10, 5, 0).ThumbLength, "content that fits fills the track.");
        Assert.AreEqual(1, ScrollbarGeometry.Compute(10, 1, 1000, 0).ThumbLength, "never shorter than one cell.");
        Assert.AreEqual(0, ScrollbarGeometry.Compute(1, 5, 50, 20).ThumbStart, "a one-cell track has nowhere to travel.");
        Assert.AreEqual(0, ScrollbarGeometry.Compute(10, 10, 5, 0).OffsetFor(7, 0));
    }
}
