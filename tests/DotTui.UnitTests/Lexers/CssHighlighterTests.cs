// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class CssHighlighterTests
{
    private static List<HighlightSpan> Highlight(CssHighlighter highlighter, string line, SyntaxState previous = default) => Highlight(highlighter, line, previous, out _);

    private static List<HighlightSpan> Highlight(CssHighlighter highlighter, string line, SyntaxState previous, out SyntaxState next)
    {
        var spans = new List<HighlightSpan>();
        next = highlighter.HighlightLine(line, previous, new ListBufferWriter(spans));
        return spans;
    }

    [TestMethod]
    public void ClassSelectorAndPropertyAndValueAreDistinctStyles()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, ".foo { color: red; }");

        var classSpan = spans.Single(s => s.Start == 0 && s.Length == 4);
        var propertySpan = spans.Single(s => s.Start == 7 && s.Length == 5);
        var valueSpan = spans.Single(s => s.Start == 14 && s.Length == 3);

        Assert.AreNotEqual(classSpan.Style, propertySpan.Style);
        Assert.AreNotEqual(propertySpan.Style, valueSpan.Style);
        Assert.AreNotEqual(classSpan.Style, valueSpan.Style);
    }

    [TestMethod]
    public void ElementIdAndPseudoSelectorsAreDistinctFromEachOther()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "a#nav:hover::before { }");

        var element = spans.Single(s => s.Start == 0 && s.Length == 1);
        var id = spans.Single(s => s.Start == 1 && s.Length == 4);
        var pseudoClass = spans.Single(s => s.Start == 5 && s.Length == 6);
        var pseudoElement = spans.Single(s => s.Start == 11 && s.Length == 8);

        Assert.AreNotEqual(element.Style, id.Style);
        Assert.AreNotEqual(id.Style, pseudoClass.Style);
        Assert.AreEqual(pseudoClass.Style, pseudoElement.Style);
        Assert.AreNotEqual(element.Style, pseudoClass.Style);
    }

    [TestMethod]
    public void StringLiteralsSupportBothQuoteKinds()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "content: \"hi\"; font-family: 'Fira Code';");

        var doubleQuoted = spans.Single(s => s.Start == 9);
        var singleQuoted = spans.Single(s => s.Start == 28);
        Assert.AreEqual(4, doubleQuoted.Length);
        Assert.AreEqual(11, singleQuoted.Length);
        Assert.AreEqual(doubleQuoted.Style, singleQuoted.Style);
    }

    [TestMethod]
    public void HexColorsOfEachLengthResolveToActualRgb()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "a { color: #f00; background: #00ff0080; border-color: #123abc; }");

        var three = spans.Single(s => s.Start == 11 && s.Length == 4);
        var eight = spans.Single(s => s.Start == 29 && s.Length == 9);
        var six = spans.Single(s => s.Start == 54 && s.Length == 7);

        Assert.AreEqual(Color.Rgb(255, 0, 0), three.Style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 255, 0), eight.Style.Foreground);
        Assert.AreEqual(Color.Rgb(0x12, 0x3a, 0xbc), six.Style.Foreground);
    }

    [TestMethod]
    public void HashInSelectorPositionIsIdNotHexColor()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "#fff { color: red; }");

        var idSpan = spans.Single(s => s.Start == 0 && s.Length == 4);
        Assert.AreNotEqual(Color.Rgb(255, 255, 255), idSpan.Style.Foreground);
    }

    [TestMethod]
    public void NumbersWithUnitsAreHighlighted()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "div { margin: -1.5em 0 10px 50%; }");

        var negativeEm = spans.Single(s => s.Start == 14 && s.Length == 6);
        var zero = spans.Single(s => s.Start == 21 && s.Length == 1);
        var px = spans.Single(s => s.Start == 23 && s.Length == 4);
        var percent = spans.Single(s => s.Start == 28 && s.Length == 3);

        var numberStyle = NumberStyleFrom(css);
        foreach (var span in new[] { negativeEm, zero, px, percent })
            Assert.AreEqual(numberStyle, span.Style);
    }

    private static Style NumberStyleFrom(CssHighlighter css)
    {
        var spans = Highlight(css, "x { z-index: 42; }");
        return spans.Single(s => s.Start == 13 && s.Length == 2).Style;
    }

    [TestMethod]
    public void AtRulesAreHighlightedDistinctlyFromSelectors()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "@media screen { body { color: black; } }");

        var atRule = spans.Single(s => s.Start == 0 && s.Length == 6);
        var bodyElement = spans.Single(s => s.Start == 16 && s.Length == 4);
        Assert.AreNotEqual(atRule.Style, bodyElement.Style);
    }

    [TestMethod]
    public void BlockCommentSpanningThreeLinesSuppressesRealSyntaxOnMiddleLine()
    {
        var css = new CssHighlighter();

        var line1 = Highlight(css, "/* start of a long comment", default, out var state1);
        Assert.AreEqual(1, line1.Count);
        Assert.AreEqual(0, line1[0].Start);
        Assert.AreEqual(26, line1[0].Length);
        Assert.AreEqual(1, state1.Token & 1);

        // This line is pure comment content but LOOKS like real CSS (a class selector and a
        // property/value pair). It must be rendered as a single comment span, not re-tokenized.
        const string middle = ".foo { color: red; }";
        var line2 = Highlight(css, middle, state1, out var state2);
        Assert.AreEqual(1, line2.Count);
        Assert.AreEqual(0, line2[0].Start);
        Assert.AreEqual(middle.Length, line2[0].Length);
        Assert.IsTrue(line2[0].Style.Decorations.HasFlag(TextDecorations.Italic));
        Assert.AreEqual(1, state2.Token & 1);

        const string closing = "still comment */ .bar { color: blue; }";
        var line3 = Highlight(css, closing, state2, out var state3);
        var commentSpan = line3.Single(s => s.Start == 0);
        Assert.AreEqual(16, commentSpan.Length);
        Assert.IsTrue(commentSpan.Style.Decorations.HasFlag(TextDecorations.Italic));
        var classSpan = line3.Single(s => s.Start == 17 && s.Length == 4);
        Assert.AreNotEqual(commentSpan.Style, classSpan.Style);
        Assert.AreEqual(0, state3.Token & 1);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "");
        Assert.AreEqual(0, spans.Count);
    }

    [TestMethod]
    public void UnterminatedStringAtEndOfFileDoesNotThrow()
    {
        var css = new CssHighlighter();
        const string line = "content: \"never closed";
        var spans = Highlight(css, line);
        var stringSpan = spans.Single(s => s.Start == 9);
        Assert.AreEqual(line.Length - 9, stringSpan.Length);
    }

    [TestMethod]
    public void UnterminatedBlockCommentAtEndOfFileDoesNotThrowAndCarriesState()
    {
        var css = new CssHighlighter();
        var spans = Highlight(css, "body { color: red; } /* trailing unterminated", default, out var state);
        Assert.AreEqual(1, state.Token & 1);
        CollectionAssert.Contains(spans.Select(s => (s.Start, s.Length)).ToArray(), (21, 24));
    }

    [TestMethod]
    public void GarbageInputDoesNotThrow()
    {
        var css = new CssHighlighter();
        _ = Highlight(css, "@@@ ### {{{ }}} ''' \"\" ::: --- 12.3.4px");
        _ = Highlight(css, new string('#', 500));
        _ = Highlight(css, "\t\t   ");
    }

    private sealed class ListBufferWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private readonly HighlightSpan[] _buffer = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_buffer[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _buffer;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _buffer;
    }
}
