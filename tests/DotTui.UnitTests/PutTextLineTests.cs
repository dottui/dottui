// SPDX-License-Identifier: MIT

using DotTui;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class PutTextLineTests
{
    [TestMethod]
    public void WritesWholeUnicodeGraphemesIntoANonzeroOriginArea()
    {
        var buffer = new CellBuffer(new Size(12, 2));
        buffer.Fill(new Rect(0, 0, 12, 2), new Cell("#", 1, Style.Default));

        buffer.PutTextLine(new Rect(3, 1, 6, 1), "A界e\u0301👩‍💻");

        Assert.AreEqual("A", buffer[3, 1].Glyph);
        Assert.AreEqual("界", buffer[4, 1].Glyph);
        Assert.AreEqual(2, buffer[4, 1].Width);
        Assert.IsTrue(buffer[5, 1].IsContinuation);
        Assert.AreEqual("e\u0301", buffer[6, 1].Glyph);
        Assert.AreEqual("👩‍💻", buffer[7, 1].Glyph);
        Assert.AreEqual(2, buffer[7, 1].Width);
        Assert.IsTrue(buffer[8, 1].IsContinuation);
        Assert.AreEqual("#", buffer[2, 1].Glyph);
        Assert.AreEqual("#", buffer[9, 1].Glyph);
        Assert.AreEqual("#", buffer[3, 0].Glyph);
    }

    [TestMethod]
    public void ClipsAgainstAreaAndBufferWithoutShiftingLogicalColumns()
    {
        var buffer = new CellBuffer(new Size(7, 1));
        buffer.PutTextLine(new Rect(2, 0, 4, 1), "A界BC");

        Assert.AreEqual("A", buffer[2, 0].Glyph);
        Assert.AreEqual("界", buffer[3, 0].Glyph);
        Assert.IsTrue(buffer[4, 0].IsContinuation);
        Assert.AreEqual("B", buffer[5, 0].Glyph);
        Assert.AreEqual(" ", buffer[6, 0].Glyph);
    }

    [TestMethod]
    public void OmitsGraphemesCutByLeftOrRightEdges()
    {
        var left = new CellBuffer(new Size(6, 1));
        left.PutTextLine(new Rect(1, 0, 4, 1), "A界BC", horizontalOffset: 2);
        Assert.IsTrue(left[1, 0].IsBlank, "The wide grapheme straddling the logical left edge must be omitted.");
        Assert.AreEqual("B", left[2, 0].Glyph);
        Assert.AreEqual("C", left[3, 0].Glyph);

        var right = new CellBuffer(new Size(5, 1));
        right.PutTextLine(new Rect(0, 0, 2, 1), "A界B");
        Assert.AreEqual("A", right[0, 0].Glyph);
        Assert.IsTrue(right[1, 0].IsBlank);
        Assert.IsTrue(right[2, 0].IsBlank);
    }

    [TestMethod]
    public void ExpandsTabsFromLogicalLineOriginAndHandlesCarriageReturnAndNewline()
    {
        var buffer = new CellBuffer(new Size(12, 2));
        buffer.PutTextLine(new Rect(2, 0, 8, 2), "A\tB\rC\nD");

        Assert.AreEqual("A", buffer[2, 0].Glyph);
        Assert.AreEqual("B", buffer[6, 0].Glyph);
        Assert.AreEqual("C", buffer[7, 0].Glyph);
        Assert.IsTrue(buffer[2, 1].IsBlank);
    }

    [TestMethod]
    public void EmptyAndZeroAreasAreNoOpsAndNegativeOffsetIsRejected()
    {
        var buffer = new CellBuffer(new Size(3, 1));
        buffer.PutTextLine(new Rect(0, 0, 3, 1), "");
        buffer.PutTextLine(new Rect(0, 0, 0, 1), "abc");
        buffer.PutTextLine(new Rect(0, 0, 3, 0), "abc");
        Assert.IsTrue(buffer[0, 0].IsBlank);

        var threw = false;
        try { buffer.PutTextLine(new Rect(0, 0, 3, 1), "abc", horizontalOffset: -1); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Assert.IsTrue(threw);
    }
}

[TestClass]
public sealed class TextCellMetricsTests
{
    [TestMethod]
    public void MapsUtf16OffsetsAndColumnsAtWholeGraphemeBoundaries()
    {
        const string text = "A界e\u0301👩‍💻";
        Assert.AreEqual(0, TextCellMetrics.ColumnAtOffset(text, 0));
        Assert.AreEqual(1, TextCellMetrics.ColumnAtOffset(text, 1));
        Assert.AreEqual(3, TextCellMetrics.ColumnAtOffset(text, 2));
        Assert.AreEqual(3, TextCellMetrics.ColumnAtOffset(text, 3));
        Assert.AreEqual(4, TextCellMetrics.ColumnAtOffset(text, 4));
        Assert.AreEqual(4, TextCellMetrics.ColumnAtOffset(text, 5));
        Assert.AreEqual(6, TextCellMetrics.ColumnAtOffset(text, text.Length));
        Assert.AreEqual(6, TextCellMetrics.ColumnAtOffset(text, int.MaxValue));

        Assert.AreEqual(0, TextCellMetrics.OffsetAtColumn(text, -1));
        Assert.AreEqual(1, TextCellMetrics.OffsetAtColumn(text, 1));
        Assert.AreEqual(1, TextCellMetrics.OffsetAtColumn(text, 2));
        Assert.AreEqual(2, TextCellMetrics.OffsetAtColumn(text, 3));
        Assert.AreEqual(4, TextCellMetrics.OffsetAtColumn(text, 4));
        Assert.AreEqual(4, TextCellMetrics.OffsetAtColumn(text, 5));
        Assert.AreEqual(text.Length, TextCellMetrics.OffsetAtColumn(text, 6));
        Assert.AreEqual(text.Length, TextCellMetrics.OffsetAtColumn(text, int.MaxValue));
    }

    [TestMethod]
    public void MapsTabsAtFourColumnStopsAndRejectsNegativeOffsets()
    {
        const string text = "A\tB";
        Assert.AreEqual(5, TextCellMetrics.ColumnAtOffset(text, text.Length));
        Assert.AreEqual(1, TextCellMetrics.OffsetAtColumn(text, 1));
        Assert.AreEqual(1, TextCellMetrics.OffsetAtColumn(text, 2));
        Assert.AreEqual(1, TextCellMetrics.OffsetAtColumn(text, 3));
        Assert.AreEqual(2, TextCellMetrics.OffsetAtColumn(text, 4));
        Assert.AreEqual(3, TextCellMetrics.OffsetAtColumn(text, 5));

        var threw = false;
        try { _ = TextCellMetrics.ColumnAtOffset(text, -1); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Assert.IsTrue(threw);
    }
}
