// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>Undo grouping: the per-word mode that ports pi's editor and input undo behaviour, and the timed mode that stays the default.</summary>
[TestClass]
[TestCategory("acceptance:editor-undo-coalescing")]
public sealed class UndoCoalescingTests
{
    private static EditorState PerWord(string text = "", TimeProvider? clock = null)
    {
        var state = new EditorState(new TextDocument(text), clock) { Coalescing = UndoCoalescing.PerWord };
        state.Apply(new Move(MoveDirection.DocumentEnd));
        return state;
    }

    private static void Type(EditorState state, string text)
    {
        foreach (var c in text) state.Apply(new InsertText(c.ToString()));
    }

    private static string TextOf(EditorState state)
    {
        using var snapshot = state.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    private static void Undo(EditorState state) => state.Apply(new Undo());

    private static void Right(EditorState state, int times)
    {
        for (var i = 0; i < times; i++) state.Apply(new Move(MoveDirection.Right));
    }

    [TestMethod]
    public void TheDefaultIsTimedGrouping()
    {
        Assert.AreEqual(UndoCoalescing.Timed, new EditorState(new TextDocument()).Coalescing);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > does nothing when undo stack is empty
    [TestMethod]
    public void DoesNothingWhenUndoStackIsEmpty()
    {
        var state = PerWord();
        var result = state.Apply(new Undo());
        Assert.IsFalse(result.Handled);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > coalesces consecutive word characters into one undo unit
    [TestMethod]
    public void CoalescesConsecutiveWordCharactersIntoOneUndoUnit()
    {
        var state = PerWord();
        Type(state, "hello world");
        Assert.AreEqual("hello world", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state), "the space starts a step that holds the next word.");
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes spaces one at a time
    [TestMethod]
    public void UndoesSpacesOneAtATime()
    {
        var state = PerWord();
        Type(state, "hello  ");
        Assert.AreEqual("hello  ", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello ", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state));
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes newlines and signals next word to capture state
    [TestMethod]
    public void UndoesNewlinesAndSignalsNextWordToCaptureState()
    {
        var state = PerWord();
        Type(state, "hello");
        state.Apply(new InsertText("\n"));
        Type(state, "world");
        Assert.AreEqual("hello\nworld", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello\n", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state));
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes backspace
    [TestMethod]
    public void UndoesBackspace()
    {
        var state = PerWord();
        Type(state, "hello");
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("hell", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state));
    }

    [TestMethod]
    public void EveryBackspaceIsItsOwnStep()
    {
        var state = PerWord("abc");
        state.Apply(new Delete(DeleteDirection.Backward));
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("a", TextOf(state));
        Undo(state);
        Assert.AreEqual("ab", TextOf(state));
        Undo(state);
        Assert.AreEqual("abc", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes forward delete
    [TestMethod]
    public void UndoesForwardDelete()
    {
        var state = PerWord();
        Type(state, "hello");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 1);
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual("hllo", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes Ctrl+W (delete word backward)
    [TestMethod]
    public void UndoesCtrlWDeleteWordBackward()
    {
        var state = PerWord();
        Type(state, "hello world");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Assert.AreEqual("hello ", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
    }

    [TestMethod]
    public void EachKillIsItsOwnStepEvenWhenTheyAccumulateInTheRing()
    {
        var state = PerWord("one two three");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        state.Apply(new Kill(DeleteDirection.WordBackward));
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Assert.AreEqual("", TextOf(state));
        Undo(state);
        Assert.AreEqual("one ", TextOf(state));
        Undo(state);
        Assert.AreEqual("one two ", TextOf(state));
        Undo(state);
        Assert.AreEqual("one two three", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes Ctrl+K (delete to line end)
    [TestMethod]
    public void UndoesCtrlKDeleteToLineEnd()
    {
        var state = PerWord();
        Type(state, "hello world");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 6);
        state.Apply(new Kill(DeleteDirection.ToLineEnd));
        Assert.AreEqual("hello ", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
        state.Apply(new InsertText("|"));
        Assert.AreEqual("hello |world", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes Ctrl+U (delete to line start)
    [TestMethod]
    public void UndoesCtrlUDeleteToLineStart()
    {
        var state = PerWord();
        Type(state, "hello world");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 6);
        state.Apply(new Kill(DeleteDirection.ToLineStart));
        Assert.AreEqual("world", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes yank
    [TestMethod]
    public void UndoesYank()
    {
        var state = PerWord();
        Type(state, "hello ");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        state.Apply(new Yank());
        Assert.AreEqual("hello ", TextOf(state));
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    [TestMethod]
    public void YankPopIsOneStep()
    {
        var state = PerWord("first");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Type(state, "second");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        state.Apply(new Yank());
        state.Apply(new YankPop());
        Assert.AreEqual("first", TextOf(state));
        Undo(state);
        Assert.AreEqual("second", TextOf(state));
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes single-line paste atomically
    [TestMethod]
    public void UndoesSingleLinePasteAtomically()
    {
        var state = PerWord("hello world");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 5);
        state.Apply(new InsertText("beep boop", InsertKind.Paste));
        Assert.AreEqual("hellobeep boop world", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
        state.Apply(new InsertText("|"));
        Assert.AreEqual("hello| world", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes multi-line paste atomically
    [TestMethod]
    public void UndoesMultiLinePasteAtomically()
    {
        var state = PerWord("hello world");
        state.Apply(new Move(MoveDirection.DocumentStart));
        Right(state, 5);
        state.Apply(new InsertText("line1\nline2\nline3", InsertKind.Paste));
        Assert.AreEqual("helloline1\nline2\nline3 world", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
        state.Apply(new InsertText("|"));
        Assert.AreEqual("hello| world", TextOf(state));
    }

    [TestMethod]
    public void TypedTextOverASelectionIsOneStepAndTheNextWordStartsAnother()
    {
        var state = PerWord("abc def");
        state.Apply(new SelectAll());
        state.Apply(new InsertText("x"));
        Type(state, "yz");
        Assert.AreEqual("xyz", TextOf(state));
        Undo(state);
        Assert.AreEqual("x", TextOf(state));
        Undo(state);
        Assert.AreEqual("abc def", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > cursor movement starts new undo unit
    [TestMethod]
    public void CursorMovementStartsNewUndoUnit()
    {
        var state = PerWord();
        Type(state, "hello world");
        for (var i = 0; i < 5; i++) state.Apply(new Move(MoveDirection.Left));
        Type(state, "lol");
        Assert.AreEqual("hello lolworld", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
        state.Apply(new InsertText("|"));
        Assert.AreEqual("hello |world", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > cursor movement starts new undo unit
    [TestMethod]
    public void MovingAwayAndBackStillStartsANewUnit()
    {
        var state = PerWord();
        Type(state, "abc");
        state.Apply(new Move(MoveDirection.Home));
        state.Apply(new Move(MoveDirection.End));
        Type(state, "de");
        Assert.AreEqual("abcde", TextOf(state));
        Undo(state);
        Assert.AreEqual("abc", TextOf(state));
        Undo(state);
        Assert.AreEqual("", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > no-op delete operations do not push undo snapshots
    [TestMethod]
    public void NoOpDeleteOperationsDoNotPushUndoSnapshots()
    {
        var state = PerWord();
        Type(state, "hello");
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Assert.AreEqual("", TextOf(state));
        state.Apply(new Kill(DeleteDirection.WordBackward));
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Undo(state);
        Assert.AreEqual("hello", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes Alt+D (delete word forward)
    [TestMethod]
    public void UndoesAltDDeleteWordForward()
    {
        var state = PerWord("hello world");
        state.Apply(new Move(MoveDirection.DocumentStart));
        state.Apply(new Kill(DeleteDirection.WordForward));
        Assert.AreEqual(" world", TextOf(state));
        Undo(state);
        Assert.AreEqual("hello world", TextOf(state));
    }

    [TestMethod]
    public void RedoReplaysTheGroupedWord()
    {
        var state = PerWord();
        Type(state, "hello world");
        Undo(state);
        Undo(state);
        Assert.AreEqual("", TextOf(state));
        state.Apply(new Redo());
        Assert.AreEqual("hello", TextOf(state));
        state.Apply(new Redo());
        Assert.AreEqual("hello world", TextOf(state));
    }

    [TestMethod]
    public void PerWordGroupingIgnoresTheClock()
    {
        var clock = new ManualTimeProvider();
        var state = PerWord(clock: clock);
        foreach (var c in "slow")
        {
            state.Apply(new InsertText(c.ToString()));
            clock.Advance(TimeSpan.FromSeconds(5));
        }
        Assert.AreEqual(1, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void TypingAfterAnUndoStartsAFreshStep()
    {
        var state = PerWord();
        Type(state, "ab");
        Undo(state);
        Type(state, "cd");
        Undo(state);
        Assert.AreEqual("", TextOf(state));
        Assert.AreEqual(0, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void TimedGroupingStillGroupsWordsAndWhitespaceWithinTheTimeout()
    {
        var clock = new ManualTimeProvider();
        var state = new EditorState(new TextDocument(), clock);
        foreach (var c in "hello world") state.Apply(new InsertText(c.ToString()));
        Assert.AreEqual(1, state.UndoHistory.UndoCount, "the timed mode does not split at whitespace.");
        state.Apply(new Undo());
        Assert.AreEqual("", TextOf(state));
    }

    [TestMethod]
    public void TimedGroupingStillGroupsBackspaces()
    {
        var clock = new ManualTimeProvider();
        var state = new EditorState(new TextDocument("abc"), clock);
        state.Apply(new Move(MoveDirection.DocumentEnd));
        state.Apply(new Delete(DeleteDirection.Backward));
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual(1, state.UndoHistory.UndoCount);
    }
}
