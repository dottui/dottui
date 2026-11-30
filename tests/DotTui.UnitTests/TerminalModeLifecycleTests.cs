// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:terminal-mode-lifecycle")]
public sealed class TerminalModeLifecycleTests
{
    private const string Esc = "\x1b";

    private static TestTerminal NewTerminal() => new(new Size(20, 5), new TerminalCapabilities());
    private static string Take(TestTerminal terminal) => Encoding.UTF8.GetString(terminal.TakeOutput().Span);

    private static async Task<string> NextCapabilityEventAsync(TerminalSession session, TestTerminal terminal, string reply)
    {
        terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.ReadEventAsync(cts.Token);
        return reply;
    }

    [TestMethod]
    public async Task FullscreenOpenAndDisposeEmitEveryModeInOrderAndUnwindInReverse()
    {
        var terminal = NewTerminal();
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        var open = Take(terminal);
        const string expectedOpen = $"{Esc}[?1049h{Esc}[2J{Esc}[?25l{Esc}[?7l{Esc}[?1006h{Esc}[?1003h{Esc}[?1004h{Esc}[?2004h";
        Assert.StartsWith(expectedOpen, open);

        await session.DisposeAsync();
        Assert.AreEqual($"{Esc}[?2004l{Esc}[?1004l{Esc}[?1003l{Esc}[?1006l{Esc}[?7h{Esc}[?25h{Esc}[?1049l", Take(terminal));
    }

    [TestMethod]
    public async Task EveryOptionalModeCanBeLeftOff()
    {
        var terminal = NewTerminal();
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { EnableMouse = false, EnableFocusEvents = false, EnableBracketedPaste = false });
        Assert.StartsWith($"{Esc}[?1049h{Esc}[2J{Esc}[?25l{Esc}[?7l{Esc}[>c", Take(terminal));

        await session.DisposeAsync();
        Assert.AreEqual($"{Esc}[?7h{Esc}[?25h{Esc}[?1049l", Take(terminal));
    }

    [TestMethod]
    public async Task InlineViewportNeverEntersTheAlternateScreen()
    {
        var terminal = NewTerminal();
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { ViewportMode = ViewportMode.Inline });
        var open = Take(terminal);
        Assert.DoesNotContain("?1049", open);
        await session.DisposeAsync();
        Assert.DoesNotContain("?1049", Take(terminal));
    }

    [TestMethod]
    public async Task SynchronizedOutputWrapsFramesOnlyAfterTheTerminalConfirmsMode2026()
    {
        var terminal = NewTerminal();
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        Take(terminal);
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "a"));
        Assert.DoesNotContain("?2026h", Take(terminal));

        await NextCapabilityEventAsync(session, terminal, $"{Esc}[?2026;2$y");
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x"));
        var wrapped = Take(terminal);
        Assert.StartsWith($"{Esc}[?2026h", wrapped);
        Assert.EndsWith($"{Esc}[?2026l", wrapped);
    }

    [TestMethod]
    public async Task AFailedWriteInsideASynchronizedFrameStillEndsTheTransaction()
    {
        var terminal = NewTerminal();
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        await NextCapabilityEventAsync(session, terminal, $"{Esc}[?2026;1$y");
        Take(terminal);
        terminal.FailNextWrite(new IOException("boom"));

        Assert.ThrowsExactly<IOException>(() => session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x")));
        Assert.AreEqual($"{Esc}[?2026l", Take(terminal));
    }

    [TestMethod]
    public async Task CursorVisibilityFollowsTheFrameAndIsNotRepeated()
    {
        var terminal = NewTerminal();
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        Take(terminal);

        session.Draw(f => { });
        session.Draw(f => f.SetCursor(new Point(3, 1)));
        var shown = Take(terminal);
        Assert.AreEqual(1, Count(shown, $"{Esc}[?25h"));
        Assert.DoesNotContain($"{Esc}[?25l", shown);

        session.Draw(f => f.SetCursor(new Point(4, 1)));
        Assert.DoesNotContain("?25", Take(terminal));

        session.Draw(f => { });
        Assert.EndsWith($"{Esc}[?25l", Take(terminal));
        session.Draw(f => { });
        Assert.DoesNotContain("?25", Take(terminal));
    }

    [TestMethod]
    public async Task KittyKeyboardIsPushedWithTheNextFrameAndPoppedFirstOnDispose()
    {
        var terminal = NewTerminal();
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        await NextCapabilityEventAsync(session, terminal, $"{Esc}[?0u");
        Assert.DoesNotContain($"{Esc}[>1u", Take(terminal), "the push must wait for a frame so it never interleaves mid-frame");

        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x"));
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>1u", frame);
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "y"));
        Assert.DoesNotContain(">1u", Take(terminal));

        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[<u{Esc}[?2004l", Take(terminal));
    }

    [TestMethod]
    public async Task NonSystemTransportsMayCoexist()
    {
        var first = await TerminalSession.OpenAsync(NewTerminal(), new TerminalOptions());
        var second = await TerminalSession.OpenAsync(NewTerminal(), new TerminalOptions());
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
