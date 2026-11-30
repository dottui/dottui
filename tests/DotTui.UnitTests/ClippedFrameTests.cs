// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-virtualization")]
public sealed class ClippedFrameTests
{
    private static string Row(CellBuffer buffer, int y)
    {
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < buffer.Width; x++)
        {
            var cell = buffer[x, y];
            text.Append(cell.IsContinuation ? "" : cell.Glyph);
        }
        return text.ToString();
    }

    private sealed class Block(string text) : Control
    {
        protected override void RenderCore(Frame frame) => frame.Render(new Text(text), Bounds);
    }

    private sealed class Plain : Control;

    private sealed class ClippingParent(Rect clip) : Control
    {
        protected override void RenderChildren(Frame frame) => base.RenderChildren(frame.Clipped(clip));
    }

    [TestMethod]
    public void WritesOutsideTheClipAreDropped()
    {
        var buffer = new CellBuffer(new Size(10, 3));
        var frame = new Frame(buffer, new Rect(0, 0, 10, 3), null);

        var clipped = frame.Clipped(new Rect(2, 1, 4, 1));
        clipped.Render(new Text("abcdefghij"), new Rect(0, 0, 10, 3));
        clipped.Render(new Text("0123456789"), new Rect(0, 1, 10, 1));
        clipped.Render(new Fill { Cell = new Cell("#", 1, Style.Default) }, new Rect(0, 2, 10, 1));

        Assert.AreEqual("          ", Row(buffer, 0), "row 0 lies outside the clip.");
        Assert.AreEqual("  2345    ", Row(buffer, 1), "only the four clipped columns of row 1 are written.");
        Assert.AreEqual("          ", Row(buffer, 2), "row 2 lies outside the clip.");
    }

    [TestMethod]
    public void TheClippedFrameAreaIsTheIntersection()
    {
        var buffer = new CellBuffer(new Size(10, 4));
        var frame = new Frame(buffer, new Rect(1, 1, 8, 2), null);

        Assert.AreEqual(new Rect(3, 1, 3, 2), frame.Clipped(new Rect(3, 0, 3, 10)).Area);
        Assert.IsTrue(frame.Clipped(new Rect(20, 20, 2, 2)).Area.IsEmpty);
    }

    [TestMethod]
    public void NestedClipsIntersect()
    {
        var buffer = new CellBuffer(new Size(10, 1));
        var frame = new Frame(buffer, new Rect(0, 0, 10, 1), null);

        var outer = frame.Clipped(new Rect(1, 0, 6, 1));
        var inner = outer.Clipped(new Rect(4, 0, 5, 1));
        inner.Render(new Text("0123456789"), new Rect(0, 0, 10, 1));

        Assert.AreEqual("    456   ", Row(buffer, 0), "the inner clip may not widen the outer one: columns 4-6 only.");
    }

    [TestMethod]
    public void AWideGlyphStraddlingTheRightClipEdgeIsNotWritten()
    {
        var buffer = new CellBuffer(new Size(8, 1));
        var frame = new Frame(buffer, new Rect(0, 0, 8, 1), null);

        frame.Clipped(new Rect(0, 0, 3, 1)).Render(new Text("ab你c"), new Rect(0, 0, 8, 1));

        Assert.AreEqual("ab", Row(buffer, 0).TrimEnd());
        Assert.AreEqual(" ", buffer[2, 0].Glyph, "the lead half would be inside the clip but the trail half is not.");
        Assert.IsFalse(buffer[3, 0].IsContinuation);
    }

    [TestMethod]
    public void AWideGlyphStraddlingTheLeftClipEdgeIsNotWritten()
    {
        var buffer = new CellBuffer(new Size(8, 1));
        var frame = new Frame(buffer, new Rect(0, 0, 8, 1), null);

        frame.Clipped(new Rect(1, 0, 5, 1)).Render(new Text("你bc"), new Rect(0, 0, 8, 1));

        Assert.AreEqual(" ", buffer[0, 0].Glyph);
        Assert.AreEqual(" ", buffer[1, 0].Glyph);
        Assert.IsFalse(buffer[1, 0].IsContinuation, "no orphan continuation cell is left inside the clip.");
        Assert.AreEqual("bc", buffer[2, 0].Glyph + buffer[3, 0].Glyph);
    }

    [TestMethod]
    public void AWideGlyphEntirelyInsideTheClipIsWritten()
    {
        var buffer = new CellBuffer(new Size(8, 1));
        var frame = new Frame(buffer, new Rect(0, 0, 8, 1), null);

        frame.Clipped(new Rect(1, 0, 4, 1)).Render(new Text("a你b"), new Rect(0, 0, 8, 1));

        Assert.AreEqual("你", buffer[1, 0].Glyph);
        Assert.AreEqual(2, buffer[1, 0].Width);
        Assert.IsTrue(buffer[2, 0].IsContinuation);
        Assert.AreEqual("b", buffer[3, 0].Glyph);
    }

    [TestMethod]
    public void AnEmptyClipWritesNothing()
    {
        var buffer = new CellBuffer(new Size(5, 1));
        var frame = new Frame(buffer, new Rect(0, 0, 5, 1), null);

        frame.Clipped(new Rect(2, 0, 0, 1)).Render(new Text("hello"), new Rect(0, 0, 5, 1));

        Assert.AreEqual("     ", Row(buffer, 0));
    }

    [TestMethod]
    public void TheClippedFrameKeepsTheCursorCallback()
    {
        var buffer = new CellBuffer(new Size(5, 1));
        Point? cursor = null;
        var frame = new Frame(buffer, new Rect(0, 0, 5, 1), p => cursor = p);

        frame.Clipped(new Rect(1, 0, 2, 1)).SetCursor(new Point(2, 0));

        Assert.AreEqual(new Point(2, 0), cursor);
    }

    [TestMethod]
    public void ClearOnAClippedBufferOnlyClearsTheClip()
    {
        var buffer = new CellBuffer(new Size(6, 1));
        buffer.PutText(new Point(0, 0), "abcdef");

        var frame = new Frame(buffer, new Rect(0, 0, 6, 1), null);
        var clipped = frame.Clipped(new Rect(2, 0, 2, 1)).Buffer;
        clipped.Clear();

        Assert.AreEqual("ab  ef", Row(buffer, 0));
    }

    [TestMethod]
    public void ControlRenderChildrenCanClipTheSubtree()
    {
        var child = new Block("abcdefgh");
        var parent = new ClippingParent(new Rect(2, 0, 3, 1));
        parent.Add(child);
        parent.Arrange(new Rect(0, 0, 8, 1));
        var buffer = new CellBuffer(new Size(8, 1));

        parent.Render(new Frame(buffer, new Rect(0, 0, 8, 1), null));

        Assert.AreEqual("  cde   ", Row(buffer, 0));
    }

    [TestMethod]
    public void ControlRenderChildrenDefaultRendersEveryVisibleChildInOrder()
    {
        var first = new Block("aaaa");
        var hidden = new Block("zzzz") { IsVisible = false };
        var second = new Block("bb");
        var parent = new Plain();
        parent.Add(first);
        parent.Add(hidden);
        parent.Add(second);
        parent.Arrange(new Rect(0, 0, 4, 1));
        var buffer = new CellBuffer(new Size(4, 1));

        parent.Render(new Frame(buffer, new Rect(0, 0, 4, 1), null));

        Assert.AreEqual("bbaa", Row(buffer, 0), "children share the column's single row: the later sibling draws on top.");
    }
}
