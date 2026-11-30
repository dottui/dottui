// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:markdown-extensions")]
public sealed class MarkdownExtensionTests
{
    /// <summary>Inline <c>$x$</c> maths; an unterminated candidate at the end of the input is pending.</summary>
    private sealed class DollarInline : IMarkdownInlineExtension
    {
        public List<(string Candidate, bool AtEnd)> Offers { get; } = [];
        public char Trigger => '$';
        public bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [NotNullWhen(true)] out MarkdownCustomInline? node)
        {
            Offers.Add((s.ToString(), atEnd));
            var close = s[1..].IndexOf('$');
            if (close > 0)
            {
                consumed = close + 2;
                node = new MarkdownCustomInline("math", s[..consumed].ToString(), s[1..(close + 1)].ToString(), false);
                return true;
            }
            if (atEnd && s.Length > 1)
            {
                consumed = s.Length;
                node = new MarkdownCustomInline("math", s.ToString(), s[1..].ToString(), true);
                return true;
            }
            consumed = 0;
            node = null;
            return false;
        }
    }

    /// <summary>Block <c>$$ ... $$</c> maths; an unterminated block at the end of the input is pending.</summary>
    private sealed class DollarBlock : IMarkdownBlockExtension
    {
        public List<(string Candidate, bool AtEnd)> Offers { get; } = [];
        public bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [NotNullWhen(true)] out MarkdownCustomBlock? node)
        {
            Offers.Add((s.ToString(), atEnd));
            consumed = 0;
            node = null;
            if (!s.StartsWith("$$")) return false;
            var close = s[2..].IndexOf("$$");
            if (close >= 0)
            {
                consumed = close + 4;
                node = new MarkdownCustomBlock("math-block", s[..consumed].ToString(), s[2..(close + 2)].Trim().ToString(), false);
                return true;
            }
            if (!atEnd) return false;
            consumed = s.Length;
            node = new MarkdownCustomBlock("math-block", s.ToString(), s[2..].Trim().ToString(), true);
            return true;
        }
    }

    private static MarkdownParseOptions Inline(DollarInline ext) => new() { InlineExtensions = [ext] };
    private static MarkdownParseOptions Block(DollarBlock ext) => new() { BlockExtensions = [ext] };

    private static IReadOnlyList<MarkdownInline> ParagraphInlines(MarkdownDocument doc, int block = 0) => ((MarkdownParagraph)doc.Blocks[block]).Inlines;

    [TestMethod]
    public void InlineExtensionProducesCustomNodeAmongText()
    {
        var doc = MarkdownDocument.Parse("a $x^2$ b", Inline(new DollarInline()));
        var inlines = ParagraphInlines(doc);
        Assert.HasCount(3, inlines);
        Assert.AreEqual(new MarkdownText("a "), inlines[0]);
        Assert.AreEqual(new MarkdownCustomInline("math", "$x^2$", "x^2", false), inlines[1]);
        Assert.AreEqual(new MarkdownText(" b"), inlines[2]);
    }

    [TestMethod]
    public void InlineExtensionIsNeverOfferedAnEscapedTrigger()
    {
        var ext = new DollarInline();
        var doc = MarkdownDocument.Parse("\\$x$ and y\n\nmore", Inline(ext));
        Assert.AreEqual("$x$ and y", MarkdownView.PlainText(ParagraphInlines(doc)));
        Assert.IsFalse(ParagraphInlines(doc).Any(i => i is MarkdownCustomInline));
        CollectionAssert.AreEqual(new[] { "$ and y" }, ext.Offers.Select(o => o.Candidate).ToArray());
    }

    [TestMethod]
    public void InlineExtensionIsNeverOfferedTextInsideCodeSpans()
    {
        var ext = new DollarInline();
        var doc = MarkdownDocument.Parse("`$x$` then $y$", Inline(ext));
        var inlines = ParagraphInlines(doc);
        Assert.AreEqual(new MarkdownCodeSpan("$x$"), inlines[0]);
        Assert.AreEqual(new MarkdownCustomInline("math", "$y$", "y", false), inlines[2]);
        Assert.HasCount(1, ext.Offers);
        Assert.AreEqual("$y$", ext.Offers[0].Candidate);
    }

    [TestMethod]
    public void InlineAtEndIsTrueOnlyWhenTheInputEndsInsideTheCandidate()
    {
        var ext = new DollarInline();
        var open = MarkdownDocument.Parse("first $x", Inline(ext));
        Assert.IsTrue(ext.Offers.Single().AtEnd);
        Assert.AreEqual(new MarkdownCustomInline("math", "$x", "x", true), ParagraphInlines(open)[1]);

        ext.Offers.Clear();
        var notLast = MarkdownDocument.Parse("first $x\n\nsecond paragraph", Inline(ext));
        Assert.IsFalse(ext.Offers.Single().AtEnd);
        Assert.AreEqual("first $x", MarkdownView.PlainText(ParagraphInlines(notLast)));
        Assert.IsFalse(ParagraphInlines(notLast).Any(i => i is MarkdownCustomInline));
    }

    [TestMethod]
    public void InlineAtEndHoldsForTheLastBlockInsideContainers()
    {
        var ext = new DollarInline();
        MarkdownDocument.Parse("> quoted $x\n", Inline(ext));
        Assert.IsTrue(ext.Offers.Single().AtEnd);

        ext.Offers.Clear();
        MarkdownDocument.Parse("- one $x\n- two", Inline(ext));
        Assert.IsFalse(ext.Offers.Single().AtEnd);

        ext.Offers.Clear();
        MarkdownDocument.Parse("- one\n- two $y", Inline(ext));
        Assert.IsTrue(ext.Offers.Single().AtEnd);
    }

    [TestMethod]
    public void InlineExtensionsWorkInHeadingsAndFirstAcceptingExtensionWins()
    {
        var first = new DollarInline();
        var second = new DollarInline();
        var doc = MarkdownDocument.Parse("# t $a$", new MarkdownParseOptions { InlineExtensions = [first, second] });
        var heading = (MarkdownHeading)doc.Blocks[0];
        Assert.AreEqual(new MarkdownCustomInline("math", "$a$", "a", false), heading.Inlines[1]);
        Assert.HasCount(1, first.Offers);
        Assert.IsEmpty(second.Offers);
    }

    [TestMethod]
    public void DeclinedInlineCandidateFallsBackToCommonMark()
    {
        var doc = MarkdownDocument.Parse("cost $5 and *more*\n\nnext", Inline(new DollarInline()));
        var inlines = ParagraphInlines(doc);
        Assert.IsInstanceOfType<MarkdownEmphasis>(inlines[1]);
        Assert.AreEqual("cost $5 and ", ((MarkdownText)inlines[0]).Text);
    }

    [TestMethod]
    public void InlineExtensionTextDoesNotBreakEmphasisOrLinksAroundIt()
    {
        var doc = MarkdownDocument.Parse("**bold $a$ text** and [lab $b$](/u)", Inline(new DollarInline()));
        var strong = (MarkdownStrong)ParagraphInlines(doc)[0];
        Assert.IsTrue(strong.Children.Any(c => c is MarkdownCustomInline { Text: "a" }));
        var link = ParagraphInlines(doc).OfType<MarkdownLink>().Single();
        Assert.IsTrue(link.Children.Any(c => c is MarkdownCustomInline { Text: "b" }));
        Assert.AreEqual("lab b", MarkdownView.PlainText(link.Children));
    }

    [TestMethod]
    public void BlockExtensionConsumesSeveralLinesAndInterruptsAParagraph()
    {
        var ext = new DollarBlock();
        var doc = MarkdownDocument.Parse("before\n$$\nx = 1\ny = 2\n$$\nafter", Block(ext));
        Assert.HasCount(3, doc.Blocks);
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$\nx = 1\ny = 2\n$$", "x = 1\ny = 2", false), doc.Blocks[1]);
        Assert.AreEqual("before", MarkdownView.PlainText(ParagraphInlines(doc, 0)));
        Assert.AreEqual("after", MarkdownView.PlainText(ParagraphInlines(doc, 2)));
    }

    [TestMethod]
    public void BlockExtensionRunsBeforeCommonMarkBlockStarts()
    {
        // "$$" is plain paragraph text to CommonMark; the extension claims it first, and a `# heading` line is untouched.
        var doc = MarkdownDocument.Parse("# head\n$$a$$\n- item", Block(new DollarBlock()));
        Assert.IsInstanceOfType<MarkdownHeading>(doc.Blocks[0]);
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$a$$", "a", false), doc.Blocks[1]);
        Assert.IsInstanceOfType<MarkdownList>(doc.Blocks[2]);
    }

    [TestMethod]
    public void UnterminatedBlockAtEndOfInputIsPending()
    {
        var doc = MarkdownDocument.Parse("text\n\n$$\nx = 1", Block(new DollarBlock()));
        var node = (MarkdownCustomBlock)doc.Blocks[1];
        Assert.IsTrue(node.Pending);
        Assert.AreEqual("x = 1", node.Text);
    }

    [TestMethod]
    public void BlockExtensionIsNotOfferedInsideFencedOrIndentedCode()
    {
        var ext = new DollarBlock();
        var doc = MarkdownDocument.Parse("```\n$$a$$\n```\n\n    $$b$$\n", Block(ext));
        Assert.HasCount(2, doc.Blocks);
        Assert.IsTrue(doc.Blocks.All(b => b is MarkdownCodeBlock));
        Assert.IsEmpty(ext.Offers.Where(o => o.Candidate.StartsWith("$$", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void BlockExtensionInsideQuotesAndListsSeesOnlyTheCurrentLine()
    {
        var ext = new DollarBlock();
        var doc = MarkdownDocument.Parse("> $$a$$\n\n- $$b$$\n\n> $$\n> c\n> $$", Block(ext));
        var quote = (MarkdownBlockQuote)doc.Blocks[0];
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$a$$", "a", false), quote.Children.Single());
        var list = (MarkdownList)doc.Blocks[1];
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$b$$", "b", false), list.Items.Single().Children.Single());
        // The multi-line quote cannot be consumed line by line: the extension declines (or is pending only on the last line).
        var multi = (MarkdownBlockQuote)doc.Blocks[2];
        Assert.IsFalse(multi.Children.Any(c => c is MarkdownCustomBlock { Text: "c" }));
        Assert.IsTrue(ext.Offers.Any(o => o.Candidate == "$$"));
    }

    [TestMethod]
    public void TextAfterABlockNodeOnItsLastLineIsParsedAsAFreshLine()
    {
        var doc = MarkdownDocument.Parse("$$a$$ tail text\n\nnext", Block(new DollarBlock()));
        Assert.HasCount(3, doc.Blocks);
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$a$$", "a", false), doc.Blocks[0]);
        Assert.AreEqual("tail text", MarkdownView.PlainText(ParagraphInlines(doc, 1)));
        Assert.AreEqual("next", MarkdownView.PlainText(ParagraphInlines(doc, 2)));
    }

    [TestMethod]
    public void BlockExtensionHandlesCrlfLineEndings()
    {
        var doc = MarkdownDocument.Parse("a\r\n$$\r\nb\r\n$$\r\nc\r\n", Block(new DollarBlock()));
        Assert.HasCount(3, doc.Blocks);
        Assert.AreEqual(new MarkdownCustomBlock("math-block", "$$\nb\n$$", "b", false), doc.Blocks[1]);
        Assert.AreEqual("c", MarkdownView.PlainText(ParagraphInlines(doc, 2)));
    }

    [TestMethod]
    public void ParsingWithoutExtensionsIsUnchanged()
    {
        var doc = MarkdownDocument.Parse("a $x$\n\n$$\nb\n$$");
        Assert.IsFalse(doc.Blocks.Any(b => b is MarkdownCustomBlock));
        Assert.AreEqual("a $x$", MarkdownView.PlainText(ParagraphInlines(doc)));
    }

    [TestMethod]
    public void StrictStrikethroughOnlyDelimitsExactlyTwoTildes()
    {
        var strict = new MarkdownParseOptions { StrictStrikethrough = true };
        Assert.IsTrue(ParagraphInlines(MarkdownDocument.Parse("Use ~~gone~~ here", strict)).Any(i => i is MarkdownStrikethrough));
        Assert.IsFalse(ParagraphInlines(MarkdownDocument.Parse("Use ~gone~ here", strict)).Any(i => i is MarkdownStrikethrough));
        Assert.AreEqual("Use ~gone~ here", MarkdownView.PlainText(ParagraphInlines(MarkdownDocument.Parse("Use ~gone~ here", strict))));
        var triple = MarkdownDocument.Parse("Use ~~~gone~~~ here", strict);
        Assert.IsFalse(ParagraphInlines(triple).Any(i => i is MarkdownStrikethrough));
        Assert.AreEqual("Use ~~~gone~~~ here", MarkdownView.PlainText(ParagraphInlines(triple)));
    }

    [TestMethod]
    public void StrictStrikethroughRequiresNonWhitespaceInsideTheDelimiters()
    {
        var strict = new MarkdownParseOptions { StrictStrikethrough = true };
        var spaced = MarkdownDocument.Parse("a ~~ not ~~ b", strict);
        Assert.IsFalse(ParagraphInlines(spaced).Any(i => i is MarkdownStrikethrough));
        Assert.AreEqual("a ~~ not ~~ b", MarkdownView.PlainText(ParagraphInlines(spaced)));
        var inWord = ParagraphInlines(MarkdownDocument.Parse("a~~b~~c", strict));
        Assert.IsTrue(inWord.Any(i => i is MarkdownStrikethrough));
    }

    [TestMethod]
    public void DefaultOptionsKeepNonStrictStrikethroughRuns()
    {
        Assert.IsFalse(MarkdownParseOptions.Default.StrictStrikethrough);
        Assert.IsNull(MarkdownParseOptions.Default.InlineExtensions);
        Assert.IsNull(MarkdownParseOptions.Default.BlockExtensions);
        Assert.IsFalse(ParagraphInlines(MarkdownDocument.Parse("~one~")).Any(i => i is MarkdownStrikethrough));
    }

    // ---- Rendering ---------------------------------------------------------------------------------

    private static MarkdownBlockRenderer Renderer(MarkdownCustomRenderer? custom, bool inline = true, bool block = true, MarkdownLayout? layout = null)
        => new(MarkdownStyles.FromTheme(Theme.Dark), layout ?? MarkdownLayout.Pi, null,
            new MarkdownRendererOptions { CustomRenderer = custom, Parse = new MarkdownParseOptions { InlineExtensions = inline ? [new DollarInline()] : null, BlockExtensions = block ? [new DollarBlock()] : null } });

    private static string[] Plain(IReadOnlyList<StyledText> lines) => [.. lines.Select(l => l.ToString().TrimEnd())];

    [TestMethod]
    public void ACustomNodeWithoutARendererShowsItsText()
    {
        var renderer = Renderer(null);

        CollectionAssert.AreEqual(new[] { "area is x^2 here" }, Plain(renderer.Render("area is $x^2$ here", 40)));
        CollectionAssert.AreEqual(new[] { "before", "", "x = 1", "", "after" }, Plain(renderer.Render("before\n\n$$\nx = 1\n$$\n\nafter", 40)));
    }

    [TestMethod]
    public void ACustomRendererSplicesInlineRunsIntoTheSurroundingText()
    {
        var style = new Style(Color.Indexed(3), Color.Default, TextDecorations.Italic);
        var seen = new List<(string Kind, int Width, Style Base)>();
        var renderer = Renderer((node, width, baseStyle) =>
        {
            var custom = (MarkdownCustomInline)node;
            seen.Add((custom.Kind, width, baseStyle));
            return [new StyledText("[" + custom.Text + "]", style)];
        });

        var line = renderer.Render("see $a$ and **$b$**", 40).Single();

        Assert.AreEqual("see [a] and [b]", line.ToString());
        Assert.AreEqual(style, line.First(r => r.Text == "[a]").Style);
        Assert.AreEqual(2, seen.Count);
        Assert.AreEqual(("math", 40), (seen[0].Kind, seen[0].Width));
        Assert.IsTrue(seen[1].Base.Decorations.HasFlag(TextDecorations.Bold), "the node is given the style of the text around it");
    }

    [TestMethod]
    public void ACustomRendererReturningNullFallsBackToTheNodeText()
    {
        var renderer = Renderer((node, width, baseStyle) => null);

        CollectionAssert.AreEqual(new[] { "a x b" }, Plain(renderer.Render("a $x$ b", 40)));
        CollectionAssert.AreEqual(new[] { "y" }, Plain(renderer.Render("$$y$$", 40)));
    }

    [TestMethod]
    public void ACustomBlockRendererLinesAreUsedAsTheyAre()
    {
        var renderer = Renderer((node, width, baseStyle) => node is MarkdownCustomBlock
            ? [new StyledText("a very long first line that is wider than the width"), new StyledText("  second")]
            : null);

        var lines = Plain(renderer.Render("$$x$$\n\nafter", 12));

        CollectionAssert.AreEqual(new[] { "a very long first line that is wider than the width", "  second", "", "after" }, lines);
    }

    [TestMethod]
    public void APendingNodeShowsItsRawSourceAndIsNeverGivenToTheRenderer()
    {
        var calls = 0;
        var renderer = Renderer((node, width, baseStyle) => { calls++; return [new StyledText("rendered")]; });

        CollectionAssert.AreEqual(new[] { "Map $\\mathbb{C}^3" }, Plain(renderer.Render("Map $\\mathbb{C}^3", 80, isStreaming: true)));
        CollectionAssert.AreEqual(new[] { "$$", "x^2" }, Plain(renderer.Render("$$\nx^2", 80, isStreaming: true)));
        Assert.AreEqual(0, calls);

        CollectionAssert.AreEqual(new[] { "Map rendered" }, Plain(renderer.Render("Map $\\mathbb{C}^3$", 80)));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void ACustomNodeInsideACodeSpanOrAfterAnEscapeIsNotRendered()
    {
        var renderer = Renderer((node, width, baseStyle) => [new StyledText("rendered")]);

        CollectionAssert.AreEqual(new[] { "use $x$ and $y$" }, Plain(renderer.Render("use `$x$` and \\$y$", 40)));
    }
}
