// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class JsonHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) Highlight(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    [TestMethod]
    public void ClassifiesKeyStringNumberAndLiteralDistinctly()
    {
        var highlighter = new JsonHighlighter();
        const string line = "  \"name\": \"Ada\", \"age\": 42, \"active\": true";
        var (spans, _) = Highlight(highlighter, line);

        var key = spans.Single(s => s.Start == 2 && s.Length == 6); // "name"
        var value = spans.Single(s => s.Start == 10 && s.Length == 5); // "Ada"
        var number = spans.Single(s => s.Start == 24 && s.Length == 2); // 42
        var literal = spans.Single(s => line.Substring(s.Start, s.Length) == "true");

        Assert.AreNotEqual(key.Style, value.Style, "object key must be styled distinctly from a string value");
        Assert.AreNotEqual(value.Style, number.Style);
        Assert.AreNotEqual(number.Style, literal.Style);
        Assert.AreNotEqual(key.Style, literal.Style);
    }

    [TestMethod]
    public void ClassifiesNumberVariants()
    {
        var highlighter = new JsonHighlighter();
        const string line = "[-1, 3.14, 2.5e-10, 0]";
        var spans = Highlight(highlighter, line).Spans.Where(s => char.IsDigit(line[s.Start]) || line[s.Start] == '-').ToList();

        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "-1"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "3.14"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "2.5e-10"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "0"));
    }

    [TestMethod]
    public void EscapesIncludingUnicodeEscapeStayInsideStringSpan()
    {
        var highlighter = new JsonHighlighter();
        const string line = "\"line\\nbreak \\u00e9nd\"";
        var (spans, _) = Highlight(highlighter, line);
        var stringSpan = spans.Single();
        Assert.AreEqual(0, stringSpan.Start);
        Assert.AreEqual(line.Length, stringSpan.Length); // whole quoted literal, escapes included, is one string span
    }

    [TestMethod]
    public void StructuralPunctuationIsHighlighted()
    {
        var highlighter = new JsonHighlighter();
        const string line = "{\"a\":[1,2]}";
        var (spans, _) = Highlight(highlighter, line);
        foreach (var ch in new[] { '{', '}', '[', ']', ':', ',' })
        {
            var idx = line.IndexOf(ch);
            Assert.IsTrue(spans.Any(s => s.Start == idx && s.Length == 1), $"expected a punctuation span at '{ch}'");
        }
    }

    // JSON-specific interpretation of the "multi-line state machine" requirement:
    // JSON's grammar has NO legal token that spans a raw newline (strings must not contain
    // literal newlines per RFC 8259), so there is nothing for SyntaxState to meaningfully
    // carry forward across lines. Instead, this test demonstrates the equivalent contract:
    // a malformed/unterminated construct on one line (an unterminated string, or a trailing
    // backslash right at end-of-line) must never throw, and a subsequent, unrelated line fed
    // through the SAME highlighter instance using the SyntaxState actually returned by the
    // malformed line's HighlightLine call (JSON never asks the next line to continue anything, so
    // the returned state must always resolve to a clean one) is still highlighted correctly -
    // i.e. one bad line cannot corrupt the highlighter's ability to classify a good line that
    // follows it.
    [TestMethod]
    public void UnterminatedStringOnOneLineDoesNotCorruptHighlightingOfTheNextLine()
    {
        var highlighter = new JsonHighlighter();

        // Line 1: malformed - unterminated string (missing closing quote). Thread the ACTUAL
        // returned SyntaxState into line 2 (not a hardcoded default) - this is JSON's genuine
        // continuation contract: HighlightLine always returns a clean state because there is
        // no legal multi-line token, so even the real return value from a malformed line must
        // not corrupt the next line's classification.
        var (firstSpans, stateAfterMalformedLine) = Highlight(highlighter, "\"unterminated value");
        Assert.AreEqual(1, firstSpans.Count);
        Assert.AreEqual(0, firstSpans[0].Start);
        Assert.AreEqual("\"unterminated value".Length, firstSpans[0].Length);

        // Line 2: fed through the same instance using the state actually returned above -
        // must classify correctly, proving no corruption leaked across.
        var (secondSpans, _) = Highlight(highlighter, "\"key\": 123", stateAfterMalformedLine);
        var key = secondSpans.Single(s => s.Start == 0 && s.Length == 5);
        var number = secondSpans.Single(s => s.Start == 7 && s.Length == 3);
        Assert.AreNotEqual(key.Style, number.Style);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var highlighter = new JsonHighlighter();
        var (spans, _) = Highlight(highlighter, "");
        Assert.AreEqual(0, spans.Count);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new JsonHighlighter();
        string[] malformed =
        [
            "\"trailing backslash escape\\",
            "\"no closing quote at all",
            "{\"a\": \"b\", \"c\":",
            "-",
            "\"\\u12",
            "tru",
            "]}}}}{{{{[[[",
        ];
        foreach (var line in malformed)
        {
            var (spans, _) = Highlight(highlighter, line);
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0);
                Assert.IsTrue(span.Start + span.Length <= line.Length);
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
