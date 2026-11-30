// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-follow-end")]
public sealed class ScrollViewFollowEndTests
{
    private static string[] Rows(params string[] rows) => rows;

    private static async Task AppendAsync(TestApplication app, ScrollView view, int first, int count)
    {
        await OnDispatcherAsync(app, () => { foreach (var line in Lines(count, first)) view.Add(line); });
        await SettleAsync(app);
    }

    private static async Task<TestApplication> StartAsync(Control root, int width, int height)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        return app;
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > renders a terminal-height viewport and preserves manual scroll position
    // differs from pi: the view is a retained ScrollView, so the manual scroll is a wheel notch of WheelLines (1 here) rows on the view under the pointer, and the jump label (off here: the viewport has no dock to keep it from covering the last row) is a ScrollView feature.
    [TestMethod]
    public async Task ARenderedViewportShowsTheEndAndPreservesAManualScrollPosition()
    {
        var view = Fill(new ScrollView { Axes = ScrollAxes.Vertical, Follow = FollowMode.End, WheelLines = 1, ShowJumpToLatest = false }, 10);
        await using var app = await StartAsync(view, 20, 4);
        CollectionAssert.AreEqual(Rows("line 7", "line 8", "line 9", "line 10"), Screen(app));
        Assert.IsTrue(view.IsAtEnd);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("line 6", "line 7", "line 8", "line 9"), Screen(app));
        Assert.AreEqual(5, view.State.Offset.Y);
        Assert.IsFalse(view.IsAtEnd);

