// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:search-version")]
public sealed class SearchVersionTests
{
    [TestMethod]
    public void AccentOnlyRegexNeverMatchesInsideACombinedGraphemeCluster()
    {
        // "e\u0301" (e + combining acute) is one grapheme cluster. A regex targeting only the combining
        // mark's code point must not report a match strictly inside that cluster.
        using var doc = new TextDocument("caf\u00e9\u0301"); // "café" with an extra combining acute on the e
        using var snap = doc.Snapshot();
        var results = snap.Search(new SearchQuery("\u0301", Regex: true));
        Assert.IsEmpty(results.Matches);
    }

    [TestMethod]
    public void SurrogatePairIsNeverMatchedAtAnInteriorOffset()
    {
        using var doc = new TextDocument("a\U0001F600b"); // surrogate-pair emoji between two ASCII chars
        using var snap = doc.Snapshot();
        // "\U0001F600" encodes as a UTF-16 surrogate pair; a pattern equal to only its low-surrogate half
        // must never align as a match, since that offset is not a grapheme boundary.
        var loneLowSurrogate = "\U0001F600"[1].ToString();
        var results = snap.Search(new SearchQuery(loneLowSurrogate, Regex: false));
        Assert.IsEmpty(results.Matches);
    }

    [TestMethod]
    public void VersionedReplaceAllAgainstAStaleVersionIsRejectedWithoutMutatingTextOrHistory()
    {
        using var doc = new TextDocument("aaa");
        var staleVersion = doc.Version;
        doc.Replace(TextRange.FromOffsets(0, 1), "b", doc.Version); // "baa", version bumps
        var currentText = doc.GetText();

        Assert.ThrowsExactly<DocumentVersionMismatchException>(() => doc.Replace(TextRange.FromOffsets(1, 2), "c", staleVersion));

        Assert.AreEqual(currentText, doc.GetText());
    }

    [TestMethod]
    public void RejectedTransactionReportsExpectedAndActualVersions()
    {
        using var doc = new TextDocument("x");
        var ex = Assert.ThrowsExactly<DocumentVersionMismatchException>(() => doc.Replace(TextRange.FromOffsets(0, 1), "y", 999));
        Assert.AreEqual(999, ex.Expected);
        Assert.AreEqual(0, ex.Actual);
    }

    [TestMethod]
    public void StreamingLiteralSearchFindsABoundarySpanningMatchWithoutMaterializingTheDocument()
    {
        using var doc = new TextDocument();
        for (var i = 0; i < 10_000; i++)
            doc.Replace(TextRange.FromOffsets(doc.Length, doc.Length), "a".AsSpan(), doc.Version);
        doc.Replace(TextRange.FromOffsets(5000, 5001), "N".AsSpan(), doc.Version);
        doc.Replace(TextRange.FromOffsets(5001, 5002), "E".AsSpan(), doc.Version);

        using var snap = doc.Snapshot();
        GC.Collect();
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var results = snap.Search(new SearchQuery("NE", Regex: false));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.HasCount(1, results.Matches);
        Assert.AreEqual(TextRange.FromOffsets(5000, 5002), results.Matches[0].Range);
        Assert.IsTrue(allocated < doc.Length,
            $"search allocated {allocated} bytes against a {doc.Length}-char, ~10,000-piece document - a literal search must stream the piece tree, not materialize it.");
    }

}
