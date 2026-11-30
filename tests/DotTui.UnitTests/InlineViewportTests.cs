// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:inline-viewport")]
public sealed class InlineViewportTests
{
    private const string Esc = "\x1b";

    private static TerminalOptions Inline(int height = 3) => new() { ViewportMode = ViewportMode.Inline, InlineHeight = height, EnableMouse = false, EnableFocusEvents = false, EnableBracketedPaste = false, ColorMode = ColorMode.TrueColor };
    private static string Take(TestTerminal terminal) => Encoding.UTF8.GetString(terminal.TakeOutput().Span);

    [TestMethod]
    public async Task OpenReservesTheRegionWithCarriageReturnAndLineFeedsOnly()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(3));
        Assert.AreEqual(new TerminalSize(20, 3), session.Size);
        var open = Take(terminal);
        Assert.StartsWith($"{Esc}[?25l{Esc}[?7l\r\n\n{Esc}[2A", open);
        Assert.DoesNotContain("?1049", open);
    }

    [TestMethod]
    public async Task ASingleRowRegionNeedsNoLineFeeds()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(1));
        Assert.StartsWith($"{Esc}[?25l{Esc}[?7l\r{Esc}[>c", Take(terminal));
    }

    [TestMethod]
    public async Task TheRegionIsClampedToTheTerminalHeight()
    {
        var terminal = new TestTerminal(new Size(20, 2), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(10));
        Assert.AreEqual(new TerminalSize(20, 2), session.Size);
    }

    [TestMethod]
    public async Task AChangedCellIsAddressedRelativelyAndNothingIsWrittenWhenUnchanged()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(3));
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "ab"));
        Take(terminal);

        session.Draw(f => { f.Buffer.PutText(new Point(0, 0), "ab"); f.Buffer.PutText(new Point(2, 1), "x"); });
        var diff = Take(terminal);
        Assert.StartsWith($"\r{Esc}[1B{Esc}[2C", diff);
        Assert.DoesNotContain($"{Esc}[2;3H", diff, "inline frames never use absolute addressing");
        Assert.EndsWith($"\r{Esc}[1A", diff, "the frame parks the cursor back at the region origin");

        session.Draw(f => { f.Buffer.PutText(new Point(0, 0), "ab"); f.Buffer.PutText(new Point(2, 1), "x"); });
        Assert.AreEqual(string.Empty, Take(terminal));
    }

    [TestMethod]
    public async Task ResizeErasesFromTheParkedRowAndReservesAgain()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(3));
        session.Draw(f => f.SetCursor(new Point(1, 2)));
        Take(terminal);

        terminal.Resize(new Size(30, 10));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var evt = await session.ReadEventAsync(cts.Token);
        Assert.AreEqual(new TerminalSize(30, 3), Assert.IsInstanceOfType<ResizeEvent>(evt).Size);

        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "z"));
        var frame = Take(terminal);
        Assert.StartsWith($"\r{Esc}[2A{Esc}[J\r\n\n{Esc}[2A", frame);
        Assert.Contains("z", frame, "the resized frame is a full redraw");
    }

    [TestMethod]
    public async Task DisposeLeavesTheFinalFrameAndMovesBelowTheRegion()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, Inline(3));
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "done"));
        Take(terminal);

        await session.DisposeAsync();
        var close = Take(terminal);
        Assert.StartsWith($"{Esc}[2B\r\n", close);
        Assert.Contains($"{Esc}[?25h", close);
        Assert.DoesNotContain("?1049", close);
    }
}
