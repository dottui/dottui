// SPDX-License-Identifier: MIT

using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>The sticky column of Up, Down and the page moves: pi's <c>computeVerticalMoveColumn</c> decision table, which keeps the column the caret is heading for across shorter rows, and follows the
/// wrapped rows when the width changes. Every case is a port of <c>editor.test.ts</c> "Sticky column". A caret offset is compared as (line, column) the way pi's <c>getCursor</c> reports it.</summary>
[TestClass]
[TestCategory("acceptance:editor-soft-wrap")]
public sealed class EditorStickyColumnTests
{
    private static EditorState New(string text)
    {
        var state = new EditorState(new TextDocument(text));
        state.Apply(new Move(MoveDirection.DocumentEnd));
        return state;
    }

    // (line, column) of the caret, as pi reports it.
    private static (int Line, int Col) Cursor(EditorState state)
    {
        var text = state.Document.GetText();
        var offset = state.Caret.Position.Offset;
        var line = text.AsSpan(0, offset).Count('\n');
        var previousBreak = offset == 0 ? -1 : text.LastIndexOf('\n', offset - 1);
        return (line, offset - (previousBreak + 1));
    }

    private static void Up(EditorState state, int times = 1) => Repeat(state, MoveDirection.Up, times);

    private static void Down(EditorState state, int times = 1) => Repeat(state, MoveDirection.Down, times);

    private static void Right(EditorState state, int times = 1) => Repeat(state, MoveDirection.Right, times);

    private static void Repeat(EditorState state, MoveDirection direction, int times)
    {
        for (var i = 0; i < times; i++) state.Apply(new Move(direction));
    }

