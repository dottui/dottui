// SPDX-License-Identifier: MIT

using DotTui;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:layout-split")]
public sealed class LayoutEngineTests
{
    [TestMethod]
    public void CacheHitMatchesStatelessOutputAndAllocatesNothingForEveryAlignment()
    {
        Alignment[] alignments = [Alignment.Start, Alignment.Center, Alignment.End, Alignment.SpaceBetween, Alignment.SpaceAround, Alignment.SpaceEvenly];
        var area = new Rect(0, 0, 60, 10);
        var margin = new Insets(1, 2, 1, 2);

        foreach (var alignment in alignments)
        {
            var options = new SplitOptions(gap: 2, margin: margin, alignment: alignment);
            Constraint[] constraintsA = [Constraint.Length(3), Constraint.Percentage(20), Constraint.Min(2), Constraint.Fill(2)];
            Constraint[] constraintsB = [Constraint.Length(3), Constraint.Percentage(20), Constraint.Min(2), Constraint.Fill(2)];
            var engine = new LayoutEngine();
            var stateless = new Rect[4];
            var dest1 = new Rect[4];
            var dest2 = new Rect[4];

            Layout.Split(area, Axis.Horizontal, constraintsB, stateless, options);
            engine.Split(area, Axis.Horizontal, constraintsA, dest1, options);
            CollectionAssert.AreEqual(stateless, dest1);

            engine.Split(area, Axis.Horizontal, constraintsB, dest2, options);
            GC.Collect();
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Split(area, Axis.Horizontal, constraintsB, dest2, options);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.AreEqual(0L, allocated, $"cache hit allocated {allocated} bytes for alignment {alignment}; a hit must allocate nothing.");
            CollectionAssert.AreEqual(stateless, dest2, $"cache hit produced the wrong rectangles for alignment {alignment}.");
        }
    }

    [TestMethod]
    public void LruEvictsLeastRecentlyUsedEntryNotTheFirstInserted()
    {
        var engine = new LayoutEngine(cacheCapacity: 2);
        var areaA = new Rect(0, 0, 10, 1);
        var areaB = new Rect(0, 0, 20, 1);
        var areaC = new Rect(0, 0, 30, 1);
        Constraint[] constraints = [Constraint.Fill()];
        var options = new SplitOptions();
        var dest = new Rect[1];

        engine.Split(areaA, Axis.Horizontal, constraints, dest, options);
        engine.Split(areaB, Axis.Horizontal, constraints, dest, options);

        GC.Collect();
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Split(areaA, Axis.Horizontal, constraints, dest, options);
        var allocatedOnHit = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocatedOnHit, "revisiting A must be a genuine allocation-free hit.");

        engine.Split(areaC, Axis.Horizontal, constraints, dest, options);

        before = GC.GetAllocatedBytesForCurrentThread();
        engine.Split(areaA, Axis.Horizontal, constraints, dest, options);
        var allocatedOnRetainedHit = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocatedOnRetainedHit, "A was recently used and must survive insertion of C.");

        before = GC.GetAllocatedBytesForCurrentThread();
        engine.Split(areaB, Axis.Horizontal, constraints, dest, options);
        var allocatedOnEvictedMiss = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(allocatedOnEvictedMiss > 0, "B was least recently used and must have been evicted.");
    }
}
