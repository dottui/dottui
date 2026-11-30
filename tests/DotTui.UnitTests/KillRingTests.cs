// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>The kill ring (a port of pi's <c>kill-ring.ts</c>) and the commands that fill and read it: <see cref="Kill"/>, <see cref="Yank"/>,
/// <see cref="YankPop"/>, and the line deletes <see cref="DeleteDirection.ToLineStart"/> and <see cref="DeleteDirection.ToLineEnd"/>.</summary>
[TestClass]
[TestCategory("acceptance:editor-kill-ring")]
public sealed class KillRingTests
{
    private static EditorState New(string text = "", KillRing? ring = null)
    {
        var state = new EditorState(new TextDocument()) { KillRing = ring ?? new KillRing() };
        SetText(state, text);
        return state;
    }

    // pi's setText: replaces the text, puts the caret at the end and breaks any kill or yank chain.
    private static void SetText(EditorState state, string text)
    {
        state.Apply(new SelectAll());
        state.Apply(new InsertText(text, InsertKind.Paste));
        state.Apply(new Move(MoveDirection.DocumentEnd));
    }

    private static string TextOf(EditorState state)
    {
        using var snapshot = state.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    private static void DoKill(EditorState state, DeleteDirection direction) => state.Apply(new Kill(direction));

    private static void CtrlW(EditorState state) => DoKill(state, DeleteDirection.WordBackward);

    private static void CtrlU(EditorState state) => DoKill(state, DeleteDirection.ToLineStart);

    private static void CtrlK(EditorState state) => DoKill(state, DeleteDirection.ToLineEnd);

    private static void AltD(EditorState state) => DoKill(state, DeleteDirection.WordForward);

    private static void DoYank(EditorState state) => state.Apply(new Yank());

    private static void AltY(EditorState state) => state.Apply(new YankPop());

    private static void Start(EditorState state) => state.Apply(new Move(MoveDirection.DocumentStart));

    private static void Right(EditorState state, int times)
    {
        for (var i = 0; i < times; i++) state.Apply(new Move(MoveDirection.Right));
    }

    // ---- KillRing ----

    // pi: packages/tui/src/kill-ring.ts > push
    [TestMethod]
    public void AddAppendsAnEntryAndCurrentIsTheMostRecent()
    {
        var ring = new KillRing();
        Assert.IsNull(ring.Current);
        ring.Add("one", prepend: false, accumulate: false);
        ring.Add("two", prepend: false, accumulate: false);
        Assert.AreEqual("two", ring.Current);
        Assert.AreEqual(2, ring.Count);
    }

    [TestMethod]
    public void AddIgnoresEmptyText()
    {
        var ring = new KillRing();
        ring.Add("", prepend: false, accumulate: false);
        Assert.AreEqual(0, ring.Count);
        Assert.IsNull(ring.Current);
    }

    [TestMethod]
    public void AccumulateMergesIntoTheLatestEntryAppendingOrPrepending()
    {
        var ring = new KillRing();
        ring.Add("mid", prepend: false, accumulate: false);
        ring.Add("-after", prepend: false, accumulate: true);
        ring.Add("before-", prepend: true, accumulate: true);
        Assert.AreEqual(1, ring.Count);
        Assert.AreEqual("before-mid-after", ring.Current);
    }

    [TestMethod]
    public void AccumulateOnAnEmptyRingStartsAnEntry()
    {
        var ring = new KillRing();
        ring.Add("x", prepend: true, accumulate: true);
        Assert.AreEqual("x", ring.Current);
        Assert.AreEqual(1, ring.Count);
    }

    [TestMethod]
    public void RotateMovesTheLatestEntryToTheFrontAndReturnsTheNewLatest()
    {
        var ring = new KillRing();
        foreach (var text in new[] { "first", "second", "third" }) ring.Add(text, prepend: false, accumulate: false);
        Assert.AreEqual("second", ring.Rotate());
        Assert.AreEqual("first", ring.Rotate());
        Assert.AreEqual("third", ring.Rotate());
        Assert.AreEqual(3, ring.Count);
    }

    [TestMethod]
    public void RotateOnASingleEntryOrAnEmptyRingChangesNothing()
    {
        var ring = new KillRing();
        Assert.IsNull(ring.Rotate());
        ring.Add("only", prepend: false, accumulate: false);
        Assert.AreEqual("only", ring.Rotate());
    }

    [TestMethod]
    public void TheRingKeepsAtMostCapacityEntriesDroppingTheOldest()
    {
        var ring = new KillRing();
        Assert.AreEqual(60, ring.Capacity);
        for (var i = 0; i < 65; i++) ring.Add($"entry{i}", prepend: false, accumulate: false);
        Assert.AreEqual(60, ring.Count);
        Assert.AreEqual("entry64", ring.Current);
        for (var i = 0; i < 59; i++) ring.Rotate();
        Assert.AreEqual("entry5", ring.Current, "the five oldest entries are gone.");

        var small = new KillRing { Capacity = 2 };
        foreach (var text in new[] { "a", "b", "c" }) small.Add(text, prepend: false, accumulate: false);
        Assert.AreEqual(2, small.Count);
        small.Add("d", prepend: false, accumulate: true);
        Assert.AreEqual("cd", small.Current, "accumulating never grows the ring.");
        Assert.AreEqual(2, small.Count);
    }

    [TestMethod]
    public void CapacityMustBePositive() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new KillRing { Capacity = 0 });

