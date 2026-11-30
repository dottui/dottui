// SPDX-License-Identifier: MIT

using System.Text.Json;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

/// <summary><see cref="IncrementalMarkdownParser"/>: where it re-parses from, and that streaming a text in pieces gives what parsing it in one go gives.</summary>
[TestClass]
[TestCategory("acceptance:markdown-incremental")]
public sealed class MarkdownStreamingTests
{
    private static readonly MarkdownStyles s_styles = MarkdownStyles.FromTheme(Theme.Dark);

    private static string[] Plain(IReadOnlyList<StyledText> lines) => [.. lines.Select(l => l.ToString())];

    private static IncrementalMarkdownParser Parser(string text, MarkdownParseOptions? options = null)
    {
        var parser = new IncrementalMarkdownParser(options);
        parser.Append(text);
        _ = parser.Document;
        return parser;
    }

    private static string Html(MarkdownDocument document) => MarkdownHtmlSerializer.Render(document);

    // ---- Where it re-parses from -------------------------------------------------------------------

    [TestMethod]
    public void TheFirstParseStartsAtTheBeginning()
    {
        var parser = Parser("one\n\ntwo");

        Assert.AreEqual(0, parser.ReparsedFromOffset);
        Assert.HasCount(2, parser.Document.Blocks);
    }

    [TestMethod]
    public void AnAppendReparsesFromTheStartOfTheLastBlock()
    {
        var parser = Parser("# Heading\n\nfirst paragraph\n\nsecond");

        parser.Append(" part");

        Assert.AreEqual("# Heading\n\nfirst paragraph\n\n".Length, parser.ReparsedFromOffset);
        Assert.AreEqual("second part", MarkdownView.PlainText(((MarkdownParagraph)parser.Document.Blocks[^1]).Inlines));
        Assert.HasCount(3, parser.Document.Blocks);
    }

    [TestMethod]
    public void ANewBlockReparsesOnlyTheBlockThatWasLast()
    {
        var parser = Parser("alpha\n\nbeta\n\ngamma");
        parser.Append("\n\ndelta");
        Assert.AreEqual("alpha\n\nbeta\n\n".Length, parser.ReparsedFromOffset, "gamma was the last block");

        parser.Append(" more");
        Assert.AreEqual("alpha\n\nbeta\n\ngamma\n\n".Length, parser.ReparsedFromOffset, "now delta is");
        CollectionAssert.AreEqual(new[] { 0, 7, 13, 20 }, parser.Document.BlockSpans.Select(s => s.Start).ToArray());
    }

    [TestMethod]
    public void ABlockDirectlyAfterAListReparsesTheListToo()
    {
        var parser = Parser("intro\n\n- one\n- two\n\nafter");

        parser.Append(" it");

        Assert.AreEqual("intro\n\n".Length, parser.ReparsedFromOffset);
        Assert.IsInstanceOfType<MarkdownList>(parser.Document.Blocks[1]);
    }

    [TestMethod]
    public void ABlockDirectlyAfterAQuoteReparsesTheQuoteToo()
    {
        var parser = Parser("> quoted\n\nafter");

        parser.Append("!");

        Assert.AreEqual(0, parser.ReparsedFromOffset);
    }

    [TestMethod]
    public void ABlockWithNoBlankLineBeforeItReparsesThePreviousBlockToo()
    {
        var parser = Parser("intro\n\ntext\n# Heading");

        parser.Append(" one");

        Assert.AreEqual("intro\n\n".Length, parser.ReparsedFromOffset, "the paragraph before the heading is not separated from it by a blank line");
    }

    [TestMethod]
    public void AnOpenFenceIsReparsedFromItsOpeningLine()
    {
        var parser = Parser("text\n\n```ts\nconst a = 1;");

        parser.Append("\nconst b = 2;");

        Assert.AreEqual("text\n\n".Length, parser.ReparsedFromOffset);
        var code = (MarkdownCodeBlock)parser.Document.Blocks[1];
        Assert.AreEqual("const a = 1;\nconst b = 2;\n", code.Code);
    }

    [TestMethod]
    public void SpansIndexTheWholeSourceAfterAnIncrementalParse()
    {
        var parser = Parser("one\n\ntwo\n\nthree");
        parser.Append("\n\nfour");

        foreach (var (block, span) in parser.Document.Blocks.Zip(parser.Document.BlockSpans))
        {
            var text = parser.Source.Substring(span.Start, span.Length);
            Assert.AreEqual(text, MarkdownView.PlainText(((MarkdownParagraph)block).Inlines));
        }
    }

    [TestMethod]
    public void ManyChunksBetweenReadsCostOneReparse()
    {
        var parser = Parser("one\n\ntwo");
        parser.Append(" and");
        parser.Append(" more");
        parser.Append("\n\nthree");

        Assert.AreEqual("one\n\n".Length, parser.ReparsedFromOffset);
        Assert.AreEqual("one\n\ntwo and more\n\nthree", parser.Source);
        Assert.HasCount(3, parser.Document.Blocks);
    }

