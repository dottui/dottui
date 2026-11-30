// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>End-to-end <see cref="TerminalSession.Draw"/> transaction tests: presenter fallback/protocol
/// bytes land in the same write as the cell diff that provoked them, overlapping cross-protocol layers
/// render as cell fallback, and every submitted layer is disposed by the end of the Draw that received it
/// - the C-02/H-09/M-11/L-08 contract clauses no single presenter-level unit test can exercise on its own.</summary>
[TestClass]
[TestCategory("acceptance:image-protocols")]
public sealed class FrameTransactionTests
{
    private const string KittyApcPrefix = "\u001b_G";
    /// <summary>Wraps a <see cref="TestTerminal"/>, additionally counting <see cref="WriteAsync"/> calls and
    /// recording each successful call's bytes, so a test can assert exactly how many transport writes one
    /// <see cref="TerminalSession.Draw"/> performed and in what order their content arrived.</summary>
    private sealed class RecordingTransport(TestTerminal inner) : ITerminalTransport
    {
        public int WriteCount { get; private set; }
        public int ExitCount { get; private set; }
        public List<byte[]> Writes { get; } = [];
        public bool IsInteractive => inner.IsInteractive;
        public TerminalSize GetSize() => inner.GetSize();
        public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => inner.EnterAsync(mode, cancellationToken);
        public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadAsync(destination, cancellationToken);
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            await inner.WriteAsync(source, cancellationToken).ConfigureAwait(false);
            Writes.Add(source.ToArray());
        }
        public ValueTask ExitAsync(CancellationToken cancellationToken = default) { ExitCount++; return inner.ExitAsync(cancellationToken); }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A minimal <see cref="IFrameLayer"/> that records whether it was disposed, for asserting
    /// exactly when the frame transaction releases a submitted layer.</summary>
    private sealed class RecordingLayer(string presenterId, string key, Rect area) : IFrameLayer
    {
        public bool Disposed { get; private set; }
        public string PresenterId => presenterId;
        public string Key => key;
        public Rect Area => area;
        public void Dispose() => Disposed = true;
    }
    private sealed class NoOpPresenter(string id) : IFrameLayerPresenter
    {
        public string Id => id;
        public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers) { }
        public void Commit() { }
        public void Invalidate() { }
        public void Dispose() { }
    }

    /// <summary>A presenter whose <see cref="Prepare"/> always throws, standing in for any presenter that
    /// fails during the disposal teardown transaction.</summary>
    private sealed class ThrowingPresenter(string id) : IFrameLayerPresenter
    {
        public string Id => id;
        public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers) => throw new InvalidOperationException("injected prepare failure");
        public void Commit() { }
        public void Invalidate() { }
        public void Dispose() { }
    }

    private const string SixelDcsPrefix = "\u001bP";

    /// <summary>A solid-color RGBA8 raster sized for <paramref name="cellsWide"/>x<paramref name="cellsHigh"/>
    /// cells at the given per-cell pixel size.</summary>
    private static byte[] MakeRgba(int cellsWide, int cellsHigh, int cellPixelWidth, int cellPixelHeight, byte r, byte g, byte b)
    {
        var pixels = new byte[cellsWide * cellPixelWidth * cellsHigh * cellPixelHeight * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = r; pixels[i + 1] = g; pixels[i + 2] = b; pixels[i + 3] = 255; }
        return pixels;
    }

    [TestMethod]
    public async Task FallbackPresenterCellsAppearInTheSameDrawThatSubmittedTheLease()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new BlocksPresenter(BlocksMode.Monochrome));
            var rgba = MakeRgba(1, 1, 8, 16, 255, 255, 255); // solid white -> full-block glyph, no color codes
            using var lease = new PixelLease("solid", new Rect(2, 1, 1, 1), rgba, 8, 16, BlocksPresenter.PresenterId);

            session.Draw(frame => frame.SubmitLayer(lease));

            Assert.IsTrue(transport.Writes.Count > 0, "Draw with content must perform at least one transport write.");
            var written = Encoding.UTF8.GetString(transport.Writes[^1]);
            Assert.Contains("\u2588", written, "the fallback full-block glyph must be part of the SAME Draw's transmitted bytes.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task ALayerIsDisposedBeforeDrawRethrowsOnATransportFailureAndTheNextDrawFullyRedraws()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.Draw(frame => frame.Render(new Text("first"), new Rect(0, 0, 10, 1)));

            var layer = new RecordingLayer("no-such-presenter", "x", new Rect(0, 0, 1, 1));
            terminal.FailNextWrite(new IOException("injected"));
            Assert.ThrowsExactly<IOException>(() => session.Draw(frame => { frame.Render(new Text("second"), new Rect(0, 0, 10, 1)); frame.SubmitLayer(layer); }));

            Assert.IsTrue(layer.Disposed, "the layer submitted to the failed Draw must be disposed before Draw rethrows, not deferred to the next Draw's start.");

            session.Draw(frame => frame.Render(new Text("second"), new Rect(0, 0, 10, 1)));
            var replayed = Encoding.UTF8.GetString(transport.Writes[^1]);
            Assert.Contains("second", replayed);
            Assert.Contains("\x1b[1;1H", replayed, "a full redraw after a write failure must re-touch the whole row, not only the cells changed since the last committed frame.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task ALayerIsDisposedByTheEndOfTheDrawThatReceivedItNotTheNextOne()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new NoOpPresenter("recording"));
            var layer = new RecordingLayer("recording", "x", new Rect(0, 0, 1, 1));
            session.Draw(frame => frame.SubmitLayer(layer));
            Assert.IsTrue(layer.Disposed, "a submitted layer must be disposed by the end of the Draw that received it, not deferred to the start of the next Draw.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task OneDrawWithAKittyLeasePerformsExactlyOneWriteWithKittyBytesAfterTheCellDiff()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new KittyPresenter());
            var rgba = MakeRgba(1, 1, 8, 16, 200, 50, 10);
            using var lease = new PixelLease("k1", new Rect(0, 0, 1, 1), rgba, 8, 16, KittyPresenter.PresenterId);
            var writesBeforeDraw = transport.WriteCount;

            session.Draw(frame => { frame.Render(new Text("hello"), new Rect(3, 0, 10, 1)); frame.SubmitLayer(lease); });

            Assert.AreEqual(1, transport.WriteCount - writesBeforeDraw, "one Draw must perform exactly one transport write, even with a Kitty layer submitted.");
            var text = Encoding.UTF8.GetString(transport.Writes[writesBeforeDraw]);
            var kittyIndex = text.IndexOf(KittyApcPrefix, StringComparison.Ordinal);
            var textIndex = text.IndexOf("hello", StringComparison.Ordinal);
            Assert.IsTrue(kittyIndex >= 0, "expected a Kitty APC command somewhere in the single write.");
            Assert.IsTrue(textIndex >= 0, "expected the ordinary cell content in the same write.");
            Assert.IsTrue(textIndex < kittyIndex, "Kitty (epilogue) bytes must come after the cell diff, not interleaved before it.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task OverlappingKittyAndBlocksLeasesBothRenderAsFallbackCellsWithNoKittyBytes()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new KittyPresenter());
            session.RegisterPresenter(new BlocksPresenter(BlocksMode.Monochrome));

            var kittyRgba = MakeRgba(2, 1, 8, 16, 255, 255, 255);
            using var kittyLease = new PixelLease("k", new Rect(0, 0, 2, 1), kittyRgba, 16, 16, KittyPresenter.PresenterId);
            var blocksRgba = MakeRgba(2, 1, 8, 16, 255, 255, 255);
            using var blocksLease = new PixelLease("b", new Rect(1, 0, 2, 1), blocksRgba, 16, 16, BlocksPresenter.PresenterId);
            var writesBeforeDraw = transport.WriteCount;

            session.Draw(frame => { frame.SubmitLayer(kittyLease); frame.SubmitLayer(blocksLease); });

            var text = Encoding.UTF8.GetString(transport.Writes[writesBeforeDraw]);
            Assert.IsFalse(text.Contains(KittyApcPrefix, StringComparison.Ordinal), "an overlapping Kitty layer must never reach the Kitty protocol path; it is withheld and routed to the cell fallback instead.");
            var blockCount = text.Split('\u2588').Length - 1;
            Assert.AreEqual(3, blockCount, "cells (0,0),(1,0),(2,0) are the union of the two overlapping leases and must all be painted as fallback cells.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task ARenderFailureBeforeTheWriteKeepsKittyPlacementsAndResendsNothing()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new KittyPresenter());
            PixelLease NewLease() => new("k1", new Rect(0, 0, 1, 1), MakeRgba(1, 1, 8, 16, 200, 50, 10), 8, 16, KittyPresenter.PresenterId);
            session.Draw(frame => frame.SubmitLayer(NewLease()));

            Assert.ThrowsExactly<InvalidOperationException>(() => session.Draw(_ => throw new InvalidOperationException("render failed")));

            var writesBefore = transport.WriteCount;
            session.Draw(frame => frame.SubmitLayer(NewLease()));
            var text = Encoding.UTF8.GetString(transport.Writes[writesBefore]);
            Assert.DoesNotContain("a=t,", text, "nothing reached the terminal in the failed Draw, so the cached image must not be retransmitted.");
            Assert.DoesNotContain("a=d,", text, "the committed placement is still valid and must not be deleted.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task AForcedFullRedrawResendsAnUnchangedSixelImage()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new SixelPresenter());
            PixelLease NewLease() => new("s1", new Rect(0, 0, 1, 1), MakeRgba(1, 1, 8, 16, 200, 50, 10), 8, 16, SixelPresenter.PresenterId);
            session.Draw(frame => frame.SubmitLayer(NewLease()));

            session.Invalidate();
            var writesBefore = transport.WriteCount;
            session.Draw(frame => frame.SubmitLayer(NewLease()));

            var text = Encoding.UTF8.GetString(transport.Writes[writesBefore]);
            Assert.Contains(SixelDcsPrefix, text, "a full redraw repaints the cells under the raster, so the unchanged image must be sent again.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task InvalidatingDeletesPreviouslyPlacedKittyImagesBeforeRetransmitting()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new KittyPresenter());
            PixelLease NewLease() => new("k1", new Rect(0, 0, 1, 1), MakeRgba(1, 1, 8, 16, 200, 50, 10), 8, 16, KittyPresenter.PresenterId);
            session.Draw(frame => frame.SubmitLayer(NewLease()));

            session.Invalidate();
            var writesBefore = transport.WriteCount;
            session.Draw(frame => frame.SubmitLayer(NewLease()));

            var text = Encoding.UTF8.GetString(transport.Writes[writesBefore]);
            var deleteIndex = text.IndexOf("a=d,d=I,i=1,", StringComparison.Ordinal);
            var transmitIndex = text.IndexOf("a=t,", StringComparison.Ordinal);
            Assert.IsTrue(deleteIndex >= 0, "the image placed before invalidation must be deleted, not orphaned on screen.");
            Assert.IsTrue(transmitIndex > deleteIndex, "the delete (prelude) must precede the retransmission (epilogue).");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task TheAppCursorIsPlacedAfterImageEpilogueBytes()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        try
        {
            session.RegisterPresenter(new SixelPresenter());
            PixelLease NewLease() => new("s1", new Rect(4, 2, 1, 1), MakeRgba(1, 1, 8, 16, 200, 50, 10), 8, 16, SixelPresenter.PresenterId);
            var writesBefore = transport.WriteCount;

            session.Draw(frame => { frame.SetCursor(new Point(7, 3)); frame.SubmitLayer(NewLease()); });

            var text = Encoding.UTF8.GetString(transport.Writes[writesBefore]);
            Assert.Contains(SixelDcsPrefix, text);
            Assert.EndsWith("\u001b[4;8H\u001b[?25h", text, "the app's cursor placement must follow the raster's own cursor move; only the cursor-show toggle may come after it.");
        }
        finally { await session.DisposeAsync(); }
    }

    [TestMethod]
    public async Task DisposeRestoresTheTerminalEvenWhenAPresenterTeardownThrows()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var transport = new RecordingTransport(terminal);
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        session.RegisterPresenter(new ThrowingPresenter("broken"));
        session.RegisterPresenter(new KittyPresenter());
        var lease = new PixelLease("k1", new Rect(0, 0, 1, 1), MakeRgba(1, 1, 8, 16, 200, 50, 10), 8, 16, KittyPresenter.PresenterId);
        // ThrowingPresenter fails every Prepare, so this Draw fails before its write (and disposes the lease).
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Draw(frame => frame.SubmitLayer(lease)));
        var writesBefore = transport.WriteCount;

        await session.DisposeAsync();

        Assert.AreEqual(1, transport.ExitCount, "terminal mode must be restored even though a presenter's teardown Prepare threw.");
        Assert.AreEqual(writesBefore + 7, transport.WriteCount, "the only teardown writes should unwind the session modes.");
        CollectionAssert.AreEqual(
            new[] { "\x1b[?2004l"u8.ToArray(), "\x1b[?1004l"u8.ToArray(), "\x1b[?1003l"u8.ToArray(), "\x1b[?1006l"u8.ToArray(), "\x1b[?7h"u8.ToArray(), "\x1b[?25h"u8.ToArray(), "\x1b[?1049l"u8.ToArray() },
            transport.Writes.TakeLast(7).ToArray());
    }
}