    // ---- editor: input.test.ts and editor.test.ts "Kill ring" ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+W saves deleted text to kill ring and Ctrl+Y yanks it
    [TestMethod]
    public void CtrlWSavesDeletedTextToKillRingAndCtrlYYanksIt()
    {
        var state = New("foo bar baz");
        CtrlW(state);
        Assert.AreEqual("foo bar ", TextOf(state));
        Start(state);
        DoYank(state);
        Assert.AreEqual("bazfoo bar ", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+W preserves ASCII punctuation boundaries
    [TestMethod]
    public void CtrlWPreservesAsciiPunctuationBoundaries()
    {
        var state = New("foo.bar");
        CtrlW(state);
        Assert.AreEqual("foo.", TextOf(state));
        SetText(state, "foo:bar");
        CtrlW(state);
        Assert.AreEqual("foo:", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+W handles Unicode word boundaries
    [TestMethod]
    public void CtrlWHandlesUnicodeWordBoundaries()
    {
        var state = New("你好世界。你好，世界");
        foreach (var expected in new[] { "你好世界。你好，", "你好世界。你好", "你好世界。", "你好世界", "你好", "" })
        {
            CtrlW(state);
            Assert.AreEqual(expected, TextOf(state));
        }
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+U saves deleted text to kill ring
    [TestMethod]
    public void CtrlUSavesDeletedTextToKillRing()
    {
        var state = New("hello world");
        Start(state);
        Right(state, 6);
        CtrlU(state);
        Assert.AreEqual("world", TextOf(state));
        DoYank(state);
        Assert.AreEqual("hello world", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+K saves deleted text to kill ring
    [TestMethod]
    public void CtrlKSavesDeletedTextToKillRing()
    {
        var state = New("hello world");
        Start(state);
        CtrlK(state);
        Assert.AreEqual("", TextOf(state));
        DoYank(state);
        Assert.AreEqual("hello world", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+Y does nothing when kill ring is empty
    [TestMethod]
    public void CtrlYDoesNothingWhenKillRingIsEmpty()
    {
        var state = New("test");
        var result = state.Apply(new Yank());
        Assert.AreEqual("test", TextOf(state));
        Assert.IsFalse(result.Handled);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Alt+Y cycles through kill ring after Ctrl+Y
    [TestMethod]
    public void AltYCyclesThroughKillRingAfterCtrlY()
    {
        var state = New("first");
        CtrlW(state);
        SetText(state, "second");
        CtrlW(state);
        SetText(state, "third");
        CtrlW(state);
        Assert.AreEqual("", TextOf(state));

        DoYank(state);
        Assert.AreEqual("third", TextOf(state));
        AltY(state);
        Assert.AreEqual("second", TextOf(state));
        AltY(state);
        Assert.AreEqual("first", TextOf(state));
        AltY(state);
        Assert.AreEqual("third", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Alt+Y does nothing if not preceded by yank
    [TestMethod]
    public void AltYDoesNothingIfNotPrecededByYank()
    {
        var state = New("test");
        CtrlW(state);
        SetText(state, "other");
        state.Apply(new InsertText("x"));
        Assert.AreEqual("otherx", TextOf(state));
        var result = state.Apply(new YankPop());
        Assert.AreEqual("otherx", TextOf(state));
        Assert.IsFalse(result.Handled);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Alt+Y does nothing if kill ring has ≤1 entry
    [TestMethod]
    public void AltYDoesNothingIfKillRingHasOneEntry()
    {
        var state = New("only");
        CtrlW(state);
        DoYank(state);
        Assert.AreEqual("only", TextOf(state));
        AltY(state);
        Assert.AreEqual("only", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > consecutive Ctrl+W accumulates into one kill ring entry
    [TestMethod]
    public void ConsecutiveCtrlWAccumulatesIntoOneKillRingEntry()
    {
        var state = New("one two three");
        CtrlW(state);
        CtrlW(state);
        CtrlW(state);
        Assert.AreEqual("", TextOf(state));
        Assert.AreEqual(1, state.KillRing.Count);
        DoYank(state);
        Assert.AreEqual("one two three", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+U accumulates multiline deletes including newlines
    [TestMethod]
    public void CtrlUAccumulatesMultilineDeletesIncludingNewlines()
    {
        var state = New("line1\nline2\nline3");
        foreach (var expected in new[] { "line1\nline2\n", "line1\nline2", "line1\n", "line1", "" })
        {
            CtrlU(state);
            Assert.AreEqual(expected, TextOf(state));
        }
        DoYank(state);
        Assert.AreEqual("line1\nline2\nline3", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > backward deletions prepend, forward deletions append during accumulation
    [TestMethod]
    public void BackwardDeletionsPrependForwardDeletionsAppendDuringAccumulation()
    {
        var state = New("prefix|suffix");
        Start(state);
        Right(state, 6);
        CtrlK(state);
        Assert.AreEqual("prefix", TextOf(state));
        DoYank(state);
        Assert.AreEqual("prefix|suffix", TextOf(state));

        state = New("prefix|suffix");
        Start(state);
        Right(state, 6);
        state.Apply(new Kill(DeleteDirection.Forward));
        state.Apply(new Kill(DeleteDirection.Forward));
        state.Apply(new Kill(DeleteDirection.Backward));
        Assert.AreEqual("prefiuffix", TextOf(state));
        Assert.AreEqual(1, state.KillRing.Count);
        Assert.AreEqual("x|s", state.KillRing.Current);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > non-delete actions break kill accumulation
    [TestMethod]
    public void NonDeleteActionsBreakKillAccumulation()
    {
        var state = New("foo bar baz");
        CtrlW(state);
        Assert.AreEqual("foo bar ", TextOf(state));
        state.Apply(new InsertText("x"));
        Assert.AreEqual("foo bar x", TextOf(state));
        CtrlW(state);
        Assert.AreEqual("foo bar ", TextOf(state));
        DoYank(state);
        Assert.AreEqual("foo bar x", TextOf(state));
        AltY(state);
        Assert.AreEqual("foo bar baz", TextOf(state));
    }

    [TestMethod]
    public void CaretMovementBreaksKillAccumulation()
    {
        var state = New("one two three");
        CtrlW(state);
        state.Apply(new Move(MoveDirection.Left));
        state.Apply(new Move(MoveDirection.Right));
        CtrlW(state);
        Assert.AreEqual(2, state.KillRing.Count);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > non-yank actions break Alt+Y chain
    [TestMethod]
    public void NonYankActionsBreakAltYChain()
    {
        var state = New("first");
        CtrlW(state);
        SetText(state, "second");
        CtrlW(state);
        DoYank(state);
        Assert.AreEqual("second", TextOf(state));
        state.Apply(new InsertText("x"));
        Assert.AreEqual("secondx", TextOf(state));
        AltY(state);
        Assert.AreEqual("secondx", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > kill ring rotation persists after cycling
    [TestMethod]
    public void KillRingRotationPersistsAfterCycling()
    {
        var state = New("first");
        CtrlW(state);
        SetText(state, "second");
        CtrlW(state);
        SetText(state, "third");
        CtrlW(state);
        DoYank(state);
        AltY(state);
        Assert.AreEqual("second", TextOf(state));
        state.Apply(new InsertText("x"));
        SetText(state, "");
        DoYank(state);
        Assert.AreEqual("second", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > consecutive deletions across lines coalesce into one entry
    [TestMethod]
    public void ConsecutiveDeletionsAcrossLinesCoalesceIntoOneEntry()
    {
        var state = New("1\n2\n3");
        foreach (var expected in new[] { "1\n2\n", "1\n2", "1\n", "1", "" })
        {
            CtrlW(state);
            Assert.AreEqual(expected, TextOf(state));
        }
        DoYank(state);
        Assert.AreEqual("1\n2\n3", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Ctrl+K at line end deletes newline and coalesces
    [TestMethod]
    public void CtrlKAtLineEndDeletesNewlineAndCoalesces()
    {
        var state = New("ab\ncd");
        state.Apply(new Move(MoveDirection.Up));
        state.Apply(new Move(MoveDirection.End));
        CtrlK(state);
        Assert.AreEqual("abcd", TextOf(state));
        CtrlK(state);
        Assert.AreEqual("ab", TextOf(state));
        DoYank(state);
        Assert.AreEqual("ab\ncd", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > handles yank in middle of text
    [TestMethod]
    public void HandlesYankInMiddleOfText()
    {
        var state = New("word");
        CtrlW(state);
        SetText(state, "hello world");
        Start(state);
        Right(state, 6);
        DoYank(state);
        Assert.AreEqual("hello wordworld", TextOf(state));
        Assert.AreEqual(10, state.Caret.Position.Offset);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > handles yank-pop in middle of text
    [TestMethod]
    public void HandlesYankPopInMiddleOfText()
    {
        var state = New("FIRST");
        CtrlW(state);
        SetText(state, "SECOND");
        CtrlW(state);
        SetText(state, "hello world");
        Start(state);
        Right(state, 6);
        DoYank(state);
        Assert.AreEqual("hello SECONDworld", TextOf(state));
        AltY(state);
        Assert.AreEqual("hello FIRSTworld", TextOf(state));
        Assert.AreEqual(11, state.Caret.Position.Offset);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > multiline yank and yank-pop in middle of text
    [TestMethod]
    public void MultilineYankAndYankPopInMiddleOfText()
    {
        var state = New("SINGLE");
        CtrlW(state);
        SetText(state, "A\nB");
        CtrlU(state);
        CtrlU(state);
        CtrlU(state);
        SetText(state, "hello world");
        Start(state);
        Right(state, 6);
        DoYank(state);
        Assert.AreEqual("hello A\nBworld", TextOf(state));
        AltY(state);
        Assert.AreEqual("hello SINGLEworld", TextOf(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Alt+D deletes word forward and saves to kill ring
    [TestMethod]
    public void AltDDeletesWordForwardAndSavesToKillRing()
    {
        var state = New("hello world test");
        Start(state);
        AltD(state);
        Assert.AreEqual(" world test", TextOf(state));
        AltD(state);
        Assert.AreEqual(" test", TextOf(state));
        DoYank(state);
        Assert.AreEqual("hello world test", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+D preserves ASCII punctuation boundaries
    [TestMethod]
    public void AltDPreservesAsciiPunctuationBoundaries()
    {
        var state = New("foo.bar baz");
        Start(state);
        AltD(state);
        Assert.AreEqual(".bar baz", TextOf(state));
        AltD(state);
        Assert.AreEqual("bar baz", TextOf(state));
        AltD(state);
        Assert.AreEqual(" baz", TextOf(state));
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+D handles Unicode word boundaries
    [TestMethod]
    public void AltDHandlesUnicodeWordBoundaries()
    {
        var state = New("你好世界。你好，世界");
        Start(state);
        foreach (var expected in new[] { "世界。你好，世界", "。你好，世界", "你好，世界", "，世界", "世界", "" })
        {
            AltD(state);
            Assert.AreEqual(expected, TextOf(state));
        }
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kill ring > Alt+D at end of line deletes newline
    [TestMethod]
    public void AltDAtEndOfLineDeletesNewline()
    {
        var state = New("line1\nline2");
        state.Apply(new Move(MoveDirection.Up));
        state.Apply(new Move(MoveDirection.End));
        AltD(state);
        Assert.AreEqual("line1line2", TextOf(state));
        DoYank(state);
        Assert.AreEqual("line1\nline2", TextOf(state));
    }

    // ---- DotTUI specifics ----

    [TestMethod]
    public void TheRingCanBeSharedBetweenEditors()
    {
        var ring = new KillRing();
        var one = New("alpha beta", ring);
        var two = New("", ring);
        CtrlW(one);
        DoYank(two);
        Assert.AreEqual("beta", TextOf(two));
    }

    [TestMethod]
    public void KillWithASelectionKillsTheSelection()
    {
        var state = New("hello world");
        state.Apply(new SetCaret(new TextCaret(new TextPosition(0))));
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        DoKill(state, DeleteDirection.WordForward);
        Assert.AreEqual("llo world", TextOf(state));
        Assert.AreEqual("he", state.KillRing.Current);
    }

    [TestMethod]
    public void KillAtADocumentEdgeDoesNothingAndKeepsTheChain()
    {
        var state = New("one two");
        CtrlW(state);
        Start(state);
        var result = state.Apply(new Kill(DeleteDirection.WordBackward));
        Assert.IsTrue(result.Handled, "an empty kill still counts as handled, like an empty Delete.");
        Assert.AreEqual(1, state.KillRing.Count);
        Assert.AreEqual("two", state.KillRing.Current);
    }

    [TestMethod]
    public void ReadOnlyEditorsNeitherKillNorYank()
    {
        var ring = new KillRing();
        ring.Add("kept", prepend: false, accumulate: false);
        var state = new EditorState(new TextDocument("text"), null) { ReadOnly = true, KillRing = ring };
        state.Apply(new Move(MoveDirection.DocumentEnd));
        Assert.IsFalse(state.Apply(new Kill(DeleteDirection.WordBackward)).Handled);
        Assert.IsFalse(state.Apply(new Yank()).Handled);
        Assert.AreEqual("text", TextOf(state));
        Assert.AreEqual("kept", ring.Current);
    }

    [TestMethod]
    public void DeleteToLineStartAndEndRemoveTextWithoutTouchingTheKillRing()
    {
        var state = New("abc\ndef");
        state.Apply(new Move(MoveDirection.Left));
        state.Apply(new Delete(DeleteDirection.ToLineStart));
        Assert.AreEqual("abc\nf", TextOf(state));
        state.Apply(new Delete(DeleteDirection.ToLineStart));
        Assert.AreEqual("abcf", TextOf(state), "at a line start the line break goes.");
        Assert.AreEqual(3, state.Caret.Position.Offset);
        state.Apply(new Delete(DeleteDirection.ToLineEnd));
        Assert.AreEqual("abc", TextOf(state));
        state.Apply(new Delete(DeleteDirection.ToLineEnd));
        Assert.AreEqual("abc", TextOf(state), "at the end of the document nothing is left to delete.");
        Assert.AreEqual(0, state.KillRing.Count);
    }

    [TestMethod]
    public void KillsAndYanksAreUndoable()
    {
        var state = New("hello world");
        CtrlW(state);
        Assert.AreEqual("hello ", TextOf(state));
        Start(state);
        DoYank(state);
        Assert.AreEqual("worldhello ", TextOf(state));
        state.Apply(new Undo());
        Assert.AreEqual("hello ", TextOf(state));
        state.Apply(new Undo());
        Assert.AreEqual("hello world", TextOf(state));
        state.Apply(new Redo());
        state.Apply(new Redo());
        Assert.AreEqual("worldhello ", TextOf(state));
    }

    [TestMethod]
    public void YankPopAfterAnOutsideEditDoesNothing()
    {
        var state = New("first");
        CtrlW(state);
        SetText(state, "second");
        CtrlW(state);
        DoYank(state);
        Assert.AreEqual("second", TextOf(state));
        state.Document.Replace(TextRange.FromOffsets(0, 0), "zz".AsSpan(), state.Document.Version);
        AltY(state);
        Assert.AreEqual("zzsecond", TextOf(state));
    }
}
