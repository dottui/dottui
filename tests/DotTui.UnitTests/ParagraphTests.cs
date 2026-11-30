// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
public sealed class ParagraphTests
{
    private static string[] RenderRows(Paragraph paragraph, int width, int height)
    {
        var buffer = new CellBuffer(new Size(width, height));
        paragraph.Render(new Rect(0, 0, width, height), ref buffer);
        var rows = new string[height];
        for (var y = 0; y < height; y++)
        {
            var row = new System.Text.StringBuilder();
            for (var x = 0; x < width; x++) row.Append(buffer[x, y].Glyph);
            rows[y] = row.ToString();
        }
        return rows;
    }

    [TestMethod]
    public void WordWrapBreaksAnOverlongRunAtWordBoundariesOntoSuccessiveRows()
    {
        var rows = RenderRows(new Paragraph("alpha beta gamma") { WrapMode = TextWrap.Word }, 10, 3);

        Assert.AreEqual("alpha beta", rows[0].TrimEnd());
        Assert.AreEqual("gamma", rows[1].TrimEnd());
        Assert.AreEqual(string.Empty, rows[2].TrimEnd());
    }

    [TestMethod]
    public void NoWrapKeepsEachRunOnOneRow()
    {
        var rows = RenderRows(new Paragraph("alpha beta gamma") { WrapMode = TextWrap.None }, 10, 2);

        Assert.AreEqual("alpha beta", rows[0].TrimEnd(), "text beyond the width is clipped, not wrapped.");
        Assert.AreEqual(string.Empty, rows[1].TrimEnd());
    }

    [TestMethod]
    public void CentreAndEndAlignmentOffsetEachWrappedLineWithinTheArea()
    {
        var centred = RenderRows(new Paragraph("abcd") { Alignment = TextAlignment.Center }, 10, 1);
        var end = RenderRows(new Paragraph("abcd") { Alignment = TextAlignment.End }, 10, 1);

        Assert.AreEqual("   abcd   ", centred[0]);
        Assert.AreEqual("      abcd", end[0]);
    }
}
