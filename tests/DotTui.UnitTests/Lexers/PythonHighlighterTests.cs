// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class PythonHighlighterTests
{
    private static readonly Color StringColor = Theme.Dark.Resolve(ThemeToken.SyntaxString).Foreground;
    private static readonly Color InterpolationColor = Theme.Dark.Resolve(ThemeToken.SyntaxFunction).Foreground;

    private static (List<HighlightSpan> Spans, SyntaxState State) Highlight(PythonHighlighter hl, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new SpanWriter(spans);
        var state = hl.HighlightLine(line, previous, writer);
        return (spans, state);
    }

    // Minimal IBufferWriter<HighlightSpan> adapter mirroring CodeView's internal HighlightSpanWriter.
    private sealed class SpanWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private HighlightSpan[] _scratch = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _scratch;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _scratch;
    }

    [TestMethod]
    public void KeywordIsHighlightedDistinctlyFromDefault()
    {
        var hl = new PythonHighlighter();
        var (spans, _) = Highlight(hl, "def foo():");
        var span = spans.Single(s => s.Start == 0 && s.Length == 3);
        Assert.AreEqual(TextDecorations.Bold, span.Style.Decorations & TextDecorations.Bold);
        Assert.AreNotEqual(Style.Default.Foreground, span.Style.Foreground);
    }

    [TestMethod]
    public void KeywordStringCommentNumberGetDistinctColors()
    {
        var hl = new PythonHighlighter();
        var (spans, _) = Highlight(hl, "return 'hi' + 42 # note");
        var kw = spans.Single(s => s.Start == 0 && s.Length == 6);
        var str = spans.Single(s => s.Start == 7 && s.Length == 4);
        var num = spans.Single(s => s.Start == 14 && s.Length == 2);
        var comment = spans.Single(s => s.Start == 17 && s.Length == 6);
        Assert.AreNotEqual(kw.Style.Foreground, str.Style.Foreground);
        Assert.AreNotEqual(kw.Style.Foreground, num.Style.Foreground);
        Assert.AreNotEqual(kw.Style.Foreground, comment.Style.Foreground);
        Assert.AreNotEqual(str.Style.Foreground, num.Style.Foreground);
        Assert.AreNotEqual(str.Style.Foreground, comment.Style.Foreground);
        Assert.AreNotEqual(num.Style.Foreground, comment.Style.Foreground);
    }

    [TestMethod]
    public void DecoratorAtLineStartIsHighlighted()
    {
        var hl = new PythonHighlighter();
        var (spans, _) = Highlight(hl, "  @app.route('/x')");
        var deco = spans.Single(s => s.Start == 2 && s.Length == 10); // "@app.route"
        Assert.AreEqual(2, deco.Start);
        Assert.AreEqual(10, deco.Length);
    }

    [TestMethod]
    public void StringPrefixCombinationsAreRecognizedInAnyCaseAndOrder()
    {
        var hl = new PythonHighlighter();
        foreach (var prefix in new[] { "r", "R", "b", "B", "f", "F", "u", "U", "rb", "Rb", "rB", "RB", "br", "Br", "fr", "Fr", "rf", "RF" })
        {
            var line = prefix + "'value'";
            var (spans, _) = Highlight(hl, line);
            var full = spans.Where(s => s.Style.Foreground == StringColor || s.Style.Foreground == InterpolationColor).ToList();
            Assert.IsTrue(full.Count > 0, $"prefix {prefix} produced no string spans");
            var totalCovered = full.Sum(s => s.Length);
            Assert.AreEqual(line.Length, totalCovered, $"prefix {prefix} did not cover the whole literal");
        }
    }

    [TestMethod]
    public void FStringInteriorExpressionIsHighlightedDistinctlyFromLiteralText()
    {
        var hl = new PythonHighlighter();
        var line = "f'hello {name} end'";
        var (spans, _) = Highlight(hl, line);
        var exprSpan = spans.Single(s => s.Start == 8 && s.Length == 6); // "{name}"
        var literalSpans = spans.Where(s => s.Start != 8).ToList();
        Assert.IsTrue(literalSpans.Count > 0);
        Assert.AreNotEqual(exprSpan.Style.Foreground, literalSpans[0].Style.Foreground);
    }

    [TestMethod]
    public void FStringEscapedDoubleBracesAreLiteralNotSubstitution()
    {
        var hl = new PythonHighlighter();
        var line = "f'{{literal}} {real}'";
        var (spans, _) = Highlight(hl, line);
        // The real substitution "{real}" must be distinctly styled...
        var realIdx = line.IndexOf("{real}", StringComparison.Ordinal);
        var exprSpan = spans.Single(s => s.Start == realIdx && s.Length == "{real}".Length);
        // ...but no span should start exactly at the escaped "{{" (it's plain string text, not a substitution).
        var escapedIdx = line.IndexOf("{{", StringComparison.Ordinal);
        Assert.IsFalse(spans.Any(s => s.Start == escapedIdx && s.Style.Foreground == exprSpan.Style.Foreground));
    }

    [TestMethod]
    public void NumericLiteralsCoverIntFloatHexOctalBinaryComplexWithUnderscores()
    {
        var hl = new PythonHighlighter();
        var cases = new[] { "1_000_000", "3.14", "0x1F_FF", "0o17", "0b1010_1", "2j", "1.5e-10", "5J" };
        foreach (var number in cases)
        {
            var (spans, _) = Highlight(hl, "x = " + number);
            var span = spans.Single(s => s.Start == 4);
            Assert.AreEqual(number.Length, span.Length, $"number literal '{number}' not fully covered");
        }
    }

    [TestMethod]
    public void MultiLineTripleQuotedDocstringSpansThreeLinesAndContinuationIsColoredAsString()
    {
        var hl = new PythonHighlighter();
        var line1 = "def f():";
        var line2 = "    \"\"\"This is a";
        var line3 = "    docstring spanning";
        var line4 = "    several lines.\"\"\"";

        var (s1, stateAfter1) = Highlight(hl, line1);
        Assert.IsTrue(s1.Any(sp => sp.Start == 0 && sp.Length == 3)); // def keyword
        Assert.AreEqual(0, stateAfter1.Token); // not inside a string yet

        var (s2, stateAfter2) = Highlight(hl, line2, stateAfter1);
        Assert.AreNotEqual(0, stateAfter2.Token); // now inside a triple-quoted string
        // The opening quote through end of line must be string-styled.
        var opener = s2.Single(sp => sp.Start == 4);
        Assert.AreEqual(line2.Length - 4, opener.Length);

        // Continuation line: entirely inside the string, must be a single string-styled span covering
        // the WHOLE line, proving it is not re-tokenized as ordinary code (e.g. "docstring" as identifier).
        var (s3, stateAfter3) = Highlight(hl, line3, stateAfter2);
        Assert.AreEqual(stateAfter2.Token, stateAfter3.Token); // still inside the same construct
        Assert.AreEqual(1, s3.Count);
        Assert.AreEqual(0, s3[0].Start);
        Assert.AreEqual(line3.Length, s3[0].Length);
        Assert.AreEqual(StringColor, s3[0].Style.Foreground);

        // Closing line: the string ends partway through; state must return to "not in string".
        var (s4, stateAfter4) = Highlight(hl, line4, stateAfter3);
        Assert.AreEqual(0, stateAfter4.Token);
        Assert.IsTrue(s4.Any(sp => sp.Style.Foreground == StringColor));
    }

    [TestMethod]
    public void MultiLineFStringDocstringTracksFVariantAcrossLines()
    {
        var hl = new PythonHighlighter();
        var (_, state1) = Highlight(hl, "x = f'''start {value}");
        Assert.AreNotEqual(0, state1.Token);

        var (s2, state2) = Highlight(hl, "still inside", state1);
        Assert.AreEqual(state1.Token, state2.Token);
        Assert.AreEqual(1, s2.Count);
        Assert.AreEqual(0, s2[0].Start);
        Assert.AreEqual("still inside".Length, s2[0].Length);

        var (s3, state3) = Highlight(hl, "end'''", state2);
        Assert.AreEqual(0, state3.Token);
        Assert.IsTrue(s3.Any(sp => sp.Style.Foreground == StringColor));
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var hl = new PythonHighlighter();
        (List<HighlightSpan> Spans, SyntaxState State)? result = null;
        Exception? ex = null;
        try { result = Highlight(hl, string.Empty); } catch (Exception e) { ex = e; }
        Assert.IsNull(ex);
        Assert.AreEqual(0, result!.Value.Spans.Count);
        Assert.AreEqual(0, result.Value.State.Token);
    }

    [TestMethod]
    public void UnterminatedStringAtEndOfFileDoesNotThrow()
    {
        var hl = new PythonHighlighter();
        Exception? ex = null;
        (List<HighlightSpan> Spans, SyntaxState State)? result = null;
        try { result = Highlight(hl, "x = \"unterminated string with no closing quote"); }
        catch (Exception e) { ex = e; }
        Assert.IsNull(ex);
        Assert.IsTrue(result!.Value.Spans.Count > 0);
        // A non-triple unterminated string is a lexer-level EOL error, not a multi-line construct: no
        // continuation state should be carried forward.
        Assert.AreEqual(0, result.Value.State.Token);
    }

    [TestMethod]
    public void UnterminatedTripleStringAtEndOfFileDoesNotThrowAndCarriesState()
    {
        var hl = new PythonHighlighter();
        Exception? ex = null;
        SyntaxState state = default;
        try { (_, state) = Highlight(hl, "'''never closed"); } catch (Exception e) { ex = e; }
        Assert.IsNull(ex);
        Assert.AreNotEqual(0, state.Token);
    }

    [TestMethod]
    public void GarbageAndUnicodeInputDoesNotThrow()
    {
        var hl = new PythonHighlighter();
        var garbage = new[] { "\u0000\u0001\uFFFF", "@@@###'''\"\"\"", "\t\t\t", "🎉🎉🎉 = 1", "'\\", "f'{{{{{" };
        SyntaxState state = default;
        foreach (var line in garbage)
        {
            Exception? ex = null;
            try { (_, state) = Highlight(hl, line, state); } catch (Exception e) { ex = e; }
            Assert.IsNull(ex, $"line '{line}' threw {ex}");
        }
    }
}