    // pi's positionCursor: go to the top, down `line` lines, to the line start and right `col` characters.
    private static void PositionCursor(EditorState state, int line, int col)
    {
        Up(state, 20);
        Down(state, line);
        state.Apply(new Move(MoveDirection.Home));
        Right(state, col);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > preserves target column when moving up through a shorter line
    [TestMethod]
    public void PreservesTheTargetColumnWhenMovingUpThroughAShorterLine()
    {
        var state = New("2222222222x222\n\n1111111111_111111111111");
        Assert.AreEqual((2, 23), Cursor(state));
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 10);
        Assert.AreEqual((2, 10), Cursor(state));

        Up(state);
        Assert.AreEqual((1, 0), Cursor(state));
        Up(state);
        Assert.AreEqual((0, 10), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > preserves target column when moving down through a shorter line
    [TestMethod]
    public void PreservesTheTargetColumnWhenMovingDownThroughAShorterLine()
    {
        var state = New("1111111111_111\n\n2222222222x222222222222");
        Up(state, 2);
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 10);
        Assert.AreEqual((0, 10), Cursor(state));

        Down(state);
        Assert.AreEqual((1, 0), Cursor(state));
        Down(state);
        Assert.AreEqual((2, 10), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on horizontal movement (left arrow)
    [TestMethod]
    public void ResetsTheStickyColumnOnLeftArrow()
    {
        var state = New("1234567890\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 5);
        Assert.AreEqual((2, 5), Cursor(state));

        Up(state, 2);
        Assert.AreEqual((0, 5), Cursor(state));
        state.Apply(new Move(MoveDirection.Left));
        Assert.AreEqual((0, 4), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((2, 4), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on horizontal movement (right arrow)
    [TestMethod]
    public void ResetsTheStickyColumnOnRightArrow()
    {
        var state = New("1234567890\n\n1234567890");
        Up(state, 2);
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 5);
        Assert.AreEqual((0, 5), Cursor(state));

        Down(state, 2);
        Assert.AreEqual((2, 5), Cursor(state));
        Right(state);
        Assert.AreEqual((2, 6), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 6), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on typing
    [TestMethod]
    public void ResetsTheStickyColumnOnTyping()
    {
        var state = New("1234567890\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 8);
        Up(state, 2);
        Assert.AreEqual((0, 8), Cursor(state));

        state.Apply(new InsertText("X"));
        Assert.AreEqual((0, 9), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((2, 9), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on backspace
    [TestMethod]
    public void ResetsTheStickyColumnOnBackspace()
    {
        var state = New("1234567890\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 8);
        Up(state, 2);
        Assert.AreEqual((0, 8), Cursor(state));

        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual((0, 7), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((2, 7), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on Ctrl+A (move to line start)
    [TestMethod]
    public void ResetsTheStickyColumnOnMoveToLineStart()
    {
        var state = New("1234567890\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 8);
        Up(state);
        Assert.AreEqual((1, 0), Cursor(state));

        state.Apply(new Move(MoveDirection.Home));
        Assert.AreEqual((1, 0), Cursor(state));
        Up(state);
        Assert.AreEqual((0, 0), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on Ctrl+E (move to line end)
    [TestMethod]
    public void ResetsTheStickyColumnOnMoveToLineEnd()
    {
        var state = New("12345\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 3);
        Up(state, 2);
        Assert.AreEqual((0, 3), Cursor(state));

        state.Apply(new Move(MoveDirection.End));
        Assert.AreEqual((0, 5), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((2, 5), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on word movement (Ctrl+Left)
    [TestMethod]
    public void ResetsTheStickyColumnOnWordMovementLeft()
    {
        var state = New("hello world\n\nhello world");
        Assert.AreEqual((2, 11), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 11), Cursor(state));

        state.Apply(new Move(MoveDirection.WordLeft));
        Assert.AreEqual((0, 6), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((2, 6), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on word movement (Ctrl+Right)
    [TestMethod]
    public void ResetsTheStickyColumnOnWordMovementRight()
    {
        var state = New("hello world\n\nhello world");
        Up(state, 2);
        state.Apply(new Move(MoveDirection.Home));
        Down(state, 2);
        Assert.AreEqual((2, 0), Cursor(state));

        state.Apply(new Move(MoveDirection.WordRight));
        Assert.AreEqual((2, 5), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 5), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > resets sticky column on undo
    [TestMethod]
    public void ResetsTheStickyColumnOnUndo()
    {
        var state = New("1234567890\n\n1234567890");
        Up(state, 2);
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 8);
        Down(state, 2);
        Assert.AreEqual((2, 8), Cursor(state));

        state.Apply(new InsertText("X"));
        Assert.AreEqual("1234567890\n\n12345678X90", state.Document.GetText());
        Assert.AreEqual((2, 9), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 9), Cursor(state));

        state.Apply(new Undo());
        Assert.AreEqual("1234567890\n\n1234567890", state.Document.GetText());
        Assert.AreEqual((2, 8), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 8), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > handles multiple consecutive up/down movements
    [TestMethod]
    public void HandlesMultipleConsecutiveUpAndDownMovements()
    {
        var state = New("1234567890\nab\ncd\nef\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 7);
        Assert.AreEqual((4, 7), Cursor(state));

        Up(state);
        Assert.AreEqual((3, 2), Cursor(state));
        Up(state);
        Assert.AreEqual((2, 2), Cursor(state));
        Up(state);
        Assert.AreEqual((1, 2), Cursor(state));
        Up(state);
        Assert.AreEqual((0, 7), Cursor(state));

        Down(state);
        Assert.AreEqual((1, 2), Cursor(state));
        Down(state, 2);
        Assert.AreEqual((3, 2), Cursor(state));
        Down(state);
        Assert.AreEqual((4, 7), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > moves correctly through wrapped visual lines without getting stuck
    [TestMethod]
    public void MovesThroughWrappedVisualLinesWithoutGettingStuck()
    {
        var state = New("short\n123456789012345678901234567890");
        state.WrapWidth = 14;
        Assert.AreEqual((1, 30), Cursor(state));

        Up(state);
        Assert.AreEqual(1, Cursor(state).Line);
        Up(state);
        Assert.AreEqual(1, Cursor(state).Line);
        Up(state);
        Assert.AreEqual(0, Cursor(state).Line);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > handles setText resetting sticky column
    [TestMethod]
    public void ResetsTheStickyColumnWhenTheTextIsReplaced()
    {
        var state = New("1234567890\n\n1234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 8);
        Up(state);

        state.Apply(new SelectAll());
        state.Apply(new InsertText("abcdefghij\n\nabcdefghij", InsertKind.Paste));
        Assert.AreEqual((2, 10), Cursor(state));
        Up(state, 2);
        Assert.AreEqual((0, 10), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > sets preferredVisualCol when pressing right at end of prompt (last line)
    [TestMethod]
    public void PressingRightAtTheEndOfTheTextSetsThePreferredColumn()
    {
        var state = New("111111111x1111111111\n\n333333333_");
        Up(state, 2);
        state.Apply(new Move(MoveDirection.End));
        Assert.AreEqual((0, 20), Cursor(state));

        Down(state, 2);
        Assert.AreEqual((2, 10), Cursor(state));
        Right(state);
        Assert.AreEqual((2, 10), Cursor(state));
        Assert.AreEqual(10, state.PreferredColumn);

        Up(state, 2);
        Assert.AreEqual((0, 10), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > handles editor resizes when preferredVisualCol is on the same line
    [TestMethod]
    public void HandlesResizesWhenThePreferredColumnIsOnTheSameLine()
    {
        var state = New("12345678901234567890\n\n12345678901234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 15);
        Up(state, 2);
        Assert.AreEqual((0, 15), Cursor(state));

        state.WrapWidth = 11; // pi: render(12)
        Down(state, 2);
        Assert.AreEqual(4, Cursor(state).Col);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > handles editor resizes when preferredVisualCol is on a different line
    [TestMethod]
    public void HandlesResizesWhenThePreferredColumnIsOnADifferentLine()
    {
        var state = New("short\n12345678901234567890");
        state.Apply(new Move(MoveDirection.Home));
        Right(state, 15);
        Assert.AreEqual((1, 15), Cursor(state));

        Up(state);
        Assert.AreEqual((0, 5), Cursor(state));

        state.WrapWidth = 9; // pi: render(10)
        Down(state);
        Assert.AreEqual((1, 8), Cursor(state));
        Up(state);
        Assert.AreEqual((0, 5), Cursor(state));

        state.WrapWidth = 79; // pi: render(80)
        Down(state);
        Assert.AreEqual((1, 15), Cursor(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > rewrapped lines: target fits current visual column
    [TestMethod]
    public void RewrappedLinesTargetFitsTheCurrentVisualColumn()
    {
        var state = New("abcdefghijklmnopqr\n123456789012345678");
        PositionCursor(state, 0, 18);
        Assert.AreEqual((0, 18), Cursor(state));

        state.WrapWidth = 9; // pi: render(10)
        Down(state);
        Assert.AreEqual((1, 8), Cursor(state));

        state.WrapWidth = 79;
        Up(state);
        Assert.AreEqual((0, 8), Cursor(state));

        Down(state);
        Assert.AreEqual((1, 8), Cursor(state), "the rewrapped branch cleared the preferred column");
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Sticky column > rewrapped lines: target shorter than current visual column
    [TestMethod]
    public void RewrappedLinesTargetShorterThanTheCurrentVisualColumn()
    {
        var state = New("abcdefghijklmnopqr\n123456789012345678\nab");
        PositionCursor(state, 0, 18);
        Assert.AreEqual((0, 18), Cursor(state));

        state.WrapWidth = 9;
        Down(state);
        Assert.AreEqual((1, 8), Cursor(state));

        state.WrapWidth = 79;
        Down(state);
        Assert.AreEqual((2, 2), Cursor(state));

        Up(state);
        Assert.AreEqual((1, 8), Cursor(state), "moving up restores the remembered column");
    }

    // ---- not in pi ----

    [TestMethod]
    public void PageMovesKeepTheStickyColumnToo()
    {
        var state = New("0123456789\nab\n0123456789\ncd\n0123456789");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 6);
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 1));
        Assert.AreEqual((1, 2), Cursor(state));
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 1));
        Assert.AreEqual((2, 6), Cursor(state));
        state.Apply(new Move(MoveDirection.PageDown, PageSize: 4));
        Assert.AreEqual((4, 6), Cursor(state));
        state.Apply(new Move(MoveDirection.PageUp, PageSize: 4));
        Assert.AreEqual((0, 6), Cursor(state));
    }

    [TestMethod]
    public void AnEditThatDoesNotGoThroughApplyForgetsThePreferredColumn()
    {
        var state = New("abcdef\nxy\nlonger");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 4);
        Down(state);
        Assert.AreEqual(4, state.PreferredColumn);

        state.Document.Replace(TextRange.FromOffsets(0, 1), "A", state.Document.Version);
        Assert.IsNull(state.PreferredColumn);
    }

    [TestMethod]
    public void VerticalMovesAtTheTopAndBottomLeaveTheCaretAlone()
    {
        var state = New("one\ntwo");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 2);
        Up(state);
        Assert.AreEqual((0, 2), Cursor(state));
        Down(state, 3);
        Assert.AreEqual((1, 2), Cursor(state));
    }
}
