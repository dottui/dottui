// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:terminal-extras")]
public sealed class TerminalExtrasTests
{
    private const string Esc = "\x1b";

    private static async Task<(TerminalSession Session, TestTerminal Terminal)> OpenAsync(string? xtversion = null)
    {
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        if (xtversion is not null) await ReplyAsync(session, terminal, $"{Esc}P>|{xtversion}{Esc}\\");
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

    // ---- window title ----

    [TestMethod]
    public async Task TheFirstTitleSavesTheOldOneAndLaterTitlesDoNot()
    {
        var (session, terminal) = await OpenAsync();
        await using var _ = session;

        session.SetTitle("h\u00e9llo\x1b[31m\a");
        Assert.AreEqual($"{Esc}[22;0t{Esc}]2;h\u00e9llo[31m{Esc}\\", Take(terminal), "control characters are removed from the title");
        session.SetTitle("second");
        Assert.AreEqual($"{Esc}]2;second{Esc}\\", Take(terminal));
        session.SetTitle(null);
        Assert.AreEqual($"{Esc}]2;{Esc}\\", Take(terminal));
    }

    [TestMethod]
    public async Task TitlesAreCappedAtTwoHundredAndFiftySixUnitsWithoutSplittingAPair()
    {
        var (session, terminal) = await OpenAsync();
        await using var _ = session;
        session.SetTitle(new string('a', 255) + "\U0001F600");
        var written = Take(terminal);
        Assert.AreEqual($"{Esc}[22;0t{Esc}]2;{new string('a', 255)}{Esc}\\", written);
    }

    [TestMethod]
    public async Task DisposalRestoresTheTitleOnlyIfOneWasSet()
    {
        var (untouched, quiet) = await OpenAsync();
        await untouched.DisposeAsync();
        Assert.DoesNotContain("[23;0t", Take(quiet));

        var (session, terminal) = await OpenAsync();
        session.SetTitle("x");
        Take(terminal);
        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[23;0t", Take(terminal), "the title is restored before any mode is unwound");
    }

    [TestMethod]
    public async Task TitlesAreNotWrittenToPlainOutput()
    {
        var transport = new CallLogTransport { IsInteractive = false };
        await using var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Writes.Clear();
        session.SetTitle("x");
        Assert.IsEmpty(transport.Writes);
    }

    [TestMethod]
    public async Task ApplicationTitleReachesTheTerminalAndIsRestoredOnExit()
    {
        await using var app = new TestApplication(new Label("x"), new Size(10, 3));
        app.TakeOutput();
        app.Application.Title = "My app";
        await app.PumpUntilIdleAsync();
        Assert.Contains($"{Esc}[22;0t{Esc}]2;My app{Esc}\\", Encoding.UTF8.GetString(app.TakeOutput().Span));
    }

    // ---- notifications ----

    [TestMethod]
    public async Task NotificationsUseTheProtocolOfTheIdentifiedTerminal()
    {
        var (kitty, kittyTerm) = await OpenAsync("kitty(0.35.2)");
        await using (kitty)
        {
            Assert.IsTrue(kitty.Notify("Build", "done"));
            Assert.AreEqual($"{Esc}]99;i=1:d=0;Build{Esc}\\{Esc}]99;i=1:d=1:p=body;done{Esc}\\", Take(kittyTerm));
        }
        var (wez, wezTerm) = await OpenAsync("WezTerm 2024");
        await using (wez)
        {
            Assert.IsTrue(wez.Notify("A;B", "x;y\x1b"));
            Assert.AreEqual($"{Esc}]777;notify;A,B;x,y{Esc}\\", Take(wezTerm));
        }
        var (iterm, itermTerm) = await OpenAsync("iTerm2 3.5");
        await using (iterm)
        {
            Assert.IsTrue(iterm.Notify("Build", "done"));
            Assert.AreEqual($"{Esc}]9;Build: done{Esc}\\", Take(itermTerm));
        }
    }

    [TestMethod]
    public async Task UnsupportedTerminalsGetNoNotificationBytes()
    {
        var (session, terminal) = await OpenAsync("xterm(388)");
        await using var _ = session;
        Assert.IsFalse(session.Notify("t", "b"));
        Assert.AreEqual(string.Empty, Take(terminal));
    }

    [TestMethod]
    public async Task ApplicationNotifyReportsWhetherItWasSent()
    {
        await using var app = new TestApplication(new Label("x"), new Size(10, 3));
        Assert.IsFalse(await app.Application.NotifyAsync("t", "b"));
    }

    // ---- progress ----

    [TestMethod]
    public async Task ProgressIsSentOnlyToTerminalsThatShowItAndClearedOnDisposal()
    {
        var (wt, wtTerm) = await OpenAsync("WezTerm 2024");
        Assert.IsTrue(wt.SetProgress(TerminalProgressState.Normal, 50));
        Assert.AreEqual($"{Esc}]9;4;1;50{Esc}\\", Take(wtTerm));
        Assert.IsTrue(wt.SetProgress(TerminalProgressState.Error, 250));
        Assert.AreEqual($"{Esc}]9;4;2;100{Esc}\\", Take(wtTerm), "the percentage is clamped");
        Assert.IsTrue(wt.SetProgress(TerminalProgressState.Indeterminate, 40));
        Assert.AreEqual($"{Esc}]9;4;3;0{Esc}\\", Take(wtTerm));
        Assert.IsTrue(wt.SetProgress(TerminalProgressState.Paused, 7));
        Assert.AreEqual($"{Esc}]9;4;4;7{Esc}\\", Take(wtTerm));
        await wt.DisposeAsync();
        Assert.StartsWith($"{Esc}]9;4;0;0{Esc}\\", Take(wtTerm));

        var (kitty, kittyTerm) = await OpenAsync("kitty(0.35.2)");
        await using (kitty)
        {
            Assert.IsFalse(kitty.SetProgress(TerminalProgressState.Normal, 10));
            Assert.AreEqual(string.Empty, Take(kittyTerm));
        }
    }

    [TestMethod]
    public async Task ClearingProgressNeedsNoFurtherCleanup()
    {
        var (session, terminal) = await OpenAsync("ghostty 1.0");
        session.SetProgress(TerminalProgressState.Normal, 5);
        session.SetProgress(TerminalProgressState.None);
        Take(terminal);
        await session.DisposeAsync();
        Assert.DoesNotContain("]9;4;", Take(terminal));
    }
}
