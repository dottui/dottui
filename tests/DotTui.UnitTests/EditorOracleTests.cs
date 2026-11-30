// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:editor-oracle")]
public sealed class UndoTransactionTests
{
    [TestMethod]
    public void ContiguousTypingWithinSevenHundredFiftyMillisecondsGroupsIntoOneTransaction()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("a"));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        state.Apply(new InsertText("b"));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        state.Apply(new InsertText("c"));

        Assert.AreEqual("abc", doc.GetText());
        Assert.AreEqual(1, state.UndoHistory.UndoCount);

        state.Apply(new Undo());
        Assert.AreEqual(string.Empty, doc.GetText());
    }

    [TestMethod]
    public void A750MillisecondGapBetweenEditsStartsANewTransaction()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("a"));
        clock.Advance(TimeSpan.FromMilliseconds(750));
        state.Apply(new InsertText("b"));

        Assert.AreEqual(2, state.UndoHistory.UndoCount);
        state.Apply(new Undo());
        Assert.AreEqual("a", doc.GetText());
        state.Apply(new Undo());
        Assert.AreEqual(string.Empty, doc.GetText());
    }

    [TestMethod]
    public void MovingTheCaretBetweenEditsBreaksGrouping()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument("xy");
        var state = new EditorState(doc, clock);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(0))));

        state.Apply(new InsertText("a"));
        state.Apply(new Move(MoveDirection.Right));
        state.Apply(new InsertText("b"));

        Assert.AreEqual(2, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void TypingThenDeletingAreDifferentTransactionKindsAndDoNotMerge()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("a"));
        state.Apply(new Delete(DeleteDirection.Backward));

        Assert.AreEqual(2, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void ContiguousBackwardDeletionsGroupIntoOneTransaction()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument("abc");
        var state = new EditorState(doc, clock);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(3))));

        state.Apply(new Delete(DeleteDirection.Backward));
        state.Apply(new Delete(DeleteDirection.Backward));

        Assert.AreEqual("a", doc.GetText());
        Assert.AreEqual(1, state.UndoHistory.UndoCount);
        state.Apply(new Undo());
        Assert.AreEqual("abc", doc.GetText());
    }

    [TestMethod]
    public void ChangingDeletionDirectionBreaksGrouping()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument("abcdef");
        var state = new EditorState(doc, clock);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(3))));

        state.Apply(new Delete(DeleteDirection.Backward));
        state.Apply(new Delete(DeleteDirection.Forward));

        Assert.AreEqual("abef", doc.GetText());
        Assert.AreEqual(2, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void PasteIsAlwaysItsOwnTransactionAndNeverMergesWithAdjacentTyping()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("a"));
        state.Apply(new InsertText("bcdef", InsertKind.Paste));
        state.Apply(new InsertText("g"));

        Assert.AreEqual("abcdefg", doc.GetText());
        Assert.AreEqual(3, state.UndoHistory.UndoCount);
    }

    [TestMethod]
    public void RedoStackIsClearedByANewEditAfterUndo()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("a"));
        state.Apply(new Undo());
        Assert.AreEqual(1, state.UndoHistory.RedoCount);

        state.Apply(new InsertText("b"));
        Assert.AreEqual(0, state.UndoHistory.RedoCount);

        var redoResult = state.Apply(new Redo());
        Assert.IsFalse(redoResult.Handled);
        Assert.AreEqual("b", doc.GetText());
    }

    [TestMethod]
    public void UndoRestoresTheCaretAndSelectionFromBeforeTheEdit()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument("hello");
        var state = new EditorState(doc, clock);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(2))));
        state.Apply(new SetCaret(new TextCaret(new TextPosition(4)), ExtendSelection: true));

        state.Apply(new Delete(DeleteDirection.Selection));
        Assert.AreEqual("heo", doc.GetText());

        state.Apply(new Undo());
        Assert.AreEqual("hello", doc.GetText());
        Assert.AreEqual(new TextPosition(4), state.Caret.Position);
        Assert.IsNotNull(state.Selection);
        Assert.AreEqual(TextRange.FromOffsets(2, 4), state.Selection!.Value.Range);
    }

    [TestMethod]
    public void RedoReappliesTheEditAndRestoresTheCaretFromAfterIt()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);

        state.Apply(new InsertText("hi"));
        state.Apply(new Undo());
        Assert.AreEqual(string.Empty, doc.GetText());

        state.Apply(new Redo());
        Assert.AreEqual("hi", doc.GetText());
        Assert.AreEqual(new TextPosition(2), state.Caret.Position);
    }

    [TestMethod]
    public void EvictsOldestCompleteTransactionsOnceRetainedBytesExceedMaxUndoBytes()
    {
        var clock = new ManualTimeProvider();
        var history = new UndoHistory(clock, maxUndoBytes: 20);
        for (var i = 0; i < 10; i++)
            history.Record(new TextEditRecord(i, string.Empty, "ab"), EditGroupKind.Atomic, default, null, default, null);

        Assert.AreEqual(5, history.UndoCount);
        Assert.AreEqual(20, history.RetainedBytes);
    }

    [TestMethod]
    public void NeverEvictsTheOnlyOpenTransactionEvenIfItAloneExceedsMaxUndoBytes()
    {
        var clock = new ManualTimeProvider();
        var history = new UndoHistory(clock, maxUndoBytes: 1);
        history.Record(new TextEditRecord(0, string.Empty, "hello world"), EditGroupKind.Atomic, default, null, default, null);

        Assert.AreEqual(1, history.UndoCount);
        Assert.IsTrue(history.RetainedBytes > 1);
    }

    [TestMethod]
    public void RetainedBytesDropsDiscardedRedoTransactionsWhenANewEditIsRecorded()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);
        state.Apply(new InsertText("abcd"));
        state.Apply(new Undo());
        Assert.AreEqual(8, state.UndoHistory.RetainedBytes);

        state.Apply(new InsertText("z"));

        Assert.AreEqual(0, state.UndoHistory.RedoCount);
        Assert.AreEqual(2, state.UndoHistory.RetainedBytes);
    }

    [TestMethod]
    public void UndoAndRedoOfACombiningMarkTypedSeparatelyDoNotThrow()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument();
        var state = new EditorState(doc, clock);
        state.Apply(new InsertText("e"));
        state.Apply(new InsertText("\u0301"));
        clock.Advance(TimeSpan.FromSeconds(1));
        state.Apply(new InsertText("x"));
        Assert.AreEqual("e\u0301x", doc.GetText());

        // Offset 1 sits inside the e+U+0301 cluster, so a grapheme-validated replay would throw here.
        state.Apply(new Undo());
        state.Apply(new Undo());
        Assert.AreEqual(string.Empty, doc.GetText());
        Assert.AreEqual(0, state.UndoHistory.UndoCount);
        Assert.AreEqual(2, state.UndoHistory.RedoCount);

        state.Apply(new Redo());
        Assert.AreEqual("e\u0301", doc.GetText());
        state.Apply(new Redo());
        Assert.AreEqual("e\u0301x", doc.GetText());
    }

    [TestMethod]
    public void BackspaceAndDeleteRemoveCompleteEmojiGraphemesAndUndoRestoresThem()
    {
        using var doc = new TextDocument("A👩‍💻Z");
        var state = new EditorState(doc);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(1))));
        state.Apply(new Delete(DeleteDirection.Forward));
        Assert.AreEqual("AZ", doc.GetText());

        state.Apply(new Undo());
        Assert.AreEqual("A👩‍💻Z", doc.GetText());
        state.Apply(new SetCaret(new TextCaret(new TextPosition(1 + "👩‍💻".Length))));
        state.Apply(new Delete(DeleteDirection.Backward));
        Assert.AreEqual("AZ", doc.GetText());
    }

    [TestMethod]
    public void UndoMemoryDoesNotScaleWithDocumentSizeAcrossManyKeystrokes()
    {
        var clock = new ManualTimeProvider();
        using var doc = new TextDocument(new string('a', 1_000_000));
        var state = new EditorState(doc, clock);
        state.Apply(new SetCaret(new TextCaret(new TextPosition(0))));

        for (var i = 0; i < 1000; i++)
        {
            state.Apply(new InsertText("x"));
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        Assert.IsTrue(state.UndoHistory.RetainedBytes < 64 * 1024,
            $"undo retained {state.UndoHistory.RetainedBytes} bytes after 1000 keystrokes into a 1,000,000-char document - undo must not retain whole-document copies.");
    }
}

