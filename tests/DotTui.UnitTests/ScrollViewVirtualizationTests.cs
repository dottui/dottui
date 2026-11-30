// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-virtualization")]
public sealed class ScrollViewVirtualizationTests
{
    /// <summary>Text that wraps at whatever width it is offered, counting how often it is measured and rendered.</summary>
    internal sealed class WrapText(string text) : Control
    {
        public int Measures { get; private set; }
        public int Renders { get; private set; }
        public int WidthSeen { get; private set; } = -1;
        public string Text { get; set; } = text;

        protected override DesiredSize MeasureCore(MeasureConstraint a)
        {
            Measures++;
            var width = (int)Math.Max(1, a.MaxWidth ?? Text.Length);
            WidthSeen = width;
            return new DesiredSize(Math.Min(Text.Length, width), Math.Max(1, (Text.Length + width - 1) / width));
        }

        protected override void RenderCore(Frame frame)
        {
            Renders++;
            for (var row = 0; row * Math.Max(1, Bounds.Width) < Text.Length; row++)
            {
                var chunk = Text.Substring(row * Bounds.Width, Math.Min(Bounds.Width, Text.Length - row * Bounds.Width));
                frame.Render(new Text(chunk), new Rect(Bounds.X, Bounds.Y + row, Bounds.Width, 1));
            }
        }
    }

    internal sealed class Plain : Control;

