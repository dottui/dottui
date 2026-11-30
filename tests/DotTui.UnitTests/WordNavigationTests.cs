// SPDX-License-Identifier: MIT

using DotTui.Unicode;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>Word boundaries for <see cref="MoveDirection.WordLeft"/>, <see cref="MoveDirection.WordRight"/> and the word deletes: ports of pi's
/// <c>word-navigation.test.ts</c> plus the editor commands built on them.</summary>
[TestClass]
[TestCategory("acceptance:editor-keymap")]
public sealed class WordNavigationTests
{
    private static int Back(string text, int cursor) => WordBoundaries.FindWordBackward(text, cursor);
    private static int Forward(string text, int cursor) => WordBoundaries.FindWordForward(text, cursor);

    private static EditorState StateWith(string text, int caret)
    {
        var state = new EditorState(new TextDocument(text));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(caret))));
        return state;
    }

    private static string TextOf(EditorState state)
    {
        using var snapshot = state.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > basic words: hello world
    [TestMethod]
    public void FindWordBackwardBasicWordsHelloWorld()
    {
        Assert.AreEqual(6, Back("hello world", 11));
        Assert.AreEqual(0, Back("hello world", 6));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > dotted: foo.bar
    [TestMethod]
    public void FindWordBackwardDottedFooBar()
    {
        Assert.AreEqual(4, Back("foo.bar", 7));
        Assert.AreEqual(3, Back("foo.bar", 4));
        Assert.AreEqual(0, Back("foo.bar", 3));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > colon: foo:bar
    [TestMethod]
    public void FindWordBackwardColonFooBar()
    {
        Assert.AreEqual(4, Back("foo:bar", 7));
        Assert.AreEqual(3, Back("foo:bar", 4));
        Assert.AreEqual(0, Back("foo:bar", 3));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > path: path/to/file
    [TestMethod]
    public void FindWordBackwardPathPathToFile()
    {
        const string text = "path/to/file";
        Assert.AreEqual(8, Back(text, 12));
        Assert.AreEqual(7, Back(text, 8));
        Assert.AreEqual(5, Back(text, 7));
        Assert.AreEqual(4, Back(text, 5));
        Assert.AreEqual(0, Back(text, 4));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > CJK mixed
    // differs from pi: pi's Intl.Segmenter finds Chinese words with a dictionary; dotTUI has none and splits a run of Han characters into two-character
    // units, which gives the same boundaries here.
    [TestMethod]
    public void FindWordBackwardCjkMixed()
    {
        const string text = "你好世界 test";
        Assert.AreEqual(5, Back(text, text.Length));
        Assert.AreEqual(2, Back(text, 5));
        Assert.AreEqual(0, Back(text, 2));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > whitespace at boundaries
    [TestMethod]
    public void FindWordBackwardWhitespaceAtBoundaries()
    {
        Assert.AreEqual(2, Back("  hello  ", 9));
        Assert.AreEqual(0, Back("  hello  ", 2));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > punctuation run: foo...bar
    [TestMethod]
    public void FindWordBackwardPunctuationRunFooBar()
    {
        Assert.AreEqual(6, Back("foo...bar", 9));
        Assert.AreEqual(3, Back("foo...bar", 6));
        Assert.AreEqual(0, Back("foo...bar", 3));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordBackward > cursor at 0 returns 0
    [TestMethod]
    public void FindWordBackwardCursorAtZeroReturnsZero() => Assert.AreEqual(0, Back("hello", 0));

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > basic words: hello world
    [TestMethod]
    public void FindWordForwardBasicWordsHelloWorld()
    {
        Assert.AreEqual(5, Forward("hello world", 0));
        Assert.AreEqual(11, Forward("hello world", 5));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > dotted: foo.bar
    [TestMethod]
    public void FindWordForwardDottedFooBar()
    {
        Assert.AreEqual(3, Forward("foo.bar", 0));
        Assert.AreEqual(4, Forward("foo.bar", 3));
        Assert.AreEqual(7, Forward("foo.bar", 4));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > colon: foo:bar
    [TestMethod]
    public void FindWordForwardColonFooBar()
    {
        Assert.AreEqual(3, Forward("foo:bar", 0));
        Assert.AreEqual(4, Forward("foo:bar", 3));
        Assert.AreEqual(7, Forward("foo:bar", 4));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > path: path/to/file
    [TestMethod]
    public void FindWordForwardPathPathToFile()
    {
        const string text = "path/to/file";
        Assert.AreEqual(4, Forward(text, 0));
        Assert.AreEqual(5, Forward(text, 4));
        Assert.AreEqual(7, Forward(text, 5));
        Assert.AreEqual(8, Forward(text, 7));
        Assert.AreEqual(12, Forward(text, 8));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > CJK mixed
    [TestMethod]
    public void FindWordForwardCjkMixed()
    {
        const string text = "你好世界 test";
        var firstEnd = Forward(text, 0);
        Assert.IsTrue(firstEnd > 0);
        Assert.IsTrue(firstEnd <= 4);
        var position = 0;
        while (position < text.Length)
        {
            var next = Forward(text, position);
            if (next == position) break;
            position = next;
        }
        Assert.AreEqual(text.Length, position);
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > whitespace at boundaries
    [TestMethod]
    public void FindWordForwardWhitespaceAtBoundaries()
    {
        Assert.AreEqual(7, Forward("  hello  ", 0));
        Assert.AreEqual(9, Forward("  hello  ", 7));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > punctuation run: foo...bar
    [TestMethod]
    public void FindWordForwardPunctuationRunFooBar()
    {
        Assert.AreEqual(3, Forward("foo...bar", 0));
        Assert.AreEqual(6, Forward("foo...bar", 3));
        Assert.AreEqual(9, Forward("foo...bar", 6));
    }

    // pi: packages/tui/test/word-navigation.test.ts > findWordForward > cursor at end returns end
    [TestMethod]
    public void FindWordForwardCursorAtEndReturnsEnd() => Assert.AreEqual(5, Forward("hello", 5));

    [TestMethod]
    public void HanRunsSplitIntoTwoCharacterUnitsAndKanaRunsStayTogether()
    {
        // Hiragana is one unit per character (as ICU), a katakana run is one unit, Han characters pair up from the start of the run.
        Assert.AreEqual(1, Forward("ひらがな", 0));
        Assert.AreEqual(4, Forward("カタカナ漢字", 0));
        Assert.AreEqual(2, Forward("你好吗", 0));
        Assert.AreEqual(3, Forward("你好吗", 2));
        Assert.AreEqual(2, Back("你好吗", 3));
    }

    [TestMethod]
    public void AnApostropheOrMiddleDotInsideAWordKeepsItTogether()
    {
        Assert.AreEqual(5, Forward("don’t go", 0));
        Assert.AreEqual(3, Forward("l·l x", 0));
        Assert.AreEqual(0, Back("don’t", 5));
    }

    [TestMethod]
    public void UnderscoresJoinWordsButALoneUnderscoreIsPunctuation()
    {
        Assert.AreEqual(7, Forward("foo_bar baz", 0));
        Assert.AreEqual(0, Back("foo_bar", 7));
        Assert.AreEqual(4, Back("foo _", 5), "a lone underscore is punctuation, not a word.");
    }

    [TestMethod]
    public void EmojiAreSingleNonWordUnitsAndNeverSplit()
    {
        const string text = "a 😀😀b";
        Assert.AreEqual(1, Forward(text, 0));
        Assert.AreEqual(6, Forward(text, 1));
        Assert.AreEqual(7, Forward(text, 6));
        Assert.AreEqual(6, Back(text, 7));
        Assert.AreEqual(2, Back(text, 6));
    }

    [TestMethod]
    public void WordLeftAndWordRightMoveByWordsAndCrossLineBreaks()
    {
        var state = StateWith("one two\nthree", 13);
        state.Apply(new Move(MoveDirection.WordLeft));
        Assert.AreEqual(8, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.WordLeft));
        Assert.AreEqual(7, state.Caret.Position.Offset, "at the start of a line the caret goes to the end of the previous line.");
        state.Apply(new Move(MoveDirection.WordLeft));
        Assert.AreEqual(4, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.WordRight));
        Assert.AreEqual(7, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.WordRight));
        Assert.AreEqual(8, state.Caret.Position.Offset, "at the end of a line the caret goes to the start of the next line.");
        state.Apply(new Move(MoveDirection.WordRight));
        Assert.AreEqual(13, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.WordRight));
        Assert.AreEqual(13, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void ShiftWordMovesExtendTheSelection()
    {
        var state = StateWith("alpha beta", 0);
        state.Apply(new Move(MoveDirection.WordRight, ExtendSelection: true));
        state.Apply(new Move(MoveDirection.WordRight, ExtendSelection: true));
        Assert.AreEqual(TextRange.FromOffsets(0, 10), state.Selection!.Value.Range);
        Assert.AreEqual(10, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void WordBackwardDeleteRemovesTheWordBeforeTheCaretAndTheCaretLandsAtItsStart()
    {
        var state = StateWith("foo bar baz", 11);
        state.Apply(new Delete(DeleteDirection.WordBackward));
        Assert.AreEqual("foo bar ", TextOf(state));
        Assert.AreEqual(8, state.Caret.Position.Offset);
        state.Apply(new Undo());
        Assert.AreEqual("foo bar baz", TextOf(state));
    }

    [TestMethod]
    public void WordForwardDeleteSkipsWhitespaceThenRemovesTheWord()
    {
        var state = StateWith("hello world test", 0);
        state.Apply(new Delete(DeleteDirection.WordForward));
        Assert.AreEqual(" world test", TextOf(state));
        state.Apply(new Delete(DeleteDirection.WordForward));
        Assert.AreEqual(" test", TextOf(state));
    }

    [TestMethod]
    public void WordDeletesJoinLinesAtLineEdgesAndDoNothingAtTheDocumentEdges()
    {
        var state = StateWith("line1\nline2", 6);
        state.Apply(new Delete(DeleteDirection.WordBackward));
        Assert.AreEqual("line1line2", TextOf(state));
        Assert.AreEqual(5, state.Caret.Position.Offset);

        state = StateWith("line1\nline2", 5);
        state.Apply(new Delete(DeleteDirection.WordForward));
        Assert.AreEqual("line1line2", TextOf(state));

        state = StateWith("one", 0);
        state.Apply(new Delete(DeleteDirection.WordBackward));
        Assert.AreEqual("one", TextOf(state));
        state = StateWith("one", 3);
        state.Apply(new Delete(DeleteDirection.WordForward));
        Assert.AreEqual("one", TextOf(state));
    }

    [TestMethod]
    public void WordDeleteWithASelectionDeletesTheSelection()
    {
        var state = StateWith("alpha beta", 0);
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        state.Apply(new Delete(DeleteDirection.WordBackward));
        Assert.AreEqual("pha beta", TextOf(state));
    }
}
