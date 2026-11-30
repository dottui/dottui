// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Documents;

namespace DotTui.UnitTests;

[TestClass]
public sealed class DiffTests
{
    [TestMethod]
    public void SingleLineChangeProducesOneRemovedOneAdded()
    {
        var hunks = TextDiff.Compare("line1\nline2\nline3\n", "line1\nCHANGED\nline3\n");
        var lines = hunks.SelectMany(h => h.Lines).ToList();
        Assert.AreEqual(" -+ ", string.Concat(lines.Select(l => l.Kind)));
        Assert.AreEqual("line2", lines.First(l => l.Kind == '-').Text);
        Assert.AreEqual("CHANGED", lines.First(l => l.Kind == '+').Text);
    }

    [TestMethod] public void IdenticalTextProducesNoHunks() => Assert.AreEqual(0, TextDiff.Compare("a\nb\nc\n", "a\nb\nc\n").Count);

    [TestMethod]
    public void IntralineDiffMarksOnlyTheChangedWord()
    {
        var hunks = TextDiff.Compare("the quick brown fox\n", "the slow brown fox\n");
        var removed = hunks.SelectMany(h => h.Lines).First(l => l.Kind == '-');
        var added = hunks.SelectMany(h => h.Lines).First(l => l.Kind == '+');
        Assert.AreEqual("quick", removed.Text.Substring(removed.Changes!.Single().Start, removed.Changes!.Single().Length));
        Assert.AreEqual("slow", added.Text.Substring(added.Changes!.Single().Start, added.Changes!.Single().Length));
    }

    [TestMethod]
    [TestCategory("acceptance:lexer-diff")]
    public void MaxWorkExhaustionYieldsCoarseHunkNotHang()
    {
        var rng = new Random(7);
        var oldLines = Enumerable.Range(0, 200).Select(_ => rng.Next(1000).ToString()).ToArray();
        var newLines = Enumerable.Range(0, 200).Select(_ => rng.Next(1000).ToString()).ToArray();
        var hunks = TextDiff.Compare(string.Join('\n', oldLines) + "\n", string.Join('\n', newLines) + "\n", new DiffOptions { MaxWork = 500 });
        Assert.IsTrue(hunks.Count > 0 && hunks[0].IsCoarse);
        Assert.AreEqual(200, hunks.SelectMany(h => h.Lines).Count(l => l.Kind == '-'));
        Assert.AreEqual(200, hunks.SelectMany(h => h.Lines).Count(l => l.Kind == '+'));
    }

    [TestMethod]
    [TestCategory("acceptance:lexer-diff")]
    public void UnifiedPatchRoundTripsAndRejectsMalformedHunk()
    {
        var hunks = TextDiff.Compare("a\nb\nc\nd\ne\n", "a\nb\nCHANGED\nd\ne\n");
        var patch = new System.Text.StringBuilder("--- a/file.txt\n+++ b/file.txt\n");
        foreach (var h in hunks)
        {
            patch.Append($"@@ -{h.OldStart},{h.OldCount} +{h.NewStart},{h.NewCount} @@\n");
            foreach (var l in h.Lines) patch.Append(l.Kind).Append(l.Text).Append('\n');
        }
        var parsed = TextDiff.ParseUnifiedPatch(patch.ToString());
        Assert.AreEqual(1, parsed.Count);
        Assert.AreEqual("a/file.txt", parsed[0].OldPath);
        CollectionAssert.AreEqual(hunks[0].Lines.Select(l => (l.Kind, l.Text)).ToArray(), parsed[0].Hunks[0].Lines.Select(l => (l.Kind, l.Text)).ToArray());

        var ex = Assert.ThrowsExactly<DiffParseException>(() => TextDiff.ParseUnifiedPatch("--- a/f\n+++ b/f\n@@ -1,3 +1,2 @@\n a\n-b\n+c\n"));
        Assert.IsTrue(ex.LineNumber > 0);
    }
}
