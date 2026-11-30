// SPDX-License-Identifier: MIT

using DotTui.Documents;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>The retained <see cref="MarkdownContent"/> control: measuring by width, caching, streaming, theming and drawing only what is visible.
/// (It is not called <c>MarkdownText</c>: that name is the AST record of a run of text.)</summary>
[TestClass]
[TestCategory("acceptance:markdown-render")]
public sealed class MarkdownContentTests
{
    private static string Row(FrameSnapshot frame, int y)
    {
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString().TrimEnd();
    }

    private static async Task<TestApplication> StartAsync(Control content, Size? size = null)
    {
        var app = new TestApplication(new Column([content]), size ?? new Size(30, 8));
        await app.PumpUntilIdleAsync();
        return app;
    }

    /// <summary>Counts how often the renderer has to draw a <c>$x$</c> node, which is once per layout.</summary>
    private sealed class CountingRenderer
    {
        public int Layouts { get; private set; }

        public MarkdownBlockRenderer Create(MarkdownLayout? layout = null) => new(
            MarkdownStyles.FromTheme(Theme.Dark), layout, null,
            new MarkdownRendererOptions { CustomRenderer = (node, width, style) => { Layouts++; return [new StyledText("◆")]; }, Parse = new MarkdownParseOptions { InlineExtensions = [new Marker()] } });

        private sealed class Marker : IMarkdownInlineExtension
        {
            public char Trigger => '$';

