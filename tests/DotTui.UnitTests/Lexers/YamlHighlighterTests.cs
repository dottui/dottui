// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class YamlHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) Highlight(YamlHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    [TestMethod]
    public void ClassifiesKeyStringAndCommentDistinctly()
    {
        const string line = "name: \"Ada\" # trailing comment";
        var (spans, _) = Highlight(new YamlHighlighter(), line);

        var key = spans.Single(s => s.Start == 0 && s.Length == 4); // name
        var value = spans.Single(s => s.Start == 6 && s.Length == 5); // "Ada"
        var comment = spans.Single(s => line.Substring(s.Start, s.Length) == "# trailing comment");

        Assert.AreNotEqual(key.Style, value.Style, "a mapping key must be styled distinctly from a string value");
        Assert.AreNotEqual(value.Style, comment.Style);
        Assert.AreNotEqual(key.Style, comment.Style);
    }

    [TestMethod]
    public void ClassifiesNumbersAndKeepsThemDistinctFromKeysAndBooleans()
    {
        var (countSpans, _) = Highlight(new YamlHighlighter(), "count: 42");
        var key = countSpans.Single(s => s.Start == 0 && s.Length == 5);
        var number = countSpans.Single(s => s.Start == 7 && s.Length == 2);
        Assert.AreNotEqual(key.Style, number.Style);

        var (floatSpans, _) = Highlight(new YamlHighlighter(), "ratio: -3.5e-2");
        var floatSpan = floatSpans.Single(s => s.Start == 7 && s.Length == 7);
        Assert.AreEqual(number.Style, floatSpan.Style);

        foreach (var (text, line) in new[] { ("true", "flag: true"), ("False", "flag: False"), ("yes", "flag: yes"), ("NO", "flag: NO"), ("null", "flag: null"), ("~", "flag: ~") })
        {
            var (spans, _) = Highlight(new YamlHighlighter(), line);
            var span = spans.Single(s => line.Substring(s.Start, s.Length) == text);
            Assert.AreNotEqual(number.Style, span.Style, $"'{text}' must not be classified as a number");
            Assert.AreNotEqual(key.Style, span.Style, $"'{text}' must not be classified as a key");
        }
    }

    [TestMethod]
    public void AnchorAliasAndTagAreHighlightedDistinctlyFromKeyAndString()
    {
        var (anchorSpans, _) = Highlight(new YamlHighlighter(), "base: &anchor value");
        var key = anchorSpans.Single(s => s.Start == 0 && s.Length == 4);
        var anchor = anchorSpans.Single(s => s.Start == 6 && s.Length == 7); // &anchor

        var (aliasSpans, _) = Highlight(new YamlHighlighter(), "ref: *anchor");
        var alias = aliasSpans.Single(s => s.Start == 5 && s.Length == 7); // *anchor

        var (tagSpans, _) = Highlight(new YamlHighlighter(), "type: !!str hello");
        var tag = tagSpans.Single(s => s.Start == 6 && s.Length == 5); // !!str

        var (customTagSpans, _) = Highlight(new YamlHighlighter(), "kind: !MyTag value");
        var customTag = customTagSpans.Single(s => s.Start == 6 && s.Length == 6); // !MyTag

        Assert.AreNotEqual(key.Style, anchor.Style);
        Assert.AreEqual(anchor.Style, alias.Style, "anchors and aliases share a reference-like style");
        Assert.AreNotEqual(anchor.Style, tag.Style);
        Assert.AreEqual(tag.Style, customTag.Style);
        Assert.AreNotEqual(key.Style, tag.Style);
    }

    [TestMethod]
    public void DocumentMarkersAndSequenceItemMarkerAreHighlighted()
    {
        var (startSpans, _) = Highlight(new YamlHighlighter(), "---");
        var startMarker = startSpans.Single();
        Assert.AreEqual(0, startMarker.Start);
        Assert.AreEqual(3, startMarker.Length);

        var (endSpans, _) = Highlight(new YamlHighlighter(), "...");
        var endMarker = endSpans.Single();
        Assert.AreEqual(startMarker.Style, endMarker.Style);

        var (seqSpans, _) = Highlight(new YamlHighlighter(), "- first");
        var marker = seqSpans.Single(s => s.Start == 0 && s.Length == 1);
        Assert.AreNotEqual(marker.Style, startMarker.Style);
    }

    [TestMethod]
    public void NestedIndentedKeysAreHighlightedLikeTopLevelKeys()
    {
        var (spans, _) = Highlight(new YamlHighlighter(), "    inner: value");
        var key = spans.Single(s => s.Start == 4 && s.Length == 5); // inner
        Assert.IsTrue(spans.All(s => s.Start >= 4));
    }

    // The core "multi-line state machine" requirement: a `|` block scalar indicator on one line opens
    // a literal block whose minimum indentation is threaded across subsequent HighlightLine calls via
    // the returned SyntaxState. Lines indented at least as much - even ones that look exactly like a
    // YAML key or a comment - must render as plain block content, not be re-parsed. A line whose
    // indentation drops back to (or below) the parent's must end the block and be parsed normally again.
    [TestMethod]
    public void BlockScalarSpansMultipleLinesAndTerminatesOnDedent()
    {
        var highlighter = new YamlHighlighter();

        var (headerSpans, state) = Highlight(highlighter, "notes: |");
        var headerKey = headerSpans.Single(s => s.Start == 0 && s.Length == 5); // notes
        var indicator = headerSpans.Single(s => s.Start == 7 && s.Length == 1); // |
        Assert.AreNotEqual(headerKey.Style, indicator.Style);
        Assert.AreEqual(1, state.Token, "block indentation is not yet established");

        const string commentLookalike = "  # not a comment";
        List<HighlightSpan> bodySpans;
        (bodySpans, state) = Highlight(highlighter, commentLookalike, state);
        Assert.AreEqual(1, bodySpans.Count);
        Assert.AreEqual(0, bodySpans[0].Start);
        Assert.AreEqual(commentLookalike.Length, bodySpans[0].Length, "the whole line is one plain-content span, not a comment");
        var blockStyle = bodySpans[0].Style;
        Assert.AreEqual(2, state.Token, "block indentation is now established");

        const string keyLookalike = "  key: not a key";
        List<HighlightSpan> keyLookalikeSpans;
        (keyLookalikeSpans, state) = Highlight(highlighter, keyLookalike, state);
        Assert.AreEqual(1, keyLookalikeSpans.Count);
        Assert.AreEqual(0, keyLookalikeSpans[0].Start);
        Assert.AreEqual(keyLookalike.Length, keyLookalikeSpans[0].Length, "the whole line is plain content, not a key/value pair");
        Assert.AreEqual(blockStyle, keyLookalikeSpans[0].Style);

        const string plainThirdLine = "  third line of the block";
        List<HighlightSpan> thirdSpans;
        (thirdSpans, state) = Highlight(highlighter, plainThirdLine, state);
        Assert.AreEqual(1, thirdSpans.Count);
        Assert.AreEqual(plainThirdLine.Length, thirdSpans[0].Length);
        Assert.AreEqual(blockStyle, thirdSpans[0].Style);

        // Blank lines inside the block never terminate it.
        List<HighlightSpan> blankSpans;
        (blankSpans, state) = Highlight(highlighter, "", state);
        Assert.AreEqual(0, blankSpans.Count);
        Assert.AreEqual(2, state.Token);

        // Dedent back to the parent's indentation ends the block; this line is parsed as ordinary YAML.
        const string dedented = "summary: done";
        List<HighlightSpan> finalSpans;
        (finalSpans, state) = Highlight(highlighter, dedented, state);
        var finalKey = finalSpans.Single(s => s.Start == 0 && s.Length == 7); // summary
        Assert.AreNotEqual(blockStyle, finalKey.Style);
        Assert.AreEqual(0, state.Token, "the block scalar has ended");
    }

    [TestMethod]
    public void ExplicitIndentationDigitAndChompingIndicatorAreHonored()
    {
        var highlighter = new YamlHighlighter();
        var (_, state) = Highlight(highlighter, "text: |2-");
        Assert.AreEqual(2, state.Token, "an explicit indentation digit establishes the minimum indentation immediately");
        Assert.AreEqual("2", state.Payload);

        const string content = "  two spaces, exactly the minimum";
        var (spans, next) = Highlight(highlighter, content, state);
        Assert.AreEqual(1, spans.Count);
        Assert.AreEqual(content.Length, spans[0].Length);
        Assert.AreEqual(2, next.Token);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var (spans, next) = Highlight(new YamlHighlighter(), "");
        Assert.AreEqual(0, spans.Count);
        Assert.AreEqual(0, next.Token);
    }

    [TestMethod]
    public void UnterminatedBlockScalarAtEndOfFileDoesNotThrow()
    {
        var highlighter = new YamlHighlighter();
        var (_, state) = Highlight(highlighter, "notes: |");
        Assert.AreEqual(1, state.Token);
        (_, state) = Highlight(highlighter, "  still open at eof", state);
        Assert.AreEqual(2, state.Token);
        Assert.IsTrue(state.Token is 1 or 2);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new YamlHighlighter();
        string[] malformed =
        [
            "key: 'unterminated single quote",
            "key: \"unterminated double quote",
            "- ",
            "-",
            "!",
            "&",
            "*",
            "key: |9",
            ":::",
            "   ",
            "key:value:value",
            "\"unterminated key without colon",
            "text: !<not closed",
        ];
        foreach (var line in malformed)
        {
            var (spans, _) = Highlight(highlighter, line);
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0, $"negative start for '{line}'");
                Assert.IsTrue(span.Start + span.Length <= line.Length, $"span exceeds line bounds for '{line}'");
            }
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
