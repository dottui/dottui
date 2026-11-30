// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class MarkdownHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) Highlight(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    [TestMethod]
    public void ClassifiesAtxHeadingMarkerAndTextDistinctlyFromBody()
    {
        var (spans, next) = Highlight(new MarkdownHighlighter(), "## Title");
        var marker = spans.Single(s => s.Start == 0 && s.Length == 3);
        var text = spans.Single(s => s.Start == 3 && s.Length == 5);
        Assert.AreEqual(marker.Style, text.Style); // heading marker and text share the level's color
        Assert.AreNotEqual(default, marker.Style.Foreground);
        Assert.AreEqual(0, next.Token);
    }

    [TestMethod]
    public void HeadingLevelsUseDifferentColors()
    {
        var h1 = Highlight(new MarkdownHighlighter(), "# One").Spans.First();
        var h3 = Highlight(new MarkdownHighlighter(), "### Three").Spans.First();
        Assert.AreNotEqual(h1.Style.Foreground, h3.Style.Foreground);
    }

    [TestMethod]
    public void ClassifiesBlockquoteMarkerDistinctlyFromText()
    {
        var spans = Highlight(new MarkdownHighlighter(), "> quoted text").Spans;
        var marker = spans.Single(s => s.Start == 0 && s.Length == 2);
        Assert.IsTrue(marker.Style.Decorations.HasFlag(TextDecorations.Italic));
        Assert.IsFalse(spans.Any(s => s.Start > 1 && s.Start < 13 && s.Style == marker.Style));
    }

    [TestMethod]
    public void ClassifiesListMarkersDistinctlyFromItemText()
    {
        var dash = Highlight(new MarkdownHighlighter(), "- item one").Spans.Single(s => s.Start == 0);
        var ordered = Highlight(new MarkdownHighlighter(), "1. item two").Spans.Single(s => s.Start == 0);
        Assert.AreEqual(2, dash.Length);
        Assert.AreEqual(3, ordered.Length);
        Assert.IsTrue(dash.Style.Decorations.HasFlag(TextDecorations.Bold));
    }

    [TestMethod]
    public void ClassifiesInlineCodeSpanDistinctlyFromEmphasis()
    {
        var spans = Highlight(new MarkdownHighlighter(), "use `code` and *em* here").Spans;
        var code = spans.Single(s => s.Start == 4 && s.Length == 6);
        var emStart = spans.Single(s => s.Start == 15 && s.Length == 1);
        var emContent = spans.Single(s => s.Start == 16 && s.Length == 2);
        Assert.AreNotEqual(code.Style, emStart.Style);
        Assert.AreNotEqual(emStart.Style, emContent.Style);
        Assert.IsTrue(emContent.Style.Decorations.HasFlag(TextDecorations.Italic));
    }

    [TestMethod]
    public void ClassifiesStrongDistinctlyFromEmphasis()
    {
        var strong = Highlight(new MarkdownHighlighter(), "a **bold** b").Spans.Single(s => s.Start == 4 && s.Length == 4);
        var emphasis = Highlight(new MarkdownHighlighter(), "a *ital* b").Spans.Single(s => s.Start == 3 && s.Length == 4);
        Assert.IsTrue(strong.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.IsTrue(emphasis.Style.Decorations.HasFlag(TextDecorations.Italic));
        Assert.AreNotEqual(strong.Style, emphasis.Style);
    }

    [TestMethod]
    public void UnderscoreEmphasisRespectsWordBoundaries()
    {
        // snake_case_word must not be misread as emphasis (CommonMark intraword-underscore rule):
        // both underscores are flanked by letters, so neither may open/close an emphasis run and the
        // line must produce zero spans. Contrast with a genuinely word-bounded underscore emphasis.
        var spans = Highlight(new MarkdownHighlighter(), "a snake_case_word b").Spans;
        Assert.AreEqual(0, spans.Count);

        var bounded = Highlight(new MarkdownHighlighter(), "a _word_ b").Spans;
        Assert.IsTrue(bounded.Any(s => s.Start == 2 && s.Length == 1));
    }

    [TestMethod]
    public void ClassifiesLinkBracketsParensAndUrlDistinctlyFromText()
    {
        var line = "see [the docs](https://example.com) now";
        var spans = Highlight(new MarkdownHighlighter(), line).Spans;
        var openDelim = spans.Single(s => s.Start == 4 && s.Length == 1); // "["
        var text = spans.Single(s => s.Start == 5 && s.Length == 8); // "the docs"
        var midDelim = spans.Single(s => s.Start == 13 && s.Length == 2); // "]("
        var url = spans.Single(s => s.Start == 15 && s.Length == 19); // the URL
        var closeDelim = spans.Single(s => s.Start == 34 && s.Length == 1); // ")"
        Assert.AreEqual(openDelim.Style, midDelim.Style);
        Assert.AreEqual(midDelim.Style, closeDelim.Style);
        Assert.AreNotEqual(openDelim.Style, text.Style);
        Assert.AreNotEqual(text.Style, url.Style);
    }

    [TestMethod]
    public void ClassifiesImageSyntaxIncludingBangAsDelimiter()
    {
        var line = "![alt](img.png)";
        var spans = Highlight(new MarkdownHighlighter(), line).Spans;
        var openDelim = spans.Single(s => s.Start == 0 && s.Length == 2); // "!["
        var alt = spans.Single(s => s.Start == 2 && s.Length == 3);
        Assert.AreNotEqual(openDelim.Style, alt.Style);
    }

    [TestMethod]
    public void FencedCodeBlockStateMachineCoversMultipleLinesIncludingHeadingLookalike()
    {
        var highlighter = new MarkdownHighlighter();

        var (openSpans, stateAfterOpen) = Highlight(highlighter, "```csharp");
        Assert.AreEqual(1, stateAfterOpen.Token, "opening fence must switch into the in-fence state");
        Assert.IsTrue(openSpans.Any(s => s.Start == 0 && s.Length == 3));

        // A line that looks exactly like a Markdown heading/list must be rendered as plain code content,
        // not re-interpreted as a heading, while state carries forward unchanged.
        var (headingLookalikeSpans, stateAfterHeadingLookalike) = Highlight(highlighter, "# not a heading, just code", stateAfterOpen);
        Assert.AreEqual(1, stateAfterHeadingLookalike.Token);
        Assert.AreEqual(1, headingLookalikeSpans.Count);
        Assert.AreEqual(0, headingLookalikeSpans[0].Start);
        Assert.AreEqual("# not a heading, just code".Length, headingLookalikeSpans[0].Length);
        Assert.IsFalse(headingLookalikeSpans[0].Style.Decorations.HasFlag(TextDecorations.Bold));

        var (listLookalikeSpans, stateAfterListLookalike) = Highlight(highlighter, "- also just code", stateAfterHeadingLookalike);
        Assert.AreEqual(1, stateAfterListLookalike.Token);
        Assert.AreEqual(1, listLookalikeSpans.Count);
        Assert.AreEqual(0, listLookalikeSpans[0].Start);
        Assert.AreEqual("- also just code".Length, listLookalikeSpans[0].Length);

        var (closeSpans, stateAfterClose) = Highlight(highlighter, "```", stateAfterListLookalike);
        Assert.AreEqual(0, stateAfterClose.Token, "matching closing fence must return to the normal state");
        Assert.IsTrue(closeSpans.Any(s => s.Start == 0 && s.Length == 3));

        // Normal Markdown interpretation resumes after the fence closes.
        var afterSpans = Highlight(highlighter, "# real heading now", stateAfterClose).Spans;
        Assert.IsTrue(afterSpans.Any(s => s.Start == 0 && s.Style.Decorations.HasFlag(TextDecorations.Bold)));
    }

    [TestMethod]
    public void TildeFenceRequiresMatchingCharacterAndSufficientLength()
    {
        var highlighter = new MarkdownHighlighter();
        var (_, afterOpen) = Highlight(highlighter, "~~~~"); // length 4
        Assert.AreEqual(1, afterOpen.Token);

        // A shorter tilde run does not close it.
        var (_, afterShort) = Highlight(highlighter, "~~~", afterOpen);
        Assert.AreEqual(1, afterShort.Token);

        // A backtick fence never closes a tilde fence.
        var (_, afterBacktick) = Highlight(highlighter, "````", afterShort);
        Assert.AreEqual(1, afterBacktick.Token);

        // A tilde run of at least the opening length closes it.
        var (_, afterClose) = Highlight(highlighter, "~~~~~", afterBacktick);
        Assert.AreEqual(0, afterClose.Token);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var (spans, next) = Highlight(new MarkdownHighlighter(), "");
        Assert.AreEqual(0, spans.Count);
        Assert.AreEqual(0, next.Token);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new MarkdownHighlighter();
        string[] malformed =
        [
            "`unterminated code span",
            "[unterminated link text",
            "[text](unterminated url",
            "**unterminated strong",
            "_unterminated emphasis",
            "#",
            "######################",
            new string('`', 50),
            "> " + new string('>', 40),
            "![](",
            "\uD83D", // lone high surrogate
        ];

        var state = default(SyntaxState);
        foreach (var line in malformed)
        {
            var (spans, next) = Highlight(highlighter, line, state);
            state = next;
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0);
                Assert.IsTrue(span.Length > 0);
                Assert.IsTrue(span.Start + span.Length <= line.Length);
            }
        }
    }

    [TestMethod]
    public void UnterminatedFencedCodeBlockAtEndOfFileNeverThrows()
    {
        var highlighter = new MarkdownHighlighter();
        var (_, state) = Highlight(highlighter, "```text");
        Assert.AreEqual(1, state.Token);
        for (var i = 0; i < 5; i++)
        {
            var (spans, next) = Highlight(highlighter, $"line {i} of unterminated block", state);
            state = next;
            Assert.AreEqual(1, state.Token);
            foreach (var span in spans) Assert.IsTrue(span.Start + span.Length <= $"line {i} of unterminated block".Length);
        }
    }

    private sealed class TestSpanWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private HighlightSpan[] _scratch = new HighlightSpan[4];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) { EnsureCapacity(sizeHint); return _scratch; }
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) { EnsureCapacity(sizeHint); return _scratch; }
        private void EnsureCapacity(int sizeHint) { if (sizeHint > _scratch.Length) Array.Resize(ref _scratch, Math.Max(sizeHint, _scratch.Length * 2)); }
    }
}