            public bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MarkdownCustomInline? node)
            {
                consumed = 0;
                node = null;
                if (s.Length < 3 || s[1] != 'x' || s[2] != '$') return false;
                consumed = 3;
                node = new MarkdownCustomInline("marker", "$x$", "x", false);
                return true;
            }
        }
    }

    // ---- Measuring -----------------------------------------------------------------------------------

    [TestMethod]
    public void ItMeasuresToTheLinesTheTextTakesAtTheOfferedWidth()
    {
        var content = new MarkdownContent { Markdown = "alpha beta gamma delta" };

        var narrow = content.Measure(new MeasureConstraint(11, null));
        var wide = content.Measure(new MeasureConstraint(40, null));

        Assert.AreEqual((11d, 2d), (narrow.Width, narrow.Height), "alpha beta / gamma delta");
        Assert.AreEqual((22d, 1d), (wide.Width, wide.Height));
    }

    [TestMethod]
    public void AnUnboundedWidthMeasuresAtEightyColumns()
    {
        var content = new MarkdownContent { Markdown = string.Join(' ', Enumerable.Repeat("word", 40)) };

        var size = content.Measure(new MeasureConstraint(null, null));

        Assert.AreEqual((79d, 3d), (size.Width, size.Height), "40 words of 4 columns and a space wrap at 80 columns");
    }

    [TestMethod]
    public void EmptyTextAndAZeroWidthMeasureAsNothing()
    {
        Assert.AreEqual((0d, 0d), (new MarkdownContent().Measure(new MeasureConstraint(20, null)).Width, new MarkdownContent().Measure(new MeasureConstraint(20, null)).Height));
        var zero = new MarkdownContent { Markdown = "text" }.Measure(new MeasureConstraint(0, null));
        Assert.AreEqual((0d, 0d), (zero.Width, zero.Height));
    }

    [TestMethod]
    public void TextWrapsToTheWidthItIsArrangedIn()
    {
        var content = new MarkdownContent { Markdown = "alpha beta gamma delta" };
        var buffer = new CellBuffer(new Size(12, 4));

        content.Arrange(new Rect(0, 0, 12, 4));
        content.Render(new Frame(buffer, new Rect(0, 0, 12, 4), null));

        Assert.AreEqual("alpha beta", RowOf(buffer, 0));
        Assert.AreEqual("gamma delta", RowOf(buffer, 1));
    }

    private static string RowOf(CellBuffer buffer, int y)
    {
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < buffer.Width; x++) text.Append(buffer[x, y].Glyph);
        return text.ToString().TrimEnd();
    }

    // ---- Caching -------------------------------------------------------------------------------------

    [TestMethod]
    public void TheLinesAreReusedUntilTheTextTheWidthOrTheRendererChanges()
    {
        var counting = new CountingRenderer();
        var content = new MarkdownContent { Renderer = counting.Create(), Markdown = "a $x$ b" };
        var buffer = new CellBuffer(new Size(20, 3));

        content.Measure(new MeasureConstraint(20, null));
        content.Measure(new MeasureConstraint(20, null));
        content.Arrange(new Rect(0, 0, 20, 3));
        content.Render(new Frame(buffer, new Rect(0, 0, 20, 3), null));
        content.Render(new Frame(buffer, new Rect(0, 0, 20, 3), null));
        Assert.AreEqual(1, counting.Layouts, "measuring and drawing at one width lay the text out once");

        content.Measure(new MeasureConstraint(10, null));
        Assert.AreEqual(2, counting.Layouts, "a new width");
        content.Measure(new MeasureConstraint(20, null));
        Assert.AreEqual(3, counting.Layouts, "the cache holds the last width only");

        content.Append(" more");
        content.Measure(new MeasureConstraint(20, null));
        Assert.AreEqual(4, counting.Layouts, "new text");
        content.Markdown = "a $x$ b more";
        content.Measure(new MeasureConstraint(20, null));
        Assert.AreEqual(5, counting.Layouts, "replaced text");
    }

    [TestMethod]
    public void AnExplicitRendererIsUsedAsItIs()
    {
        var content = new MarkdownContent { Renderer = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark), MarkdownLayout.Pi), Markdown = "### Title\n\ntext" };

        var size = content.Measure(new MeasureConstraint(30, null));

        Assert.AreEqual(3d, size.Height, "pi's layout puts a blank line between the blocks");
    }

    [TestMethod]
    public void TheDefaultRendererTakesItsLayoutAndOptionsFromTheControl()
    {
        var content = new MarkdownContent { Layout = MarkdownLayout.Pi, Markdown = "### Title\n\ntext" };

        Assert.AreEqual(3d, content.Measure(new MeasureConstraint(30, null)).Height);
    }

    // ---- Streaming -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task AppendGrowsTheTextAndRepaints()
    {
        var content = new MarkdownContent { Markdown = "# Title\n\nfirst" };
        await using var app = await StartAsync(content);
        Assert.AreEqual("# Title", Row(app.CaptureFrame(), 0));
        Assert.AreEqual("first", Row(app.CaptureFrame(), 1));

        await app.Application.Dispatcher.PostAsync(() => content.Append(" second\n\n- item"));
        app.Advance(TimeSpan.FromMilliseconds(50));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("first second", Row(app.CaptureFrame(), 1));
        Assert.AreEqual("- item", Row(app.CaptureFrame(), 2));
        Assert.AreEqual("# Title\n\nfirst second\n\n- item", content.Markdown);
    }

    [TestMethod]
    public void AChunkedTextReadsTheSameAsTheWholeText()
    {
        const string text = "# Plan\n\n1. one\n2. two\n\n```csharp\nvar x = 1;\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nSee [docs][d].\n\n[d]: /docs";
        var whole = new MarkdownContent { Markdown = text };
        var chunked = new MarkdownContent { IsStreaming = true };
        var measured = new List<double>();
        for (var i = 0; i < text.Length; i += 3)
        {
            chunked.Append(text.Substring(i, Math.Min(3, text.Length - i)));
            measured.Add(chunked.Measure(new MeasureConstraint(30, null)).Height);
        }
        chunked.IsStreaming = false;

        Assert.AreEqual(whole.Measure(new MeasureConstraint(30, null)).Height, chunked.Measure(new MeasureConstraint(30, null)).Height);
        Assert.AreEqual(text, chunked.Markdown);
        Assert.IsGreaterThan(measured.First(), measured.Max());
    }

    [TestMethod]
    public void TransformersAreToldWhetherTheTextIsStillStreaming()
    {
        var seen = new List<bool>();
        var content = new MarkdownContent
        {
            RendererOptions = new MarkdownRendererOptions { Transformers = [new Recorder(seen)] },
            Markdown = "text",
            IsStreaming = true,
        };

        content.Measure(new MeasureConstraint(20, null));
        content.Append(" more");
        content.Measure(new MeasureConstraint(20, null));
        content.IsStreaming = false;
        content.Measure(new MeasureConstraint(20, null));

        CollectionAssert.AreEqual(new[] { true, true, false }, seen);
    }

    private sealed class Recorder(List<bool> seen) : IMarkdownTransformer
    {
        public string Transform(string markdown, MarkdownTransformContext context)
        {
            seen.Add(context.IsStreaming);
            return markdown;
        }
    }

    [TestMethod]
    public void StoppingTheStreamCompletesTheDocument()
    {
        var content = new MarkdownContent { IsStreaming = true };
        content.Append("Read [docs].\n\nmiddle\n\n");
        content.Measure(new MeasureConstraint(40, null));
        content.Append("[docs]: /docs");

        content.IsStreaming = false;

        var app = content.Measure(new MeasureConstraint(40, null));
        Assert.AreEqual(2d, app.Height, "the definition is not shown as text");
    }

    [TestMethod]
    public void SettingTheMarkdownStartsAfresh()
    {
        var content = new MarkdownContent { IsStreaming = true };
        content.Append("old text\n\nmore old");
        content.Measure(new MeasureConstraint(40, null));

        content.Markdown = "new";

        Assert.AreEqual("new", content.Markdown);
        Assert.AreEqual((3d, 1d), (content.Measure(new MeasureConstraint(40, null)).Width, content.Measure(new MeasureConstraint(40, null)).Height));
    }

    [TestMethod]
    public void NullTextIsRejectedAndEmptyChunksAreIgnored()
    {
        var content = new MarkdownContent { Markdown = "x" };

        Assert.Throws<ArgumentNullException>(() => content.Markdown = null!);
        Assert.Throws<ArgumentNullException>(() => content.Append(null!));
        content.Append(string.Empty);
        Assert.AreEqual("x", content.Markdown);
    }

    [TestMethod]
    public void TextOverTheParseLimitIsShownAsPlainWrappedText()
    {
        var content = new MarkdownContent
        {
            RendererOptions = new MarkdownRendererOptions { Parse = new MarkdownParseOptions { MaxInputBytes = 30 } },
            Markdown = "# This heading is far over the limit of the parser",
        };

        var size = content.Measure(new MeasureConstraint(20, null));

        Assert.AreEqual(3d, size.Height, "wrapped as plain text, the # included");
    }

    // ---- Theme ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ChangingTheApplicationThemeRebuildsTheDefaultRenderer()
    {
        var content = new MarkdownContent { Markdown = "## Title" };
        await using var app = await StartAsync(content);
        var dark = app.CaptureFrame()[0, 0].Style.Foreground;

        await app.Application.Dispatcher.PostAsync(() => app.Application.SetTheme(Theme.Light));
        app.Advance(TimeSpan.FromMilliseconds(50));
        await app.PumpUntilIdleAsync();

        var light = app.CaptureFrame()[0, 0].Style.Foreground;
        Assert.AreEqual(MarkdownStyles.FromTheme(Theme.Dark).Heading.Foreground, dark);
        Assert.AreEqual(MarkdownStyles.FromTheme(Theme.Light).Heading.Foreground, light);
        Assert.AreNotEqual(dark, light);
    }

    // ---- Painting ------------------------------------------------------------------------------------

    [TestMethod]
    public void OnlyTheRowsInsideTheFramesAreaAreDrawn()
    {
        var content = new MarkdownContent { Markdown = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"- row{i}")) };
        var buffer = new CellBuffer(new Size(20, 30));
        buffer.Fill(new Rect(0, 0, 20, 30), new Cell(".", 1, Style.Default));
        content.Arrange(new Rect(0, 0, 20, 30));

        content.Render(new Frame(buffer, new Rect(0, 10, 20, 5), null));

        Assert.AreEqual(".", buffer[0, 9].Glyph);
        Assert.AreEqual("-", buffer[0, 10].Glyph);
        Assert.AreEqual("row10", RowOf(buffer, 10)[2..7]);
        Assert.AreEqual("row14", RowOf(buffer, 14)[2..7]);
        Assert.AreEqual(".", buffer[0, 15].Glyph);
        Assert.AreEqual(".", buffer[0, 0].Glyph);
    }

    [TestMethod]
    public void TheAreaOfAFrameAlsoClipsColumns()
    {
        var content = new MarkdownContent { Markdown = "abcdefghij" };
        var buffer = new CellBuffer(new Size(20, 2));
        buffer.Fill(new Rect(0, 0, 20, 2), new Cell(".", 1, Style.Default));
        content.Arrange(new Rect(0, 0, 10, 1));

        content.Render(new Frame(buffer, new Rect(3, 0, 4, 1), null));

        Assert.AreEqual("...defg", RowOf(buffer, 0)[..7]);
        Assert.AreEqual(".", buffer[7, 0].Glyph);
    }

    [TestMethod]
    public void ARowInsideTheAreaTheContentDoesNotReachIsLeftAlone()
    {
        var content = new MarkdownContent { Markdown = "short" };
        var buffer = new CellBuffer(new Size(20, 5));
        buffer.Fill(new Rect(0, 0, 20, 5), new Cell(".", 1, Style.Default));
        content.Arrange(new Rect(0, 0, 20, 5));

        content.Render(new Frame(buffer, new Rect(0, 0, 20, 5), null));

        Assert.AreEqual("short", RowOf(buffer, 0)[..5]);
        Assert.AreEqual(".", buffer[0, 1].Glyph);
    }

    [TestMethod]
    public void AnEmptyBoundsDrawsNothing()
    {
        var content = new MarkdownContent { Markdown = "text" };
        var buffer = new CellBuffer(new Size(10, 2));
        buffer.Fill(new Rect(0, 0, 10, 2), new Cell(".", 1, Style.Default));
        content.Arrange(new Rect(0, 0, 0, 0));

        content.Render(new Frame(buffer, new Rect(0, 0, 10, 2), null));

        Assert.AreEqual(".", buffer[0, 0].Glyph);
    }

    [TestMethod]
    public async Task ItSitsInAColumnBesideOtherControls()
    {
        var content = new MarkdownContent { Markdown = "- one\n- two" };
        await using var app = await StartAsync(content, new Size(12, 4));

        Assert.AreEqual("- one", Row(app.CaptureFrame(), 0));
        Assert.AreEqual("- two", Row(app.CaptureFrame(), 1));
        Assert.AreEqual(string.Empty, Row(app.CaptureFrame(), 2));
    }

    [TestMethod]
    public void LinksCarryTheirDestinationIntoTheCells()
    {
        var content = new MarkdownContent { Markdown = "[docs](https://example.com)" };
        var buffer = new CellBuffer(new Size(20, 1));
        content.Arrange(new Rect(0, 0, 20, 1));

        content.Render(new Frame(buffer, new Rect(0, 0, 20, 1), null));

        Assert.AreEqual("https://example.com", buffer[0, 0].Style.Link);
        Assert.IsNull(buffer[5, 0].Style.Link);
    }

    /// <summary>Hardening probe: Markdown may come from anywhere, and a character reference such as <c>&amp;#27;</c> decodes to a raw control character.
    /// The payload is inert: it would only set the window title, to the word PWNED.</summary>
    [TestMethod]
    public async Task ControlCharactersWrittenAsCharacterReferencesNeverReachTheTerminal()
    {
        const string markdown = "a&#27;]0;PWNED&#7;b &#x9b;31mc &#155;d &#8;e `&#27;[2J` [f&#27;]0;PWNED&#7;](http://x/&#27;]0;PWNED&#7;)\n\n    code&#27;]0;PWNED&#7;\n";
        await using var app = await StartAsync(new MarkdownContent { Markdown = markdown }, new Size(60, 8));

        var frame = app.CaptureFrame();
        for (var y = 0; y < frame.Size.Height; y++)
            for (var x = 0; x < frame.Size.Width; x++)
                foreach (var c in frame[x, y].Glyph)
                    Assert.IsFalse(char.IsControl(c), $"cell ({x},{y}) holds the control character U+{(int)c:X4}");

        var output = System.Text.Encoding.UTF8.GetString(app.TakeOutput().Span);
        Assert.IsFalse(output.Contains("\u001b]0;PWNED", StringComparison.Ordinal), "the title sequence reached the terminal");
        Assert.IsFalse(output.Contains('\u0007'), "a BEL from the content reached the terminal");
        Assert.IsFalse(output.Contains('\u009b'), "a C1 CSI from the content reached the terminal");
        Assert.IsFalse(output.Contains('\u0008'), "a backspace from the content reached the terminal");
    }

    /// <summary>The same guarantee for text that is not Markdown: a label, a cell set directly, and a control character that follows another character (which is
    /// zero-width, so it would be joined to the cell before it).</summary>
    [TestMethod]
    public async Task ControlCharactersInAnyDrawnTextNeverReachTheTerminal()
    {
        await using var app = await StartAsync(new Label("x\u001b]0;PWNED\u0007y\u009b31mz\u0008"), new Size(40, 3));

        var output = System.Text.Encoding.UTF8.GetString(app.TakeOutput().Span);
        Assert.IsFalse(output.Contains("\u001b]0;PWNED", StringComparison.Ordinal), "the title sequence reached the terminal");
        Assert.IsFalse(output.Contains('\u0007') || output.Contains('\u009b') || output.Contains('\u0008'), "a control character from the label reached the terminal");
        StringAssert.Contains(Row(app.CaptureFrame(), 0), "x]0;PWNEDy31mz", "the printable characters are kept, as text");

        Assert.AreEqual("a", GlyphAfterSetCell("a\u001b"), "SetCell strips control characters from a glyph it is handed");
    }

    private static string GlyphAfterSetCell(string glyph)
    {
        var buffer = new CellBuffer(new Size(4, 1));
        buffer.SetCell(0, 0, new Cell(glyph, 1, Style.Default));
        return buffer.GetCell(0, 0).Glyph;
    }

    /// <summary>Hardening probe: inline nesting far deeper than any real document must end in a result or a <see cref="MarkdownLimitException"/>, never in a
    /// stack overflow, which no caller can catch.</summary>
    [TestMethod]
    [DataRow("*_", "_*")]
    [DataRow("[", "](u)")]
    [DataRow("~~*", "*~~")]
    public void DeeplyNestedInlinesAreParsedAndRenderedOrRefusedButNeverOverflowTheStack(string open, string close)
    {
        const int depth = 20_000;
        var markdown = string.Concat(Enumerable.Repeat(open, depth)) + "x" + string.Concat(Enumerable.Repeat(close, depth));
        try
        {
            var lines = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark)).Render(markdown, 80);
            Assert.IsNotEmpty(lines);
        }
        catch (MarkdownLimitException) { }
    }
}