    [TestMethod]
    public void ADefinitionThatArrivesLaterChangesAnEarlierBlockSoTheWholeTextIsParsedAgain()
    {
        var parser = Parser("See [the docs][docs].\n\nmiddle\n\nlast");
        Assert.IsFalse(((MarkdownParagraph)parser.Document.Blocks[0]).Inlines.Any(i => i is MarkdownLink), "no definition yet");

        parser.Append("\n\n[docs]: https://example.com/docs");

        Assert.AreEqual(0, parser.ReparsedFromOffset);
        Assert.IsTrue(((MarkdownParagraph)parser.Document.Blocks[0]).Inlines.Any(i => i is MarkdownLink { Destination: "https://example.com/docs" }));
        Assert.AreEqual(Html(MarkdownDocument.Parse(parser.Source)), Html(parser.Document));
    }

    [TestMethod]
    public void ADefinitionInTheReusedPartStillResolvesLinksInTheNewBlocks()
    {
        var parser = Parser("[docs]: https://example.com/docs\n\nintro\n\nmiddle");
        parser.Append("\n\nSee [docs] now");
        parser.Append(".");

        var last = (MarkdownParagraph)parser.Document.Blocks[^1];
        Assert.IsGreaterThan(0, parser.ReparsedFromOffset);
        Assert.IsTrue(last.Inlines.Any(i => i is MarkdownLink { Destination: "https://example.com/docs" }));
        Assert.AreEqual(Html(MarkdownDocument.Parse(parser.Source)), Html(parser.Document));
    }

    [TestMethod]
    public void ADefinitionThatStopsBeingOneCausesAFullParse()
    {
        var parser = Parser("Use [a].\n\nmid\n\n[a]: /u");
        Assert.IsTrue(((MarkdownParagraph)parser.Document.Blocks[0]).Inlines.Any(i => i is MarkdownLink));

        parser.Append(" trailing words");

        Assert.AreEqual(0, parser.ReparsedFromOffset);
        Assert.IsFalse(((MarkdownParagraph)parser.Document.Blocks[0]).Inlines.Any(i => i is MarkdownLink));
        Assert.AreEqual(Html(MarkdownDocument.Parse(parser.Source)), Html(parser.Document));
    }

    [TestMethod]
    public void CompleteParsesEverythingAndMatchesAOneShotParse()
    {
        var parser = Parser("one\n\n- a\n- b\n\ntwo");
        parser.Append(" more\n\n> q");
        Assert.IsGreaterThan(0, parser.ReparsedFromOffset);

        parser.Complete();

        Assert.AreEqual(0, parser.ReparsedFromOffset);
        Assert.AreEqual(Html(MarkdownDocument.Parse(parser.Source)), Html(parser.Document));
    }

    [TestMethod]
    public void AppendingNothingChangesNothing()
    {
        var parser = Parser("one\n\ntwo");
        var document = parser.Document;

        parser.Append(ReadOnlySpan<char>.Empty);

        Assert.AreSame(document, parser.Document);
    }

    [TestMethod]
    public void AnEmptyParserHasAnEmptyDocument()
    {
        var parser = new IncrementalMarkdownParser();

        Assert.IsEmpty(parser.Document.Blocks);
        Assert.AreEqual(string.Empty, parser.Source);
        Assert.AreEqual(0, parser.ReparsedFromOffset);
    }

    [TestMethod]
    public void ParseOptionsApplyToEveryPart()
    {
        var parser = Parser("~one~ first\n\nsecond", new MarkdownParseOptions { StrictStrikethrough = true });

        parser.Append(" ~~gone~~");

        Assert.IsFalse(((MarkdownParagraph)parser.Document.Blocks[0]).Inlines.Any(i => i is MarkdownStrikethrough), "single tildes stay text in the reused part");
        Assert.IsTrue(((MarkdownParagraph)parser.Document.Blocks[1]).Inlines.Any(i => i is MarkdownStrikethrough));
    }

    [TestMethod]
    public void ALimitExceededWhileParsingTheTailSurfacesAndLeavesTheLastDocument()
    {
        var parser = Parser("short\n\ntail", new MarkdownParseOptions { MaxInputBytes = 40 });
        var before = parser.Document;

        parser.Append(new string('x', 100));

        Assert.Throws<MarkdownLimitException>(() => _ = parser.Document);
        Assert.AreEqual("short\n\ntail", MarkdownView.PlainText(((MarkdownParagraph)before.Blocks[0]).Inlines) + "\n\ntail");
    }

    // ---- Same as parsing in one go -----------------------------------------------------------------

    private sealed record SpecCase(int Example, string Markdown);