[TestClass]
[TestCategory("acceptance:editor-oracle")]
public sealed class SegmentLeaseAndCompactionTests
{
    [TestMethod]
    public void DisposingASnapshotReleasesItsSegmentLease()
    {
        using var doc = new TextDocument("hello world");
        var snap = doc.Snapshot();
        Assert.AreEqual(1, doc.LiveLeaseCount);

        snap.Dispose();
        Assert.AreEqual(0, doc.LiveLeaseCount);
    }

    [TestMethod]
    public void SnapshotDisposeIsIdempotent()
    {
        using var doc = new TextDocument("x");
        var snap = doc.Snapshot();

        snap.Dispose();
        snap.Dispose();

        Assert.AreEqual(0, doc.LiveLeaseCount);
    }

    [TestMethod]
    public void SnapshotTextIsUnchangedAfterCompactWhileTheSnapshotIsStillHeld()
    {
        using var doc = new TextDocument("important data");
        using var snap = doc.Snapshot();
        doc.Replace(TextRange.FromOffsets(0, 9), "changed".AsSpan(), doc.Version);

        doc.Compact();

        var buffer = new char[snap.Length];
        snap.CopyTo(TextRange.FromOffsets(0, snap.Length), buffer);
        Assert.AreEqual("important data", new string(buffer));
    }

