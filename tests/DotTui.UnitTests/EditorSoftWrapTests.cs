// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Testing;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>Soft wrapping in <see cref="TextArea"/> and <see cref="TextEditor"/>: the row layout (a port of pi's <c>wordWrapLine</c> and the wrapping cases of <c>editor.test.ts</c>), where the caret sits
/// at wrap points, scrolling by rows, selection, search and highlight painting across rows, mouse hits on wrapped rows, and unicode editing. pi reserves one column of the layout width for the caret, so
/// where pi renders at <c>width</c> a test here renders into an area one column wider than the width wrapped at.</summary>
[TestClass]
[TestCategory("acceptance:editor-soft-wrap")]
public sealed class EditorSoftWrapTests
{
    private static EditorState New(string text, int? caret = null)
    {
        var state = new EditorState(new TextDocument(text));
        state.Apply(caret is { } at ? new SetCaret(new TextCaret(new TextPosition(at))) : new Move(MoveDirection.DocumentEnd));
        return state;
    }

    private static string TextOf(EditorState state) => state.Document.GetText();

    // The rows of `text` when laid out by a TextArea in an area `areaWidth` wide.
    private static string[] Rows(string text, int areaWidth, TextWrapMode wrap = TextWrapMode.Word, int height = 12)
    {
        var area = new TextArea(New(text)) { Wrap = wrap };
        var buffer = new CellBuffer(new Size(areaWidth, height));
        area.Render(new Rect(0, 0, areaWidth, height), ref buffer);
        var rows = new string[Math.Min(height, area.VisualRowCount)];
        for (var y = 0; y < rows.Length; y++) rows[y] = RowText(buffer, y, areaWidth);
        return rows;
    }

    private static string RowText(CellBuffer buffer, int y, int width)
    {
        var row = new System.Text.StringBuilder();
        for (var x = 0; x < width; x++) row.Append(buffer[x, y].Glyph);
        return row.ToString().TrimEnd();
    }

    // The visual rows of one line at a wrap width, as the text of each.
    private static string[] Chunks(string line, int width, Action<AtomicRangeSet>? atomics = null, TextWrapMode mode = TextWrapMode.Word)
    {
        var state = new EditorState(new TextDocument(line));
        atomics?.Invoke(state.AtomicRanges);
        using var snapshot = state.Document.Snapshot();
        var map = new VisualLineMap(snapshot, width, mode, state.AtomicRanges);
        return map.Line(0).Rows.Select(row => line.Substring(row.Start, row.Length)).ToArray();
    }

    private static int Width(string text) => TextCellMetrics.ColumnAtOffset(text, text.Length);

    private const string Marker = "[paste #1 +20 lines]";

