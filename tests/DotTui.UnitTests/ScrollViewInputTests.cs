// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-chaining")]
public sealed class ScrollViewInputTests
{
    /// <summary>A control of a fixed height that hosts one child at its full size.</summary>
    private sealed class Box(int height) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, height);
    }

    /// <summary>A control that takes every wheel event itself and counts them.</summary>
    private sealed class WheelEater(string text) : Control
    {
        public int Wheels { get; private set; }
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(text.Length, 1);
        protected override void RenderCore(Frame frame) => frame.Render(new Text(text), Bounds);
        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Action != MouseAction.Wheel) return false;
            Wheels++;
            return true;
        }
    }

    private static ScrollView Prefixed(string prefix, int count, Action<ScrollView>? configure = null, bool primary = false)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Follow = FollowMode.End, WheelLines = 1, ShowJumpToLatest = false, IsPrimary = primary };
        for (var i = 1; i <= count; i++) view.Add(new Line($"{prefix}{i}"));
        configure?.Invoke(view);
        return view;
    }

    private static async Task<TestApplication> StartAsync(Control root, int width, int height)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        return app;
    }

    private static ValueTask Focus(TestApplication app, Control control) => OnDispatcherAsync(app, () => app.Application.SetFocus(control));

    private static string[] Rows(params string[] rows) => rows;

    // ---- Wheel routing ----------------------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > routes wheel input to the scroll view under the pointer
    [TestMethod]
    public async Task TheWheelScrollsTheViewUnderThePointer()
    {
        var left = Prefixed("a", 7, primary: true);
        var right = Prefixed("b", 7);
        left.LayoutStyle = new LayoutStyle { Width = 10 };
        right.LayoutStyle = new LayoutStyle { Width = 10 };
        await using var app = await StartAsync(new Row([left, right]), 20, 4);

        app.Mouse(Wheel(15, 0));
        await SettleAsync(app);

        Assert.AreEqual(3, left.State.Offset.Y);
        Assert.AreEqual(2, right.State.Offset.Y);
        CollectionAssert.AreEqual(Rows("a4        b3", "a5        b4", "a6        b5", "a7        b6"), Screen(app));
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > applies runtime wheel line count updates
    // differs from pi: the line count is a ScrollView property read at each event, not a terminal option.
    [TestMethod]
    public async Task WheelLinesApplyToTheNextNotchWhateverTheSetting()
    {
        var view = Prefixed("l", 30);
        await using var app = await StartAsync(view, 20, 4);
        Assert.AreEqual(26, view.State.Offset.Y);

        view.WheelLines = 3;
        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.AreEqual(23, view.State.Offset.Y);

        view.WheelLines = 2;
        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.AreEqual(21, view.State.Offset.Y);

        view.WheelLines = 0;
        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.AreEqual(20, view.State.Offset.Y, "a value below 1 scrolls one row.");

        Assert.AreEqual(2, new ScrollView().WheelLines, "the default is today's two rows per notch.");
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > keeps an explicit dock fixed while the transcript scrolls
    [TestMethod]
    public async Task TheWheelOverADockFallsBackToThePrimaryView()
    {
        var transcript = Prefixed("line ", 8, primary: true);
        transcript.LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        var dock = new Column([new Label("editor"), new Label("footer")]);
        await using var app = await StartAsync(new Column([transcript, dock]), 20, 6);
        CollectionAssert.AreEqual(Rows("line 5", "line 6", "line 7", "line 8", "editor", "footer"), Screen(app));

        app.Mouse(Wheel(0, 5));
        await SettleAsync(app);

        CollectionAssert.AreEqual(Rows("line 4", "line 5", "line 6", "line 7", "editor", "footer"), Screen(app));
        Assert.IsFalse(transcript.IsAtEnd);

        await OnDispatcherAsync(app, () => { transcript.Add(new Line("line 9")); transcript.Add(new Line("line 10")); });
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("line 4", "line 5", "line 6", "line 7", "editor", "footer"), Screen(app), "content added while scrolled away does not move the transcript.");

        await OnDispatcherAsync(app, () => app.Application.ScrollPrimary(ScrollAction.Bottom));
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("line 7", "line 8", "line 9", "line 10", "editor", "footer"), Screen(app), "the dock stays fixed while the transcript jumps to its end.");
    }

    [TestMethod]
    public async Task AViewThatIsNotPrimaryDoesNotReceiveTheWheelOverOtherControls()
    {
        var transcript = Prefixed("line ", 8);
        transcript.LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        var dock = new Column([new Label("editor")]);
        await using var app = await StartAsync(new Column([transcript, dock]), 20, 5);

        app.Mouse(Wheel(0, 4));
        await SettleAsync(app);

        Assert.IsTrue(transcript.IsAtEnd);
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > lets mouse-aware components consume wheel events before viewport scrolling
    [TestMethod]
    public async Task AChildThatHandlesTheWheelItselfWinsOverTheView()
    {
        var eater = new WheelEater("eats the wheel");
        var view = Prefixed("l", 10);
        view.Add(eater);
        await using var app = await StartAsync(view, 20, 4);
        var before = view.State.Offset.Y;

        app.Mouse(Wheel(2, 3));
        await SettleAsync(app);

        Assert.AreEqual(1, eater.Wheels);
        Assert.AreEqual(before, view.State.Offset.Y);

        app.Mouse(Wheel(2, 0));
        await SettleAsync(app);
        Assert.AreEqual(before - 1, view.State.Offset.Y, "the same view scrolls when the pointer is over a child that does not take the wheel.");
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > ignores horizontal trackpad wheel events
    [TestMethod]
    public async Task HorizontalWheelReportsAreIgnored()
    {
        var view = Prefixed("l", 8);
        await using var app = await StartAsync(view, 20, 4);
        var before = view.State.Offset.Y;

        app.TypeText("\x1b[<66;1;1M\x1b[<67;1;1M");
        await SettleAsync(app);

        Assert.AreEqual(before, view.State.Offset.Y);
        CollectionAssert.AreEqual(Rows("l5", "l6", "l7", "l8"), Screen(app));
    }

    [TestMethod]
    public async Task TheWheelOverThePaddingStillScrollsTheView()
    {
        var view = Prefixed("l", 10);
        view.LayoutStyle = new LayoutStyle { Padding = new Insets(1, 3, 1, 3) };
        await using var app = await StartAsync(view, 20, 6);
        Assert.AreEqual(6, view.State.Offset.Y);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.AreEqual(5, view.State.Offset.Y, "the top-left padding cell belongs to the view.");

        app.Mouse(Wheel(19, 5));
        await SettleAsync(app);
        Assert.AreEqual(4, view.State.Offset.Y, "and so does the bottom-right one.");
    }

    [TestMethod]
    public async Task ShiftWheelScrollsABothAxesViewSideways()
    {
        var wide = new Line(new string('w', 40));
        var view = new ScrollView { WheelLines = 2 };
        view.Add(wide);
        await using var app = await StartAsync(view, 10, 3);

        app.Mouse(Wheel(0, 0, -1, KeyModifiers.Shift));
        await SettleAsync(app);
        Assert.AreEqual(new Point(2, 0), view.State.Offset);

        app.Mouse(Wheel(0, 0, 1, KeyModifiers.Shift));
        app.Mouse(Wheel(0, 0, 1, KeyModifiers.Shift));
        await SettleAsync(app);
        Assert.AreEqual(new Point(0, 0), view.State.Offset);
    }

    [TestMethod]
    public async Task TheWheelScrollsAHorizontalViewSideways()
    {
        var view = new ScrollView { Axes = ScrollAxes.Horizontal, WheelLines = 3 };
        view.Add(new Line(new string('a', 20)));
        view.Add(new Line(new string('b', 20)));
        await using var app = await StartAsync(view, 10, 2);

        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);

        Assert.AreEqual(new Point(3, 0), view.State.Offset);
        Assert.AreEqual("aaaaaaaaaa", Screen(app)[0]);
    }

    // ---- Chaining -------------------------------------------------------------------------------------------------------------------------------

    private static (ScrollView Outer, ScrollView Inner) Nested(Overscroll innerOverscroll)
    {
        var inner = new ScrollView { Axes = ScrollAxes.Vertical, WheelLines = 3, Overscroll = innerOverscroll };
        for (var i = 1; i <= 6; i++) inner.Add(new Line($"i{i}"));
        var box = new Box(2);
        box.Add(inner);
        var outer = new ScrollView { Axes = ScrollAxes.Vertical, WheelLines = 3, IsPrimary = true };
        outer.Add(box);
        for (var i = 1; i <= 5; i++) outer.Add(new Line($"tail{i}"));
        return (outer, inner);
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > chains unused wheel delta to an outer scroll view
    // differs from pi: a notch that moves the inner view at all is consumed whole (pi hands the unused remainder on), so the outer view moves on the next notch.
    [TestMethod]
    public async Task ANotchTheInnerViewCannotUseChainsToTheEnclosingView()
    {
        var (outer, inner) = Nested(Overscroll.Chain);
        await using var app = await StartAsync(outer, 20, 4);

        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);
        Assert.AreEqual(3, inner.State.Offset.Y);
        Assert.AreEqual(0, outer.State.Offset.Y);

        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);
        Assert.AreEqual(4, inner.State.Offset.Y, "the inner view uses what it can of the notch and consumes it whole.");
        Assert.AreEqual(0, outer.State.Offset.Y);

        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);
        Assert.AreEqual(4, inner.State.Offset.Y);
        Assert.AreEqual(3, outer.State.Offset.Y, "the inner view is at its end, so the notch chains to the outer view.");
    }

    [TestMethod]
    public async Task ContainKeepsTheNotchEvenWhenTheViewCannotMove()
    {
        var (outer, inner) = Nested(Overscroll.Contain);
        await using var app = await StartAsync(outer, 20, 4);

        for (var i = 0; i < 4; i++) app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);

        Assert.AreEqual(4, inner.State.Offset.Y);
        Assert.AreEqual(0, outer.State.Offset.Y, "a contained view swallows the notches it cannot use.");
    }

    [TestMethod]
    public async Task ChainingAlsoPassesAnUpwardNotchAtTheStart()
    {
        var (outer, inner) = Nested(Overscroll.Chain);
        await using var app = await StartAsync(outer, 20, 4);
        await OnDispatcherAsync(app, () => outer.Perform(ScrollAction.LineDown));
        await SettleAsync(app);
        Assert.AreEqual(1, outer.State.Offset.Y);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);

        Assert.AreEqual(0, inner.State.Offset.Y, "the inner view is at its start, so it does not take the notch.");
        Assert.AreEqual(0, outer.State.Offset.Y, "the upward notch reached the outer view, which moves up by its three rows (clamped).");
    }

    // ---- Keys and actions -------------------------------------------------------------------------------------------------------------------

    private static async Task<(TestApplication App, ScrollView View)> FocusedViewAsync(int lines, int height, Action<ScrollView>? configure = null)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Focusable = true, WheelLines = 1 };
        for (var i = 1; i <= lines; i++) view.Add(new Line($"line {i}"));
        configure?.Invoke(view);
        var app = await StartAsync(view, 20, height);
        await Focus(app, view);
        await SettleAsync(app);
        return (app, view);
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > supports configurable keyboard viewport navigation with four rows of page overlap
    // differs from pi: the keys are fixed on a focused ScrollView; an application binds its own keys to Application.ScrollPrimary.
    [TestMethod]
    public async Task PageKeysMoveByTheViewportLessFourRowsOfOverlap()
    {
        var (app, view) = await FocusedViewAsync(12, 8);
        await using var _ = app;
        CollectionAssert.AreEqual(Rows("line 1", "line 2", "line 3", "line 4", "line 5", "line 6", "line 7", "line 8"), Screen(app));

        app.Press("pageDown");
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("line 5", "line 6", "line 7", "line 8", "line 9", "line 10", "line 11", "line 12"), Screen(app));

        app.Press("pageUp");
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("line 1", "line 2", "line 3", "line 4", "line 5", "line 6", "line 7", "line 8"), Screen(app));

        app.Press("end");
        await SettleAsync(app);
        Assert.AreEqual(4, view.State.Offset.Y);
        app.Press("home");
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y);
    }

    [TestMethod]
    public async Task ArrowKeysMoveOneLine()
    {
        var (app, view) = await FocusedViewAsync(12, 8);
        await using var _ = app;

        app.Press("down");
        app.Press("down");
        await SettleAsync(app);
        Assert.AreEqual(2, view.State.Offset.Y);
        app.Press("up");
        await SettleAsync(app);
        Assert.AreEqual(1, view.State.Offset.Y);
    }

    [TestMethod]
    public async Task PageOverlapIsConfigurable()
    {
        var configured = new ScrollView { Axes = ScrollAxes.Vertical, PageOverlap = 1 };
        for (var i = 0; i < 40; i++) configured.Add(new Line($"line {i}"));
        await using var app = await StartAsync(configured, 20, 8);

        await OnDispatcherAsync(app, () => configured.Perform(ScrollAction.PageDown));

        Assert.AreEqual(7, configured.State.Offset.Y, "eight rows less one of overlap.");
        Assert.AreEqual(4, new ScrollView().PageOverlap);
    }

    [TestMethod]
    public async Task KeysAreIgnoredUnlessTheViewIsFocusedAndUnmodified()
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Focusable = true };
        for (var i = 1; i <= 12; i++) view.Add(new Line($"line {i}"));
        await using var app = await StartAsync(view, 20, 8);

        app.Press("pageDown");
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "not focused.");

        await Focus(app, view);
        app.Press("ctrl+pageDown");
        app.Press("shift+down");
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "modified keys are for the application to bind.");

        app.Press("pageDown");
        await SettleAsync(app);
        Assert.AreEqual(4, view.State.Offset.Y);
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > scrolls the transcript by half a page with custom bindings
    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > scrolls the transcript by one line with custom bindings
    [TestMethod]
    public async Task HalfPageAndLineActionsMoveFromThePrimaryViewWhateverHasFocus()
    {
        var transcript = Prefixed("line ", 30, primary: true);
        var editor = new TextInput { Focusable = true };
        var root = new Column([transcript, editor]);
        transcript.LayoutStyle = new LayoutStyle { FlexGrow = 1 };
        await using var app = await StartAsync(root, 20, 11);
        await Focus(app, editor);
        await SettleAsync(app);
        Assert.AreEqual(20, transcript.State.Offset.Y);
        Assert.AreEqual(10, transcript.State.ViewportExtent.Height);

        var performed = false;
        await OnDispatcherAsync(app, () => performed = app.Application.ScrollPrimary(ScrollAction.HalfPageUp));
        Assert.IsTrue(performed);
        await SettleAsync(app);
        Assert.AreEqual(15, transcript.State.Offset.Y, "half of the ten-row viewport.");

        await OnDispatcherAsync(app, () => app.Application.ScrollPrimary(ScrollAction.LineDown));
        await SettleAsync(app);
        Assert.AreEqual(16, transcript.State.Offset.Y);
        await OnDispatcherAsync(app, () => app.Application.ScrollPrimary(ScrollAction.LineUp));
        await OnDispatcherAsync(app, () => app.Application.ScrollPrimary(ScrollAction.HalfPageDown));
        await SettleAsync(app);
        Assert.AreEqual(20, transcript.State.Offset.Y);
        Assert.IsTrue(transcript.IsAtEnd);
        Assert.AreSame(editor, app.FocusedControl, "focus stayed in the editor.");
    }

    [TestMethod]
    public async Task TopAndBottomActionsStopAndResumeFollowing()
    {
        var view = Prefixed("l", 20, primary: true);
        await using var app = await StartAsync(view, 20, 5);

        await OnDispatcherAsync(app, () => view.Perform(ScrollAction.Top));
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y);
        Assert.IsFalse(view.IsAtEnd);
        await OnDispatcherAsync(app, () => view.Add(new Line("l21")));
        await SettleAsync(app);
        Assert.AreEqual(0, view.State.Offset.Y, "Top stopped following.");

        await OnDispatcherAsync(app, () => view.Perform(ScrollAction.Bottom));
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd);
        await OnDispatcherAsync(app, () => view.Add(new Line("l22")));
        await SettleAsync(app);
        Assert.AreEqual(17, view.State.Offset.Y, "Bottom started following again.");
    }

    [TestMethod]
    public void PerformRejectsAnUndefinedAction()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ScrollView().Perform((ScrollAction)99));
    }

    // ---- The primary view -----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ThePrimaryViewIsTheMostRecentlyMountedOneAndHandsBackOnRemoval()
    {
        var first = Prefixed("a", 3, primary: true);
        var second = Prefixed("b", 3, primary: true);
        var plain = Prefixed("c", 3);
        var root = new Column([first, plain]);
        await using var app = await StartAsync(root, 20, 6);
        Assert.AreSame(first, app.Application.PrimaryScrollView);

        await OnDispatcherAsync(app, () => root.Add(second));
        Assert.AreSame(second, app.Application.PrimaryScrollView, "the most recently mounted wins.");

        await OnDispatcherAsync(app, () => root.Remove(second));
        Assert.AreSame(first, app.Application.PrimaryScrollView);
        await OnDispatcherAsync(app, () => root.Remove(first));
        Assert.IsNull(app.Application.PrimaryScrollView);
        var performed = true;
        await OnDispatcherAsync(app, () => performed = app.Application.ScrollPrimary(ScrollAction.Top));
        Assert.IsFalse(performed);
        Assert.IsNull(new Application().PrimaryScrollView);
        Assert.IsFalse(new Application().ScrollPrimary(ScrollAction.Top));
    }

    // ---- ScrollIntoView -----------------------------------------------------------------------------------------------------------------------

    private static (ScrollView View, Line[] Rows) Rows100()
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Virtualize = true };
        var rows = Lines(100);
        foreach (var row in rows) view.Add(row);
        view.Arrange(new Rect(0, 0, 20, 10));
        return (view, rows);
    }

    [TestMethod]
    public void ScrollIntoViewNearestMovesAsLittleAsNeeded()
    {
        var (view, rows) = Rows100();

        view.ScrollIntoView(rows[5]);
        Assert.AreEqual(0, view.State.Offset.Y, "already visible.");

        view.ScrollIntoView(rows[50]);
        Assert.AreEqual(41, view.State.Offset.Y, "below the view: its end meets the viewport's end.");
        view.Arrange(new Rect(0, 0, 20, 10));

        view.ScrollIntoView(rows[30]);
        Assert.AreEqual(30, view.State.Offset.Y, "above the view: its start meets the viewport's start.");
    }

    [TestMethod]
    public void ScrollIntoViewAlignsStartCentreAndEnd()
    {
        var (view, rows) = Rows100();

        view.ScrollIntoView(rows[50], ScrollAlignment.Start);
        Assert.AreEqual(50, view.State.Offset.Y);
        view.ScrollIntoView(rows[50], ScrollAlignment.Center);
        Assert.AreEqual(45, view.State.Offset.Y, "row 50 lands on the sixth of ten viewport rows: five rows before it and four after.");
        view.ScrollIntoView(rows[50], ScrollAlignment.End);
        Assert.AreEqual(41, view.State.Offset.Y);
        view.ScrollIntoView(rows[99], ScrollAlignment.Start);
        Assert.AreEqual(90, view.State.Offset.Y, "clamped to the end of the content.");
    }

    [TestMethod]
    public void ScrollIntoViewReachesADescendantInsideAChild()
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical };
        var tall = new Box(30);
        var inner = new Line("target");
        tall.Add(inner);
        view.Add(new Line("before"));
        view.Add(tall);
        view.Arrange(new Rect(0, 0, 20, 5));

        view.ScrollIntoView(inner, ScrollAlignment.Start);

        Assert.AreEqual(1, view.State.Offset.Y);
    }

    [TestMethod]
    public void ScrollIntoViewRejectsAControlOutsideTheView()
    {
        var (view, _) = Rows100();

        Assert.ThrowsExactly<ArgumentException>(() => view.ScrollIntoView(new Line("stranger")));
        Assert.ThrowsExactly<ArgumentNullException>(() => view.ScrollIntoView(null!));
    }

    [TestMethod]
    public void ScrollIntoViewIgnoresAHiddenChild()
    {
        var (view, rows) = Rows100();
        rows[50].IsVisible = false;
        view.Arrange(new Rect(0, 0, 20, 10));

        view.ScrollIntoView(rows[50]);

        Assert.AreEqual(0, view.State.Offset.Y);
    }

    [TestMethod]
    public void ScrollIntoViewHonoursPaddingAndMargins()
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, LayoutStyle = new LayoutStyle { Padding = new Insets(1, 0, 1, 0), Gap = 1 } };
        var rows = Lines(20);
        foreach (var row in rows) { row.LayoutStyle = new LayoutStyle { Margin = new Insets(0, 0, 1, 0) }; view.Add(row); }
        view.Arrange(new Rect(0, 0, 20, 10));

        view.ScrollIntoView(rows[10], ScrollAlignment.Start);

        Assert.AreEqual(30, view.State.Offset.Y, "each row takes a row, a margin row and a gap row: the eleventh starts at 30.");
    }
}
