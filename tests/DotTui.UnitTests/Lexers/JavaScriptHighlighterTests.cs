// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class JavaScriptHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState State) Highlight(JavaScriptHighlighter hl, string line, SyntaxState previous = default)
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
    public void KeywordStringCommentNumberGetDistinctColors()
    {
        var hl = new JavaScriptHighlighter();
        const string line = "return 'hi' + 42 // note";
        var (spans, _) = Highlight(hl, line);
        var kw = spans.Single(s => s.Start == line.IndexOf("return", StringComparison.Ordinal) && s.Length == 6);
        var str = spans.Single(s => s.Start == line.IndexOf("'hi'", StringComparison.Ordinal) && s.Length == 4);
        var num = spans.Single(s => s.Start == line.IndexOf("42", StringComparison.Ordinal) && s.Length == 2);
        var comment = spans.Single(s => s.Start == line.IndexOf("// note", StringComparison.Ordinal));
        Assert.AreEqual(TextDecorations.Bold, kw.Style.Decorations & TextDecorations.Bold);
        Assert.AreNotEqual(Style.Default.Foreground, kw.Style.Foreground);
        Assert.AreNotEqual(kw.Style.Foreground, str.Style.Foreground);
        Assert.AreNotEqual(kw.Style.Foreground, num.Style.Foreground);
        Assert.AreNotEqual(kw.Style.Foreground, comment.Style.Foreground);
        Assert.AreNotEqual(str.Style.Foreground, num.Style.Foreground);
        Assert.AreNotEqual(str.Style.Foreground, comment.Style.Foreground);
        Assert.AreNotEqual(num.Style.Foreground, comment.Style.Foreground);
        Assert.AreEqual(TextDecorations.Italic, comment.Style.Decorations & TextDecorations.Italic);
    }

    [TestMethod]
    public void TypeScriptSpecificKeywordsAreHighlighted()
    {
        var hl = new JavaScriptHighlighter();
        const string line = "export interface Foo extends Bar implements Baz { readonly x: number; }";
        var (spans, _) = Highlight(hl, line);
        foreach (var word in new[] { "export", "interface", "extends", "implements", "readonly" })
        {
            var at = line.IndexOf(word, StringComparison.Ordinal);
            var span = spans.Single(s => s.Start == at && s.Length == word.Length);
            Assert.AreEqual(TextDecorations.Bold, span.Style.Decorations & TextDecorations.Bold);
        }
        var typeSpan = spans.Single(s => s.Start == line.IndexOf("number", StringComparison.Ordinal) && s.Length == 6);
        var kwSpan = spans.Single(s => s.Start == line.IndexOf("readonly", StringComparison.Ordinal));
        Assert.AreNotEqual(kwSpan.Style.Foreground, typeSpan.Style.Foreground);
    }

    [TestMethod]
    public void NumericLiteralsCoverHexBinaryOctalSeparatorsFloatExponentAndBigInt()
    {
        var hl = new JavaScriptHighlighter();
        const string line = "const nums = [0xFF, 0b101, 0o17, 1_000, 3.14, 1e10, 123n];";
        var (spans, state) = Highlight(hl, line);
        foreach (var token in new[] { "0xFF", "0b101", "0o17", "1_000", "3.14", "1e10", "123n" })
        {
            var at = line.IndexOf(token, StringComparison.Ordinal);
            var span = spans.Single(s => s.Start == at && s.Length == token.Length);
            Assert.AreNotEqual(Style.Default.Foreground, span.Style.Foreground);
        }
        Assert.IsNull(state.Payload);
    }

    [TestMethod]
    public void RegexLiteralIsRecognizedAfterAssignmentButDivisionAfterIdentifierIsNot()
    {
        var hl = new JavaScriptHighlighter();
        const string regexLine = "const re = /ab+c/gi;";
        var (regexSpans, _) = Highlight(hl, regexLine);
        var regexToken = "/ab+c/gi";
        var regexSpan = regexSpans.Single(s => s.Start == regexLine.IndexOf(regexToken, StringComparison.Ordinal) && s.Length == regexToken.Length);
        Assert.AreNotEqual(Style.Default.Foreground, regexSpan.Style.Foreground);

        const string divisionLine = "let d = a / b;";
        var (divisionSpans, _) = Highlight(hl, divisionLine);
        var slashIndex = divisionLine.IndexOf('/');
        Assert.IsFalse(divisionSpans.Any(s => s.Start <= slashIndex && slashIndex < s.Start + s.Length));
    }

    [TestMethod]
    public void JsxTagAndAttributeNamesAreHighlightedDistinctlyAndTextIsPlain()
    {
        var hl = new JavaScriptHighlighter();
        const string line = "const el = <Foo bar=\"baz\" qux={1}>hello</Foo>;";
        var (spans, state) = Highlight(hl, line);

        var openName = spans.Single(s => s.Start == line.IndexOf("Foo", StringComparison.Ordinal) && s.Length == 3);
        var closeNameStart = line.LastIndexOf("Foo", StringComparison.Ordinal);
        var closeName = spans.Single(s => s.Start == closeNameStart && s.Length == 3);
        var attr = spans.Single(s => s.Start == line.IndexOf("bar", StringComparison.Ordinal) && s.Length == 3);
        var attrValue = spans.Single(s => s.Start == line.IndexOf("\"baz\"", StringComparison.Ordinal) && s.Length == 5);

        Assert.AreEqual(openName.Style, closeName.Style);
        Assert.AreNotEqual(openName.Style.Foreground, attr.Style.Foreground);
        Assert.AreNotEqual(attr.Style.Foreground, attrValue.Style.Foreground);

        var helloStart = line.IndexOf("hello", StringComparison.Ordinal);
        Assert.IsFalse(spans.Any(s => s.Start <= helloStart && helloStart < s.Start + s.Length));
        Assert.IsNull(state.Payload);
    }

    [TestMethod]
    public void TemplateLiteralSpanningThreeLinesIsTrackedAsStringAcrossLinesIncludingNestedSubstitution()
    {
        var hl = new JavaScriptHighlighter();

        // Establish the exact "string" foreground color from an ordinary single-line string, to compare
        // the continuation line's classification against without hardcoding an internal color constant.
        var (refSpans, _) = Highlight(hl, "const r = 'x';");
        var stringForeground = refSpans.Single(s => s.Length == 3).Style.Foreground;

        const string line1 = "const s = `line one";
        const string line2 = "line two still inside the template";
        const string line3 = "end`;";

        var (spans1, state1) = Highlight(hl, line1);
        Assert.IsNotNull(state1.Payload);
        Assert.AreEqual('T', state1.Payload![^1]);
        var textSpan1 = spans1.Single(s => s.Start == line1.IndexOf("line one", StringComparison.Ordinal));
        Assert.AreEqual(stringForeground, textSpan1.Style.Foreground);

        var (spans2, state2) = Highlight(hl, line2, state1);
        // The whole continuation line must be classified as still-inside-the-template (string), not as
        // unrelated code tokens - this is the entire point of threading SyntaxState across lines.
        var covering = spans2.Where(s => s.Start == 0 && s.Length == line2.Length).ToList();
        Assert.AreEqual(1, covering.Count);
        Assert.AreEqual(stringForeground, covering[0].Style.Foreground);
        Assert.AreEqual('T', state2.Payload![^1]);

        var (_, state3) = Highlight(hl, line3, state2);
        Assert.IsNull(state3.Payload);
    }

    [TestMethod]
    public void NestedTemplateLiteralInsideSubstitutionDoesNotBreakTracking()
    {
        var hl = new JavaScriptHighlighter();
        const string line1 = "const s = `outer ${`inner ${x}`} more text";
        const string line2 = "still outer template text";
        const string line3 = "closed`;";

        var (_, state1) = Highlight(hl, line1);
        Assert.AreEqual('T', state1.Payload![^1]);

        var (spans2, state2) = Highlight(hl, line2, state1);
        Assert.IsTrue(spans2.Any(s => s.Start == 0 && s.Length == line2.Length));
        Assert.AreEqual('T', state2.Payload![^1]);

        var (_, state3) = Highlight(hl, line3, state2);
        Assert.IsNull(state3.Payload);
    }

    [TestMethod]
    public void BlockCommentSpanningTwoLinesIsTrackedAcrossLines()
    {
        var hl = new JavaScriptHighlighter();
        const string line1 = "const x = 1; /* start of";
        const string line2 = "comment still open */ const y = 2;";

        var (_, state1) = Highlight(hl, line1);
        Assert.AreEqual('C', state1.Payload![^1]);

        var (spans2, state2) = Highlight(hl, line2, state1);
        var commentSpan = spans2.Single(s => s.Start == 0);
        Assert.AreEqual(line2.IndexOf("*/", StringComparison.Ordinal) + 2, commentSpan.Length);
        Assert.IsNull(state2.Payload);
        var ySpan = spans2.Single(s => s.Start == line2.IndexOf('2'));
        Assert.AreNotEqual(commentSpan.Style.Foreground, ySpan.Style.Foreground);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var hl = new JavaScriptHighlighter();
        var (spans, state) = Highlight(hl, "");
        Assert.AreEqual(0, spans.Count);
        Assert.AreEqual(0, state.Token);
        Assert.IsNull(state.Payload);
    }

    [TestMethod]
    public void UnterminatedStringAtEndOfFileDoesNotThrow()
    {
        var hl = new JavaScriptHighlighter();
        var (spans, state) = Highlight(hl, "const s = \"never closed");
        var strSpan = spans.Single(s => s.Start == "const s = ".Length);
        Assert.AreEqual("const s = \"never closed".Length - "const s = ".Length, strSpan.Length);
        Assert.IsNull(state.Payload);
    }

    [TestMethod]
    public void MalformedAndGarbageInputNeverThrows()
    {
        var hl = new JavaScriptHighlighter();
        foreach (var line in new[]
        {
            "`unterminated template with ${ substitution and { braces",
            "/* unterminated block comment with `backtick` and \"quote",
            "<<<>>><a<b>>",
            "🙂<Foo bar=`👩\u200d💻`>text",
            "/regex with no closing delimiter",
            "}}}}}}{{{{{",
            "'unterminated string \\",
        })
        {
            var (_, state) = Highlight(hl, line);
            Assert.IsTrue(state.Payload is null || state.Payload.Length < 1000);
        }
    }
}
