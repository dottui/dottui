// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;
using DotTui.Terminal.Emulation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TerminalScreenTests
{
    [TestMethod]
    public void CupMovesCursorToOneBasedRowColumn()
    {
        var screen = new TerminalScreen(new Size(10, 5));
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[3;5H"));
        Assert.AreEqual(new Point(4, 2), screen.Cursor);
    }

    [TestMethod]
    public void SgrAppliesBoldAndIndexedForegroundToPrintedCell()
    {
        var screen = new TerminalScreen(new Size(10, 3));
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[1;31mX"));
        var cell = screen.Capture()[0];
        Assert.AreEqual("X", cell.Glyph);
        Assert.IsTrue(cell.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(ColorKind.Indexed, cell.Style.Foreground.Kind);
        Assert.AreEqual((byte)1, cell.Style.Foreground.Index);
    }

    [TestMethod]
    public void SplitUtf8CharacterAcrossTwoFeedsDecodesCorrectly()
    {
        var screen = new TerminalScreen(new Size(10, 1));
        var bytes = Encoding.UTF8.GetBytes("界");
        Assert.AreEqual(3, bytes.Length);
        screen.Feed(bytes.AsSpan(0, 2));
        screen.Feed(bytes.AsSpan(2, 1));
        var cell = screen.Capture()[0];
        Assert.AreEqual("界", cell.Glyph);
        Assert.AreEqual(2, cell.Width);
        Assert.AreNotEqual("\uFFFD", cell.Glyph);
    }

    [TestMethod]
    public void SplitEscapeSequenceAcrossTwoFeedsAppliesCorrectly()
    {
        var screen = new TerminalScreen(new Size(10, 1));
        // "CSI 31 m" (indexed red foreground) split mid-parameter across two Feed calls.
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[3"));
        screen.Feed(Encoding.ASCII.GetBytes("1m"));
        screen.Feed(Encoding.ASCII.GetBytes("Y"));
        var cell = screen.Capture()[0];
        Assert.AreEqual("Y", cell.Glyph);
        Assert.AreEqual(ColorKind.Indexed, cell.Style.Foreground.Kind);
        Assert.AreEqual((byte)1, cell.Style.Foreground.Index);
    }

    [TestMethod]
    public void AlternateScreenTogglePreservesMainBufferUnderneath()
    {
        var screen = new TerminalScreen(new Size(5, 2));
        screen.Feed(Encoding.ASCII.GetBytes("main"));
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[?1049h"));
        Assert.IsTrue(screen.IsAlternateScreenActive);
        screen.Feed(Encoding.ASCII.GetBytes("alt!"));
        Assert.AreEqual("a", screen.Capture()[0].Glyph);

        screen.Feed(Encoding.ASCII.GetBytes("\x1b[?1049l"));
        Assert.IsFalse(screen.IsAlternateScreenActive);
        var cells = screen.Capture();
        Assert.AreEqual("m", cells[0].Glyph);
        Assert.AreEqual("a", cells[1].Glyph);
        Assert.AreEqual("i", cells[2].Glyph);
        Assert.AreEqual("n", cells[3].Glyph);
        Assert.AreEqual(new Point(4, 0), screen.Cursor);
    }

    [TestMethod]
    public void ScrollbackEvictsOldestLineAtConfiguredLimit()
    {
        var options = new TerminalScreenOptions { ScrollbackLines = 2, ScrollbackBytes = 1_000_000 };
        var screen = new TerminalScreen(new Size(3, 1), options);
        for (var i = 0; i < 5; i++)
        {
            screen.Feed(Encoding.ASCII.GetBytes(((char)('A' + i)).ToString()));
            screen.Feed(Encoding.ASCII.GetBytes("\n\r"));
        }
        Assert.AreEqual(2, screen.ScrollbackLineCount);
        var lines = screen.Scrollback;
        Assert.AreEqual("D", lines[0][0].Glyph);
        Assert.AreEqual("E", lines[1][0].Glyph);
    }

    [TestMethod]
    public void DsrCursorPositionReportRespondsThroughOnResponse()
    {
        var screen = new TerminalScreen(new Size(10, 5));
        byte[]? captured = null;
        screen.OnResponse = bytes => captured = bytes.ToArray();
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[4;7H"));
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[6n"));
        Assert.IsNotNull(captured);
        Assert.AreEqual("\x1b[4;7R", Encoding.ASCII.GetString(captured!));
    }

    [TestMethod]
    public void UnknownDcsAndApcPayloadsAreDiscardedWithoutCorruptingSubsequentParsing()
    {
        var screen = new TerminalScreen(new Size(10, 1));
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes("\x1bPunknown-dcs-payload\x1b\\"));
        payload.AddRange(Encoding.ASCII.GetBytes("Z"));
        payload.AddRange(Encoding.ASCII.GetBytes("\x1b_unknown-apc-payload\x1b\\"));
        payload.AddRange(Encoding.ASCII.GetBytes("W"));
        screen.Feed(payload.ToArray());
        var cells = screen.Capture();
        Assert.AreEqual("Z", cells[0].Glyph);
        Assert.AreEqual("W", cells[1].Glyph);
    }

    [TestMethod]
    public void OversizeControlSequenceIsDiscardedWithoutCorruptingSubsequentParsing()
    {
        var screen = new TerminalScreen(new Size(10, 1));
        var garbage = new byte[TerminalLimits.MaxControlSequenceBytes + 1];
        Array.Fill(garbage, (byte)'0');
        var payload = new List<byte> { 0x1b, (byte)'[' };
        payload.AddRange(garbage);
        payload.AddRange(Encoding.ASCII.GetBytes("Q"));
        screen.Feed(payload.ToArray());
        Assert.AreEqual("Q", screen.Capture()[0].Glyph);
    }

    [TestMethod]
    public void LineFeedAtScrollBottomScrollsWithoutMovingColumn()
    {
        var screen = new TerminalScreen(new Size(4, 2));
        screen.Feed(Encoding.ASCII.GetBytes("ab"));
        screen.Feed(Encoding.ASCII.GetBytes("\n"));
        screen.Feed(Encoding.ASCII.GetBytes("\n"));
        // Two line feeds from row 0 (the second at the scroll bottom) scroll the single-row screen
        // region up; the column must be preserved by LF (only CR resets it).
        Assert.AreEqual(2, screen.Cursor.X);
    }

    [TestMethod]
    public void NewLineModeMakesLineFeedReturnToColumnZeroUntilReset()
    {
        // LNM (ANSI mode 20) is how a host without a tty line discipline (a child on a pipe, so no
        // onlcr) gets "\n" to start a new line instead of stair-stepping down from the current column.
        var screen = new TerminalScreen(new Size(6, 4));
        screen.Feed(Encoding.ASCII.GetBytes("\x1b[20hab\ncd\n"));
        var cells = screen.Capture();
        Assert.AreEqual("c", cells[6].Glyph, "after LF in newline mode the next text starts at column 0 of the next row");
        Assert.AreEqual(new Point(0, 2), screen.Cursor);

        screen.Feed(Encoding.ASCII.GetBytes("\x1b[20lef\n"));
        Assert.AreEqual(new Point(2, 3), screen.Cursor, "with newline mode reset, LF moves down and keeps the column");
    }
}
