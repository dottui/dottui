// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Testing;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TextAreaTests
{
    private static EditorState StateWith(string text, int caret)
    {
        var state = new EditorState(new TextDocument(text));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(caret))));
        return state;
    }

    private static CellBuffer RenderArea(EditorState state, int width, int height)
    {
        var buffer = new CellBuffer(new Size(width, height));
        new TextArea(state).Render(new Rect(0, 0, width, height), ref buffer);
        return buffer;
    }

    private static string Row(CellBuffer buffer, int y, int width)
    {
        var row = new System.Text.StringBuilder();
        for (var x = 0; x < width; x++) row.Append(buffer[x, y].Glyph);
        return row.ToString();
    }

    [TestMethod]
    public void MovingUpAndDownKeepsTheColumnAndClampsToAShorterLine()
    {
        var state = StateWith("abcdef\nxy\nlonger line", 4); // column 4 of line 0

        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(9, state.Caret.Position.Offset, "the caret clamps to the short line's end.");

        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(14, state.Caret.Position.Offset, "the original preferred column is restored on the longer line.");

        state.Apply(new Move(MoveDirection.Up));
        state.Apply(new Move(MoveDirection.Up));
        Assert.AreEqual(4, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void MovingUpOnTheFirstLineAndDownOnTheLastLineStayPut()
    {
        var state = StateWith("one\ntwo", 1);
        state.Apply(new Move(MoveDirection.Up));
        Assert.AreEqual(1, state.Caret.Position.Offset);

        state.Apply(new Move(MoveDirection.Down));
        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(5, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void PageMovementRetainsPreferredColumnAndClampsAtDocumentBoundaries()
    {
        var state = StateWith(string.Join('\n', Enumerable.Repeat("abcdef", 10)), 4);

        state.Apply(new Move(MoveDirection.PageDown, PageSize: 3));
        Assert.AreEqual(3 * 7 + 4, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 3));
        Assert.AreEqual(6 * 7 + 4, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.PageDown, PageSize: int.MaxValue));
        Assert.AreEqual(9 * 7 + 4, state.Caret.Position.Offset);
        state.Apply(new Move(MoveDirection.PageUp, PageSize: 3));
        Assert.AreEqual(6 * 7 + 4, state.Caret.Position.Offset);

        var zeroPage = StateWith("x\ny", 0);
        zeroPage.Apply(new Move(MoveDirection.PageDown, PageSize: 0));
        Assert.AreEqual(2, zeroPage.Caret.Position.Offset);
    }

    [TestMethod]
    public void VerticalMovementRetainsDisplayColumnAcrossWideGraphemesAndExternalEdits()
    {
        var wide = StateWith("a界bc\nx\ny界bc", 3);
        wide.Apply(new Move(MoveDirection.Down, ExtendSelection: true));
        wide.Apply(new Move(MoveDirection.Down, ExtendSelection: true));
        Assert.AreEqual(10, wide.Caret.Position.Offset);
        Assert.AreEqual(3, wide.Selection?.Anchor.Offset);

        var state = StateWith("abcdef\nxy\nlonger", 4);
        state.Apply(new Move(MoveDirection.Down));
        state.Document.Replace(TextRange.FromOffsets(0, 1), "A", state.Document.Version);
        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(12, state.Caret.Position.Offset, "the externally changed version recaptures the current short-line column.");
    }

    [TestMethod]
    public void HorizontalMovementAndExplicitCaretResetThePreferredColumn()
    {
        var state = StateWith("abcdef\nxy\nlonger", 4);
        state.Apply(new Move(MoveDirection.Down));
        state.Apply(new Move(MoveDirection.Right));
        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(10, state.Caret.Position.Offset);

        state.Apply(new SetCaret(new TextCaret(new TextPosition(8))));
        state.Apply(new Move(MoveDirection.Down));
        Assert.AreEqual(11, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void HorizontalMovementAndDeletionUseWholeGraphemeBoundaries()
    {
        const string sample = "A界e\u0301👩‍💻Z";
        var state = StateWith(sample, sample.Length - 1);
        state.Apply(new Move(MoveDirection.Left));
        Assert.AreEqual(sample.Length - "Z".Length - "👩‍💻".Length, state.Caret.Position.Offset);
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual("A界e\u0301Z", state.Document.GetText());
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("A界Z", state.Document.GetText());
    }

    [TestMethod]
    public void RightMovementAndOvertypeUseTheWholeEmojiGrapheme()
    {
        const string text = "A👩‍💻Z";
        var movement = StateWith(text, 1);
        movement.Apply(new Move(MoveDirection.Right));
        Assert.AreEqual(1 + "👩‍💻".Length, movement.Caret.Position.Offset);

        var overtype = StateWith(text, 1);
        overtype.Apply(new SetInsertMode(false));
        overtype.Apply(new InsertText("X"));
        Assert.AreEqual("AXZ", overtype.Document.GetText());
    }

    [TestMethod]
    public void TextAreaPreservesWideGlyphWhenReversingCaretAndClipsWholeGraphemes()
    {
        const string sample = "A界e\u0301👩‍💻";
        var state = StateWith(sample, 1);
        var buffer = new CellBuffer(new Size(12, 1));
        new TextArea(state).Render(new Rect(2, 0, 8, 1), ref buffer);

        Assert.AreEqual("界", buffer[3, 0].Glyph);
        Assert.AreEqual(2, buffer[3, 0].Width);
        Assert.IsTrue(buffer[3, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(buffer[4, 0].IsContinuation);
        Assert.IsTrue(buffer[4, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.AreEqual("e\u0301", buffer[5, 0].Glyph);
        Assert.AreEqual("👩‍💻", buffer[6, 0].Glyph);
        Assert.AreEqual(2, buffer[6, 0].Width);
        Assert.IsTrue(buffer[7, 0].IsContinuation);
        Assert.AreEqual(" ", buffer[0, 0].Glyph);
        Assert.AreEqual(" ", buffer[10, 0].Glyph);

        var narrow = new CellBuffer(new Size(1, 1));
        new TextArea(state).Render(new Rect(0, 0, 1, 1), ref narrow);
        Assert.AreEqual(" ", narrow[0, 0].Glyph);
        Assert.AreEqual(1, narrow[0, 0].Width);
        Assert.IsFalse(narrow[0, 0].IsContinuation);
        Assert.IsTrue(narrow[0, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
    }

    [TestMethod]
    public void TextAreaZeroAreaIsANoOpAndEmptyTextShowsAnEndCaret()
    {
        var buffer = new CellBuffer(new Size(2, 2));
        new TextArea(StateWith(string.Empty, 0)).Render(new Rect(1, 1, 0, 1), ref buffer);
        Assert.IsFalse(buffer[1, 1].Style.Decorations.HasFlag(TextDecorations.Reverse));

        new TextArea(StateWith(string.Empty, 0)).Render(new Rect(1, 1, 1, 1), ref buffer);
        Assert.AreEqual(" ", buffer[1, 1].Glyph);
        Assert.IsTrue(buffer[1, 1].Style.Decorations.HasFlag(TextDecorations.Reverse));
    }

    [TestMethod]
    public async Task TextEditorPageKeysUseArrangedHeightAndShiftExtendsSelection()
    {
        var state = new EditorState(new TextDocument(string.Join('\n', Enumerable.Repeat("abcdef", 10))));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(4))));
        var editor = new TextEditor(state);
        await using var app = new TestApplication(editor, new Size(20, 3));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.PageDown));
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(3 * 7 + 4, state.Caret.Position.Offset);
        var first = app.CaptureFrame();
        Assert.IsTrue(first[4, 2].Style.Decorations.HasFlag(TextDecorations.Reverse));

        app.Resize(new Size(20, 5));
        await Task.Delay(120);
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.PageDown));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(8 * 7 + 4, state.Caret.Position.Offset);

        app.SendKey(new KeyEvent(Key.PageUp));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(3 * 7 + 4, state.Caret.Position.Offset);
        app.SendKey(new KeyEvent(Key.PageDown, KeyModifiers.Shift));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(8 * 7 + 4, state.Caret.Position.Offset);
        Assert.IsNotNull(state.Selection);
    }

    [TestMethod]
    public async Task TextEditorUsesOneLineForPageKeysWhenArrangedHeightIsZero()
    {
        var state = new EditorState(new TextDocument("abcdef\nghijkl\nmnopqr"));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(4))));
        var editor = new TextEditor(state);
        await using var app = new TestApplication(editor, new Size(20, 0));
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.PageDown));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(11, state.Caret.Position.Offset);
    }

    [TestMethod]
    public void RendersEveryLineAndKeepsTheCharacterUnderTheCaretVisible()
    {
        var buffer = RenderArea(StateWith("first\nsecond", 8), 10, 3); // caret on 'c' of "second"

        Assert.AreEqual("first     ", Row(buffer, 0, 10));
        Assert.AreEqual("second    ", Row(buffer, 1, 10));
        var caretCell = buffer[2, 1];
        Assert.AreEqual("c", caretCell.Glyph, "the caret must not overwrite the character it sits on.");
        Assert.IsTrue(caretCell.Style.Decorations.HasFlag(TextDecorations.Reverse), "the caret is shown by reversing that cell.");
    }

    [TestMethod]
    public void CaretAtTheEndOfALineIsAReversedBlank()
    {
        var buffer = RenderArea(StateWith("ab", 2), 6, 1);

        Assert.AreEqual("ab    ", Row(buffer, 0, 6));
        Assert.IsTrue(buffer[2, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
    }

    [TestMethod]
    public void ScrollsSoTheCaretLineIsVisibleWhenThereAreMoreLinesThanRows()
    {
        var buffer = RenderArea(StateWith("l0\nl1\nl2\nl3", 11), 4, 2); // caret on the last line

        Assert.AreEqual("l2  ", Row(buffer, 0, 4));
        Assert.AreEqual("l3  ", Row(buffer, 1, 4));
    }

    [TestMethod]
    public void ScrollsHorizontallySoTheCaretColumnIsVisible()
    {
        var buffer = RenderArea(StateWith("0123456789", 10), 4, 1);

        Assert.AreEqual("789 ", Row(buffer, 0, 4));
        Assert.IsTrue(buffer[3, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
    }

    [TestMethod]
    public async Task TextEditorEditsAcrossLinesFromTheKeyboard()
    {
        var state = new EditorState(new TextDocument(string.Empty));
        var editor = new TextEditor(state);
        await using var app = new TestApplication(editor, new Size(20, 4));
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(editor, app.FocusedControl);

        foreach (var ch in "hi") app.SendKey(new KeyEvent(Key.Character, KeyModifiers.None, Text: ch.ToString()));
        app.SendKey(new KeyEvent(Key.Enter));
        foreach (var ch in "yo") app.SendKey(new KeyEvent(Key.Character, KeyModifiers.None, Text: ch.ToString()));
        app.SendKey(new KeyEvent(Key.Up));
        app.SendKey(new KeyEvent(Key.Backspace));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("h\nyo", state.Document.GetText(), "Up lands at line 0 column 2 (after \"hi\"); Backspace removes the \"i\" before it.");
        Assert.AreEqual(1, state.Caret.Position.Offset);
    }
}
