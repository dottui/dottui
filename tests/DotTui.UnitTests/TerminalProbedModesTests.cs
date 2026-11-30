// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:terminal-probed-modes")]
public sealed class TerminalProbedModesTests
{
    private const string Esc = "\x1b";

    private static async Task<(TerminalSession Session, TestTerminal Terminal)> OpenAsync(TerminalOptions? options = null)
    {
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, options ?? new TerminalOptions());
        terminal.TakeOutput();
        return (session, terminal);
    }

    private static async Task ReplyAsync(TerminalSession session, TestTerminal terminal, string reply)
    {
        terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.ReadEventAsync(cts.Token);
    }

    private static string Take(TestTerminal terminal) => Encoding.UTF8.GetString(terminal.TakeOutput().Span);

    private static void Paint(TerminalSession session, string text = "x") => session.Draw(f => f.Buffer.PutText(new Point(0, 0), text));

    [TestMethod]
    public async Task GraphemeClusteringIsEnabledWithTheNextFrameAndDisabledOnDisposal()
    {
        var (session, terminal) = await OpenAsync();
        await ReplyAsync(session, terminal, $"{Esc}[?2027;2$y");
        Assert.AreEqual(string.Empty, Take(terminal), "enabling waits for a frame so it never interleaves mid-frame");

        Paint(session);
        Assert.StartsWith($"{Esc}[?2027h", Take(terminal));
        Paint(session, "y");
        Assert.DoesNotContain("?2027h", Take(terminal));

        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[?2027l{Esc}[?2004l", Take(terminal));
    }

    [TestMethod]
    public async Task GraphemeClusteringStaysOffWhenTheTerminalDeniesIt()
    {
        var (session, terminal) = await OpenAsync();
        await ReplyAsync(session, terminal, $"{Esc}[?2027;0$y");
        Paint(session);
        Assert.DoesNotContain("?2027", Take(terminal));
        await session.DisposeAsync();
        Assert.DoesNotContain("?2027", Take(terminal));
    }

    [TestMethod]
    public async Task ResumingAfterSuspendEnablesTheProbedModesAgain()
    {
        var (session, terminal) = await OpenAsync();
        await ReplyAsync(session, terminal, $"{Esc}[?2027;1$y");
        Paint(session);
        Take(terminal);

        await session.SuspendAsync(_ => ValueTask.CompletedTask);
        var suspended = Take(terminal);
        Assert.Contains($"{Esc}[?2027l", suspended);

        Paint(session, "z");
        Assert.StartsWith($"{Esc}[?2027h", Take(terminal));
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task ThemeReportsAreEnabledWhenSupportedAndAReportRequeriesTheBackground()
    {
        var (session, terminal) = await OpenAsync();
        await ReplyAsync(session, terminal, $"{Esc}[?2031;2$y");
        Paint(session);
        Assert.StartsWith($"{Esc}[?2031h", Take(terminal));

        terminal.FeedUtf8(Encoding.ASCII.GetBytes($"{Esc}[?997;2n"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var changed = Assert.IsInstanceOfType<CapabilitiesChangedEvent>(await session.ReadEventAsync(cts.Token));
        Assert.AreEqual(ColorScheme.Light, changed.Capabilities.Scheme);
        Paint(session, "y");
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}]11;?{Esc}\\", frame, "the default background is asked for again after a scheme report");
        Assert.DoesNotContain("?2031h", frame);
        Paint(session, "z");
        Assert.DoesNotContain("]11;?", Take(terminal), "the re-query is sent once per report");

        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[?2031l{Esc}[?2004l", Take(terminal));
    }

    [TestMethod]
    public async Task ThemeReportsAreNotEnabledWithoutSupport()
    {
        var (session, terminal) = await OpenAsync();
        Paint(session);
        Assert.DoesNotContain("?2031", Take(terminal));
        await session.DisposeAsync();
        Assert.DoesNotContain("?2031", Take(terminal));
    }

    private static async Task<(TerminalSession Session, TestTerminal Terminal)> OpenWithPixelMouseAsync(bool enable, bool geometry = true)
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { EnablePixelMouse = enable });
        await ReplyAsync(session, terminal, $"{Esc}[?1016;2$y");
        if (geometry) await ReplyAsync(session, terminal, $"{Esc}[6;20;10t");
        return (session, terminal);
    }

    [TestMethod]
    public async Task PixelMouseIsEnabledOnlyWhenRequestedSupportedAndTheCellSizeIsKnown()
    {
        var (session, terminal) = await OpenWithPixelMouseAsync(enable: true);
        Paint(session);
        Assert.StartsWith($"{Esc}[?1016h", Take(terminal));
        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[?1016l", Take(terminal));

        foreach (var (enable, geometry) in new[] { (false, true), (true, false) })
        {
            var (other, otherTerminal) = await OpenWithPixelMouseAsync(enable, geometry);
            Paint(other);
            Assert.DoesNotContain("?1016", Take(otherTerminal), $"enable={enable}, cell size known={geometry}");
            await other.DisposeAsync();
            Assert.DoesNotContain("?1016", Take(otherTerminal));
        }
    }

    [TestMethod]
    public async Task PixelReportsMapToTheCellAndKeepThePixelPosition()
    {
        var (session, terminal) = await OpenWithPixelMouseAsync(enable: true);
        await using var _ = session;
        Paint(session);
        Take(terminal);

        // Cell size is 10x20 pixels. Pixel (95, 41) reported 1-based as (96, 42) lies in cell (9, 2).
        terminal.FeedUtf8(Encoding.ASCII.GetBytes($"{Esc}[<0;96;42M"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var mouse = Assert.IsInstanceOfType<MouseEvent>(await session.ReadEventAsync(cts.Token));
        Assert.AreEqual(new Point(9, 2), mouse.Position);
        Assert.AreEqual(new Point(95, 41), mouse.PixelPosition);
    }

    [TestMethod]
    public async Task CellModeReportsCarryNoPixelPosition()
    {
        var (session, terminal) = await OpenAsync();
        await using var _ = session;
        terminal.FeedUtf8(Encoding.ASCII.GetBytes($"{Esc}[<0;5;3M"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var mouse = Assert.IsInstanceOfType<MouseEvent>(await session.ReadEventAsync(cts.Token));
        Assert.AreEqual(new Point(4, 2), mouse.Position);
        Assert.IsNull(mouse.PixelPosition);
    }
}
