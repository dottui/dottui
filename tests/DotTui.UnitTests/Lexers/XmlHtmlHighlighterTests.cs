// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class XmlHtmlHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState State) Highlight(XmlHtmlHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var state = highlighter.HighlightLine(line, previous, writer);
        return (spans, state);
    }

    [TestMethod]
    public void ClassifiesTagDelimitersNameAttributesAndEntityDistinctly()
    {
        const string line = "<div id=\"main\">Text &amp; more</div>";
        var highlighter = new XmlHtmlHighlighter();
        var (spans, _) = Highlight(highlighter, line);

        var open = spans.Single(s => s.Start == 0 && s.Length == 1);
        var tagName = spans.Single(s => s.Start == line.IndexOf("div", StringComparison.Ordinal) && s.Length == 3);
        var attrName = spans.Single(s => s.Start == line.IndexOf("id", StringComparison.Ordinal) && s.Length == 2);
        var attrValue = spans.Single(s => s.Start == line.IndexOf("\"main\"", StringComparison.Ordinal) && s.Length == 6);
        var close = spans.Single(s => s.Start == line.IndexOf('>') && s.Length == 1);
        var entity = spans.Single(s => s.Start == line.IndexOf("&amp;", StringComparison.Ordinal) && s.Length == 5);
        var closingSlash = spans.Single(s => s.Start == line.IndexOf("</", StringComparison.Ordinal) && s.Length == 2);
        var closingName = spans.Single(s => s.Start == line.LastIndexOf("div", StringComparison.Ordinal) && s.Length == 3);

        // Tag names, attribute names, attribute values, and entities must all be visually distinct.
        Assert.AreNotEqual(tagName.Style, attrName.Style);
        Assert.AreNotEqual(tagName.Style, attrValue.Style);
        Assert.AreNotEqual(attrName.Style, attrValue.Style);
        Assert.AreNotEqual(tagName.Style, entity.Style);
        Assert.AreNotEqual(attrValue.Style, entity.Style);
        Assert.AreEqual(tagName.Style, closingName.Style);
        Assert.AreEqual(open.Style, close.Style);
        Assert.AreEqual(open.Style, closingSlash.Style);
        // Bare text ("Text", " more") must not be classified as a tag/attribute/entity construct.
        Assert.IsFalse(spans.Any(s => s.Start == line.IndexOf("Text", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ClassifiesNumericAndHexEntityReferences()
    {
        const string line = "A&#65;B&#x41;C";
        var highlighter = new XmlHtmlHighlighter();
        var (spans, _) = Highlight(highlighter, line);

        var decimalEntity = spans.Single(s => s.Start == line.IndexOf("&#65;", StringComparison.Ordinal) && s.Length == 5);
        var hexEntity = spans.Single(s => s.Start == line.IndexOf("&#x41;", StringComparison.Ordinal) && s.Length == 6);
        Assert.AreEqual(decimalEntity.Style, hexEntity.Style);
        // Bare letters around the entities are not spuriously classified.
        Assert.IsFalse(spans.Any(s => s.Start == 0));
    }

    [TestMethod]
    public void SelfClosingTagUsesTagDelimiterStyleForSlashGreaterThan()
    {
        const string line = "<br/>";
        var highlighter = new XmlHtmlHighlighter();
        var (spans, _) = Highlight(highlighter, line);

        var open = spans.Single(s => s.Start == 0 && s.Length == 1);
        var selfClose = spans.Single(s => s.Start == line.IndexOf("/>", StringComparison.Ordinal) && s.Length == 2);
        Assert.AreEqual(open.Style, selfClose.Style);
    }

    [TestMethod]
    public void MultiLineCommentSpanningThreeLinesIsClassifiedAsCommentThroughoutAndTerminationDetected()
    {
        var highlighter = new XmlHtmlHighlighter();

        var openingLine = "<div>";
        var (openSpans, stateAfterOpening) = Highlight(highlighter, openingLine);
        Assert.AreEqual(0, stateAfterOpening.Token);
        // The '<' and '>' of <div> must still be classified as tag delimiters, not comment.
        Assert.IsTrue(openSpans.Count > 0);

        var commentStartLine = "<!-- unterminated comment starts here";
        var (_, stateInComment1) = Highlight(highlighter, commentStartLine, stateAfterOpening);
        Assert.AreEqual(1, stateInComment1.Token, "line opening an unterminated comment must carry Token=1 forward");

        var commentMiddleLine = "still fully inside the comment, <not a real tag> &notreal;";
        var (middleSpans, stateInComment2) = Highlight(highlighter, commentMiddleLine, stateInComment1);
        Assert.AreEqual(1, stateInComment2.Token, "a line entirely inside the comment must still carry Token=1 forward");
        // The whole continuation line renders as a single comment span, not tag/entity spans.
        Assert.AreEqual(1, middleSpans.Count);
        Assert.AreEqual(0, middleSpans[0].Start);
        Assert.AreEqual(commentMiddleLine.Length, middleSpans[0].Length);

        var commentEndLine = "trailing text before close --> <p>after comment</p>";
        var (endSpans, stateAfterEnd) = Highlight(highlighter, commentEndLine, stateInComment2);
        Assert.AreEqual(0, stateAfterEnd.Token, "the line containing --> must close the comment and resume normal lexing");

        var closeIndex = commentEndLine.IndexOf("-->", StringComparison.Ordinal);
        var commentSpan = endSpans.Single(s => s.Start == 0 && s.Length == closeIndex + 3);
        var pTagName = endSpans.Single(s => s.Start == commentEndLine.IndexOf("p>", StringComparison.Ordinal) && s.Length == 1);
        Assert.AreNotEqual(commentSpan.Style, pTagName.Style);
    }

    [TestMethod]
    public void MultiLineCDataSpanningThreeLinesRendersInertPlainTextThroughoutAndTerminationDetected()
    {
        var highlighter = new XmlHtmlHighlighter();

        var openingLine = "<data>";
        var (_, stateAfterOpening) = Highlight(highlighter, openingLine);

        var cdataStartLine = "<![CDATA[ raw content begins";
        var (_, stateInCData1) = Highlight(highlighter, cdataStartLine, stateAfterOpening);
        Assert.AreEqual(2, stateInCData1.Token, "line opening an unterminated CDATA section must carry Token=2 forward");

        var cdataMiddleLine = "<tag>this looks like a tag but is inert &amp; this looks like an entity</tag>";
        var (middleSpans, stateInCData2) = Highlight(highlighter, cdataMiddleLine, stateInCData1);
        Assert.AreEqual(2, stateInCData2.Token, "a line entirely inside CDATA must still carry Token=2 forward");
        // Nothing inside CDATA is tag/entity-classified: exactly one inert span covering the whole line.
        Assert.AreEqual(1, middleSpans.Count);
        Assert.AreEqual(0, middleSpans[0].Start);
        Assert.AreEqual(cdataMiddleLine.Length, middleSpans[0].Length);

        var cdataEndLine = "end of raw content ]]> <p>real markup</p>";
        var (endSpans, stateAfterEnd) = Highlight(highlighter, cdataEndLine, stateInCData2);
        Assert.AreEqual(0, stateAfterEnd.Token, "the line containing ]]> must close the CDATA section and resume normal lexing");

        var closeIndex = cdataEndLine.IndexOf("]]>", StringComparison.Ordinal);
        var cdataSpan = endSpans.Single(s => s.Start == 0 && s.Length == closeIndex + 3);
        var pTagName = endSpans.Single(s => s.Start == cdataEndLine.IndexOf("p>", StringComparison.Ordinal) && s.Length == 1);
        Assert.AreNotEqual(cdataSpan.Style, pTagName.Style);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrowInAnyState()
    {
        var highlighter = new XmlHtmlHighlighter();
        Assert.AreEqual(0, Highlight(highlighter, "").Spans.Count);
        Assert.AreEqual(0, Highlight(highlighter, "", new SyntaxState(1)).Spans.Count);
        Assert.AreEqual(0, Highlight(highlighter, "", new SyntaxState(2)).Spans.Count);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new XmlHtmlHighlighter();

        // Unterminated attribute value (no closing quote) at end of line/file.
        var (spans1, _) = Highlight(highlighter, "<a href=\"http://example.com/no-closing-quote");
        Assert.IsTrue(spans1.Count > 0);

        // Unterminated comment at end of file: never throws, and the state correctly says "still open".
        var (_, commentState) = Highlight(highlighter, "<!-- this comment is never closed");
        Assert.AreEqual(1, commentState.Token);

        // Unterminated CDATA at end of file.
        var (_, cdataState) = Highlight(highlighter, "<![CDATA[ this is never closed either");
        Assert.AreEqual(2, cdataState.Token);

        // Bare '&' not forming a valid entity, stray '<' with no name, dangling '=', unmatched quotes.
        Highlight(highlighter, "a & b < c = ' d");
        Highlight(highlighter, "<");
        Highlight(highlighter, "<>");
        Highlight(highlighter, "</");
        Highlight(highlighter, "&");
        Highlight(highlighter, "&#");
        Highlight(highlighter, "&#x");
        Highlight(highlighter, "<tag attr=");
        Highlight(highlighter, "<tag attr=>");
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
