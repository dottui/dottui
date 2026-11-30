// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:keyboard-protocol")]
public sealed class EscapeTimeoutOptionTests
{
    private const string Esc = "\x1b";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static InputParser ParserFor(TerminalOptions options, ManualTimeProvider clock, List<TerminalEvent> timedOut)
    {
        var parser = new InputParser { TimeProvider = clock, EscapeTimeout = options.EscapeTimeout };
        parser.TimedOut += timedOut.Add;
        return parser;
    }

    [TestMethod]
    public void TheDefaultIsThirtyFiveMilliseconds() =>
        Assert.AreEqual(TimeSpan.FromMilliseconds(35), new TerminalOptions().EscapeTimeout);

    // ---- Through a real session -----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheOptionReachesTheSessionsParser()
    {
        var clock = new ManualTimeProvider();
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { TimeProvider = clock, EscapeTimeout = TimeSpan.FromMilliseconds(120) });

        terminal.FeedUtf8(Encoding.ASCII.GetBytes(Esc));
        using var cts = new CancellationTokenSource(Wait);
        var read = session.ReadEventAsync(cts.Token).AsTask();
        while (terminal.HasPendingInput) await Task.Delay(10, cts.Token);
        await Task.Delay(100, cts.Token); // the read loop parses the byte, which arms the timer, right after the transport hands it over

        clock.Advance(TimeSpan.FromMilliseconds(100)); // past the 35 ms default, short of the configured 120 ms
        await Task.Delay(250, cts.Token);
        Assert.IsFalse(read.IsCompleted, "the lone ESC must wait for the configured timeout, not the default");

        clock.Advance(TimeSpan.FromMilliseconds(20));
        var key = Assert.IsInstanceOfType<KeyEvent>(await read);
        Assert.AreEqual(Key.Escape, key.Key);
    }

    [TestMethod]
    public async Task TheDefaultTimeoutDeliversTheLoneEscapeAtThirtyFiveMilliseconds()
    {
        var clock = new ManualTimeProvider();
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { TimeProvider = clock });

        terminal.FeedUtf8(Encoding.ASCII.GetBytes(Esc));
        using var cts = new CancellationTokenSource(Wait);
        var read = session.ReadEventAsync(cts.Token).AsTask();
        while (terminal.HasPendingInput) await Task.Delay(10, cts.Token);
        await Task.Delay(100, cts.Token);

        clock.Advance(TimeSpan.FromMilliseconds(34));
        await Task.Delay(250, cts.Token);
        Assert.IsFalse(read.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(Key.Escape, Assert.IsInstanceOfType<KeyEvent>(await read).Key);
    }

    // ---- The parser contract the option feeds ---------------------------------------------------------------------------------

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Partial Escape Sequences > should flush a lone ESC as Escape when CR arrives after the timeout
    [TestMethod]
    public void ALoneEscapeIsDeliveredOnTheConfiguredClockBeforeALateEnter()
    {
        var clock = new ManualTimeProvider();
        var timedOut = new List<TerminalEvent>();
        var parser = ParserFor(new TerminalOptions { EscapeTimeout = TimeSpan.FromMilliseconds(10) }, clock, timedOut);

        Assert.IsEmpty(parser.Parse("\x1b"u8));
        clock.Advance(TimeSpan.FromMilliseconds(20));
        Assert.AreEqual(new KeyEvent(Key.Escape), Assert.ContainsSingle(timedOut));
        Assert.AreEqual(new KeyEvent(Key.Enter), Assert.ContainsSingle(parser.Parse("\r"u8)));
    }

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Partial Escape Sequences > should merge ESC + CR split across chunks within a larger timeout
    // differs from pi: a legacy ESC CR is reported as Alt plus the character, Key.Character with Text "\r", as dotTUI has always reported it; pi names it alt+enter.
    [TestMethod]
    public void ALongerTimeoutKeepsEscapeAndTheNextByteTogether()
    {
        var clock = new ManualTimeProvider();
        var timedOut = new List<TerminalEvent>();
        var parser = ParserFor(new TerminalOptions { EscapeTimeout = TimeSpan.FromMilliseconds(100) }, clock, timedOut);

        Assert.IsEmpty(parser.Parse("\x1b"u8));
        clock.Advance(TimeSpan.FromMilliseconds(20));
        var events = parser.Parse("\r"u8);
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.Alt, Text: "\r"), Assert.ContainsSingle(events));
        clock.Advance(TimeSpan.FromMilliseconds(200));
        Assert.IsEmpty(timedOut, "the pending Escape was consumed by the CR, so nothing is delivered later");
    }

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Partial Escape Sequences > does not apply the sequence timeout to a lone ESC
    [TestMethod]
    public void TheSequenceTimeoutDoesNotApplyToALoneEscape()
    {
        var clock = new ManualTimeProvider();
        var timedOut = new List<TerminalEvent>();
        var parser = new InputParser { TimeProvider = clock, EscapeTimeout = TimeSpan.FromMilliseconds(35), SequenceTimeout = TimeSpan.FromMilliseconds(400) };
        parser.TimedOut += timedOut.Add;

        parser.Parse("\x1b"u8);
        clock.Advance(TimeSpan.FromMilliseconds(35));
        Assert.AreEqual(new KeyEvent(Key.Escape), Assert.ContainsSingle(timedOut));
    }
}
