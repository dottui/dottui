// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:exit-input-drain")]
public sealed class ExitDrainTests
{
    private const string Esc = "\x1b";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static readonly KittyKeyboardFlags WithReleases = KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes;

    private static async Task<(TerminalSession Session, TestTerminal Terminal, ManualTimeProvider Clock)> OpenPushedAsync(TerminalOptions options)
    {
        var clock = new ManualTimeProvider();
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, options with { TimeProvider = clock });
        terminal.FeedUtf8(Encoding.ASCII.GetBytes($"{Esc}[?0u"));
        using var cts = new CancellationTokenSource(Patience);
        await session.ReadEventAsync(cts.Token);
        session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x"));
        terminal.TakeOutput();
        return (session, terminal, clock);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Timed out waiting until {because}.");
            await Task.Delay(5);
        }
    }

    private static void FeedRelease(TestTerminal terminal) => terminal.FeedUtf8(InputEncoder.EncodeKitty(new KeyEvent(Key.Character, KeyModifiers.None, KeyAction.Release, "a")));

    // ---- The options -----------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheDefaultDrainsForAtMostOneSecondAndEndsAfterFiftyMillisecondsOfSilence()
    {
        var drain = new TerminalOptions().ExitInputDrain;
        Assert.AreSame(ExitInputDrain.WhenReleaseEventsEnabled, drain);
        Assert.AreEqual(new ExitInputDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50), true), drain);
        Assert.AreEqual(new ExitInputDrain(TimeSpan.Zero, TimeSpan.Zero, false), ExitInputDrain.None);
    }

    // ---- Consumed bytes --------------------------------------------------------------------------------------------------------

    // pi: packages/tui/src/terminal.ts drains Kitty release bytes on exit; packages/tui/test/terminal.test.ts has no drain case, so these are new.
    [TestMethod]
    public async Task ReleaseBytesArrivingAfterThePopAreConsumedAndTheDrainEndsAtIdle()
    {
        var (session, terminal, clock) = await OpenPushedAsync(new TerminalOptions { KittyKeyboardFlags = WithReleases });
        var dispose = session.DisposeAsync().AsTask();

        await WaitUntilAsync(() => Encoding.ASCII.GetString(terminal.TakeOutput().Span).Contains($"{Esc}[<u", StringComparison.Ordinal) || dispose.IsCompleted, "the pop is written");
        Assert.IsFalse(dispose.IsCompleted, "disposal waits in the drain");

        FeedRelease(terminal);
        FeedRelease(terminal);
        await WaitUntilAsync(() => !terminal.HasPendingInput, "the drain reads the late release reports");
        await Task.Delay(50); // the drain loop starts its next idle window right after the read
        Assert.IsFalse(dispose.IsCompleted, "bytes just arrived, so the terminal has not been quiet yet");

        clock.Advance(TimeSpan.FromMilliseconds(49));
        await Task.Delay(50);
        Assert.IsFalse(dispose.IsCompleted, "49 ms of silence is not yet the 50 ms idle window");

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await dispose.WaitAsync(Patience);
        Assert.IsFalse(terminal.HasPendingInput);
    }

    [TestMethod]
    public async Task EachByteRestartsTheIdleWindow()
    {
        var (session, terminal, clock) = await OpenPushedAsync(new TerminalOptions { KittyKeyboardFlags = WithReleases });
        var dispose = session.DisposeAsync().AsTask();
        await Task.Delay(100);

        for (var i = 0; i < 3; i++)
        {
            FeedRelease(terminal);
            await WaitUntilAsync(() => !terminal.HasPendingInput, "the byte is read");
            await Task.Delay(50); // the drain loop starts its next idle window right after the read
            clock.Advance(TimeSpan.FromMilliseconds(40));
            await Task.Delay(50);
            Assert.IsFalse(dispose.IsCompleted, $"40 ms after byte {i + 1} is inside the idle window");
        }

        clock.Advance(TimeSpan.FromMilliseconds(50));
        await dispose.WaitAsync(Patience);
    }

    [TestMethod]
    public async Task TheDrainStopsAtMaxEvenWhileBytesKeepArriving()
    {
        var options = new TerminalOptions { KittyKeyboardFlags = WithReleases, ExitInputDrain = new ExitInputDrain(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(50), true) };
        var (session, terminal, clock) = await OpenPushedAsync(options);
        var dispose = session.DisposeAsync().AsTask();
        await Task.Delay(100);

        var advanced = TimeSpan.Zero;
        while (!dispose.IsCompleted && advanced < TimeSpan.FromSeconds(2))
        {
            FeedRelease(terminal);
            await WaitUntilAsync(() => !terminal.HasPendingInput || dispose.IsCompleted, "the byte is read");
            await Task.Delay(30);
            clock.Advance(TimeSpan.FromMilliseconds(40)); // always inside the 50 ms idle window, so only Max can end the drain
            advanced += TimeSpan.FromMilliseconds(40);
            await Task.Delay(30);
        }

        await dispose.WaitAsync(Patience);
        Assert.IsLessThanOrEqualTo(TimeSpan.FromMilliseconds(280), advanced, "Max (200 ms) ended the drain although input never went quiet");
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(200), advanced, "the drain ran for the whole Max");
    }

    [TestMethod]
    public async Task TheDrainEndsAtOnceWhenTheTransportCloses()
    {
        var (session, terminal, _) = await OpenPushedAsync(new TerminalOptions { KittyKeyboardFlags = WithReleases });
        var dispose = session.DisposeAsync().AsTask();
        await Task.Delay(100);
        terminal.Close();
        await dispose.WaitAsync(Patience);
    }

    // ---- When it does not run --------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ASessionThatNeverEnabledReleaseEventsClosesAtOnceAndLeavesInputAlone()
    {
        var (session, terminal, _) = await OpenPushedAsync(new TerminalOptions());
        FeedRelease(terminal);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        Assert.IsTrue(terminal.HasPendingInput, "nothing was drained");
    }

    [TestMethod]
    public async Task ASessionWhoseKittyPushNeverHappenedDoesNotDrain()
    {
        var clock = new ManualTimeProvider();
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { KittyKeyboardFlags = WithReleases, TimeProvider = clock });
        FeedRelease(terminal);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        Assert.IsTrue(terminal.HasPendingInput, "the terminal never confirmed Kitty, so no flags were pushed and no release can be in flight");
    }

    [TestMethod]
    public async Task NoneNeverDrainsEvenWithReleaseEventsEnabled()
    {
        var (session, terminal, _) = await OpenPushedAsync(new TerminalOptions { KittyKeyboardFlags = WithReleases, ExitInputDrain = ExitInputDrain.None });
        FeedRelease(terminal);
        await session.DisposeAsync().AsTask().WaitAsync(Patience);
        Assert.IsTrue(terminal.HasPendingInput);
    }

    [TestMethod]
    public async Task ADrainThatIsNotRestrictedToReleaseEventsRunsAnyway()
    {
        var options = new TerminalOptions { ExitInputDrain = new ExitInputDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50), false) };
        var (session, terminal, clock) = await OpenPushedAsync(options);
        FeedRelease(terminal);
        var dispose = session.DisposeAsync().AsTask();
        await WaitUntilAsync(() => !terminal.HasPendingInput, "the drain reads the byte");
        await Task.Delay(50);
        Assert.IsFalse(dispose.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        await dispose.WaitAsync(Patience);
    }

    [TestMethod]
    public async Task TheDrainRunsAfterEveryModeIsUnwound()
    {
        // The pop and the rest of the unwind are written first; the drain then waits, still holding the terminal, before the transport is released.
        var (session, terminal, clock) = await OpenPushedAsync(new TerminalOptions { KittyKeyboardFlags = WithReleases });
        var dispose = session.DisposeAsync().AsTask();
        var output = new StringBuilder();
        await WaitUntilAsync(() => { output.Append(Encoding.ASCII.GetString(terminal.TakeOutput().Span)); return output.ToString().Contains($"{Esc}[?1049l", StringComparison.Ordinal); }, "the unwind is written");
        Assert.StartsWith($"{Esc}[<u", output.ToString());
        await Task.Delay(50);
        Assert.IsFalse(dispose.IsCompleted, "the drain is still waiting for the terminal to go quiet");
        clock.Advance(TimeSpan.FromMilliseconds(50));
        await dispose.WaitAsync(Patience);
    }
}
