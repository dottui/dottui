// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>Atomic ranges: spans of text (a paste marker, say) that the caret skips over and that a delete removes whole. Ports the generic half of pi's
/// "Paste marker atomic behavior" tests; the marker text format stays with the application.</summary>
[TestClass]
[TestCategory("acceptance:editor-atomic-ranges")]
public sealed class AtomicRangeTests
{
    private const string Marker = "[paste #1 +20 lines]";

    private static EditorState New(string text, UndoCoalescing coalescing = UndoCoalescing.Timed) =>
        new(new TextDocument(text)) { Coalescing = coalescing };

    // "A[paste #1 +20 lines]B" with the marker atomic and the caret at the end.
    private static (EditorState State, AtomicRange Marker) WithMarker(UndoCoalescing coalescing = UndoCoalescing.Timed)
    {
        var state = New("A" + Marker + "B", coalescing);
        var range = state.AtomicRanges.Add(TextRange.FromOffsets(1, 1 + Marker.Length), tag: "paste1");
        state.Apply(new Move(MoveDirection.DocumentEnd));
        return (state, range);
    }

    private static string TextOf(EditorState state)
    {
        using var snapshot = state.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    private static int Caret(EditorState state) => state.Caret.Position.Offset;

    private static void Move(EditorState state, MoveDirection direction, int times = 1)
    {
        for (var i = 0; i < times; i++) state.Apply(new Move(direction));
    }

    private static void Place(EditorState state, int offset) => state.Apply(new SetCaret(new TextCaret(new TextPosition(offset))));

    // ---- caret movement ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > treats paste marker as single unit for right arrow
    [TestMethod]
    public void TreatsMarkerAsSingleUnitForRightArrow()
    {
        var (state, _) = WithMarker();
        Move(state, MoveDirection.DocumentStart);
        Move(state, MoveDirection.Right);
        Assert.AreEqual(1, Caret(state));
        Move(state, MoveDirection.Right);
        Assert.AreEqual(1 + Marker.Length, Caret(state));
        Move(state, MoveDirection.Right);
        Assert.AreEqual(2 + Marker.Length, Caret(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > treats paste marker as single unit for left arrow
    [TestMethod]
    public void TreatsMarkerAsSingleUnitForLeftArrow()
    {
        var (state, _) = WithMarker();
        Move(state, MoveDirection.Left);
        Assert.AreEqual(1 + Marker.Length, Caret(state));
        Move(state, MoveDirection.Left);
        Assert.AreEqual(1, Caret(state));
        Move(state, MoveDirection.Left);
        Assert.AreEqual(0, Caret(state));
    }

    [TestMethod]
    public void ShiftArrowSelectsTheWholeMarker()
    {
        var (state, _) = WithMarker();
        Place(state, 1);
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), state.Selection!.Value.Range);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > handles multiple paste markers in same line
    [TestMethod]
    public void HandlesMultipleMarkersInSameLine()
    {
        var second = "[paste #2 +30 lines]";
        var state = New(Marker + " " + second);
        state.AtomicRanges.Add(TextRange.FromOffsets(0, Marker.Length));
        state.AtomicRanges.Add(TextRange.FromOffsets(Marker.Length + 1, Marker.Length + 1 + second.Length));
        Move(state, MoveDirection.Right);
        Assert.AreEqual(Marker.Length, Caret(state));
        Move(state, MoveDirection.Right);
        Assert.AreEqual(Marker.Length + 1, Caret(state));
        Move(state, MoveDirection.Right);
        Assert.AreEqual(Marker.Length + 1 + second.Length, Caret(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > does not treat manually typed marker-like text as atomic (no valid paste ID)
    [TestMethod]
    public void DoesNotTreatMarkerLikeTextAsAtomicWithoutARange()
    {
        var state = New("");
        state.Apply(new InsertText("[paste #99 +5 lines]"));
        Move(state, MoveDirection.DocumentStart);
        Move(state, MoveDirection.Right);
        Assert.AreEqual(1, Caret(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > treats paste marker as single unit for word movement
    [TestMethod]
    public void TreatsMarkerAsSingleUnitForWordMovement()
    {
        var state = New("X " + Marker + " Y");
        state.AtomicRanges.Add(TextRange.FromOffsets(2, 2 + Marker.Length));
        Move(state, MoveDirection.WordRight);
        Assert.AreEqual(1, Caret(state));
        Move(state, MoveDirection.WordRight);
        Assert.AreEqual(2 + Marker.Length, Caret(state));
        Move(state, MoveDirection.WordRight);
        Assert.AreEqual(4 + Marker.Length, Caret(state));
        Move(state, MoveDirection.WordLeft);
        Assert.AreEqual(3 + Marker.Length, Caret(state));
        Move(state, MoveDirection.WordLeft);
        Assert.AreEqual(2, Caret(state), "the marker is skipped as one unit, whitespace first.");
        Move(state, MoveDirection.WordLeft);
        Assert.AreEqual(0, Caret(state));
    }

    private static EditorState WordMarkerText(out string text)
    {
        text = "hello " + Marker.Replace("20", "5") + " world";
        var state = New(text);
        state.AtomicRanges.Add(TextRange.FromOffsets(6, 6 + "[paste #1 +5 lines]".Length));
        return state;
    }

    // pi: packages/tui/test/word-navigation.test.ts > atomic segments > backward skips word then stops before atomic marker
    [TestMethod]
    public void BackwardSkipsWordThenStopsBeforeAtomicMarker()
    {
        var state = WordMarkerText(out var text);
        Move(state, MoveDirection.DocumentEnd);
        Move(state, MoveDirection.WordLeft);
        Assert.AreEqual(26, Caret(state));
        Assert.AreEqual("world", text[26..]);
    }

    // pi: packages/tui/test/word-navigation.test.ts > atomic segments > backward skips whitespace then atomic marker as one unit
    [TestMethod]
    public void BackwardSkipsWhitespaceThenAtomicMarkerAsOneUnit()
    {
        var state = WordMarkerText(out _);
        Place(state, 26);
        Move(state, MoveDirection.WordLeft);
        Assert.AreEqual(6, Caret(state));
    }

    // pi: packages/tui/test/word-navigation.test.ts > atomic segments > forward skips atomic marker as one unit
    [TestMethod]
    public void ForwardSkipsAtomicMarkerAsOneUnit()
    {
        var state = WordMarkerText(out _);
        Place(state, 6);
        Move(state, MoveDirection.WordRight);
        Assert.AreEqual(6 + "[paste #1 +5 lines]".Length, Caret(state));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > snaps to the paste marker start when navigating down into it
    [TestMethod]
    public void SnapsToTheMarkerStartWhenNavigatingDownIntoIt()
    {
        var state = New("12345678901234567890\n\nhello " + Marker);
        var start = "12345678901234567890\n\nhello ".Length;
        state.AtomicRanges.Add(TextRange.FromOffsets(start, start + Marker.Length));
        Place(state, 10);
        Move(state, MoveDirection.Down);
        Assert.AreEqual(21, Caret(state));
        Move(state, MoveDirection.Down);
        Assert.AreEqual(start, Caret(state), "column 10 is inside the marker, which starts at column 6.");
        Move(state, MoveDirection.Up);
        Move(state, MoveDirection.Up);
        Assert.AreEqual(10, Caret(state), "the preferred column survives the snap.");
    }

    // ---- deleting ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > treats paste marker as single unit for backspace
    [TestMethod]
    public void TreatsMarkerAsSingleUnitForBackspace()
    {
        var (state, range) = WithMarker();
        Place(state, 1 + Marker.Length);
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("AB", TextOf(state));
        Assert.AreEqual(1, Caret(state));
        Assert.IsFalse(range.IsActive);
        Assert.AreEqual(0, state.AtomicRanges.Ranges.Count);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > treats paste marker as single unit for forward delete
    [TestMethod]
    public void TreatsMarkerAsSingleUnitForForwardDelete()
    {
        var (state, _) = WithMarker();
        Place(state, 1);
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual("AB", TextOf(state));
        Assert.AreEqual(1, Caret(state));
    }

    [TestMethod]
    public void WordDeletesAndLineKillsTakeTheWholeMarker()
    {
        var (state, _) = WithMarker();
        Place(state, 1 + Marker.Length);
        state.Apply(new Kill(DeleteDirection.WordBackward));
        Assert.AreEqual("AB", TextOf(state));
        Assert.AreEqual(Marker, state.KillRing.Current);

        (state, _) = WithMarker();
        Place(state, 1);
        state.Apply(new Kill(DeleteDirection.WordForward));
        Assert.AreEqual("AB", TextOf(state));

        (state, _) = WithMarker();
        Place(state, 5);
        state.Apply(new Kill(DeleteDirection.ToLineEnd));
        Assert.AreEqual("A", TextOf(state), "a kill that ends inside the marker takes all of it, and the text after it.");
        Assert.AreEqual(Marker + "B", state.KillRing.Current);
    }

    [TestMethod]
    public void AKillThatStartsInsideAMarkerTakesAllOfIt()
    {
        var (state, _) = WithMarker();
        Place(state, 5);
        state.Apply(new Kill(DeleteDirection.ToLineStart));
        Assert.AreEqual("B", TextOf(state));
        Assert.AreEqual("A" + Marker, state.KillRing.Current);
    }

    [TestMethod]
    public void DeletingNextToAMarkerLeavesItAlone()
    {
        var (state, range) = WithMarker();
        Place(state, 1);
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual(Marker + "B", TextOf(state));
        Assert.IsTrue(range.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(0, Marker.Length), range.Range, "the range moved left with the text.");
        Place(state, Marker.Length);
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual(Marker, TextOf(state));
        Assert.IsTrue(range.IsActive);
    }

    // ---- ranges follow the text ----

    [TestMethod]
    public void RangesShiftWithEditsBeforeThem()
    {
        var (state, range) = WithMarker();
        Place(state, 0);
        state.Apply(new InsertText("xyz"));
        Assert.AreEqual(TextRange.FromOffsets(4, 4 + Marker.Length), range.Range);
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual(TextRange.FromOffsets(3, 3 + Marker.Length), range.Range);
    }

    [TestMethod]
    public void TypingAtEitherEdgeLeavesTheRangeIntact()
    {
        var (state, range) = WithMarker();
        Place(state, 1 + Marker.Length);
        state.Apply(new InsertText("!"));
        Assert.IsTrue(range.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), range.Range);
        Place(state, 1);
        state.Apply(new InsertText("?"));
        Assert.IsTrue(range.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(2, 2 + Marker.Length), range.Range, "text inserted at the start pushes the range right.");
    }

    [TestMethod]
    public void AnEditInsideTheRangeRemovesIt()
    {
        var (state, range) = WithMarker();
        Place(state, 5);
        state.Apply(new InsertText("x"));
        Assert.IsFalse(range.IsActive);
        Assert.AreEqual(0, state.AtomicRanges.Ranges.Count);
        Assert.AreEqual("A[pasxte #1 +20 lines]B", TextOf(state));
    }

    [TestMethod]
    public void ASelectionDeleteOrReplacementThatTouchesTheRangeRemovesIt()
    {
        var (state, range) = WithMarker();
        Place(state, 0);
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        state.Apply(new Move(MoveDirection.Right, ExtendSelection: true));
        Assert.AreEqual(TextRange.FromOffsets(0, 1 + Marker.Length), state.Selection!.Value.Range);
        state.Apply(new Delete(DeleteDirection.Selection));
        Assert.AreEqual("B", TextOf(state));
        Assert.IsFalse(range.IsActive);

        (state, range) = WithMarker();
        state.Apply(new ReplaceRanges([new TextEdit(TextRange.FromOffsets(2, 4), "ZZ")]));
        Assert.IsFalse(range.IsActive);
    }

    [TestMethod]
    public void ReplaceRangesShiftsAndRemovesRangesPerEdit()
    {
        var state = New("aa [one] bb [two] cc");
        var one = state.AtomicRanges.Add(TextRange.FromOffsets(3, 8));
        var two = state.AtomicRanges.Add(TextRange.FromOffsets(12, 17));
        state.Apply(new ReplaceRanges([new TextEdit(TextRange.FromOffsets(0, 2), "xxxx"), new TextEdit(TextRange.FromOffsets(9, 11), "y")]));
        Assert.AreEqual("xxxx [one] y [two] cc", TextOf(state));
        Assert.AreEqual(TextRange.FromOffsets(5, 10), one.Range);
        Assert.AreEqual(TextRange.FromOffsets(13, 18), two.Range);
    }

    [TestMethod]
    public void RangesAreOrderedAndEnumerable()
    {
        var state = New("0123456789");
        var late = state.AtomicRanges.Add(TextRange.FromOffsets(6, 8), tag: "late");
        var early = state.AtomicRanges.Add(TextRange.FromOffsets(1, 3), tag: "early");
        CollectionAssert.AreEqual(new[] { early, late }, state.AtomicRanges.Ranges.ToArray());
        Assert.AreEqual("early", early.Tag);
    }

    [TestMethod]
    public void AddRejectsEmptyOverlappingOutOfBoundsAndMisalignedRanges()
    {
        var state = New("0123456789e\u0301");
        state.AtomicRanges.Add(TextRange.FromOffsets(2, 5));
        Assert.ThrowsExactly<ArgumentException>(() => state.AtomicRanges.Add(TextRange.FromOffsets(3, 3)));
        Assert.ThrowsExactly<ArgumentException>(() => state.AtomicRanges.Add(TextRange.FromOffsets(4, 7)));
        Assert.ThrowsExactly<ArgumentException>(() => state.AtomicRanges.Add(TextRange.FromOffsets(0, 3)));
        Assert.ThrowsExactly<ArgumentException>(() => state.AtomicRanges.Add(TextRange.FromOffsets(8, 30)));
        Assert.ThrowsExactly<ArgumentException>(() => state.AtomicRanges.Add(TextRange.FromOffsets(10, 11)), "the range ends inside the grapheme e + combining acute.");
        state.AtomicRanges.Add(TextRange.FromOffsets(5, 7), tag: "adjacent is fine");
    }

    [TestMethod]
    public void RemoveStopsTheRangeBeingAtomic()
    {
        var (state, range) = WithMarker();
        Assert.IsTrue(state.AtomicRanges.Remove(range));
        Assert.IsFalse(range.IsActive);
        Assert.IsFalse(state.AtomicRanges.Remove(range));
        Move(state, MoveDirection.DocumentStart);
        Move(state, MoveDirection.Right, 2);
        Assert.AreEqual(2, Caret(state));
    }

    // ---- undo and redo ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > undo restores marker after backspace deletion
    [TestMethod]
    public void UndoRestoresMarkerAfterBackspaceDeletion()
    {
        var (state, range) = WithMarker();
        var before = TextOf(state);
        Place(state, 1 + Marker.Length);
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("AB", TextOf(state));
        state.Apply(new Undo());
        Assert.AreEqual(before, TextOf(state));
        Assert.IsTrue(range.IsActive, "the same range comes back, with its tag.");
        Assert.AreEqual(1, state.AtomicRanges.Ranges.Count);
        Assert.AreSame(range, state.AtomicRanges.Ranges[0]);
        Assert.AreEqual("paste1", range.Tag);
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), range.Range);
        state.Apply(new Redo());
        Assert.AreEqual("AB", TextOf(state));
        Assert.IsFalse(range.IsActive);
        state.Apply(new Undo());
        Assert.IsTrue(range.IsActive);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Paste marker atomic behavior > undo after deleting the first of two paste markers restores both registry entries
    [TestMethod]
    public void UndoAfterDeletingTheFirstOfTwoMarkersRestoresBoth()
    {
        var second = "[paste #2 +30 lines]";
        var state = New(Marker + second);
        var one = state.AtomicRanges.Add(TextRange.FromOffsets(0, Marker.Length), tag: 1);
        var two = state.AtomicRanges.Add(TextRange.FromOffsets(Marker.Length, Marker.Length + second.Length), tag: 2);
        Place(state, 0);
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual(second, TextOf(state));
        Assert.AreEqual(TextRange.FromOffsets(0, second.Length), two.Range);
        state.Apply(new Undo());
        Assert.AreEqual(Marker + second, TextOf(state));
        CollectionAssert.AreEqual(new[] { one, two }, state.AtomicRanges.Ranges.ToArray());
        Assert.AreEqual(TextRange.FromOffsets(0, Marker.Length), one.Range);
        Assert.AreEqual(TextRange.FromOffsets(Marker.Length, Marker.Length + second.Length), two.Range);
    }

    [TestMethod]
    public void UndoOfAnInsertDropsARangeAddedOverItAndRedoBringsItBack()
    {
        var state = New("ab");
        Place(state, 1);
        state.Apply(new InsertText(Marker, InsertKind.Paste));
        var range = state.AtomicRanges.Add(TextRange.FromOffsets(1, 1 + Marker.Length), tag: "paste");
        state.Apply(new Undo());
        Assert.AreEqual("ab", TextOf(state));
        Assert.IsFalse(range.IsActive);
        state.Apply(new Redo());
        Assert.AreEqual("a" + Marker + "b", TextOf(state));
        Assert.IsTrue(range.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), range.Range);
    }

    [TestMethod]
    public void UndoShiftsLiveRangesBack()
    {
        var (state, range) = WithMarker();
        Place(state, 0);
        state.Apply(new InsertText("xyz", InsertKind.Paste));
        Assert.AreEqual(TextRange.FromOffsets(4, 4 + Marker.Length), range.Range);
        state.Apply(new Undo());
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), range.Range);
        state.Apply(new Redo());
        Assert.AreEqual(TextRange.FromOffsets(4, 4 + Marker.Length), range.Range);
    }

    [TestMethod]
    public void GroupedDeletesRestoreTheMarkerOnOneUndo()
    {
        var (state, range) = WithMarker(UndoCoalescing.Timed);
        Place(state, 1 + Marker.Length);
        state.Apply(new Delete(DeleteDirection.Backward));
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("B", TextOf(state));
        Assert.AreEqual(1, state.UndoHistory.UndoCount, "both Backspaces are one timed step.");
        state.Apply(new Undo());
        Assert.AreEqual("A" + Marker + "B", TextOf(state));
        Assert.IsTrue(range.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(1, 1 + Marker.Length), range.Range);
    }

    [TestMethod]
    public void ReplaceRangesUndoRestoresRemovedRanges()
    {
        var state = New("aa [one] bb [two] cc");
        var one = state.AtomicRanges.Add(TextRange.FromOffsets(3, 8));
        var two = state.AtomicRanges.Add(TextRange.FromOffsets(12, 17));
        state.Apply(new ReplaceRanges([new TextEdit(TextRange.FromOffsets(2, 9), "-"), new TextEdit(TextRange.FromOffsets(18, 20), "Z")]));
        Assert.AreEqual("aa-bb [two] Z", TextOf(state));
        Assert.AreEqual(TextRange.FromOffsets(6, 11), two.Range);
        Assert.IsFalse(one.IsActive);
        state.Apply(new Undo());
        Assert.AreEqual("aa [one] bb [two] cc", TextOf(state));
        Assert.IsTrue(one.IsActive);
        Assert.AreEqual(TextRange.FromOffsets(3, 8), one.Range);
        Assert.AreEqual(TextRange.FromOffsets(12, 17), two.Range);
    }
}