    [TestMethod]
    public void LeaseCountAndRetainedSegmentBytesReturnToZeroAfterDisposeAndCompact()
    {
        using var doc = new TextDocument("original content");
        var snap = doc.Snapshot();

        doc.Compact();

        Assert.AreEqual(1, doc.LiveLeaseCount);
        Assert.IsTrue(doc.RetainedSegmentBytes > 0, "the segment the still-open snapshot leases must be tracked as retained while it is alive.");

        snap.Dispose();

        Assert.AreEqual(0, doc.LiveLeaseCount);
        Assert.AreEqual(0, doc.RetainedSegmentBytes);
    }

    [TestMethod]
    public void AnUndisposedSnapshotIsCollectableAndPinsNothingOnTheDocument()
    {
        using var doc = new TextDocument("original content");
        var weak = TakeAndDropSnapshot(doc);
        doc.Replace(TextRange.FromOffsets(0, 8), "changed".AsSpan(), doc.Version);
        doc.Compact();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(weak.TryGetTarget(out _), "the document must not keep a dropped snapshot reachable.");
        Assert.AreEqual(0, doc.LiveLeaseCount);
        Assert.AreEqual(0, doc.RetainedSegmentBytes, "segments only a collected snapshot referenced must not stay pinned by the document.");
    }

    [TestMethod]
    public void RegistrationsOfLeakedSnapshotsArePrunedAsNewSnapshotsAreTaken()
    {
        using var doc = new TextDocument("text");
        for (var i = 0; i < 10_000; i++)
        {
            TakeAndDropSnapshot(doc);
            if (i % 1_000 == 999) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        }

        Assert.IsTrue(doc.SnapshotRegistrationCount <= 2_048, $"{doc.SnapshotRegistrationCount} registrations retained after 10,000 leaked snapshots; dead registrations must be pruned without a diagnostic read.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<TextSnapshot> TakeAndDropSnapshot(TextDocument doc) => new(doc.Snapshot());

    [TestMethod]
    public void SnapshotAllocationDoesNotScaleWithThePieceCount()
    {
        using var doc = FragmentedDocument(pieces: 5_000);
        doc.Snapshot().Dispose(); // warm up

        var before = GC.GetAllocatedBytesForCurrentThread();
        doc.Snapshot().Dispose();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(allocated < 1024, $"Snapshot() allocated {allocated} bytes over 5,000 pieces; it must not walk or copy the piece set.");
    }

    [TestMethod]
    public void ADeletingEditDoesNotWalkThePieceSet()
    {
        using var doc = FragmentedDocument(pieces: 5_000);
        doc.Replace(TextRange.FromOffsets(0, 1), ReadOnlySpan<char>.Empty, doc.Version); // warm up

        var before = GC.GetAllocatedBytesForCurrentThread();
        doc.Replace(TextRange.FromOffsets(0, 1), ReadOnlySpan<char>.Empty, doc.Version);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(allocated < 16 * 1024, $"one deletion allocated {allocated} bytes over 5,000 pieces; the auto-compaction check must not collect every segment.");
    }

    private static TextDocument FragmentedDocument(int pieces)
    {
        var doc = new TextDocument();
        for (var i = 0; i < pieces; i++) doc.Replace(TextRange.FromOffsets(doc.Length, doc.Length), "ab".AsSpan(), doc.Version);
        return doc;
    }

    [TestMethod]
    public void CompactThrowsWhenCalledFromAThreadOtherThanTheOwner()
    {
        using var doc = new TextDocument("x");
        Exception? caught = null;
        var worker = new Thread(() =>
        {
            try { doc.Compact(); }
            catch (Exception ex) { caught = ex; }
        });
        worker.Start();
        worker.Join();

        Assert.IsInstanceOfType<InvalidOperationException>(caught);
    }

    [TestMethod]
    public void CompactPreservesDocumentTextLengthAndLineStructure()
    {
        using var doc = new TextDocument("line one\nline two\nline three");
        for (var i = 0; i < 50; i++) doc.Replace(TextRange.FromOffsets(doc.Length, doc.Length), $"\nextra{i}".AsSpan(), doc.Version);
        var before = doc.GetText();
        var version = doc.Version;

        doc.Compact();

        Assert.AreEqual(before, doc.GetText());
        Assert.AreEqual(version, doc.Version, "compaction is a storage-layout change only; it must not bump the document's edit version.");
        Assert.AreEqual(before.Count(c => c == '\n') + 1, doc.LineCount);
    }
}
