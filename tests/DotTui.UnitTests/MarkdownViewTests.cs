// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Documents;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class MarkdownViewTests
{
    private static string[] RenderRows(string markdown, int width, int height)
    {
        var buffer = new CellBuffer(new Size(width, height));
        new MarkdownView(MarkdownDocument.Parse(markdown)).Render(new Rect(0, 0, width, height), ref buffer);
        var rows = new string[height];
        for (var y = 0; y < height; y++)
        {
            var row = new System.Text.StringBuilder();
            for (var x = 0; x < width; x++) row.Append(buffer[x, y].Glyph);
            rows[y] = row.ToString().TrimEnd();
        }
        return rows;
    }

    [TestMethod]
    public void ListItemTextSharesItsRowWithTheMarker()
    {
        var rows = RenderRows("- Headings\n- Inline code\n", 20, 3);

        Assert.AreEqual("- Headings", rows[0]);
        Assert.AreEqual("- Inline code", rows[1]);
        Assert.AreEqual(string.Empty, rows[2]);
    }

    [TestMethod]
    public void OrderedListItemsNumberOnTheSameRowAsTheirText()
    {
        var rows = RenderRows("1. one\n2. two\n", 20, 2);

        Assert.AreEqual("1. one", rows[0]);
        Assert.AreEqual("2. two", rows[1]);
    }

    [TestMethod]
    public void AParagraphWiderThanTheAreaWrapsAtWordBoundariesInsteadOfBeingCut()
    {
        var rows = RenderRows("alpha beta gamma delta", 11, 3);

        Assert.AreEqual("alpha beta", rows[0]);
        Assert.AreEqual("gamma delta", rows[1]);
    }

    [TestMethod]
    public void AWrappedListItemIndentsItsContinuationUnderTheText()
    {
        var rows = RenderRows("- alpha beta gamma\n", 12, 3);

        Assert.AreEqual("- alpha beta", rows[0]);
        Assert.AreEqual("  gamma", rows[1]);
    }

    [TestMethod]
    public void MarkdownLinesClipWholeGraphemesToTheDrawingRectangle()
    {
        // Headings and paragraphs now wrap to the area's width, so "# 界a" takes two rows at width 3 instead of being clipped; what is still clipped is a
        // grapheme that is wider than the area itself, which is dropped whole rather than cut in half.
        var buffer = new CellBuffer(new Size(8, 4));
        buffer.Fill(new Rect(0, 0, 8, 4), new Cell(".", 1, Style.Default));

        new MarkdownView(MarkdownDocument.Parse("# 界a\n\n`e\u0301x`"))
            .Render(new Rect(2, 0, 3, 3), ref buffer);

        Assert.AreEqual("#", buffer[2, 0].Glyph);
        Assert.AreEqual(".", buffer[3, 0].Glyph);
        Assert.AreEqual("界", buffer[2, 1].Glyph);
        Assert.AreEqual("a", buffer[4, 1].Glyph);
        Assert.AreEqual(".", buffer[1, 1].Glyph);
        Assert.AreEqual(".", buffer[5, 1].Glyph);
        Assert.AreEqual("e\u0301", buffer[2, 2].Glyph);
        Assert.AreEqual("x", buffer[3, 2].Glyph);
        Assert.AreEqual(".", buffer[4, 2].Glyph);

        var narrow = new CellBuffer(new Size(4, 1));
        narrow.Fill(new Rect(0, 0, 4, 1), new Cell(".", 1, Style.Default));
        new MarkdownView(MarkdownDocument.Parse("界")).Render(new Rect(1, 0, 1, 1), ref narrow);
        Assert.AreEqual(".", narrow[1, 0].Glyph, "a wide grapheme never fits half a cell");
        Assert.AreEqual(".", narrow[2, 0].Glyph);
    }

    [TestMethod]
    public void ParagraphsWrapUsingDisplayCellsAndPreserveWideGraphemes()
    {
        var rows = RenderRows("A界B", 3, 2);

        Assert.AreEqual("A界", rows[0]);
        Assert.AreEqual("B", rows[1]);
    }

    [TestMethod]
    public void NarrowNestedTaskListDoesNotForceIndentIntoTheLastColumn()
    {
        var buffer = new CellBuffer(new Size(3, 5));
        new MarkdownView(MarkdownDocument.Parse("- [x] item\n")).Render(new Rect(0, 0, 3, 5), ref buffer);

        Assert.AreEqual("-", buffer[0, 0].Glyph);
        Assert.AreEqual(" ", buffer[1, 0].Glyph);
        Assert.AreEqual("[", buffer[2, 0].Glyph);
        for (var y = 1; y < 5; y++)
            for (var x = 0; x < 3; x++)
                Assert.AreEqual(" ", buffer[x, y].Glyph);
    }

    [TestMethod]
    public void NestedTaskMarkerIsClippedAndItsTextAndChildrenAreOmittedWhenNoColumnsRemain()
    {
        var buffer = new CellBuffer(new Size(5, 5));
        new MarkdownView(MarkdownDocument.Parse("- outer\n  - [x] child\n"))
            .Render(new Rect(0, 0, 5, 5), ref buffer);

        Assert.AreEqual("-", buffer[2, 2].Glyph);
        Assert.AreEqual(" ", buffer[3, 2].Glyph);
        Assert.AreEqual("[", buffer[4, 2].Glyph);
        for (var y = 3; y < 5; y++)
            for (var x = 0; x < 5; x++)
                Assert.AreEqual(" ", buffer[x, y].Glyph);
    }

    [TestMethod]
    public void TableRowsDoNotSplitEmojiAndEmptyAreaDoesNotRender()
    {
        // The default layout draws a table as a bordered grid, so the header row is "│ 👩‍💻 │ x │" rather than "👩‍💻 | x".
        var buffer = new CellBuffer(new Size(12, 4));
        buffer.Fill(new Rect(0, 0, 12, 4), new Cell(".", 1, Style.Default));
        var view = new MarkdownView(MarkdownDocument.Parse("| 👩‍💻 | x |\n| --- | --- |\n"));

        view.Render(new Rect(0, 0, 10, 3), ref buffer);
        view.Render(new Rect(1, 0, 0, 2), ref buffer);

        Assert.AreEqual("│", buffer[0, 1].Glyph);
        Assert.AreEqual("👩‍💻", buffer[2, 1].Glyph);
        Assert.AreEqual(2, buffer[2, 1].Width);
        Assert.IsTrue(buffer[3, 1].IsContinuation);
        Assert.AreEqual(" ", buffer[4, 1].Glyph);
        Assert.AreEqual("│", buffer[5, 1].Glyph);
        Assert.AreEqual(".", buffer[10, 1].Glyph);
    }

    [TestMethod]
    public void ATableTooNarrowForItsGridIsDrawnAsWrappedSourceWithoutSplittingEmoji()
    {
        var buffer = new CellBuffer(new Size(6, 4));
        buffer.Fill(new Rect(0, 0, 6, 4), new Cell(".", 1, Style.Default));

        new MarkdownView(MarkdownDocument.Parse("| 👩‍💻 | x |\n| --- | --- |\n")).Render(new Rect(0, 0, 3, 4), ref buffer);

        Assert.AreEqual("|", buffer[0, 0].Glyph);
        Assert.AreEqual("👩‍💻", buffer[0, 1].Glyph);
        Assert.IsTrue(buffer[1, 1].IsContinuation);
        Assert.AreEqual(".", buffer[3, 1].Glyph);
    }

    [TestMethod]
    public void ElementsAreDrawnInTheThemesMarkdownStyles()
    {
        var buffer = new CellBuffer(new Size(20, 4));
        var styles = MarkdownStyles.FromTheme(Theme.Dark);

        new MarkdownView(MarkdownDocument.Parse("## Title\n\nsome **bold** and [link](https://example.com)")).Render(new Rect(0, 0, 20, 4), ref buffer);

        Assert.AreEqual(styles.Heading.Foreground, buffer[0, 0].Style.Foreground);
        Assert.IsTrue(buffer[0, 0].Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.IsTrue(buffer[5, 1].Style.Decorations.HasFlag(TextDecorations.Bold), "the bold word");
        Assert.AreEqual("https://example.com", buffer[14, 1].Style.Link, "the first letter of \"link\"");
        Assert.IsNull(buffer[13, 1].Style.Link);
    }

    [TestMethod]
    public void ACustomRendererPassesThroughTheViewsRenderer()
    {
        var renderer = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark), null, null, new MarkdownRendererOptions { CustomRenderer = (node, width, style) => node is MarkdownCustomBlock ? [new StyledText("custom!")] : null });
        var document = new MarkdownDocument([new MarkdownCustomBlock("k", "raw", "plain", false)], new Dictionary<string, LinkReference>());
        var buffer = new CellBuffer(new Size(10, 2));

        new MarkdownView(document) { Renderer = renderer }.Render(new Rect(0, 0, 10, 2), ref buffer);
        Assert.AreEqual("c", buffer[0, 0].Glyph);

        var plain = new CellBuffer(new Size(10, 2));
        new MarkdownView(document).Render(new Rect(0, 0, 10, 2), ref plain);
        Assert.AreEqual("p", plain[0, 0].Glyph, "without a custom renderer the node's text is drawn");
    }

    [TestMethod]
    public void StreamingViewDrawsTheTextAppendedSoFar()
    {
        var view = new StreamingMarkdownView();
        var buffer = new CellBuffer(new Size(12, 3));

        view.Append("# Title\n\n- one");
        view.Render(new Rect(0, 0, 12, 3), ref buffer);
        Assert.AreEqual("#", buffer[0, 0].Glyph);
        Assert.AreEqual("o", buffer[2, 1].Glyph);

        view.Append("\n- two");
        view.Render(new Rect(0, 0, 12, 3), ref buffer);
        Assert.AreEqual("t", buffer[2, 2].Glyph, "text appended after a render shows up on the next one");
    }

    [TestMethod]
    public void DeepIndentConsumesRowsWithoutWritingOutsideTheArea()
    {
        var buffer = new CellBuffer(new Size(8, 4));
        buffer.Fill(new Rect(0, 0, 8, 4), new Cell(".", 1, Style.Default));

        new MarkdownView(MarkdownDocument.Parse("> > > text"))
            .Render(new Rect(2, 0, 2, 4), ref buffer);

        Assert.AreEqual(".", buffer[1, 0].Glyph);
        Assert.AreEqual(".", buffer[4, 0].Glyph);
        Assert.AreEqual(".", buffer[2, 0].Glyph);
        Assert.AreEqual(".", buffer[3, 0].Glyph);
        Assert.AreEqual(".", buffer[2, 3].Glyph);
    }
}