    // ---- Grapheme-aware text wrapping ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > wraps lines correctly when text contains wide emojis
    [TestMethod]
    public void WrapsLinesCorrectlyWhenTextContainsWideEmojis()
    {
        var rows = Rows("Hello ✅ World", 20);
        CollectionAssert.AreEqual(new[] { "Hello ✅ World" }, rows);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > wraps long text with emojis at correct positions
    [TestMethod]
    public void WrapsLongTextWithEmojisAtCorrectPositions()
    {
        var rows = Rows("✅✅✅✅✅✅", 11);
        CollectionAssert.AreEqual(new[] { "✅✅✅✅✅", "✅" }, rows);
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > renders isolated Thai and Lao AM clusters without width drift
    [TestMethod]
    public void RendersIsolatedThaiAndLaoAmClustersWithoutWidthDrift()
    {
        foreach (var text in new[] { "ำabc", "ຳabc" })
        {
            var rows = Rows(text, 9);
            Assert.AreEqual(1, rows.Length, text);
            Assert.IsTrue(rows[0].EndsWith("abc", StringComparison.Ordinal), text);
        }
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > wraps CJK characters correctly (each is 2 columns wide)
    [TestMethod]
    public void WrapsCjkCharactersCorrectly()
    {
        var rows = Rows("日本語テスト", 11);
        CollectionAssert.AreEqual(new[] { "日本語テス", "ト" }, rows); // 5 characters = 10 columns, then one more
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > handles mixed ASCII and wide characters in wrapping
    [TestMethod]
    public void HandlesMixedAsciiAndWideCharactersInWrapping()
    {
        var rows = Rows("Test ✅ OK 日本", 16); // 15 columns fit in the 15-column layout
        Assert.AreEqual(1, rows.Length);
        Assert.AreEqual(15, Width(rows[0]));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > renders cursor correctly on wide characters
    [TestMethod]
    public void RendersCursorCorrectlyOnWideCharacters()
    {
        var buffer = new CellBuffer(new Size(20, 2));
        new TextArea(New("A✅B")) { Wrap = TextWrapMode.Word }.Render(new Rect(0, 0, 20, 2), ref buffer);

        Assert.AreEqual("A✅B", RowText(buffer, 0, 20));
        var caret = buffer[4, 0]; // A (1) + ✅ (2) + B (1): the caret is the blank after the text
        Assert.IsTrue(caret.Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.AreEqual(" ", caret.Glyph);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > does not exceed terminal width with emoji at wrap boundary
    [TestMethod]
    public void DoesNotExceedTheWidthWithAnEmojiAtTheWrapBoundary()
    {
        var rows = Rows("0123456789✅", 11); // 10 ASCII + a 2-column emoji wraps before the emoji
        CollectionAssert.AreEqual(new[] { "0123456789", "✅" }, rows);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Grapheme-aware text wrapping > shows cursor at end of line before wrap, wraps on next char
    [TestMethod]
    public void ShowsTheCursorAtTheEndOfTheLineBeforeTheWrapAndWrapsOnTheNextCharacter()
    {
        var state = new EditorState(new TextDocument());
        var area = new TextArea(state) { Wrap = TextWrapMode.Word };
        for (var i = 0; i < 9; i++) state.Apply(new InsertText("a"));

        var buffer = new CellBuffer(new Size(10, 4));
        area.Render(new Rect(0, 0, 10, 4), ref buffer); // wraps at 9 columns
        Assert.AreEqual(1, area.VisualRowCount, "nine characters fill the layout width exactly and stay on one row");
        Assert.IsTrue(buffer[9, 0].Style.Decorations.HasFlag(TextDecorations.Reverse), "the caret sits in the reserved column");

        state.Apply(new InsertText("a"));
        buffer = new CellBuffer(new Size(10, 4));
        area.Render(new Rect(0, 0, 10, 4), ref buffer);
        Assert.AreEqual(2, area.VisualRowCount, "the tenth character wraps");
        Assert.AreEqual("a", RowText(buffer, 1, 10));
    }

    // ---- Word wrapping ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > wraps at word boundaries instead of mid-word
    [TestMethod]
    public void WrapsAtWordBoundariesInsteadOfMidWord()
    {
        var rows = Rows("Hello world this is a test of word wrapping functionality", 41);
        Assert.IsTrue(rows.Length > 1);
        foreach (var row in rows) Assert.IsTrue(row.Length == 0 || char.IsLetter(row[^1]), $"row ends mid-word: '{row}'");
        Assert.AreEqual("Hello world this is a test of word wrapping functionality", string.Join(" ", rows));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > does not start lines with leading whitespace after word wrap
    [TestMethod]
    public void DoesNotStartRowsWithWhitespaceAfterAWordWrap()
    {
        var rows = Rows("Word1 Word2 Word3 Word4 Word5 Word6", 21);
        Assert.IsTrue(rows.Length > 1);
        foreach (var row in rows) Assert.IsFalse(row.Length > 0 && char.IsWhiteSpace(row[0]), $"'{row}'");
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > breaks long words (URLs) at character level
    [TestMethod]
    public void BreaksLongWordsAtCharacterLevel()
    {
        var rows = Rows("Check https://example.com/very/long/path/that/exceeds/width here", 31);
        Assert.IsTrue(rows.Length > 2);
        Assert.IsTrue(rows.All(row => Width(row) <= 30));
        Assert.AreEqual("Check https://example.com/very/long/path/that/exceeds/width here".Replace(" ", string.Empty), string.Concat(rows).Replace(" ", string.Empty), "no character is lost");
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > preserves multiple spaces within words on same line
    [TestMethod]
    public void PreservesMultipleSpacesWithinWordsOnTheSameRow()
    {
        var rows = Rows("Word1   Word2    Word3", 51);
        Assert.AreEqual("Word1   Word2    Word3", rows[0]);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > handles empty string
    [TestMethod]
    public void HandlesTheEmptyString()
    {
        CollectionAssert.AreEqual(new[] { string.Empty }, Rows(string.Empty, 41));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > handles single word that fits exactly
    [TestMethod]
    public void HandlesASingleWordThatFitsExactly()
    {
        CollectionAssert.AreEqual(new[] { "1234567890" }, Rows("1234567890", 11));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > wraps word to next line when it ends exactly at terminal width
    [TestMethod]
    public void WrapsAWordToTheNextRowWhenItEndsExactlyAtTheWidth()
    {
        // "hello " (6) + "world" (5) = 11, but "world" is non-whitespace ending at the width, so it wraps; the trailing space stays with "hello".
        CollectionAssert.AreEqual(new[] { "hello ", "world test" }, Chunks("hello world test", 11));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > keeps whitespace at terminal width boundary on same line
    [TestMethod]
    public void KeepsWhitespaceAtTheWidthBoundaryOnTheSameRow()
    {
        CollectionAssert.AreEqual(new[] { "hello world ", "test" }, Chunks("hello world test", 12));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > handles unbreakable word filling width exactly followed by space
    [TestMethod]
    public void HandlesAnUnbreakableWordFillingTheWidthExactlyFollowedByASpace()
    {
        CollectionAssert.AreEqual(new[] { "aaaaaaaaaaaa", " aaaa" }, Chunks("aaaaaaaaaaaa aaaa", 12));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > wraps word to next line when it fits width but not remaining space
    [TestMethod]
    public void WrapsAWordToTheNextRowWhenItFitsTheWidthButNotTheRemainingSpace()
    {
        CollectionAssert.AreEqual(new[] { "      ", "aaaaaaaaaaaa" }, Chunks("      aaaaaaaaaaaa", 12));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > keeps word with multi-space and following word together when they fit
    [TestMethod]
    public void KeepsAWordWithMultipleSpacesAndTheFollowingWordTogetherWhenTheyFit()
    {
        CollectionAssert.AreEqual(new[] { "Lorem ipsum dolor sit ", "amet,    consectetur" }, Chunks("Lorem ipsum dolor sit amet,    consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > keeps word with multi-space and following word when they fill width exactly
    [TestMethod]
    public void KeepsAWordWithMultipleSpacesAndTheFollowingWordWhenTheyFillTheWidthExactly()
    {
        CollectionAssert.AreEqual(new[] { "Lorem ipsum dolor sit ", "amet,              consectetur" }, Chunks("Lorem ipsum dolor sit amet,              consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > splits when word plus multi-space plus word exceeds width
    [TestMethod]
    public void SplitsWhenAWordPlusMultipleSpacesPlusAWordExceedsTheWidth()
    {
        CollectionAssert.AreEqual(new[] { "Lorem ipsum dolor sit ", "amet,               ", "consectetur" }, Chunks("Lorem ipsum dolor sit amet,               consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > breaks long whitespace at line boundary
    [TestMethod]
    public void BreaksLongWhitespaceAtTheRowBoundary()
    {
        CollectionAssert.AreEqual(
            new[] { "Lorem ipsum dolor sit ", "amet,                         ", "consectetur" },
            Chunks("Lorem ipsum dolor sit amet,                         consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > breaks long whitespace at line boundary 2
    [TestMethod]
    public void BreaksLongWhitespaceAtTheRowBoundaryOneSpaceLonger()
    {
        CollectionAssert.AreEqual(
            new[] { "Lorem ipsum dolor sit ", "amet,                         ", " consectetur" },
            Chunks("Lorem ipsum dolor sit amet,                          consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > breaks whitespace spanning full lines
    [TestMethod]
    public void BreaksWhitespaceSpanningFullRows()
    {
        CollectionAssert.AreEqual(
            new[] { "Lorem ipsum dolor sit ", "amet,                         ", "            consectetur" },
            Chunks("Lorem ipsum dolor sit amet,                                     consectetur", 30));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > force-breaks when wide char after word boundary wrap still overflows
    [TestMethod]
    public void ForceBreaksWhenAWideCharacterAfterAWordBoundaryWrapStillOverflows()
    {
        // " " + 186 a + 你 is 189 columns wide. At 187, backtracking to the space would leave 186 + 2 = 188 > 187, so the row breaks before the wide character.
        var line = " " + new string('a', 186) + "你";
        var rows = Chunks(line, 187);
        Assert.IsTrue(rows.All(row => Width(row) <= 187));
        Assert.AreEqual(line, string.Concat(rows));
        Assert.AreEqual(2, rows.Length);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > splits oversized atomic segment across multiple chunks
    [TestMethod]
    public void SplitsAnOversizedAtomicSegmentAcrossMultipleRows()
    {
        var line = "A" + Marker + "B";
        var rows = Chunks(line, 10, atomics => atomics.Add(TextRange.FromOffsets(1, 1 + Marker.Length)));
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
        Assert.AreEqual(line, string.Concat(rows));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > splits oversized atomic segment at start of line
    [TestMethod]
    public void SplitsAnOversizedAtomicSegmentAtTheStartOfTheLine()
    {
        var line = Marker + "B";
        var rows = Chunks(line, 10, atomics => atomics.Add(TextRange.FromOffsets(0, Marker.Length)));
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
        Assert.IsTrue(rows[^1].Contains('B'));
        Assert.AreEqual(line, string.Concat(rows));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > splits oversized atomic segment at end of line
    [TestMethod]
    public void SplitsAnOversizedAtomicSegmentAtTheEndOfTheLine()
    {
        var line = "A" + Marker;
        var rows = Chunks(line, 10, atomics => atomics.Add(TextRange.FromOffsets(1, line.Length)));
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
        Assert.AreEqual("A", rows[0]);
        Assert.AreEqual(line, string.Concat(rows));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > splits consecutive oversized atomic segments
    [TestMethod]
    public void SplitsConsecutiveOversizedAtomicSegments()
    {
        var line = Marker + Marker;
        var rows = Chunks(line, 10, atomics =>
        {
            atomics.Add(TextRange.FromOffsets(0, Marker.Length));
            atomics.Add(TextRange.FromOffsets(Marker.Length, 2 * Marker.Length));
        });
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
        Assert.AreEqual(line, string.Concat(rows));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Word wrapping > wraps normally after oversized atomic segment
    [TestMethod]
    public void WrapsNormallyAfterAnOversizedAtomicSegment()
    {
        var line = Marker + " hello world";
        var rows = Chunks(line, 10, atomics => atomics.Add(TextRange.FromOffsets(0, Marker.Length)));
        Assert.IsTrue(rows.All(row => Width(row) <= 10));
        Assert.AreEqual("world", rows[^1]);
        Assert.AreEqual(line, string.Concat(rows));
    }

    // ---- not in pi ----

    // differs from pi: dotTUI also offers grapheme wrapping, which breaks wherever the row runs out of width.
    [TestMethod]
    public void GraphemeWrapBreaksWhereTheRowRunsOutInsteadOfAtWords()
    {
        CollectionAssert.AreEqual(new[] { "hello wor", "ld test" }, Chunks("hello world test", 9, mode: TextWrapMode.Grapheme));
        CollectionAssert.AreEqual(new[] { "hello ", "world ", "test" }, Chunks("hello world test", 9, mode: TextWrapMode.Word), "word wrapping keeps whole words");
    }

    // pi: packages/tui/src/components/editor.ts > wordWrapLine (CJK break opportunities)
    [TestMethod]
    public void CjkTextBreaksBetweenAnyTwoCharactersEvenNextToLatinWords()
    {
        CollectionAssert.AreEqual(new[] { "abc你好", "世界def" }, Chunks("abc你好世界def", 8));
    }

    [TestMethod]
    public void TabsAdvanceToTheNextFourColumnStopOfTheirRow()
    {
        var rows = Chunks("ab\tcd\tef", 6);
        Assert.AreEqual("ab\tcd\tef", string.Concat(rows));
        Assert.IsTrue(rows.All(row => TextCellMetrics.ColumnAtOffset(row, row.Length) <= 6), string.Join("|", rows));
    }

    [TestMethod]
    public void AGraphemeWiderThanTheWholeWidthSitsAloneOnItsRow()
    {
        CollectionAssert.AreEqual(new[] { "a", "界", "b" }, Chunks("a界b", 1));
    }

    [TestMethod]
    public void WithoutWrappingOrWidthEveryLineIsOneRow()
    {
        var line = new string('x', 500);
        Assert.AreEqual(1, Chunks(line, 10, mode: TextWrapMode.None).Length);
        Assert.AreEqual(1, Chunks(line, 0).Length);
    }

    [TestMethod]
    public void TheCaretAtAWrapPointBelongsToTheNextRowAndTheEndOfTheLineToTheLast()
    {
        var state = New("hello world test", 6); // the start of "world test"
        var area = new TextArea(state) { Wrap = TextWrapMode.Word };
        var buffer = new CellBuffer(new Size(12, 3)); // wraps at 11: "hello " / "world test"
        area.Render(new Rect(0, 0, 12, 3), ref buffer);

        Assert.IsTrue(buffer[0, 1].Style.Decorations.HasFlag(TextDecorations.Reverse), "caret on the 'w' at the start of row 1");
        Assert.IsFalse(buffer[6, 0].Style.Decorations.HasFlag(TextDecorations.Reverse), "not at the end of row 0");

        state.Apply(new Move(MoveDirection.DocumentEnd));
        buffer = new CellBuffer(new Size(12, 3));
        area.Render(new Rect(0, 0, 12, 3), ref buffer);
        Assert.IsTrue(buffer[10, 1].Style.Decorations.HasFlag(TextDecorations.Reverse), "the end of the last row is a caret blank");
    }

    [TestMethod]
    public void RendersWrappedRowsAndCountsThem()
    {
        var area = new TextArea(New("one two three four five\n\nsix seven")) { Wrap = TextWrapMode.Word };
        var buffer = new CellBuffer(new Size(10, 8));
        area.Render(new Rect(0, 0, 10, 8), ref buffer); // wraps at 9

        var shown = new string[5];
        for (var y = 0; y < shown.Length; y++) shown[y] = RowText(buffer, y, 10);
        CollectionAssert.AreEqual(new[] { "one two", "three", "four five", string.Empty, "six seven" }, shown);
        Assert.AreEqual(5, area.VisualRowCount);
        Assert.AreEqual(9, area.State.WrapWidth);
    }

    [TestMethod]
    public void WithoutWrapTheRowCountIsTheLineCountAndRenderingLeavesWrapWidthAtZero()
    {
        var state = New("a long line that would wrap\nsecond");
        state.WrapWidth = 5;
        var area = new TextArea(state);
        var buffer = new CellBuffer(new Size(10, 4));
        area.Render(new Rect(0, 0, 10, 4), ref buffer);

        Assert.AreEqual(0, state.WrapWidth);
        Assert.AreEqual(2, area.VisualRowCount);
    }

    [TestMethod]
    public void ScrollsByRowsKeepingTheCaretRowInView()
    {
        var state = New("aaaa bbbb cccc dddd eeee ffff"); // five rows at width 9: each word but the last pair, because a space that would overflow wraps the word before it
        var area = new TextArea(state) { Wrap = TextWrapMode.Word };
        var buffer = new CellBuffer(new Size(10, 2));
        area.Render(new Rect(0, 0, 10, 2), ref buffer);

        Assert.AreEqual(0, area.TopLine);
        Assert.AreEqual(3, area.TopRow, "the caret is on row 4 and the area shows two rows");
        Assert.AreEqual("dddd", RowText(buffer, 0, 10));
        Assert.AreEqual("eeee ffff", RowText(buffer, 1, 10));

        state.Apply(new Move(MoveDirection.DocumentStart));
        buffer = new CellBuffer(new Size(10, 2));
        area.Render(new Rect(0, 0, 10, 2), ref buffer);
        Assert.AreEqual(0, area.TopRow);
        Assert.AreEqual("aaaa", RowText(buffer, 0, 10));
        Assert.AreEqual("bbbb", RowText(buffer, 1, 10));
    }

    [TestMethod]
    public void ScrollsAcrossLogicalLinesWhenEarlierLinesWrap()
    {
        var state = New("aaaa bbbb cccc\nsecond\nthird line here ok");
        var area = new TextArea(state) { Wrap = TextWrapMode.Word };
        var buffer = new CellBuffer(new Size(10, 4));
        area.Render(new Rect(0, 0, 10, 4), ref buffer); // rows: "aaaa ", "bbbb ", "cccc", "second", "third ", "line ", "here ok"; the caret is on the last

        Assert.AreEqual(1, area.TopLine);
        Assert.AreEqual(0, area.TopRow);
        Assert.AreEqual("second", RowText(buffer, 0, 10));
        Assert.AreEqual("third", RowText(buffer, 1, 10));
        Assert.AreEqual("line", RowText(buffer, 2, 10));
        Assert.AreEqual("here ok", RowText(buffer, 3, 10));
    }

    [TestMethod]
    public void SelectionIsPaintedOnEveryWrappedRowItCovers()
    {
        var state = New("hello world test", 3);
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true, PageSize: 1));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(13)), ExtendSelection: true)); // "lo world te"
        var area = new TextArea(state) { Wrap = TextWrapMode.Word };
        var buffer = new CellBuffer(new Size(12, 3));
        area.Render(new Rect(0, 0, 12, 3), ref buffer);

        Assert.IsFalse(buffer[2, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(buffer[3, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(buffer[5, 0].Style.Decorations.HasFlag(TextDecorations.Reverse), "the space that ends row 0");
        Assert.IsTrue(buffer[0, 1].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(buffer[6, 1].Style.Decorations.HasFlag(TextDecorations.Reverse), "the 't' of 'test'");
        Assert.IsFalse(buffer[8, 1].Style.Decorations.HasFlag(TextDecorations.Reverse), "the 's' after the selection (the caret itself, on the 'e', is reversed too)");
    }

    private sealed class SpanHighlighter(int start, int length, Style style) : ISyntaxHighlighter
    {
        public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
        {
            if (line.Length >= start + length)
            {
                output.GetSpan(1)[0] = new HighlightSpan(start, length, style);
                output.Advance(1);
            }
            return previous;
        }
    }

    [TestMethod]
    public void HighlightSpansLandOnTheWrappedRowThatHoldsThem()
    {
        var style = new Style(Color.Rgb(255, 0, 0), Color.Default);
        var state = New("hello world test", 0);
        var area = new TextArea(state) { Wrap = TextWrapMode.Word, Highlighter = new SpanHighlighter(12, 4, style) }; // "test"
        var buffer = new CellBuffer(new Size(12, 3));
        area.Render(new Rect(0, 0, 12, 3), ref buffer);

        Assert.AreNotEqual(style.Foreground, buffer[0, 0].Style.Foreground);
        Assert.AreNotEqual(style.Foreground, buffer[5, 1].Style.Foreground, "the space before 'test' is not highlighted");
        Assert.AreEqual(style.Foreground, buffer[6, 1].Style.Foreground, "'test' starts at offset 12, column 6 of row 1 ('world ' is 6 wide)");
    }

    [TestMethod]
    public void SearchHighlightsAreDrawnOnWrappedRows()
    {
        var state = New("hello world test", 0);
        var area = new TextArea(state)
        {
            Wrap = TextWrapMode.Word,
            Highlights = [TextRange.FromOffsets(6, 11)], // "world"
        };
        var buffer = new CellBuffer(new Size(12, 3));
        area.Render(new Rect(0, 0, 12, 3), ref buffer);

        Assert.IsTrue(buffer[0, 1].Style.Decorations.HasFlag(TextDecorations.Underline));
        Assert.IsTrue(buffer[4, 1].Style.Decorations.HasFlag(TextDecorations.Underline));
        Assert.IsFalse(buffer[5, 1].Style.Decorations.HasFlag(TextDecorations.Underline));
    }

    [TestMethod]
    public async Task ClickingAWrappedRowPlacesTheCaretInThatRow()
    {
        var state = new EditorState(new TextDocument("hello world test"));
        var editor = new TextEditor(state) { Wrap = TextWrapMode.Word };
        await using var app = new TestApplication(editor, new Size(12, 4));
        await app.PumpUntilIdleAsync();

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(3, 1)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(3, 1)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(9, state.Caret.Position.Offset, "column 3 of the second row 'world test'");

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(11, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(11, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(5, state.Caret.Position.Offset, "past the end of a row that wraps on, the caret stops before the row's last character (the space)");
    }

    [TestMethod]
    public async Task ATextEditorWithWrapLaysOutAndMovesByRows()
    {
        var state = new EditorState(new TextDocument("one two three four five six seven eight nine ten"));
        var editor = new TextEditor(state) { Wrap = TextWrapMode.Word };
        await using var app = new TestApplication(editor, new Size(15, 5));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        state.Apply(new Move(MoveDirection.DocumentEnd));
        app.Application.Invalidate();
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(14, state.WrapWidth);
        app.SendKey(new KeyEvent(Key.Up));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(36, state.Caret.Position.Offset, "the row above 'nine ten' is 'seven eight ', and the caret keeps column 8");
        app.SendKey(new KeyEvent(Key.Down));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(state.Document.Length, state.Caret.Position.Offset);
    }

    // ---- Unicode text editing behavior ----

    private static void Type(EditorState state, params string[] text)
    {
        foreach (var piece in text) state.Apply(new InsertText(piece));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > inserts mixed ASCII, umlauts, and emojis as literal text
    [TestMethod]
    public void InsertsMixedAsciiUmlautsAndEmojisAsLiteralText()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "H", "e", "l", "l", "o", " ", "ä", "ö", "ü", " ", "😀");
        Assert.AreEqual("Hello äöü 😀", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > deletes single-code-unit unicode characters (umlauts) with Backspace
    [TestMethod]
    public void DeletesUmlautsWithBackspace()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "ä", "ö", "ü");
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("äö", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > deletes multi-code-unit emojis with single Backspace
    [TestMethod]
    public void DeletesMultiCodeUnitEmojisWithASingleBackspace()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "😀", "👍");
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("😀", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > inserts characters at the correct position after cursor movement over umlauts
    [TestMethod]
    public void InsertsAtTheCorrectPositionAfterCursorMovementOverUmlauts()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "ä", "ö", "ü");
        state.Apply(new Move(MoveDirection.Left));
        state.Apply(new Move(MoveDirection.Left));
        Type(state, "x");
        Assert.AreEqual("äxöü", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > moves cursor across multi-code-unit emojis with single arrow key
    [TestMethod]
    public void MovesTheCursorAcrossMultiCodeUnitEmojisWithASingleArrowKey()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "😀", "👍", "🎉");
        state.Apply(new Move(MoveDirection.Left));
        state.Apply(new Move(MoveDirection.Left));
        Type(state, "x");
        Assert.AreEqual("😀x👍🎉", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > preserves umlauts across line breaks
    [TestMethod]
    public void PreservesUmlautsAcrossLineBreaks()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "ä", "ö", "ü", "\n", "Ä", "Ö", "Ü");
        Assert.AreEqual("äöü\nÄÖÜ", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > replaces the entire document with unicode text via setText (paste simulation)
    [TestMethod]
    public void ReplacesTheEntireDocumentWithUnicodeTextByAPaste()
    {
        var state = new EditorState(new TextDocument("old"));
        state.Apply(new SelectAll());
        state.Apply(new InsertText("Hällö Wörld! 😀 äöüÄÖÜß", InsertKind.Paste));
        Assert.AreEqual("Hällö Wörld! 😀 äöüÄÖÜß", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > moves cursor to document start on Ctrl+A and inserts at the beginning
    [TestMethod]
    public void InsertsAtTheDocumentStartAfterMovingThere()
    {
        var state = new EditorState(new TextDocument());
        Type(state, "a", "b");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Type(state, "x");
        Assert.AreEqual("xab", TextOf(state));
    }

    [TestMethod]
    public void VisualLineStartAndEndStayWithinTheRowWhileHomeAndEndStayLogical()
    {
        var state = New("hello world test", 9); // "wor|ld test" on row 1
        state.WrapWidth = 11;

        state.Apply(new Move(MoveDirection.VisualLineStart));
        Assert.AreEqual(6, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.VisualLineEnd));
        Assert.AreEqual(16, state.Caret.Position.Offset, "the last row ends at the end of the line");

        state.Apply(new SetCaret(new TextCaret(new TextPosition(2))));
        state.Apply(new Move(MoveDirection.VisualLineEnd));
        Assert.AreEqual(5, state.Caret.Position.Offset, "row 0 wraps on, so the caret stops on its last character: the space");
        state.Apply(new Move(MoveDirection.VisualLineStart));
        Assert.AreEqual(0, state.Caret.Position.Offset);

        state.Apply(new SetCaret(new TextCaret(new TextPosition(9))));
        state.Apply(new Move(MoveDirection.Home));
        Assert.AreEqual(0, state.Caret.Position.Offset, "Home goes to the start of the logical line");
        state.Apply(new Move(MoveDirection.End));
        Assert.AreEqual(16, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void VisualLineStartAndEndWorkLikeHomeAndEndWithoutWrapping()
    {
        var state = New("hello world", 4);
        state.Apply(new Move(MoveDirection.VisualLineEnd));
        Assert.AreEqual(11, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.VisualLineStart));
        Assert.AreEqual(0, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void PageMovesCountRowsWhenWrapping()
    {
        var state = New("aaaa bbbb cccc dddd eeee ffff gggg hhhh", 0);
        state.WrapWidth = 9; // rows: "aaaa " "bbbb " "cccc " "dddd " "eeee " "ffff " "gggg hhhh"
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 2));
        Assert.AreEqual(10, state.Caret.Position.Offset, "two rows down, same column");
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 10));
        Assert.AreEqual(30, state.Caret.Position.Offset, "the last row");
        state.Apply(new Move(MoveDirection.PageUp, PageSize: 3));
        Assert.AreEqual(15, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void MovingDownThroughAnOversizedAtomicRangeSkipsItsContinuationRows()
    {
        var state = new EditorState(new TextDocument("A" + Marker + " tail line"));
        state.AtomicRanges.Add(TextRange.FromOffsets(1, 1 + Marker.Length));
        state.WrapWidth = 10;
        state.Apply(new SetCaret(new TextCaret(new TextPosition(0))));

        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(1, state.Caret.Position.Offset, "row 1 starts the marker, which is where the caret snaps");
        state.Apply(new Move(MoveDirection.Down));
        Assert.IsTrue(state.Caret.Position.Offset >= 1 + Marker.Length, $"went past the marker, was {state.Caret.Position.Offset}");
    }
}
