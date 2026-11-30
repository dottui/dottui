// SPDX-License-Identifier: MIT

using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Documents;

namespace DotTui.UnitTests;

/// <summary>Runs the official CommonMark 0.31.2 spec.json example corpus (652 cases) through
/// CommonMarkParser + the test-only MarkdownHtmlSerializer and compares against each example's expected
/// HTML. This is an honest conformance report, not a claim of 100%: GFM extensions (tables/strikethrough/
/// task lists) are not part of the base CommonMark corpus and are exercised separately below. The base
/// suite's pass rate is asserted against a floor established from the currently passing count so a
/// regression fails the build, while genuinely unimplemented edge cases (documented in
/// CommonMarkParser.cs's summary: mixed-tab-indentation column tracking, some HTML-block-type and
/// lazy-continuation corner cases, URL/backslash edge cases in link destinations) are not silently hidden -
/// failures are printed per section.</summary>
[TestClass]
public sealed class MarkdownConformanceTests
{
    private sealed record SpecCase(int Example, string Markdown, string Html, string Section);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repo root (DotTui.slnx) from " + AppContext.BaseDirectory);
    }

    private static List<SpecCase> LoadCases()
    {
        var path = Path.Combine(FindRepoRoot(), "data", "commonmark", "0.31.2", "spec.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var cases = new List<SpecCase>();
        foreach (var el in doc.RootElement.EnumerateArray())
            cases.Add(new SpecCase(el.GetProperty("example").GetInt32(), el.GetProperty("markdown").GetString()!, el.GetProperty("html").GetString()!, el.GetProperty("section").GetString()!));
        return cases;
    }

    [TestMethod]
    [TestCategory("acceptance:markdown-stream")]
    public void CommonMarkSpecConformance()
    {
        var cases = LoadCases();
        var failuresBySection = new Dictionary<string, int>();
        var totalFailures = 0;
        var options = new MarkdownParseOptions();
        foreach (var c in cases)
        {
            string actual;
            try { actual = MarkdownHtmlSerializer.Render(MarkdownDocument.Parse(c.Markdown, options)); }
            catch (Exception ex) { actual = "<<EXCEPTION: " + ex.Message + ">>"; }
            if (actual != c.Html)
            {
                totalFailures++;
                failuresBySection[c.Section] = failuresBySection.GetValueOrDefault(c.Section) + 1;
            }
        }
        var passed = cases.Count - totalFailures;
        var rate = 100.0 * passed / cases.Count;
        Console.WriteLine($"CommonMark 0.31.2 conformance: {passed}/{cases.Count} ({rate:F1}%) passed.");
        if (totalFailures > 0)
        {
            Console.WriteLine("Failures by section:");
            foreach (var (section, count) in failuresBySection.OrderByDescending(kv => kv.Value)) Console.WriteLine($"  {section}: {count}");
        }
        // Floor, not a moving target for regressions: this parser is a documented subset (see
        // CommonMarkParser.cs summary), not a 100% spec claim - but it must not silently get worse.
        Assert.IsTrue(passed >= 561, $"CommonMark conformance regressed below the established floor: {passed}/{cases.Count} passed.");
    }

    [TestMethod]
    public void GfmTableParsesAlignmentsAndCells()
    {
        var doc = MarkdownDocument.Parse("| A | B | C |\n| :- | :-: | -: |\n| 1 | 2 | 3 |\n");
        var table = (MarkdownTable)doc.Blocks[0];
        CollectionAssert.AreEqual(new[] { MarkdownTableAlignment.Left, MarkdownTableAlignment.Center, MarkdownTableAlignment.Right }, table.Alignments.ToArray());
        Assert.AreEqual("A", MarkdownView.PlainText(table.Header[0]));
        Assert.AreEqual("2", MarkdownView.PlainText(table.Rows[0][1]));
    }

    [TestMethod]
    public void GfmStrikethroughAndTaskListParse()
    {
        var doc = MarkdownDocument.Parse("~~gone~~\n\n- [x] done\n- [ ] todo\n");
        var strike = (MarkdownStrikethrough)((MarkdownParagraph)doc.Blocks[0]).Inlines[0];
        Assert.AreEqual("gone", MarkdownView.PlainText(strike.Children));
        var list = (MarkdownList)doc.Blocks[1];
        Assert.AreEqual(true, list.Items[0].TaskChecked);
        Assert.AreEqual(false, list.Items[1].TaskChecked);
    }

    [TestMethod]
    public void TaskListMarkerIsNotPartOfTheItemText()
    {
        var list = (MarkdownList)MarkdownDocument.Parse("- [x] done\n- [ ] todo\n- [ ]\n- plain\n").Blocks[0];

        Assert.AreEqual("done", MarkdownView.PlainText(((MarkdownParagraph)list.Items[0].Children[0]).Inlines));
        Assert.AreEqual("todo", MarkdownView.PlainText(((MarkdownParagraph)list.Items[1].Children[0]).Inlines));
        Assert.IsNull(list.Items[2].TaskChecked, "a marker with no text after it is ordinary text");
        Assert.IsNull(list.Items[3].TaskChecked);
    }

    [TestMethod]
    public void AFencedCodeBlockInterruptsAParagraph()
    {
        var doc = MarkdownDocument.Parse("foo\n```\nbar\n```\nbaz");

        Assert.HasCount(3, doc.Blocks);
        Assert.IsInstanceOfType<MarkdownParagraph>(doc.Blocks[0]);
        Assert.AreEqual(new MarkdownCodeBlock(null, "bar\n", true), doc.Blocks[1]);
        Assert.IsInstanceOfType<MarkdownParagraph>(doc.Blocks[2]);
    }

    [TestMethod]
    public void AParagraphLineWithoutAMarkerContinuesAQuoteOrItemLazily()
    {
        var quote = (MarkdownBlockQuote)MarkdownDocument.Parse(">Foo\nbar").Blocks.Single();
        Assert.AreEqual("Foo bar", MarkdownView.PlainText(((MarkdownParagraph)quote.Children.Single()).Inlines));
        var list = (MarkdownList)MarkdownDocument.Parse("- a\nb").Blocks.Single();
        Assert.AreEqual("a b", MarkdownView.PlainText(((MarkdownParagraph)list.Items.Single().Children.Single()).Inlines));
    }

    [TestMethod]
    public void ASiblingListItemIsNotLazyContinuationText()
    {
        var list = (MarkdownList)MarkdownDocument.Parse("1. one\n2. two\n").Blocks.Single();

        Assert.HasCount(2, list.Items);
    }

    [TestMethod]
    public void LinkReferenceDefinitionResolvesAcrossDocument()
    {
        var doc = MarkdownDocument.Parse("[foo][bar]\n\n[bar]: /url \"title\"\n");
        var link = (MarkdownLink)((MarkdownParagraph)doc.Blocks[0]).Inlines[0];
        Assert.AreEqual("/url", link.Destination);
        Assert.AreEqual("title", link.Title);
        Assert.AreEqual(0, doc.Blocks.Count(b => b is MarkdownParagraph p && MarkdownView.PlainText(p.Inlines).Contains("bar]:", StringComparison.Ordinal)));
    }

    [TestMethod]
    [TestCategory("acceptance:markdown-stream")]
    public void StreamingViewMatchesOnePassParseAtEveryChunkBoundary()
    {
        var source = "# Heading\n\nSome *emphasis* and `code` and a [link][ref].\n\n- item one\n- item two\n  continued\n\n```csharp\nfenced code\nstill fenced\n```\n\n[ref]: /url \"title\"\n";
        var onePass = MarkdownHtmlSerializer.Render(MarkdownDocument.Parse(source));
        var rng = new Random(99);
        for (var trial = 0; trial < 20; trial++)
        {
            var view = new StreamingMarkdownView();
            var pos = 0;
            while (pos < source.Length)
            {
                var take = Math.Min(source.Length - pos, rng.Next(1, 12));
                view.Append(source.AsSpan(pos, take));
                pos += take;
            }
            var streamed = MarkdownHtmlSerializer.Render(view.Document);
            Assert.AreEqual(onePass, streamed, $"Trial {trial}: streamed-chunk result diverged from one-pass parse.");
        }
    }
}
