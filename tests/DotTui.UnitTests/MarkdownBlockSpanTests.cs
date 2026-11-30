// SPDX-License-Identifier: MIT

using System.Text.Json;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:markdown-incremental")]
public sealed class MarkdownBlockSpanTests
{
    private static string[] Slices(string source, MarkdownDocument doc)
        => [.. doc.BlockSpans.Select(s => source.Substring(s.Start, s.Length))];

    [TestMethod]
    public void EachTopLevelBlockHasASpanFromItsFirstLineToItsLastNonBlankCharacter()
    {
        const string source = "# Title\n\nfirst line\nsecond line\n\n```cs\nvar x = 1;\n\n```\n\n> quote\n> more\n\n- a\n- b\n\n---\n";
        var doc = MarkdownDocument.Parse(source);
        Assert.HasCount(6, doc.Blocks);
        CollectionAssert.AreEqual(new[]
        {
            "# Title", "first line\nsecond line", "```cs\nvar x = 1;\n\n```", "> quote\n> more", "- a\n- b", "---",
        }, Slices(source, doc));
    }

    [TestMethod]
    public void SpansExcludeBlankLinesAndTrailingWhitespace()
    {
        const string source = "\n\n  para with trailing   \n\n\n\ttail  ";
        var doc = MarkdownDocument.Parse(source);
        CollectionAssert.AreEqual(new[] { "  para with trailing", "\ttail" }, Slices(source, doc));
    }

    [TestMethod]
    public void SpansIndexTheOriginalTextWithCrlfAndCarriageReturnEndings()
    {
        const string source = "one\r\ntwo\r\n\r\nthree\rfour\r\n\r\n- x\r\n";
        var doc = MarkdownDocument.Parse(source);
        CollectionAssert.AreEqual(new[] { "one\r\ntwo", "three\rfour", "- x" }, Slices(source, doc));
    }

    [TestMethod]
    public void SetextHeadingSpansItsTextAndUnderline()
    {
        const string source = "para\n\nHeading\n===\n\nafter";
        var doc = MarkdownDocument.Parse(source);
        CollectionAssert.AreEqual(new[] { "para", "Heading\n===", "after" }, Slices(source, doc));
    }

    [TestMethod]
    public void ReferenceDefinitionOnlyParagraphsHaveNoBlockAndNoSpan()
    {
        const string source = "[a]: /url\n\ntext [a]\n\n[b]: /other\n";
        var doc = MarkdownDocument.Parse(source);
        Assert.HasCount(1, doc.Blocks);
        CollectionAssert.AreEqual(new[] { "text [a]" }, Slices(source, doc));
    }

    [TestMethod]
    public void TableAndHtmlBlocksGetSpans()
    {
        const string source = "| a | b |\n| - | - |\n| 1 | 2 |\n\n<div>\nhtml\n</div>\n";
        var doc = MarkdownDocument.Parse(source);
        CollectionAssert.AreEqual(new[] { "| a | b |\n| - | - |\n| 1 | 2 |", "<div>\nhtml\n</div>" }, Slices(source, doc));
    }

    [TestMethod]
    public void EmptyAndBlankInputHaveNoSpans()
    {
        Assert.IsEmpty(MarkdownDocument.Parse("").BlockSpans);
        Assert.IsEmpty(MarkdownDocument.Parse("\n \n  \n").BlockSpans);
    }

    [TestMethod]
    public void MarkdownSourceSpanEndIsStartPlusLength() => Assert.AreEqual(9, new MarkdownSourceSpan(4, 5).End);

    [TestMethod]
    public void ADocumentBuiltByHandHasNoSpans()
        => Assert.IsEmpty(new MarkdownDocument([], new Dictionary<string, LinkReference>()).BlockSpans);

    [TestMethod]
    public void ExtensionNodesHaveSpansAndTheTextAfterAMultiLineNodeStartsTheNextSpan()
    {
        var options = new MarkdownParseOptions { BlockExtensions = [new DollarBlock()] };
        const string source = "a\n$$\nb\n$$ tail\n\nz\n";
        var doc = MarkdownDocument.Parse(source, options);
        Assert.HasCount(4, doc.Blocks);
        CollectionAssert.AreEqual(new[] { "a", "$$\nb\n$$", " tail", "z" }, Slices(source, doc));
    }

    [TestMethod]
    public void SpansAreOrderedAndInsideTheInputForEveryCommonMarkExample()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        Assert.IsNotNull(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "data", "commonmark", "0.31.2", "spec.json")));
        var examples = 0;
        foreach (var element in json.RootElement.EnumerateArray())
        {
            var source = element.GetProperty("markdown").GetString()!;
            var doc = MarkdownDocument.Parse(source);
            var label = $"example {element.GetProperty("example").GetInt32()}";
            Assert.AreEqual(doc.Blocks.Count, doc.BlockSpans.Count, label);
            var previousEnd = 0;
            foreach (var span in doc.BlockSpans)
            {
                Assert.IsGreaterThanOrEqualTo(previousEnd, span.Start, label);
                Assert.IsGreaterThan(0, span.Length, label);
                Assert.IsLessThanOrEqualTo(source.Length, span.End, label);
                Assert.IsFalse(string.IsNullOrWhiteSpace(source.Substring(span.Start, span.Length)), label);
                previousEnd = span.End;
            }
            examples++;
        }
        Assert.AreEqual(652, examples);
    }

    [TestMethod]
    public void SeededReferencesResolveLinksAndTheFirstDefinitionWins()
    {
        var seeds = new Dictionary<string, LinkReference> { ["FOO"] = new("FOO", "/seeded", null) };
        var doc = CommonMarkParser.Parse("[foo] and [bar]\n\n[FOO]: /local\n[bar]: /bar-local\n", MarkdownParseOptions.Default, seeds);
        var inlines = ((MarkdownParagraph)doc.Blocks.Single()).Inlines;
        Assert.AreEqual("/seeded", inlines.OfType<MarkdownLink>().First().Destination);
        Assert.AreEqual("/bar-local", inlines.OfType<MarkdownLink>().Last().Destination);
        Assert.AreEqual("/seeded", doc.References["FOO"].Destination);
        Assert.AreEqual("/bar-local", doc.References["BAR"].Destination);
        Assert.HasCount(1, doc.BlockSpans);

        var plain = MarkdownDocument.Parse("[foo]");
        Assert.IsFalse(((MarkdownParagraph)plain.Blocks.Single()).Inlines.Any(i => i is MarkdownLink));
        Assert.AreEqual(1, seeds.Count, "seeds must not be mutated");
    }

    private sealed class DollarBlock : IMarkdownBlockExtension
    {
        public bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MarkdownCustomBlock? node)
        {
            consumed = 0;
            node = null;
            if (!s.StartsWith("$$")) return false;
            var close = s[2..].IndexOf("$$");
            if (close < 0) return false;
            consumed = close + 4;
            node = new MarkdownCustomBlock("math", s[..consumed].ToString(), s[2..(close + 2)].Trim().ToString(), false);
            return true;
        }
    }
}
