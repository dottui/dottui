// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:palette-query")]
public sealed class PaletteQueryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static async Task<(TestTerminal Terminal, TerminalSession Session)> OpenAsync()
    {
        var terminal = new TestTerminal(new Size(80, 24), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        terminal.TakeOutput();
        return (terminal, session);
    }

    private static async Task<List<TerminalEvent>> ReadAsync(TerminalSession session, int capabilityChanges)
    {
        using var cts = new CancellationTokenSource(Timeout);
        var events = new List<TerminalEvent>();
        while (events.OfType<CapabilitiesChangedEvent>().Count() < capabilityChanges) events.Add(await session.ReadEventAsync(cts.Token));
        return events;
    }

    private static async Task<TerminalCapabilities> FeedAsync(string reply, int capabilityChanges = 1)
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
            var events = await ReadAsync(session, capabilityChanges);
            Assert.IsTrue(events.All(e => e is CapabilitiesChangedEvent), "a colour report must surface only as a capability change, never as key or text input");
            return events.OfType<CapabilitiesChangedEvent>().Last().Capabilities;
        }
    }

    private static string PaletteReplies(Func<int, string> colour, string terminator = "\a") =>
        string.Concat(Enumerable.Range(0, 16).Select(i => $"\x1b]4;{i};{colour(i)}{terminator}"));

    // pi: packages/tui/test/terminal-colors.test.ts > parseOscColorResponse > parses OSC 10, 11, and 4 replies
    [TestMethod]
    public async Task ParsesOsc10Osc11AndOsc4Replies()
    {
        var foreground = await FeedAsync("\x1b]10;rgb:ffff/ffff/ffff\a");
        Assert.AreEqual(Color.Rgb(255, 255, 255), foreground.DefaultForeground);

        var palette = await FeedAsync("\x1b]4;13;#ff0080\x1b\\");
        Assert.IsNotNull(palette.Palette);
        Assert.AreEqual(Color.Rgb(255, 0, 128), palette.Palette[13]);
    }

    // pi: packages/tui/test/terminal-colors.test.ts > parseOscColorResponse > parses OSC 10, 11, and 4 replies
    // (the unparseable-colour and other-OSC cases: a reply that is not a colour must not change anything)
    [TestMethod]
    public async Task AReplyThatIsNotAColourChangesNothing()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            // Each of these is consumed silently; the valid reply after them is the first event.
            terminal.FeedUtf8("\x1b]4;1;bogus\a\x1b]12;#ffffff\a\x1b]4;1;\a\x1b]4;;#ffffff\a\x1b]4;x;#ffffff\a\x1b]4;1;rgb:zz/00/00\a\x1b]4;1;#ffff\a\x1b]4;1;rgb:ff/00\a\x1b]4;3;#010203\a"u8);
            var capabilities = (await ReadAsync(session, 1)).OfType<CapabilitiesChangedEvent>().Single().Capabilities;
            Assert.IsNotNull(capabilities.Palette);
            Assert.AreEqual(1, capabilities.Palette.Count(c => c is not null), "only the valid reply landed");
            Assert.AreEqual(Color.Rgb(1, 2, 3), capabilities.Palette[3]);
        }
    }

    [TestMethod]
    public async Task IndexesPastFifteenAreIgnored()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            terminal.FeedUtf8("\x1b]4;16;#ffffff\a\x1b]4;255;#ffffff\a\x1b]4;99999;#ffffff\a\x1b]4;15;#abcdef\a"u8);
            var capabilities = (await ReadAsync(session, 1)).OfType<CapabilitiesChangedEvent>().Single().Capabilities;
            Assert.AreEqual(Color.Rgb(0xab, 0xcd, 0xef), capabilities.Palette![15]);
            Assert.AreEqual(1, capabilities.Palette.Count(c => c is not null));
        }
    }

    [TestMethod]
    public async Task ColourValuesAcceptEveryFormPiDoes()
    {
        var cases = new (string Value, Color Expected)[]
        {
            ("rgb:cc/00/00", Color.Rgb(204, 0, 0)),
            ("rgb:cccc/0000/0000", Color.Rgb(204, 0, 0)),
            ("rgb:f/0/8", Color.Rgb(255, 0, 136)),
            ("rgb:fff/000/888", Color.Rgb(255, 0, 136)),
            ("RGB:ffff/8000/0000", Color.Rgb(255, 128, 0)),
            ("rgba:ffff/0000/ffff/ffff", Color.Rgb(255, 0, 255)),
            ("#ff0080", Color.Rgb(255, 0, 128)),
            ("#FF0080", Color.Rgb(255, 0, 128)),
            ("#ffff00000000", Color.Rgb(255, 0, 0)),
            ("#80008000ffff", Color.Rgb(128, 128, 255)),
            ("  rgb:11/22/33  ", Color.Rgb(17, 34, 51)),
        };
        foreach (var (value, expected) in cases)
            Assert.AreEqual(expected, (await FeedAsync($"\x1b]4;2;{value}\a")).Palette![2], value);
    }

    [TestMethod]
    public async Task BelAndStringTerminatorBothEndAReply()
    {
        Assert.AreEqual(Color.Rgb(1, 2, 3), (await FeedAsync("\x1b]4;5;rgb:01/02/03\a")).Palette![5]);
        Assert.AreEqual(Color.Rgb(1, 2, 3), (await FeedAsync("\x1b]4;5;rgb:01/02/03\x1b\\")).Palette![5]);
        Assert.AreEqual(Color.Rgb(1, 2, 3), (await FeedAsync("\x1b]10;rgb:01/02/03\x1b\\")).DefaultForeground);
        Assert.AreEqual(Color.Rgb(1, 2, 3), (await FeedAsync("\x1b]11;rgb:01/02/03\a")).DefaultBackground);
    }

    [TestMethod]
    public async Task DefaultColoursAcceptTheHashAndRgbaFormsToo()
    {
        var background = await FeedAsync("\x1b]11;#000000\a");
        Assert.AreEqual(Color.Rgb(0, 0, 0), background.DefaultBackground);
        Assert.AreEqual(ColorScheme.Dark, background.Scheme);
        Assert.AreEqual(Color.Rgb(255, 255, 255), (await FeedAsync("\x1b]10;rgba:ffff/ffff/ffff/0000\a")).DefaultForeground);
        Assert.AreEqual(ColorScheme.Light, (await FeedAsync("\x1b]11;#ffffff\a")).Scheme);
    }

    // pi: packages/tui/test/terminal-colors.test.ts > TUI.queryTerminalColors > queries all colors in one write and consumes the replies
    [TestMethod]
    public async Task QueryPaletteAsksForAllSixteenColoursInOneWrite()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            session.QueryPalette();
            var expected = string.Concat(Enumerable.Range(0, 16).Select(i => $"\x1b]4;{i};?\x1b\\"));
            Assert.AreEqual(expected, Encoding.ASCII.GetString(terminal.TakeOutput().Span));
        }
    }

    [TestMethod]
    public async Task PaletteQueriesAreNotPartOfTheOpenTimeProbe()
    {
        var terminal = new TestTerminal(new Size(80, 24), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        Assert.DoesNotContain("\x1b]4;", Encoding.ASCII.GetString(terminal.TakeOutput().Span));
        Assert.IsNull(session.Capabilities.Palette);
    }

    // pi: packages/tui/test/terminal-colors.test.ts > TUI.queryTerminalColors > queries all colors in one write and consumes the replies
    // differs from pi: there is no query object to await, so every reply raises its own CapabilitiesChangedEvent; the palette is complete after the sixteenth.
    [TestMethod]
    public async Task SixteenRepliesRaiseSixteenCapabilityChangesAndAreNotInput()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            session.QueryPalette();
            terminal.FeedUtf8(Encoding.UTF8.GetBytes("x" + "\x1b]10;#ffffff\a" + "\x1b]11;rgb:0000/0000/0000\x1b\\" + PaletteReplies(_ => "#000000")));
            var events = await ReadAsync(session, 18);
            Assert.AreEqual(18, events.OfType<CapabilitiesChangedEvent>().Count());
            // The parser reports the replies as it meets them and delivers the typed text at the end of the chunk, so the x follows them.
            using var cts = new CancellationTokenSource(Timeout);
            events.Add(await session.ReadEventAsync(cts.Token));
            Assert.AreEqual(1, events.Count(e => e is not CapabilitiesChangedEvent), "only the typed x is input");
            var capabilities = events.OfType<CapabilitiesChangedEvent>().Last().Capabilities;
            Assert.AreEqual(Color.Rgb(255, 255, 255), capabilities.DefaultForeground);
            Assert.AreEqual(Color.Rgb(0, 0, 0), capabilities.DefaultBackground);
            var palette = capabilities.Palette;
            Assert.IsNotNull(palette);
            Assert.HasCount(16, palette);
            Assert.IsTrue(palette.All(c => c == Color.Rgb(0, 0, 0)));
            Assert.AreEqual(capabilities, session.Capabilities);
        }
    }

    // pi: packages/tui/test/terminal-colors.test.ts > TUI.queryTerminalColors > resolves on DA1 with the replies that arrived, in query order
    // differs from pi: pi drops an incomplete palette; dotTUI keeps what arrived and leaves null for every index that has not answered.
    [TestMethod]
    public async Task APartialPaletteKeepsTheRepliesThatArrivedAndNullElsewhere()
    {
        var capabilities = await FeedAsync("\x1b]11;#000000\a" + string.Concat(Enumerable.Range(0, 8).Select(i => $"\x1b]4;{i};#000000\a")), capabilityChanges: 9);
        Assert.AreEqual(Color.Rgb(0, 0, 0), capabilities.DefaultBackground);
        var palette = capabilities.Palette;
        Assert.IsNotNull(palette);
        Assert.HasCount(16, palette);
        for (var i = 0; i < 16; i++) Assert.AreEqual(i < 8 ? Color.Rgb(0, 0, 0) : (Color?)null, palette[i], $"index {i}");
    }

    [TestMethod]
    public async Task EachReplyYieldsANewSnapshotAndEarlierOnesDoNotChange()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            terminal.FeedUtf8("\x1b]4;0;#010101\a\x1b]4;1;#020202\a\x1b]4;1;#030303\a"u8);
            var events = (await ReadAsync(session, 3)).OfType<CapabilitiesChangedEvent>().ToList();
            Assert.HasCount(1, events[0].Capabilities.Palette!.Where(c => c is not null).ToList());
            Assert.HasCount(2, events[1].Capabilities.Palette!.Where(c => c is not null).ToList());
            Assert.AreEqual(Color.Rgb(2, 2, 2), events[1].Capabilities.Palette![1], "an earlier snapshot keeps its own value");
            Assert.AreEqual(Color.Rgb(3, 3, 3), events[2].Capabilities.Palette![1], "a repeated reply replaces the entry");
            Assert.IsNull(events[0].Capabilities.Palette![1]);
        }
    }

    // pi: packages/tui/test/terminal-colors.test.ts > TUI.queryTerminalColors > reports late replies after a timeout and consumes them until DA1
    // differs from pi: dotTUI has no query timeout or pending-query state, so a reply is applied whenever it arrives, and a colour reply is never input.
    [TestMethod]
    public async Task LateRepliesAreAppliedWheneverTheyArriveAndNeverReachTheApplicationAsInput()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            session.QueryPalette();
            terminal.FeedUtf8("\x1b]11;#ffffff\a"u8);
            var first = await ReadAsync(session, 1);
            Assert.AreEqual(Color.Rgb(255, 255, 255), ((CapabilitiesChangedEvent)first.Single()).Capabilities.DefaultBackground);
            Assert.AreEqual(ColorScheme.Light, ((CapabilitiesChangedEvent)first.Single()).Capabilities.Scheme);

            terminal.FeedUtf8("\x1b]11;#ffffff\a"u8);
            terminal.FeedUtf8("a"u8);
            using var cts = new CancellationTokenSource(Timeout);
            var next = await session.ReadEventAsync(cts.Token);
            Assert.IsInstanceOfType<CapabilitiesChangedEvent>(next);
            var typed = await session.ReadEventAsync(cts.Token);
            Assert.IsNotInstanceOfType<CapabilitiesChangedEvent>(typed);
            Assert.DoesNotContain("]11", typed.ToString() ?? "", "the reply text must not leak into the typed event");
        }
    }

    [TestMethod]
    public async Task RepliesSplitAcrossReadsStillParse()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            foreach (var chunk in new[] { "\x1b", "]4;7;rgb:", "12/3", "4/56", "\x1b", "\\" })
                terminal.FeedUtf8(Encoding.UTF8.GetBytes(chunk));
            var capabilities = (await ReadAsync(session, 1)).OfType<CapabilitiesChangedEvent>().Single().Capabilities;
            Assert.AreEqual(Color.Rgb(0x12, 0x34, 0x56), capabilities.Palette![7]);
        }
    }

    // pi: packages/tui/test/terminal-colors.test.ts > parseTerminalColorSchemeReport > parses color scheme reports
    [TestMethod]
    public async Task ColourSchemeReportsSetTheSchemeAndTheLastOneWins()
    {
        Assert.AreEqual(ColorScheme.Dark, (await FeedAsync("\x1b[?997;1n")).Scheme);
        Assert.AreEqual(ColorScheme.Light, (await FeedAsync("\x1b[?997;2n")).Scheme);
        Assert.AreEqual(ColorScheme.Dark, (await FeedAsync("\x1b[?997;2n\x1b[?997;1n\x1b[?997;1n", capabilityChanges: 3)).Scheme);
        Assert.AreEqual(ColorScheme.Light, (await FeedAsync("\x1b[?997;1n\x1b[?997;2n\x1b[?997;2n", capabilityChanges: 3)).Scheme);
    }

    // pi: packages/tui/test/terminal-colors.test.ts > parseTerminalColorSchemeReport > parses color scheme reports
    [TestMethod]
    public async Task AColourSchemeReportWithAnyOtherValueIsIgnored()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            terminal.FeedUtf8("\x1b[?997;3n\x1b[?997;1n"u8);
            var events = await ReadAsync(session, 1);
            Assert.AreEqual(ColorScheme.Dark, events.OfType<CapabilitiesChangedEvent>().Single().Capabilities.Scheme);
            Assert.HasCount(1, events, "the 997;3 report produced no event");
        }
    }

    // pi: packages/tui/test/terminal-colors.test.ts > parseTerminalColorSchemeReport > parses color scheme reports
    [TestMethod]
    public async Task AReportAfterTypedTextKeepsTheTextAsInput()
    {
        var (terminal, session) = await OpenAsync();
        await using (session)
        {
            terminal.FeedUtf8("x\x1b[?997;1n"u8);
            var events = await ReadAsync(session, 1);
            Assert.HasCount(1, events, "the report itself is not input");
            Assert.AreEqual(ColorScheme.Dark, ((CapabilitiesChangedEvent)events[0]).Capabilities.Scheme);
            using var cts = new CancellationTokenSource(Timeout);
            var typed = await session.ReadEventAsync(cts.Token);
            Assert.IsNotInstanceOfType<CapabilitiesChangedEvent>(typed, "the x is input");
        }
    }

    [TestMethod]
    public async Task QueryPaletteWritesNothingOnANonInteractiveTransport()
    {
        var transport = new CallLogTransport { IsInteractive = false };
        await using var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Writes.Clear();
        session.QueryPalette();
        Assert.IsEmpty(transport.Writes);
    }

    [TestMethod]
    public async Task QueryPaletteIsRejectedAfterDisposeAndInsideDraw()
    {
        var (_, session) = await OpenAsync();
        session.Draw(frame => Assert.ThrowsExactly<InvalidOperationException>(() => session.QueryPalette()));
        await session.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => session.QueryPalette());
    }

    [TestMethod]
    public void NegotiatorFoldsPaletteRepliesWithoutAnInputParser()
    {
        var negotiator = new CapabilityNegotiator();
        Assert.IsNull(negotiator.Capabilities.Palette);
        Assert.IsTrue(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PaletteColor, "4;rgb:1/2/3")));
        Assert.AreEqual(Color.Rgb(17, 34, 51), negotiator.Capabilities.Palette![4]);
        Assert.IsFalse(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PaletteColor, "16;#000000")));
        Assert.IsFalse(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PaletteColor, "-1;#000000")));
        Assert.IsFalse(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PaletteColor, "nosemicolon")));
        Assert.IsFalse(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PaletteColor, "3;")));
        Assert.AreEqual(1, negotiator.Capabilities.Palette.Count(c => c is not null));
        Assert.AreEqual(Color.Rgb(17, 34, 51), negotiator.Complete().Palette![4], "Complete keeps the palette");
    }
}