    private static List<SpecCase> LoadSpec()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        var path = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("repo root not found"), "data", "commonmark", "0.31.2", "spec.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return [.. json.RootElement.EnumerateArray().Select(e => new SpecCase(e.GetProperty("example").GetInt32(), e.GetProperty("markdown").GetString()!))];
    }

    [TestMethod]
    public void EveryCommonMarkExampleFedInSevenCharacterChunksRendersLikeAOneShotRender()
    {
        var cases = LoadSpec();
        Assert.HasCount(652, cases);
        var renderers = new[]
        {
            new MarkdownBlockRenderer(s_styles),
            new MarkdownBlockRenderer(s_styles, MarkdownLayout.Pi),
        };
        foreach (var renderer in renderers)
        {
            foreach (var example in cases)
            {
                var parser = new IncrementalMarkdownParser(renderer.ParseOptions);
                for (var i = 0; i < example.Markdown.Length; i += 7)
                {
                    parser.Append(example.Markdown.AsSpan(i, Math.Min(7, example.Markdown.Length - i)));
                    _ = parser.Document;
                }
                parser.Complete();

                CollectionAssert.AreEqual(
                    Plain(renderer.Render(example.Markdown, 40)),
                    Plain(renderer.Render(parser, 40)),
                    $"example {example.Example}: {example.Markdown}");
            }
        }
    }

    [TestMethod]
    public void EveryCommonMarkExampleFedInSevenCharacterChunksParsesLikeAOneShotParseAfterComplete()
    {
        foreach (var example in LoadSpec())
        {
            var parser = new IncrementalMarkdownParser();
            for (var i = 0; i < example.Markdown.Length; i += 7)
            {
                parser.Append(example.Markdown.AsSpan(i, Math.Min(7, example.Markdown.Length - i)));
                _ = parser.Document;
            }
            parser.Complete();

            Assert.AreEqual(Html(MarkdownDocument.Parse(example.Markdown)), Html(parser.Document), $"example {example.Example}");
            CollectionAssert.AreEqual(MarkdownDocument.Parse(example.Markdown).BlockSpans.ToArray(), parser.Document.BlockSpans.ToArray(), $"example {example.Example} spans");
        }
    }

    [TestMethod]
    public void EveryPrefixOfAChatReplyRendersLikeAOneShotRender()
    {
        const string reply = "# Plan\n\nWe will do **three** things:\n\n1. Read the file\n2. Change it\n   - carefully\n3. Run `tests`\n\n> Note: keep it small.\n\n"
            + "```csharp\nvar x = 1;\nConsole.WriteLine(x);\n```\n\n| name | value |\n| --- | --- |\n| a | 1 |\n| b | 2 |\n\nSee [the docs][docs] or https://example.com.\n\n---\n\nDone.\n\n[docs]: https://example.com/docs\n";
        foreach (var layout in new[] { new MarkdownLayout(), MarkdownLayout.Pi })
        {
            var renderer = new MarkdownBlockRenderer(s_styles, layout);
            var parser = new IncrementalMarkdownParser(renderer.ParseOptions);
            for (var length = 1; length <= reply.Length; length++)
            {
                parser.Append(reply.AsSpan(length - 1, 1));

                CollectionAssert.AreEqual(Plain(renderer.Render(reply[..length], 50, isStreaming: true)), Plain(renderer.Render(parser, 50)), $"after {length} characters: {reply[..length]}");
            }
        }
    }

    [TestMethod]
    public void EveryChunkBoundaryOfEveryCommonMarkExampleRendersLikeAOneShotRender()
    {
        var renderer = new MarkdownBlockRenderer(s_styles, MarkdownLayout.Pi);
        var mismatches = new List<string>();
        foreach (var example in LoadSpec())
        {
            var parser = new IncrementalMarkdownParser(renderer.ParseOptions);
            for (var i = 0; i < example.Markdown.Length; i += 5)
            {
                parser.Append(example.Markdown.AsSpan(i, Math.Min(5, example.Markdown.Length - i)));
                var prefix = example.Markdown[..Math.Min(example.Markdown.Length, i + 5)];
                if (!Plain(renderer.Render(prefix, 40)).SequenceEqual(Plain(renderer.Render(parser, 40)))) mismatches.Add($"example {example.Example} after {prefix.Length} chars");
            }
        }

        Assert.IsEmpty(mismatches, string.Join("; ", mismatches.Take(10)));
    }

    // ---- pi: streaming code fences -----------------------------------------------------------------

    [TestMethod]
    public void StreamingACodeBlockNeverShowsAPartialClosingFence()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Streaming code fences > stabilizes partial closing fence rendering
        var renderer = new MarkdownBlockRenderer(s_styles, MarkdownLayout.Pi);
        var parser = new IncrementalMarkdownParser(renderer.ParseOptions);
        var shown = new List<string>();
        foreach (var ch in "```ts\nconst x = 1;\n```\n\nafter")
        {
            parser.Append([ch]);
            shown.Add(string.Join("|", Plain(renderer.Render(parser, 40)).Select(l => l.TrimEnd())));
        }

        Assert.IsFalse(shown.Any(s => s.Contains("  ``|", StringComparison.Ordinal) || s.EndsWith("  `", StringComparison.Ordinal) || s.EndsWith("  ``", StringComparison.Ordinal)), "a partial fence is never shown as code: " + string.Join(" / ", shown));
        Assert.AreEqual("```ts|  const x = 1;|```||after", shown[^1]);
    }
}
