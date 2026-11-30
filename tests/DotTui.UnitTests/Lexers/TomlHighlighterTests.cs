// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TomlHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState State) Highlight(TomlHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new ListBufferWriter(spans);
        var state = highlighter.HighlightLine(line, previous, writer);
        return (spans, state);
    }

    [TestMethod]
    public void ClassifiesKeyValueStringAndComment()
    {
        var h = new TomlHighlighter();
        var line = "name = \"value\" # trailing";
        var (spans, _) = Highlight(h, line);

        var key = spans.Single(s => line.Substring(s.Start, s.Length) == "name");
        var value = spans.Single(s => line.Substring(s.Start, s.Length) == "\"value\"");
        var comment = spans.Single(s => s.Start == line.IndexOf('#'));

        Assert.AreNotEqual(key.Style.Foreground, value.Style.Foreground);
        Assert.AreNotEqual(value.Style.Foreground, comment.Style.Foreground);
        Assert.AreNotEqual(key.Style.Foreground, comment.Style.Foreground);
    }

    [TestMethod]
    public void ClassifiesTableHeaderAndArrayOfTablesDistinctly()
    {
        var h = new TomlHighlighter();
        var (table, _) = Highlight(h, "[server]");
        var (arrayOfTables, _) = Highlight(h, "[[servers]]");

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual((0, 8), (table[0].Start, table[0].Length));
        Assert.AreEqual(1, arrayOfTables.Count);
        Assert.AreEqual((0, 11), (arrayOfTables[0].Start, arrayOfTables[0].Length));
        // Table headers use the same distinctive style whether single or double-bracketed, but must
        // differ from a plain key's style.
        var (keySpans, _) = Highlight(h, "x = 1");
        var key = keySpans.Single(s => s.Length == 1 && s.Start == 0);
        Assert.AreNotEqual(key.Style.Foreground, table[0].Style.Foreground);
    }

    [TestMethod]
    public void ClassifiesBooleanNumberAndDateTimeValues()
    {
        var h = new TomlHighlighter();
        var boolLine = "flag = true";
        var boolSpan = Highlight(h, boolLine).Spans.Single(s => s.Start == boolLine.IndexOf("true", StringComparison.Ordinal));
        var intLine = "count = 42";
        var intSpan = Highlight(h, intLine).Spans.Single(s => s.Start == intLine.IndexOf("42", StringComparison.Ordinal));
        var hexLine = "mask = 0xDEAD_BEEF";
        var hexSpan = Highlight(h, hexLine).Spans.Single(s => s.Start == hexLine.IndexOf("0x", StringComparison.Ordinal));
        var floatLine = "ratio = 3.14";
        var floatSpan = Highlight(h, floatLine).Spans.Single(s => s.Start == floatLine.IndexOf("3.14", StringComparison.Ordinal));
        var infLine = "limit = inf";
        var infSpan = Highlight(h, infLine).Spans.Single(s => s.Start == infLine.IndexOf("inf", StringComparison.Ordinal));
        var dateLine = "when = 1979-05-27T07:32:00Z";
        var dateSpan = Highlight(h, dateLine).Spans.Single(s => s.Start == dateLine.IndexOf("1979", StringComparison.Ordinal));

        Assert.AreNotEqual(boolSpan.Style.Foreground, intSpan.Style.Foreground);
        Assert.AreNotEqual(intSpan.Style.Foreground, dateSpan.Style.Foreground);
        Assert.AreEqual(intSpan.Style.Foreground, hexSpan.Style.Foreground);
        Assert.AreEqual(intSpan.Style.Foreground, floatSpan.Style.Foreground);
        Assert.AreEqual(intSpan.Style.Foreground, infSpan.Style.Foreground);
    }

    [TestMethod]
    public void LiteralStringHasNoEscapeProcessingButIsStyledAsString()
    {
        var h = new TomlHighlighter();
        const string raw = @"'C:\Users\nodejs\templates'";
        var (spans, _) = Highlight(h, "path = " + raw);
        // The whole literal string (no backslash-escape interpretation) is one span, styled as a string.
        Assert.IsTrue(spans.Exists(s => s.Length == raw.Length));
    }

    [TestMethod]
    public void InlineTableAndArrayPunctuationDistinctFromValues()
    {
        var h = new TomlHighlighter();
        var line = "point = { x = 1, y = 2 }";
        var (spans, _) = Highlight(h, line);
        var brace = spans.Single(s => s.Start == line.IndexOf('{'));
        var number = spans.Single(s => s.Start == line.IndexOf('1'));
        Assert.AreNotEqual(brace.Style.Foreground, number.Style.Foreground);

        var arrLine = "list = [ 1, 2, 3 ]";
        var (arrSpans, _) = Highlight(h, arrLine);
        Assert.IsTrue(arrSpans.Exists(s => s.Start == arrLine.IndexOf('[')));
        Assert.IsTrue(arrSpans.Exists(s => s.Start == arrLine.IndexOf(']')));
    }

    [TestMethod]
    public void MultilineBasicStringStateThreadsAcrossThreeLines()
    {
        var h = new TomlHighlighter();

        var (line1Spans, state1) = Highlight(h, "description = \"\"\"");
        Assert.AreEqual(1, state1.Token, "opening a \"\"\" multi-line string must set a nonzero continuation token");
        // The opener line has no closing triple-quote, so the whole rest of the line is the string opener.
        Assert.IsTrue(line1Spans.Exists(s => s.Start == "description = ".Length));

        var line2 = "This is a long line of prose that continues";
        var (line2Spans, state2) = Highlight(h, line2, state1);
        Assert.AreEqual(state1.Token, state2.Token, "still inside the multi-line string on line 2");
        // Entire continuation line must be styled as string, not tokenized as bare key/value garbage.
        Assert.AreEqual(1, line2Spans.Count);
        Assert.AreEqual(0, line2Spans[0].Start);
        Assert.AreEqual(line2.Length, line2Spans[0].Length);

        var line3 = "and finally closes here.\"\"\"";
        var (line3Spans, state3) = Highlight(h, line3, state2);
        Assert.AreEqual(0, state3.Token, "the closing \"\"\" on line 3 must return to the None state");
        // The closing portion of line3 up through the terminator is styled as string.
        Assert.IsTrue(line3Spans.Exists(s => s.Start == 0 && s.Length == line3.Length));

        // A subsequent normal line parses as an ordinary key/value again, proving the state reset took.
        var (line4Spans, _) = Highlight(h, "next = 1", state3);
        Assert.IsTrue(line4Spans.Exists(s => s.Start == 0 && s.Length == "next".Length));
    }

    [TestMethod]
    public void MultilineLiteralStringTracksIndependentlyFromBasicString()
    {
        var h = new TomlHighlighter();
        var (_, afterOpen) = Highlight(h, "raw = '''");
        Assert.AreEqual(2, afterOpen.Token);

        var (middleSpans, afterMiddle) = Highlight(h, "still inside, no escapes here \\n", afterOpen);
        Assert.AreEqual(afterOpen.Token, afterMiddle.Token);
        Assert.AreEqual(1, middleSpans.Count);
        Assert.AreEqual(middleSpans[0].Length, "still inside, no escapes here \\n".Length);

        var (_, afterClose) = Highlight(h, "closes here'''", afterMiddle);
        Assert.AreEqual(0, afterClose.Token);
    }

    [TestMethod]
    public void DoesNotThrowOnEmptyOrMalformedLines()
    {
        var h = new TomlHighlighter();

        var (_, emptyState) = Highlight(h, "");
        Assert.AreEqual(0, emptyState.Token);

        // Unterminated basic string at EOF.
        Highlight(h, "key = \"unterminated no closing quote");
        // Unterminated literal string at EOF.
        Highlight(h, "key = 'unterminated no closing quote");
        // Unterminated table header.
        Highlight(h, "[section without close");
        // Bare garbage / stray punctuation.
        Highlight(h, "==== ]]] {{{ ,,, ###");
        // Line consisting solely of a dangling escape at end of a single-line string.
        Highlight(h, "key = \"trailing backslash\\");
        // Unterminated multi-line opener that never appears to close, followed by another line.
        var (_, openState) = Highlight(h, "x = \"\"\"never closes");
        var (_, finalState) = Highlight(h, "more text and more text", openState);

        // Reaching here without an exception is the assertion; also sanity-check state is well-formed.
        Assert.IsTrue(finalState.Token is 0 or 1 or 2);
    }
}

/// <summary>Minimal <see cref="IBufferWriter{T}"/> adapter mirroring the one <c>CodeView</c> uses
/// internally, so tests can drive <see cref="ISyntaxHighlighter"/> implementations directly.</summary>
internal sealed class ListBufferWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
{
    private HighlightSpan[] _scratch = new HighlightSpan[1];
    public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
    public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _scratch = new HighlightSpan[Math.Max(1, sizeHint)];
    public Span<HighlightSpan> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
}
