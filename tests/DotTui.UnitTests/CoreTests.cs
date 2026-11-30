// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Testing;
using DotTui.Graphics;
using DotTui.Graphics.ThreeD;
using DotTui.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class CoreTests
{
    [TestMethod] public void RectIntersectionIsHalfOpen() { var r = new Rect(0, 0, 4, 4).Intersect(new Rect(4, 0, 2, 2)); Assert.AreEqual(0, r.Width); Assert.IsFalse(r.Contains(new Point(4, 0))); }
    [TestMethod] public void WideCellReplacementClearsContinuation() { var b = new CellBuffer(new Size(4, 1)); b.SetCell(0, 0, new Cell("界", 2, Style.Default)); b.SetCell(1, 0, new Cell("x", 1, Style.Default)); Assert.AreEqual("x", b[1, 0].Glyph); Assert.IsFalse(b[0, 0].IsContinuation); }
    [TestMethod][TestCategory("acceptance:unicode-width")] public void UnicodeWidthMatchesContract() { Assert.AreEqual(6, new TextLayout("A界e\u0301👩‍💻").DisplayWidth); }
    [TestMethod][TestCategory("acceptance:layout-split")] public void LayoutFillUsesLargestRemainder() { Span<Rect> result = stackalloc Rect[3]; Layout.Split(new Rect(0, 0, 11, 1), Axis.Horizontal, [Constraint.Fill(), Constraint.Fill(), Constraint.Fill()], result); CollectionAssert.AreEqual(new[] { 4, 4, 3 }, result.ToArray().Select(x => x.Width).ToArray()); }
    [TestMethod] public async Task PcmReadsFramesNotSamples() { var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight); await using var source = new PcmSource(format, new float[] { 1, 2, 3, 4 }); var buffer = new float[4]; Assert.AreEqual(2, await source.ReadFramesAsync(buffer)); CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f }, buffer); }
    [TestMethod] public void PixelCanvasWritesRgba() { using var surface = new PixelSurface(2, 2); new RasterCanvas(surface).SetPixel(1, 1, new System.Numerics.Vector4(1, 0, 0, 1)); Assert.AreEqual(255, surface.GetRow(1)[4]); }
    [TestMethod] public void PixelSurfacePixelsCoverExactlyItsRasterNotThePooledRental() { using var surface = new PixelSurface(960, 192); Assert.AreEqual(960 * 192 * 4, surface.Pixels.Length); }
    [TestMethod] public void PixelSurfaceIsZeroedEvenWhenThePoolHandsBackADirtyBuffer() { for (var i = 0; i < 8; i++) { using var dirty = new PixelSurface(64, 64); dirty.Clear(255, 255, 255); } using var surface = new PixelSurface(64, 64); Assert.IsFalse(surface.Pixels.Span.ContainsAnyExcept((byte)0)); }
    [TestMethod] public void ObjLoaderSupportsNegativeIndices() { var mesh = new ObjLoader().Load(new StringReader("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1"), new ObjLoadOptions { AssetRoot = Path.GetTempPath(), OpenAsset = _ => null }); Assert.AreEqual(3, mesh.Indices.Count); }
    [TestMethod][TestCategory("acceptance:search-version")] public void SearchRequiresGraphemeBoundaries() { using var doc = new TextDocument("e\u0301"); using var snap = doc.Snapshot(); Assert.AreEqual(0, snap.Search(new SearchQuery("\u0301")).Matches.Count); }
    [TestMethod] public void SnapshotIsImmutableAfterLaterEdits() { using var doc = new TextDocument("original"); using var before = doc.Snapshot(); doc.Replace(TextRange.FromOffsets(0, 8), "changed".AsSpan(), doc.Version); var buf = new char[before.Length]; before.CopyTo(TextRange.FromOffsets(0, before.Length), buf); Assert.AreEqual("original", new string(buf)); }
    [TestMethod][TestCategory("acceptance:editor-oracle")] public void PieceTreeEditsMatchStringOracle() { var rng = new Random(12345); var oracle = "abcdefghijklmnopqrstuvwxyz\nline two\nand line three\n0123456789"; using var doc = new TextDocument(oracle); var v = doc.Version; for (var i = 0; i < 200; i++) { if (oracle.Length > 0 && rng.Next(2) == 0) { var start = rng.Next(oracle.Length + 1); var len = rng.Next(0, Math.Min(5, oracle.Length - start + 1)); oracle = oracle.Remove(start, len); v = doc.Replace(TextRange.FromOffsets(start, start + len), ReadOnlySpan<char>.Empty, v); } else { var start = rng.Next(oracle.Length + 1); var insert = rng.Next(4) switch { 0 => "X", 1 => "\n", 2 => "hi\nthere", _ => "" }; oracle = oracle.Insert(start, insert); v = doc.Replace(TextRange.FromOffsets(start, start), insert.AsSpan(), v); } } using var final = doc.Snapshot(); var buf = new char[final.Length]; final.CopyTo(TextRange.FromOffsets(0, final.Length), buf); Assert.AreEqual(oracle, new string(buf)); var lines = oracle.Split('\n'); Assert.AreEqual(lines.Length, doc.LineCount); for (var i = 0; i < lines.Length; i++) { var line = doc.GetLine(i); var chars = new char[line.Length]; line.CopyTo(chars); Assert.AreEqual(lines[i], new string(chars)); } }
    [TestMethod]
    public void PieceTreeEditDoesNotCopyWholeDocument()
    {
        // A persistent piece tree edit is O(log n) tree nodes touched, not O(document length): a single
        // one-character insert into a multi-megabyte document must allocate/copy nowhere near the
        // document's own size, and must stay fast regardless of document size. This is the plaintext
        // regression proof for "edits retain logical ranges... without copying the document" - a flat
        // StringBuilder-rebuild implementation would fail both assertions below.
        var big = new string('a', 4_000_000);
        using var doc = new TextDocument(big);
        var v = doc.Version;
        GC.Collect(); GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) v = doc.Replace(TextRange.FromOffsets(2_000_000, 2_000_000), "X".AsSpan(), v);
        sw.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(allocated < big.Length, $"100 single-char edits allocated {allocated} bytes against a {big.Length}-char document - a piece-tree edit must not copy the whole document.");
        Assert.IsTrue(sw.ElapsedMilliseconds < 2000, $"100 single-char edits into a 4M-char document took {sw.ElapsedMilliseconds}ms - too slow for O(log n) edits.");
        Assert.AreEqual(big.Length + 100, doc.Length);
    }
    [TestMethod] public void TestTerminalCapturesOutputAndErrors() { var t = new TestTerminal(new Size(2, 1), new()); t.WriteAsync("ok"u8.ToArray()).GetAwaiter().GetResult(); CollectionAssert.AreEqual("ok"u8.ToArray(), t.TakeOutput().ToArray()); t.FailNextWrite(new IOException()); Assert.ThrowsExactly<IOException>(() => t.WriteAsync("x"u8.ToArray()).GetAwaiter().GetResult()); }
}