    private static ScrollView Vertical(params Control[] children)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical };
        foreach (var child in children) view.Add(child);
        return view;
    }

    // ---- Vertical layout: measured at the viewport width -------------------------------------------------------------------------------

    [TestMethod]
    public void AVerticalViewMeasuresWrappingChildrenAtTheViewportWidth()
    {
        var first = new WrapText(new string('a', 25));
        var second = new WrapText(new string('b', 5));
        var view = Vertical(first, second);

        view.Arrange(new Rect(0, 0, 10, 4));

        Assert.AreEqual(10, first.WidthSeen);
        Assert.AreEqual(new Rect(0, 0, 10, 3), first.Bounds, "25 characters wrap to three rows of ten.");
        Assert.AreEqual(new Rect(0, 3, 10, 1), second.Bounds, "children are stacked top to bottom.");
        Assert.AreEqual(new Size(10, 4), view.State.ContentExtent);
        Assert.AreEqual(new Size(10, 4), view.State.ViewportExtent);
    }

    [TestMethod]
    public void AVerticalViewReflowsWhenTheViewportWidthChanges()
    {
        var child = new WrapText(new string('a', 40));
        var view = Vertical(child);

        view.Arrange(new Rect(0, 0, 10, 3));
        Assert.AreEqual(4, view.State.ContentExtent.Height);

        view.Arrange(new Rect(0, 0, 20, 3));
        Assert.AreEqual(2, view.State.ContentExtent.Height);
        Assert.AreEqual(new Rect(0, 0, 20, 2), child.Bounds);
    }

    [TestMethod]
    public void TheOffsetMovesTheStackedChildrenUp()
    {
        var first = new WrapText("one");
        var second = new WrapText("two");
        var third = new WrapText("three");
        var view = Vertical(first, second, third);
        view.Arrange(new Rect(0, 0, 10, 2));

        view.State.ScrollTo(new Point(0, 1));
        view.Arrange(new Rect(0, 0, 10, 2));

        Assert.AreEqual(new Rect(0, -1, 10, 1), first.Bounds);
        Assert.AreEqual(new Rect(0, 0, 10, 1), second.Bounds);
        Assert.AreEqual(new Rect(0, 1, 10, 1), third.Bounds);
    }

    [TestMethod]
    public void TheGapSeparatesStackedChildren()
    {
        var first = new WrapText("one");
        var second = new WrapText("two");
        var view = Vertical(first, second);
        view.LayoutStyle = new LayoutStyle { Gap = 2 };

        view.Arrange(new Rect(0, 0, 10, 3));

        Assert.AreEqual(new Rect(0, 0, 10, 1), first.Bounds);
        Assert.AreEqual(new Rect(0, 3, 10, 1), second.Bounds);
        Assert.AreEqual(4, view.State.ContentExtent.Height);
    }

    [TestMethod]
    public void AnInvisibleChildTakesNoSpaceAndNoGap()
    {
        var first = new WrapText("one");
        var hidden = new WrapText("zzz") { IsVisible = false };
        var second = new WrapText("two");
        var view = Vertical(first, hidden, second);
        view.LayoutStyle = new LayoutStyle { Gap = 1 };

        view.Arrange(new Rect(0, 0, 10, 3));

        Assert.AreEqual(new Rect(0, 2, 10, 1), second.Bounds);
        Assert.AreEqual(3, view.State.ContentExtent.Height);
    }

    [TestMethod]
    public void ChildMarginsNarrowTheMeasureWidthAndAddToTheContentHeight()
    {
        var child = new WrapText(new string('a', 12)) { LayoutStyle = new LayoutStyle { Margin = new Insets(1, 2, 0, 3) } };
        var view = Vertical(child);

        view.Arrange(new Rect(0, 0, 15, 4));

        Assert.AreEqual(10, child.WidthSeen, "15 columns minus 3 left and 2 right margin.");
        Assert.AreEqual(new Rect(3, 1, 10, 2), child.Bounds);
        Assert.AreEqual(3, view.State.ContentExtent.Height, "two text rows plus one row of top margin.");
    }

    [TestMethod]
    public void PaddingInsetsTheViewportAndTheMeasureWidth()
    {
        var child = new WrapText(new string('a', 12));
        var view = Vertical(child);
        view.LayoutStyle = new LayoutStyle { Padding = new Insets(1, 2, 1, 3) };

        view.Arrange(new Rect(5, 2, 15, 6));

        Assert.AreEqual(10, child.WidthSeen);
        Assert.AreEqual(new Rect(8, 3, 10, 2), child.Bounds);
        Assert.AreEqual(new Size(10, 4), view.State.ViewportExtent, "the padding is not part of the viewport.");
        Assert.AreEqual(new Size(10, 2), view.State.ContentExtent);
    }

    [TestMethod]
    public void MeasureAddsPaddingAndMarginsAndWrapsAtTheOfferedWidth()
    {
        var child = new WrapText(new string('a', 12)) { LayoutStyle = new LayoutStyle { Margin = new Insets(1, 0, 1, 0) } };
        var view = Vertical(child);
        view.LayoutStyle = new LayoutStyle { Padding = new Insets(1, 1, 1, 1) };

        var desired = view.Measure(new MeasureConstraint(8, null));

        Assert.AreEqual(8, desired.Width);
        Assert.AreEqual(2 + 2 + 2, desired.Height, "two rows of text at width 6, a margin row each side, a padding row each side.");
    }

    // ---- Horizontal -------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void AHorizontalViewPlacesChildrenLeftToRightAtTheViewportHeight()
    {
        var first = new WrapText("abcd");
        var second = new WrapText("ef");
        var view = new ScrollView { Axes = ScrollAxes.Horizontal };
        view.Add(first);
        view.Add(second);
        view.LayoutStyle = new LayoutStyle { Gap = 1, Padding = new Insets(0, 0, 0, 1) };

        view.Arrange(new Rect(0, 0, 5, 3));

        Assert.AreEqual(new Rect(1, 0, 4, 3), first.Bounds, "the child takes its measured width and the viewport's height.");
        Assert.AreEqual(new Rect(6, 0, 2, 3), second.Bounds);
        Assert.AreEqual(new Size(7, 3), view.State.ContentExtent);
        Assert.AreEqual(new Size(4, 3), view.State.ViewportExtent);
    }

    // ---- Both: today's single origin, now clipped -------------------------------------------------------------------------------

    [TestMethod]
    public void BothKeepsTheSingleOriginLayoutAtTheUnconstrainedSize()
    {
        var wide = new WrapText(new string('w', 30));
        var tall = new Plain();
        var view = new ScrollView();
        view.Add(wide);
        view.Add(tall);

        view.Arrange(new Rect(2, 1, 10, 4));

        Assert.AreEqual(ScrollAxes.Both, view.Axes);
        Assert.AreEqual(new Rect(2, 1, 30, 1), wide.Bounds, "measured unconstrained, at the view's origin.");
        Assert.AreEqual(new Size(30, 1), view.State.ContentExtent);
        Assert.AreEqual(new Size(10, 4), view.State.ViewportExtent);
    }

    [TestMethod]
    public void ChildrenAreClippedToTheViewport()
    {
        var wide = new WrapText(new string('w', 30));
        var view = new ScrollView();
        view.Add(wide);
        view.Arrange(new Rect(1, 1, 5, 1));

        var rows = Draw(view, new Size(12, 3));

        Assert.AreEqual("", rows[0]);
        Assert.AreEqual(" wwwww", rows[1], "only the five viewport columns show the wide child.");
        Assert.AreEqual("", rows[2]);
    }

    [TestMethod]
    public void ChildrenScrolledOutOfViewDoNotPaintOverTheSurroundings()
    {
        var view = Vertical(new WrapText("one"), new WrapText("two"), new WrapText("three"), new WrapText("four"));
        view.Arrange(new Rect(0, 1, 6, 2));
        view.State.ScrollTo(new Point(0, 1));
        view.Arrange(new Rect(0, 1, 6, 2));

        var rows = Draw(view, new Size(6, 5));

        Assert.AreEqual("", rows[0], "the row above the view is untouched by the child scrolled off its top.");
        Assert.AreEqual("two", rows[1]);
        Assert.AreEqual("three", rows[2]);
        Assert.AreEqual("", rows[3], "and so are the rows below it.");
        Assert.AreEqual("", rows[4]);
    }

    [TestMethod]
    public void AViewDoesNotLetChildrenPaintIntoItsPadding()
    {
        var wide = new WrapText(new string('w', 30));
        var view = new ScrollView { LayoutStyle = new LayoutStyle { Padding = new Insets(1, 2, 0, 2) } };
        view.Add(wide);
        view.Arrange(new Rect(0, 0, 12, 3));

        var rows = Draw(view, new Size(12, 3));

        Assert.AreEqual("", rows[0], "the top padding row stays empty.");
        Assert.AreEqual("  wwwwwwww", rows[1], "two padding columns on each side stay empty.");
    }

    // ---- Virtualisation ----------------------------------------------------------------------------------------------------------------------

    private static ScrollView Virtual(int count, out WrapText[] rows)
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Virtualize = true };
        rows = new WrapText[count];
        for (var i = 0; i < count; i++) { rows[i] = new WrapText($"row {i}"); view.Add(rows[i]); }
        return view;
    }

    [TestMethod]
    public void OnlyChildrenWithinOneViewportAboveAndTwoBelowGetRealBounds()
    {
        var view = Virtual(100, out var rows);

        view.Arrange(new Rect(0, 0, 20, 10));

        for (var i = 0; i < 20; i++) Assert.IsFalse(rows[i].Bounds.IsEmpty, $"row {i} is within the window [-10, 20).");
        for (var i = 20; i < 100; i++) Assert.IsTrue(rows[i].Bounds.IsEmpty, $"row {i} is parked.");
        Assert.AreEqual(new Size(20, 100), view.State.ContentExtent, "parked children still count towards the content height.");
    }

    [TestMethod]
    public void OnlyChildrenIntersectingTheViewportAreRendered()
    {
        var view = Virtual(100, out var rows);
        view.Arrange(new Rect(0, 0, 20, 10));

        var drawn = Draw(view, new Size(20, 10));

        Assert.AreEqual("row 0", drawn[0]);
        Assert.AreEqual("row 9", drawn[9]);
        for (var i = 0; i < 10; i++) Assert.AreEqual(1, rows[i].Renders, $"row {i} is on screen.");
        for (var i = 10; i < 100; i++) Assert.AreEqual(0, rows[i].Renders, $"row {i} is off screen, even the ones that have real bounds.");
    }

    [TestMethod]
    public void ScrollingMovesTheWindowAndParksWhatLeftIt()
    {
        var view = Virtual(100, out var rows);
        view.Arrange(new Rect(0, 0, 20, 10));

        view.State.ScrollTo(new Point(0, 50));
        view.Arrange(new Rect(0, 0, 20, 10));

        Assert.IsTrue(rows[0].Bounds.IsEmpty, "a row that left the window is parked again.");
        Assert.IsTrue(rows[39].Bounds.IsEmpty);
        Assert.AreEqual(new Rect(0, -10, 20, 1), rows[40].Bounds);
        Assert.AreEqual(new Rect(0, 0, 20, 1), rows[50].Bounds);
        Assert.IsFalse(rows[69].Bounds.IsEmpty);
        Assert.IsTrue(rows[70].Bounds.IsEmpty);
    }

    [TestMethod]
    public void TheHeightCacheMeasuresEachChildOnceAcrossArranges()
    {
        var view = Virtual(50, out var rows);

        view.Arrange(new Rect(0, 0, 20, 10));
        view.Arrange(new Rect(0, 0, 20, 10));
        view.Arrange(new Rect(0, 0, 20, 10));

        Assert.IsTrue(rows.All(r => r.Measures == 1), "unchanged children are not measured again.");
    }

    [TestMethod]
    public void AViewThatDoesNotVirtualizeMeasuresEveryChildOnEveryArrange()
    {
        var rows = new[] { new WrapText("a"), new WrapText("b") };
        var view = Vertical(rows);

        view.Arrange(new Rect(0, 0, 20, 10));
        view.Arrange(new Rect(0, 0, 20, 10));

        Assert.IsTrue(rows.All(r => r.Measures == 2));
    }

    [TestMethod]
    public void InvalidatingOneChildRemeasuresOnlyThatChild()
    {
        var view = Virtual(50, out var rows);
        view.Arrange(new Rect(0, 0, 20, 10));

        rows[7].Text = new string('x', 45);
        rows[7].Invalidate();
        view.Arrange(new Rect(0, 0, 20, 10));

        for (var i = 0; i < rows.Length; i++) Assert.AreEqual(i == 7 ? 2 : 1, rows[i].Measures, $"row {i}");
        Assert.AreEqual(new Rect(0, 7, 20, 3), rows[7].Bounds, "the new height is used straight away.");
        Assert.AreEqual(52, view.State.ContentExtent.Height);
    }

    [TestMethod]
    public void ChangingTheWidthRemeasuresAndTheTwoMostRecentWidthsAreCached()
    {
        var view = Virtual(5, out var rows);

        view.Arrange(new Rect(0, 0, 20, 10));
        view.Arrange(new Rect(0, 0, 19, 10));
        Assert.IsTrue(rows.All(r => r.Measures == 2), "a new width is measured once.");

        view.Arrange(new Rect(0, 0, 20, 10));
        view.Arrange(new Rect(0, 0, 19, 10));
        Assert.IsTrue(rows.All(r => r.Measures == 2), "going back to either of the last two widths is free.");

        view.Arrange(new Rect(0, 0, 18, 10));
        Assert.IsTrue(rows.All(r => r.Measures == 3));
    }

    [TestMethod]
    public void AVirtualizedViewWrapsAtTheViewportWidthAndReflows()
    {
        var child = new WrapText(new string('a', 40));
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Virtualize = true };
        view.Add(child);

        view.Arrange(new Rect(0, 0, 10, 3));
        Assert.AreEqual(4, view.State.ContentExtent.Height);
        view.Arrange(new Rect(0, 0, 20, 3));
        Assert.AreEqual(2, view.State.ContentExtent.Height);
        Assert.AreEqual(new Rect(0, 0, 20, 2), child.Bounds);
    }

    [TestMethod]
    public void ARemovedChildLeavesTheCacheAndTheContentHeight()
    {
        var view = Virtual(5, out var rows);
        view.Arrange(new Rect(0, 0, 20, 10));

        view.Remove(rows[2]);
        view.Arrange(new Rect(0, 0, 20, 10));

        Assert.AreEqual(4, view.State.ContentExtent.Height);
        Assert.AreEqual(new Rect(0, 2, 20, 1), rows[3].Bounds);
    }

    [TestMethod]
    public void PaddingAndMarginsShapeTheWindowAndTheContentHeight()
    {
        var view = new ScrollView { Axes = ScrollAxes.Vertical, Virtualize = true, LayoutStyle = new LayoutStyle { Padding = new Insets(2, 0, 2, 0) } };
        var rows = new WrapText[100];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = new WrapText($"row {i}") { LayoutStyle = new LayoutStyle { Margin = new Insets(0, 0, 1, 0) } };
            view.Add(rows[i]);
        }

        view.Arrange(new Rect(0, 0, 20, 10));

        Assert.AreEqual(new Size(20, 6), view.State.ViewportExtent, "ten rows less two of padding top and bottom.");
        Assert.AreEqual(200, view.State.ContentExtent.Height, "each child takes a row plus its bottom margin.");
        Assert.AreEqual(new Rect(0, 2, 20, 1), rows[0].Bounds);
        Assert.AreEqual(new Rect(0, 4, 20, 1), rows[1].Bounds);
        Assert.IsFalse(rows[5].Bounds.IsEmpty, "start 10 is inside the window [-6, 12).");
        Assert.IsTrue(rows[6].Bounds.IsEmpty, "start 12 is outside it.");
    }

    [TestMethod]
    public async Task AThemeChangeDropsTheCachedHeights()
    {
        var view = Virtual(5, out var rows);
        await using var app = new TestApplication(view, new Size(20, 10));
        await SettleAsync(app);
        Assert.IsTrue(rows.All(r => r.Measures == 1));

        await app.Application.Dispatcher.PostAsync(() => app.Application.SetTheme(Theme.Light));
        await SettleAsync(app);

        Assert.IsTrue(rows.All(r => r.Measures == 2), "a theme can change how every control measures.");
    }

    [TestMethod]
    public async Task TenThousandChildrenAfterTheFirstFrameCostOnlyWhatChanged()
    {
        var view = Virtual(10_000, out var rows);
        await using var app = new TestApplication(view, new Size(20, 10));
        await SettleAsync(app);
        Assert.IsTrue(rows.All(r => r.Measures == 1), "the first frame measures every child exactly once.");
        Assert.IsTrue(rows.Take(10).All(r => r.Renders >= 1));
        var measuresBefore = rows.Select(r => r.Measures).ToArray();
        var rendersBefore = rows.Select(r => r.Renders).ToArray();

        await app.Application.Dispatcher.PostAsync(() => { rows[5000].Text = new string('z', 45); rows[5000].Invalidate(); });
        await SettleAsync(app);

        for (var i = 0; i < rows.Length; i++)
            Assert.AreEqual(i == 5000 ? 1 : 0, rows[i].Measures - measuresBefore[i], $"row {i} re-measured: only the invalidated child may be.");
        var renderedNow = Enumerable.Range(0, rows.Length).Where(i => rows[i].Renders != rendersBefore[i]).ToList();
        Assert.IsTrue(renderedNow.Count > 0 && renderedNow.Count <= 30, $"{renderedNow.Count} children rendered; the viewport plus overscan holds at most 30.");
        Assert.IsTrue(renderedNow.All(i => i < 30), "and they are the ones around the viewport.");
        Assert.AreEqual(10_000 + 2, view.State.ContentExtent.Height);
    }

    private static string[] Draw(Control root, Size size)
    {
        var buffer = new CellBuffer(size);
        root.Render(new Frame(buffer, new Rect(0, 0, size.Width, size.Height), null));
        var rows = new string[size.Height];
        for (var y = 0; y < size.Height; y++)
        {
            var text = new System.Text.StringBuilder();
            for (var x = 0; x < size.Width; x++) text.Append(buffer[x, y].Glyph);
            rows[y] = text.ToString().TrimEnd();
        }
        return rows;
    }
}
