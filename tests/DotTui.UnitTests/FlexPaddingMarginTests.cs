// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
public sealed class FlexPaddingMarginTests
{
    private sealed class Probe(int width, int height) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(width, height);
    }

    [TestMethod]
    public void ColumnPaddingInsetsEveryChild()
    {
        var child = new Probe(3, 2);
        var column = new Column([child]) { LayoutStyle = new LayoutStyle { Padding = new Insets(1, 2, 1, 3) } };

        column.Arrange(new Rect(0, 0, 20, 10));

        Assert.AreEqual(new Rect(3, 1, 15, 2), child.Bounds);
    }

    [TestMethod]
    public void RowChildMarginSurroundsTheChildAndMovesItsSiblings()
    {
        var first = new Probe(4, 1) { LayoutStyle = new LayoutStyle { Margin = new Insets(1, 2, 0, 3) } };
        var second = new Probe(5, 1);
        var row = new Row([first, second]);

        row.Arrange(new Rect(0, 0, 30, 4));

        Assert.AreEqual(new Rect(3, 1, 4, 3), first.Bounds);
        Assert.AreEqual(new Rect(9, 0, 5, 4), second.Bounds, "the sibling starts after the first child's width plus both horizontal margins.");
    }

    [TestMethod]
    public void MeasureAddsPaddingAndChildMargins()
    {
        var child = new Probe(6, 2) { LayoutStyle = new LayoutStyle { Margin = new Insets(0, 1, 1, 0) } };
        var column = new Column([child]) { LayoutStyle = new LayoutStyle { Padding = new Insets(1, 2, 1, 2) } };

        var desired = column.Measure(new MeasureConstraint(null, null));

        Assert.AreEqual(6 + 1 + 4, desired.Width);
        Assert.AreEqual(2 + 1 + 2, desired.Height);
    }

    [TestMethod]
    public void ZeroPaddingAndMarginLeaveTheLayoutUnchanged()
    {
        var a = new Probe(3, 1);
        var b = new Probe(3, 1);
        var column = new Column([a, b]) { LayoutStyle = new LayoutStyle { Gap = 1 } };

        column.Arrange(new Rect(2, 2, 10, 6));

        Assert.AreEqual(new Rect(2, 2, 10, 1), a.Bounds);
        Assert.AreEqual(new Rect(2, 4, 10, 1), b.Bounds);
    }
}
