// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal.Emulation;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>Exercises AnsiEncoder's cell diff against an independent consumer (TerminalScreen - a
/// separately implemented VT interpreter, not AnsiEncoder's own code) so a shared bug in both cannot
/// validate itself; direct byte-count/content assertions complement the cross-checked ones.</summary>
[TestClass]
[TestCategory("acceptance:wide-cell-diff")]
public sealed class WideCellDiffTests
{
    private static Cell[] MakeRow(params Cell[] cells) => cells;

    [TestMethod]
    public void UnchangedFrameEmitsZeroBytes()
    {
        var cells = MakeRow(new Cell("a", 1, Style.Default), new Cell("b", 1, Style.Default));
        var bytes = DotTui.AnsiEncoder.Encode(cells, cells, width: 2, new EncodeOptions());
        Assert.IsEmpty(bytes);
    }

    [TestMethod]
    public void WideGlyphReplacedByNarrowGlyphLeavesNoStaleContinuationOnTheIndependentOracle()
    {
        var before = MakeRow(new Cell("\u754c", 2, Style.Default), new Cell("", 0, Style.Default, IsContinuation: true), new Cell(" ", 1, Style.Default));
        var after = MakeRow(new Cell("x", 1, Style.Default), new Cell(" ", 1, Style.Default), new Cell(" ", 1, Style.Default));
        var bytes = DotTui.AnsiEncoder.Encode(before, after, width: 3, new EncodeOptions());

        var screen = new TerminalScreen(new Size(3, 1));
        screen.Feed(bytes);
        var captured = screen.Capture();
        Assert.AreEqual("x", captured[0].Glyph);
        Assert.IsFalse(captured[1].IsContinuation, "no stale wide-glyph continuation cell must survive the replacement.");
    }

    [TestMethod]
    public void StyleRemovalIsObservedByTheIndependentOracleNotJustLeftFromThePreviousCell()
    {
        var boldStyle = Style.Default with { Decorations = TextDecorations.Bold };
        var before = MakeRow(new Cell("a", 1, boldStyle));
        var after = MakeRow(new Cell("a", 1, Style.Default));
        var bytes = DotTui.AnsiEncoder.Encode(before, after, width: 1, new EncodeOptions());

        var screen = new TerminalScreen(new Size(1, 1));
        screen.Feed(bytes);
        Assert.IsFalse(screen.Capture()[0].Style.Bold, "the diff must actively clear bold, not merely omit setting it again.");
    }

    [TestMethod]
    public void HyperlinkOpensAndSelfTerminatesWithinTheSameEncodePassNeverLeftOpenPastItsOwnCell()
    {
        // AnsiEncoder never emits a link spanning past its own write: opening OSC 8 for a linked cell is
        // always paired with a close before the run ends, so a later unrelated cell (in this or a future
        // frame) can never inherit a stale hyperlink range left open by an earlier draw.
        var linked = Style.Default with { Link = "https://example.invalid" };
        var before = MakeRow(new Cell("a", 1, Style.Default));
        var after = MakeRow(new Cell("a", 1, linked));
        var bytes = DotTui.AnsiEncoder.Encode(before, after, width: 1, new EncodeOptions());

        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("\x1b]8;;https://example.invalid\x1b\\", text);
        Assert.Contains("\x1b]8;;\x1b\\", text);
        // The close must come after the open, not merely appear somewhere in the byte stream.
        Assert.IsLessThan(text.IndexOf("\x1b]8;;\x1b\\", StringComparison.Ordinal), text.IndexOf("\x1b]8;;https://example.invalid", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task FailedWriteForcesTheNextSuccessfulDrawToBeAFullRedraw()
    {
        var failing = new FailOnceTransport(new CallLogTransport());
        var failingSession = await TerminalSession.OpenAsync(failing, new TerminalOptions());
        failingSession.Draw(frame => frame.Render(new Text("first"), new Rect(0, 0, 10, 1)));

        failing.FailNext = true;
        try { failingSession.Draw(frame => frame.Render(new Text("second"), new Rect(0, 0, 10, 1))); }
        catch (InvalidOperationException) { /* expected: the injected write failure */ }

        failing.LastWrite = null;
        failingSession.Draw(frame => frame.Render(new Text("second"), new Rect(0, 0, 10, 1)));
        Assert.IsNotNull(failing.LastWrite);
        var replayed = System.Text.Encoding.UTF8.GetString(failing.LastWrite!);
        Assert.Contains("second", replayed);
        // A full redraw after a failure re-touches the whole row, not only the cells that logically
        // changed since the last successfully-committed frame.
        Assert.Contains("\x1b[1;1H", replayed);

        await failingSession.DisposeAsync();
    }

    private sealed class FailOnceTransport(CallLogTransport inner) : ITerminalTransport
    {
        public bool FailNext;
        public byte[]? LastWrite;
        public bool IsInteractive => inner.IsInteractive;
        public TerminalSize GetSize() => inner.GetSize();
        public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => inner.EnterAsync(mode, cancellationToken);
        public ValueTask ExitAsync(CancellationToken cancellationToken = default) => inner.ExitAsync(cancellationToken);
        public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadAsync(destination, cancellationToken);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (FailNext) { FailNext = false; throw new InvalidOperationException("injected write failure"); }
            LastWrite = source.ToArray();
            return ValueTask.CompletedTask;
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
