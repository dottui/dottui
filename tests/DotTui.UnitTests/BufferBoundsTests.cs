// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:buffer-bounds")]
public sealed class BufferBoundsTests
{
    [TestMethod]
    public void ZeroSizedBufferConstructsAndAcceptsOutOfBoundsWritesAsNoOps()
    {
        var buffer = new CellBuffer(new Size(0, 0));
        Assert.AreEqual(0, buffer.Width);
        Assert.AreEqual(0, buffer.Height);
        buffer.SetCell(0, 0, new Cell("x", 1, Style.Default)); // must not throw
        buffer.Fill(new Rect(-5, -5, 20, 20), Cell.Empty()); // fully outside; must not throw
    }

    [TestMethod]
    public void OneByOneBufferAcceptsExactlyOneCellAndClipsEverythingElse()
    {
        var buffer = new CellBuffer(new Size(1, 1));
        buffer.SetCell(0, 0, new Cell("x", 1, Style.Default));
        Assert.AreEqual("x", buffer[0, 0].Glyph);
        buffer.SetCell(1, 0, new Cell("y", 1, Style.Default)); // outside; no-op, no throw
        buffer.SetCell(-1, 0, new Cell("z", 1, Style.Default)); // outside; no-op, no throw
        Assert.AreEqual("x", buffer[0, 0].Glyph);
    }

    [TestMethod]
    public void FillWithARectPartlyOutsideTheBufferClipsToTheInBoundsPortionOnly()
    {
        var buffer = new CellBuffer(new Size(4, 4));
        buffer.Fill(new Rect(-2, -2, 4, 4), new Cell("#", 1, Style.Default)); // overlaps only the top-left 2x2
        Assert.AreEqual("#", buffer[0, 0].Glyph);
        Assert.AreEqual("#", buffer[1, 1].Glyph);
        Assert.IsTrue(buffer[2, 2].IsBlank, "cells outside the clipped intersection must be untouched.");
        Assert.IsTrue(buffer[3, 3].IsBlank);
    }

    [TestMethod]
    public void GetCellOutsideBoundsThrowsATypedException()
    {
        var buffer = new CellBuffer(new Size(2, 2));
        var threw = false;
        try { buffer.GetCell(5, 5); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Assert.IsTrue(threw);
    }

    [TestMethod]
    public void ConstructingABufferOverTheCellLimitIsATypedRejectionBeforeAnyAllocation()
    {
        // TerminalLimits.MaxCells caps allocation; a size whose area exceeds it must fail before the
        // backing Cell[] is ever allocated, not after an attempted multi-gigabyte allocation.
        var hugeSide = (int)Math.Sqrt(TerminalLimits.MaxCells) + 1000;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CellBuffer(new Size(hugeSide, hugeSide)));
    }

    [TestMethod]
    public void RectIntersectionWithAnEmptyOrOutsideRectangleProducesAnEmptyBoundedResult()
    {
        var empty = new Rect(0, 0, 0, 0).Intersect(new Rect(0, 0, 10, 10));
        Assert.AreEqual(0, empty.Width);
        Assert.AreEqual(0, empty.Height);

        var outside = new Rect(0, 0, 4, 4).Intersect(new Rect(10, 10, 4, 4));
        Assert.AreEqual(0, outside.Width);
        Assert.AreEqual(0, outside.Height);
        Assert.IsFalse(outside.Width < 0, "a disjoint intersection must clamp to zero, never a negative size.");
    }
}
