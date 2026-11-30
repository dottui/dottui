// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class CSharpHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) Highlight(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    [TestMethod]
    public void ClassifiesKeywordStringAndCommentDistinctly()
    {
        var highlighter = new CSharpHighlighter();
        const string line = "var s = \"hello\"; // trailing comment";
        var (spans, state) = Highlight(highlighter, line);

        var keyword = spans.Single(s => line.Substring(s.Start, s.Length) == "var");
        var str = spans.Single(s => line.Substring(s.Start, s.Length) == "\"hello\"");
        var comment = spans.Single(s => s.Start == line.IndexOf("//", StringComparison.Ordinal));

        Assert.AreNotEqual(keyword.Style, str.Style);
        Assert.AreNotEqual(str.Style, comment.Style);
        Assert.AreNotEqual(keyword.Style, comment.Style);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void XmlDocCommentIsStyledDifferentlyFromAnOrdinaryComment()
    {
        var highlighter = new CSharpHighlighter();
        var (docSpans, _) = Highlight(highlighter, "/// <summary>doc</summary>");
        var (plainSpans, _) = Highlight(highlighter, "// plain comment");

        Assert.AreEqual(1, docSpans.Count);
        Assert.AreEqual(1, plainSpans.Count);
        Assert.AreNotEqual(docSpans[0].Style, plainSpans[0].Style);
    }

    [TestMethod]
    public void ClassifiesNumberLiteralVariantsDistinctlyFromKeywords()
    {
        var highlighter = new CSharpHighlighter();
        const string line = "int n = 0x1A_2B + 0b1010_1010 + 3.14e-2f + 1_000;";
        var (spans, state) = Highlight(highlighter, line);

        var hex = spans.Single(s => line.Substring(s.Start, s.Length) == "0x1A_2B");
        var binary = spans.Single(s => line.Substring(s.Start, s.Length) == "0b1010_1010");
        var exponentFloat = spans.Single(s => line.Substring(s.Start, s.Length) == "3.14e-2f");
        var separated = spans.Single(s => line.Substring(s.Start, s.Length) == "1_000");
        var keyword = spans.First(s => line.Substring(s.Start, s.Length) == "int");

        Assert.AreEqual(hex.Style, binary.Style);
        Assert.AreEqual(hex.Style, exponentFloat.Style);
        Assert.AreEqual(hex.Style, separated.Style);
        Assert.AreNotEqual(hex.Style, keyword.Style);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void BlockCommentStateCarriesAcrossMultipleLinesThenResumesCode()
    {
        var highlighter = new CSharpHighlighter();

        const string line1 = "/* start of a block comment";
        var (spans1, state1) = Highlight(highlighter, line1);
        Assert.AreEqual(1, spans1.Count);
        Assert.AreEqual(0, spans1[0].Start);
        Assert.AreEqual(line1.Length, spans1[0].Length);
        Assert.AreNotEqual(default(SyntaxState), state1); // still inside the comment

        const string line2 = "still inside, with \"quotes\" and var keyword text that stays comment-colored";
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        // The whole continuation line is ONE comment span - the embedded quotes/keyword text must
        // not be re-tokenized as string/keyword while still inside the comment.
        Assert.AreEqual(1, spans2.Count);
        Assert.AreEqual(0, spans2[0].Start);
        Assert.AreEqual(line2.Length, spans2[0].Length);
        Assert.AreEqual(spans1[0].Style, spans2[0].Style);

        const string line3 = "end of comment */ var x = 1;";
        var (spans3, state3) = Highlight(highlighter, line3, state2);
        var closing = spans3.Single(s => s.Start == 0 && s.Start + s.Length == line3.IndexOf("*/", StringComparison.Ordinal) + 2);
        var varSpan = spans3.Single(s => line3.Substring(s.Start, s.Length) == "var");
        var numberSpan = spans3.Single(s => line3.Substring(s.Start, s.Length) == "1");
        Assert.AreEqual(spans1[0].Style, closing.Style);
        Assert.AreNotEqual(closing.Style, varSpan.Style);
        Assert.AreNotEqual(varSpan.Style, numberSpan.Style);
        Assert.AreEqual(default(SyntaxState), state3);
    }

    // The flagship hard case: a raw string literal (3+ quote delimiter) that spans several lines.
    // SyntaxState.Payload must remember the exact opening quote count so a continuation line knows
    // how many consecutive quotes are required to close it, and content that merely LOOKS like code
    // (keywords, numbers, stray quote pairs) must stay uncolored as code while inside it.
    [TestMethod]
    [TestCategory("acceptance:lexer-diff")]
    public void RawStringLiteralSpansMultipleLinesAndTracksExactQuoteCount()
    {
        var highlighter = new CSharpHighlighter();

        const string line1 = "var s = \"\"\"";
        var (spans1, state1) = Highlight(highlighter, line1);
        Assert.IsTrue(spans1.Any(s => line1.Substring(s.Start, s.Length) == "var"));
        Assert.AreNotEqual(default(SyntaxState), state1);

        const string line2 = "raw \"content\" with var keyword text and 42 inside, still just text";
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        Assert.AreEqual(1, spans2.Count);
        Assert.AreEqual(0, spans2[0].Start);
        Assert.AreEqual(line2.Length, spans2[0].Length);

        const string line3 = "end \"\"\" var y = 2;";
        var (spans3, state3) = Highlight(highlighter, line3, state2);
        var closingString = spans3.Single(s => s.Start == 0);
        var varSpan = spans3.Single(s => line3.Substring(s.Start, s.Length) == "var");
        var numberSpan = spans3.Single(s => line3.Substring(s.Start, s.Length) == "2");
        Assert.AreEqual(spans2[0].Style, closingString.Style);
        Assert.AreNotEqual(closingString.Style, varSpan.Style);
        Assert.AreNotEqual(varSpan.Style, numberSpan.Style);
        Assert.AreEqual(default(SyntaxState), state3);
    }

    [TestMethod]
    public void RawInterpolatedStringHighlightsHoleDistinctlyAcrossContinuationLines()
    {
        var highlighter = new CSharpHighlighter();
        var (_, state1) = Highlight(highlighter, "var s = $\"\"\"");

        const string line2 = "Hello {name}, raw text with \"quotes\" literal";
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        var hole = spans2.Single(s => line2.Substring(s.Start, s.Length) == "name");
        var literalBefore = spans2.Single(s => s.Start == 0);
        Assert.AreNotEqual(hole.Style, literalBefore.Style);

        const string line3 = "end of string \"\"\";";
        var (spans3, state3) = Highlight(highlighter, line3, state2);
        Assert.IsTrue(spans3.Any(s => s.Start == 0));
        Assert.AreEqual(default(SyntaxState), state3);
    }

    // $"{a}{$"{b}"}" - a fully nested interpolated string inside an outer hole. A brace-depth-less
    // scanner would close the outer hole at the FIRST '}' belonging to the inner {b}, corrupting
    // everything after it; this proves real depth tracking plus recursive skip-over of the nested
    // string (with its own hole) instead.
    [TestMethod]
    public void NestedInterpolationTracksBraceDepthWithoutConfusingTheOuterHole()
    {
        var highlighter = new CSharpHighlighter();
        const string line = "var t = $\"{a}{$\"{b}\"}\";";
        var (spans, state) = Highlight(highlighter, line);

        var aSpan = spans.Single(s => s.Length == 1 && line[s.Start] == 'a');
        var bSpan = spans.Single(s => s.Length == 1 && line[s.Start] == 'b');
        var keyword = spans.Single(s => line.Substring(s.Start, s.Length) == "var");
        Assert.AreEqual(aSpan.Style, bSpan.Style);
        Assert.AreNotEqual(keyword.Style, aSpan.Style);

        // The outer string's REAL closing quote (the last '"' on the line) must be covered by a
        // string-styled span, proving the scanner walked past the nested string/hole correctly
        // instead of terminating early on one of the inner braces or quotes.
        var closingQuoteIndex = line.LastIndexOf('"');
        var closingSpan = spans.Single(s => s.Start <= closingQuoteIndex && closingQuoteIndex < s.Start + s.Length);
        Assert.AreNotEqual(closingSpan.Style, aSpan.Style);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void VerbatimStringSpansMultipleLinesWithDoubledQuoteEscape()
    {
        var highlighter = new CSharpHighlighter();
        const string line1 = "var s = @\"line one has \"\"escaped\"\" quotes and continues";
        var (_, state1) = Highlight(highlighter, line1);
        Assert.AreNotEqual(default(SyntaxState), state1);

        const string line2 = "line two has var keyword text, still just text\" var z = 3;";
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        var closeIndex = line2.IndexOf('"');
        var leadingString = spans2.Single(s => s.Start == 0 && s.Start + s.Length == closeIndex + 1);
        var trailingVar = spans2.Single(s => line2.Substring(s.Start, s.Length) == "var");
        Assert.AreNotEqual(leadingString.Style, trailingVar.Style);
        Assert.AreEqual(default(SyntaxState), state2);
    }

    [TestMethod]
    public void CharLiteralsWithEscapesAreHighlightedAsStringsAndDifferFromKeywords()
    {
        var highlighter = new CSharpHighlighter();
        const string line = "char a = 'x'; char nl = '\\n'; char q = '\\''; char bs = '\\\\';";
        var (spans, state) = Highlight(highlighter, line);

        var simpleChar = spans.Single(s => line.Substring(s.Start, s.Length) == "'x'");
        var escapedNewline = spans.Single(s => line.Substring(s.Start, s.Length) == "'\\n'");
        var escapedQuote = spans.Single(s => line.Substring(s.Start, s.Length) == "'\\''");
        var escapedBackslash = spans.Single(s => line.Substring(s.Start, s.Length) == "'\\\\'");
        var keyword = spans.First(s => line.Substring(s.Start, s.Length) == "char");

        Assert.AreEqual(simpleChar.Style, escapedNewline.Style);
        Assert.AreEqual(simpleChar.Style, escapedQuote.Style);
        Assert.AreEqual(simpleChar.Style, escapedBackslash.Style);
        Assert.AreNotEqual(simpleChar.Style, keyword.Style);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void AttributeBracketsAreHighlighted()
    {
        var highlighter = new CSharpHighlighter();
        const string line = "[Obsolete(\"old\")]";
        var (spans, state) = Highlight(highlighter, line);

        var openBracket = spans.Single(s => s.Start == 0 && s.Length == 1);
        var closeBracket = spans.Single(s => s.Start == line.Length - 1 && s.Length == 1);
        var typeSpan = spans.Single(s => line.Substring(s.Start, s.Length) == "Obsolete");
        var stringSpan = spans.Single(s => line.Substring(s.Start, s.Length) == "\"old\"");

        Assert.AreEqual(openBracket.Style, closeBracket.Style);
        Assert.AreNotEqual(openBracket.Style, typeSpan.Style);
        Assert.AreNotEqual(openBracket.Style, stringSpan.Style);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var highlighter = new CSharpHighlighter();
        var (spans, state) = Highlight(highlighter, "");
        Assert.AreEqual(0, spans.Count);
        Assert.AreEqual(default(SyntaxState), state);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new CSharpHighlighter();
        string[] malformed =
        [
            "\"unterminated regular string",
            "'",
            "@\"verbatim unterminated",
            "\"\"\"raw unterminated",
            "/* block comment unterminated",
            "$\"interpolated with unterminated hole {oops",
            "]}}}}{{{{[[[",
            "@",
            "$",
            "\"trailing backslash\\",
            "0x",
            "'\\",
        ];
        foreach (var line in malformed)
        {
            var (spans, next) = Highlight(highlighter, line);
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0);
                Assert.IsTrue(span.Start + span.Length <= line.Length);
            }
            // A malformed line's returned (possibly still-open) continuation state must never make
            // the highlighter throw when fed into an unrelated following line.
            const string next1 = "int ok = 1;";
            var (nextSpans, _) = Highlight(highlighter, next1, next);
            foreach (var span in nextSpans)
            {
                Assert.IsTrue(span.Start >= 0);
                Assert.IsTrue(span.Start + span.Length <= next1.Length);
            }
        }

        // Adversarial previous states that never actually came from this highlighter.
        const string plain = "some line";
        var (spansA, _) = Highlight(highlighter, plain, new SyntaxState(999, "garbage"));
        var (spansB, _) = Highlight(highlighter, plain, new SyntaxState(3, "not-a-number"));
        var (spansC, _) = Highlight(highlighter, plain, new SyntaxState(2, null));
        foreach (var span in spansA.Concat(spansB).Concat(spansC))
        {
            Assert.IsTrue(span.Start >= 0 && span.Start + span.Length <= plain.Length);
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