        await AppendAsync(app, view, 11, 2);
        CollectionAssert.AreEqual(Rows("line 6", "line 7", "line 8", "line 9"), Screen(app), "content added while scrolled away does not move the view.");
    }

    [TestMethod]
    public async Task ItSticksToTheEndWhileContentIsAppended()
    {
        var view = Transcript(6);
        await using var app = await StartAsync(view, 20, 4);

        await AppendAsync(app, view, 7, 1);
        CollectionAssert.AreEqual(Rows("line 4", "line 5", "line 6", "line 7"), Screen(app));
        await AppendAsync(app, view, 8, 3);
        CollectionAssert.AreEqual(Rows("line 7", "line 8", "line 9", "line 10"), Screen(app));
        Assert.IsTrue(view.IsAtEnd);
    }

    [TestMethod]
    public async Task AUserScrollAwayReleasesFollowAndReachingTheEndAgainResumesIt()
    {
        var view = Transcript(10);
        await using var app = await StartAsync(view, 20, 4);

        Notch(app, 0, 0, 2);
        await SettleAsync(app);
        Assert.AreEqual(4, view.State.Offset.Y);
        await AppendAsync(app, view, 11, 1);
        Assert.AreEqual(4, view.State.Offset.Y, "released: appended content leaves the offset alone.");
        Assert.IsFalse(view.IsAtEnd);

        Notch(app, 0, 0, -7);
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd);
        await AppendAsync(app, view, 12, 2);
        CollectionAssert.AreEqual(Rows("line 10", "line 11", "line 12", "line 13"), Screen(app), "reaching the end by hand follows again.");
        Assert.IsTrue(view.IsAtEnd);
    }

    [TestMethod]
    public async Task IsAtEndChangedFiresOnEveryChange()
    {
        var view = Transcript(10);
        var raised = new List<bool>();
        view.IsAtEndChanged += (_, _) => raised.Add(view.IsAtEnd);
        await using var app = await StartAsync(view, 20, 4);
        var initial = raised.Count;

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);
        await OnDispatcherAsync(app, () => view.Add(new Line("more")));
        await SettleAsync(app);

        CollectionAssert.AreEqual(new[] { false, true }, raised.Skip(initial).ToArray(), "leaving the end and returning to it; growing while following stays at the end.");
    }

    [TestMethod]
    public async Task ContentThatFitsIsAtTheEndAndNeverShowsTheIndicator()
    {
        var view = Transcript(2);
        await using var app = await StartAsync(view, 30, 4);

        Assert.IsTrue(view.IsAtEnd);
        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd);
        Assert.IsFalse(Screen(app).Any(r => r.Contains("Jump")));
    }

    [TestMethod]
    public async Task SettingFollowAtRuntimeJumpsToTheEndAtTheNextArrange()
    {
        var view = Transcript(10, v => v.Follow = FollowMode.None);
        await using var app = await StartAsync(view, 20, 4);
        CollectionAssert.AreEqual(Rows("line 1", "line 2", "line 3", "line 4"), Screen(app));

        await OnDispatcherAsync(app, () => view.Follow = FollowMode.End);
        await SettleAsync(app);

        CollectionAssert.AreEqual(Rows("line 7", "line 8", "line 9", "line 10"), Screen(app));
    }

    [TestMethod]
    public async Task ContentThatShrinksBackToTheEndStartsFollowingAgain()
    {
        var view = Transcript(10);
        await using var app = await StartAsync(view, 20, 4);
        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.IsFalse(view.IsAtEnd);

        await OnDispatcherAsync(app, () => { for (var i = 0; i < 3; i++) view.Remove(view.Children[^1]); });
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd, "the offset was clamped to the new end.");
        await AppendAsync(app, view, 8, 1);

        CollectionAssert.AreEqual(Rows("line 5", "line 6", "line 7", "line 8"), Screen(app));
    }

    // ---- The jump-to-latest indicator ------------------------------------------------------------------------------------------------------------

    private static async Task<(TestApplication App, ScrollView View)> DockedTranscriptAsync(int lines, string label)
    {
        var configured = Fill(new ScrollView { Axes = ScrollAxes.Vertical, Follow = FollowMode.End, WheelLines = 1, JumpToLatestLabel = label, LayoutStyle = new LayoutStyle { FlexGrow = 1 } }, lines);
        var dock = new Column([new Label("editor"), new Label("footer")]);
        var app = await StartAsync(new Column([configured, dock]), 30, 6);
        return (app, configured);
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > shows a clickable jump-to-end indicator on the transcript's last row while scrolled up
    [TestMethod]
    public async Task AClickableIndicatorShowsOnTheLastRowWhileScrolledUp()
    {
        var (app, view) = await DockedTranscriptAsync(8, " ↓ Jump to end ");
        await using var _ = app;
        Assert.IsFalse(Screen(app).Any(r => r.Contains("Jump to end")));

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);
        Assert.IsFalse(view.IsAtEnd);
        var rows = Screen(app);
        Assert.AreEqual("line 7  ↓ Jump to end", rows[3]);
        Assert.AreEqual("editor", rows[4]);

        // Pressing next to the label does not jump.
        Click(app, 2, 3);
        await SettleAsync(app);
        Assert.IsFalse(view.IsAtEnd);

        Click(app, 15, 3);
        await SettleAsync(app);
        Assert.IsTrue(view.IsAtEnd);
        CollectionAssert.AreEqual(Rows("line 5", "line 6", "line 7", "line 8", "editor", "footer"), Screen(app));
    }

    // pi: packages/tui/test/tui-alt-screen.test.ts > TuiAltScreen > never shows the jump-to-end indicator for a primary scroll view without follow-end
    [TestMethod]
    public async Task TheIndicatorNeverShowsWithoutFollowEnd()
    {
        var view = Transcript(5, v => v.Follow = FollowMode.None);
        await using var app = await StartAsync(view, 30, 3);

        Assert.IsFalse(view.IsAtEnd);
        Assert.IsFalse(Screen(app).Any(r => r.Contains("Jump")));
        app.Mouse(Wheel(0, 0, -1));
        await SettleAsync(app);
        app.Mouse(Wheel(0, 0, 1));
        await SettleAsync(app);
        Assert.IsFalse(Screen(app).Any(r => r.Contains("Jump")));
    }

    [TestMethod]
    public async Task ShowJumpToLatestCanBeTurnedOff()
    {
        var quiet = Fill(new ScrollView { Axes = ScrollAxes.Vertical, Follow = FollowMode.End, WheelLines = 1, ShowJumpToLatest = false }, 10);
        await using var app = await StartAsync(quiet, 30, 4);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);

        Assert.IsFalse(quiet.IsAtEnd);
        Assert.IsFalse(Screen(app).Any(r => r.Contains("Jump")));
    }

    [TestMethod]
    public async Task TheDefaultLabelIsCentredOnTheLastViewportRow()
    {
        var view = Transcript(10);
        await using var app = await StartAsync(view, 30, 4);

        app.Mouse(Wheel(0, 0));
        await SettleAsync(app);

        var row = Screen(app)[3];
        Assert.AreEqual("↓ Jump to latest", view.JumpToLatestLabel);
        Assert.AreEqual((30 - view.JumpToLatestLabel.Length) / 2, row.IndexOf("↓ Jump to latest", StringComparison.Ordinal));
    }

    // ---- Padding and margins ----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task PaddingAndMarginsKeepTheLastChildFullyInViewWhileFollowing()
    {
        var view = new ScrollView
        {
            Axes = ScrollAxes.Vertical,
            Follow = FollowMode.End,
            WheelLines = 1,
            LayoutStyle = new LayoutStyle { Padding = new Insets(1, 0, 1, 2) },
        };
        foreach (var line in Lines(6)) { line.LayoutStyle = new LayoutStyle { Margin = new Insets(0, 0, 0, 1) }; view.Add(line); }
        await using var app = await StartAsync(view, 20, 6);

        CollectionAssert.AreEqual(Rows("", "   line 3", "   line 4", "   line 5", "   line 6", ""), Screen(app), "one row of padding above and below, two columns plus the one-column margin on the left.");
        await OnDispatcherAsync(app, () => view.Add(new Line("line 7") { LayoutStyle = new LayoutStyle { Margin = new Insets(0, 0, 0, 1) } }));
        await SettleAsync(app);
        CollectionAssert.AreEqual(Rows("", "   line 4", "   line 5", "   line 6", "   line 7", ""), Screen(app));

        app.Mouse(Wheel(5, 2));
        await SettleAsync(app);
        Assert.IsFalse(view.IsAtEnd);
        var labelRow = Screen(app)[4];
        StringAssert.Contains(labelRow, "↓ Jump to latest", "the label sits on the last row inside the bottom padding.");
        Assert.AreEqual("", Screen(app)[5]);
    }
}
