// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;

namespace DotTui.UnitTests;

/// <summary>Application.SuspendAsync hands the terminal to an action (an editor, a pager, the shell) and takes it back: modes unwound in reverse, input and drawing stopped, everything restored and repainted after.</summary>
[TestClass]
[TestCategory("acceptance:app-suspend")]
public sealed class ApplicationSuspendTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private sealed class KeyProbe : Control
    {
        public KeyProbe() => Focusable = true;
        public List<KeyEvent> Seen { get; } = [];
        public string Text { get; set; } = "probe";
        protected internal override bool OnKey(KeyEvent e) { Seen.Add(e); return true; }
        protected override void RenderCore(Frame frame) => frame.Buffer.PutText(new Point(Bounds.X, Bounds.Y), Text);
        protected override DesiredSize MeasureCore(MeasureConstraint constraint) => new(10, 1);
    }

    private static string Take(TestApplication app) => Encoding.UTF8.GetString(app.TakeOutput().Span);

    private static int IndexOf(string haystack, string needle, int from = 0)
    {
        var at = haystack.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, at, $"'{needle.Replace("\x1b", "ESC")}' was not written (from {from}): {haystack.Replace("\x1b", "ESC")}");
        return at;
    }

    // The same order the session itself documents: unwound strictly in reverse of how they were enabled.
    private static readonly string[] Unwind = ["\x1b[?2004l", "\x1b[?1004l", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l"];
    private static readonly string[] Rewind = ["\x1b[?1049h", "\x1b[?25l", "\x1b[?7l", "\x1b[?1006h", "\x1b[?1003h", "\x1b[?1004h", "\x1b[?2004h"];

    private static void AssertInOrder(string output, string[] sequences)
    {
        var from = 0;
        foreach (var sequence in sequences) from = IndexOf(output, sequence, from) + sequence.Length;
    }

    [TestMethod]
    public async Task ModesAreUnwoundInReverseBeforeTheActionAndRestoredInOrderAfter()
    {
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        app.TakeOutput();

        string? during = null;
        await app.Application.SuspendAsync(_ => { during = Take(app); return ValueTask.CompletedTask; }).AsTask().WaitAsync(Patience);

        Assert.IsNotNull(during, "the action ran");
        AssertInOrder(during, Unwind);
        Assert.DoesNotContain("probe", during, "nothing is drawn once the terminal has been released");
        var after = Take(app);
        AssertInOrder(after, Rewind);
    }

    [TestMethod]
    public async Task TheScreenIsRepaintedInFullAfterwardsEvenThoughNothingChanged()
    {
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        app.TakeOutput();

        await app.Application.SuspendAsync(_ => ValueTask.CompletedTask).AsTask().WaitAsync(Patience);

        var after = Take(app);
        Assert.Contains("probe", after, "an unchanged frame would diff to nothing; the repaint must write every cell again");
        Assert.IsGreaterThan(IndexOf(after, "\x1b[?2004h"), IndexOf(after, "probe"), "the repaint follows the modes");
    }

    [TestMethod]
    public async Task AnExceptionInTheActionStillRestoresAndRepaintsAndReachesTheCaller()
    {
        var probe = new KeyProbe();
        await using var app = new TestApplication(probe, new Size(20, 3));
        app.Application.SetFocus(probe);
        app.TakeOutput();

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            app.Application.SuspendAsync(_ => throw new InvalidOperationException("editor crashed")).AsTask().WaitAsync(Patience));

        Assert.AreEqual("editor crashed", failure.Message);
        var output = Take(app);
        AssertInOrder(output, Unwind);
        AssertInOrder(output, Rewind);
        Assert.Contains("probe", output);

        app.Press("x");
        await app.PumpUntilIdleAsync();
        Assert.HasCount(1, probe.Seen, "the application is running normally again");
    }

    [TestMethod]
    public async Task ACanceledActionStillRestoresTheTerminal()
    {
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        app.TakeOutput();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            app.Application.SuspendAsync(async token => { await cts.CancelAsync(); token.ThrowIfCancellationRequested(); await Task.CompletedTask; }, cts.Token).AsTask().WaitAsync(Patience));

        AssertInOrder(Take(app), Rewind);
    }

    [TestMethod]
    public async Task InputIsNotReadAndNothingIsDrawnWhileTheActionRuns()
    {
        var probe = new KeyProbe();
        await using var app = new TestApplication(probe, new Size(20, 3));
        app.Application.SetFocus(probe);
        app.TakeOutput();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var suspended = app.Application.SuspendAsync(async _ => { entered.SetResult(); await release.Task; }).AsTask();
        await entered.Task.WaitAsync(Patience);
        app.TakeOutput();

        // Typed into the terminal while an editor owns it: those bytes belong to the editor.
        app.Press("x");
        probe.Text = "changed";
        probe.Invalidate();
        app.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(100);
        Assert.IsEmpty(probe.Seen, "the application must not take input while the action owns the terminal");
        Assert.AreEqual("", Take(app), "and must not draw over it");
        Assert.IsFalse(suspended.IsCompleted);

        release.SetResult();
        await suspended.WaitAsync(Patience);
        await app.PumpUntilIdleAsync();

        Assert.Contains("changed", Take(app), "the repaint after the action shows the state as it is now");
        Assert.HasCount(1, probe.Seen, "the key waiting in the terminal is read once the application owns it again");
    }

    [TestMethod]
    public async Task SuspendingWhileAlreadySuspendedIsRejected()
    {
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var suspended = app.Application.SuspendAsync(async _ => { entered.SetResult(); await release.Task; }).AsTask();
        await entered.Task.WaitAsync(Patience);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => app.Application.SuspendAsync(_ => ValueTask.CompletedTask).AsTask().WaitAsync(Patience));

        release.SetResult();
        await suspended.WaitAsync(Patience);
    }

    [TestMethod]
    public async Task SuspendingAnApplicationThatIsNotRunningThrows()
    {
        await using var application = new Application();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => application.SuspendAsync(_ => ValueTask.CompletedTask).AsTask().WaitAsync(Patience));
    }

    [TestMethod]
    public async Task TheActionMustNotBeNull()
    {
        await using var application = new Application();

        Assert.Throws<ArgumentNullException>(() => application.SuspendAsync(null!));
    }

    [TestMethod]
    public async Task SuspendProcessStopsTheProcessGroupBetweenTheUnwindAndTheRestore()
    {
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        app.TakeOutput();
        string? atStop = null;
        app.Application.ProcessGroupStopper = () => { atStop = Take(app); return true; };

        var stopped = await app.Application.SuspendProcessAsync().AsTask().WaitAsync(Patience);

        if (OperatingSystem.IsWindows())
        {
            Assert.IsFalse(stopped, "Windows has no process groups to stop");
            Assert.IsNull(atStop);
            return;
        }
        Assert.IsTrue(stopped);
        Assert.IsNotNull(atStop, "the process is stopped from inside the suspension");
        AssertInOrder(atStop, Unwind);
        Assert.DoesNotContain("\x1b[?1049h", atStop, "the terminal is still released when the process stops");
        AssertInOrder(Take(app), Rewind);
    }

    [TestMethod]
    public async Task SuspendProcessReportsAStopThatFailed()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("No process groups on Windows.");
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        app.Application.ProcessGroupStopper = () => false;

        Assert.IsFalse(await app.Application.SuspendProcessAsync().AsTask().WaitAsync(Patience));
        Assert.Contains("probe", Take(app), "the terminal is restored and repainted whether or not the signal could be sent");
    }

    [TestMethod]
    public async Task TheTestApplicationCountsProcessStopsWithoutStoppingTheTestProcess()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("No process groups on Windows.");
        await using var app = new TestApplication(new KeyProbe(), new Size(20, 3));
        Assert.AreEqual(0, app.ProcessStopCount);

        Assert.IsTrue(await app.Application.SuspendProcessAsync().AsTask().WaitAsync(Patience));
        Assert.IsTrue(await app.Application.SuspendProcessAsync().AsTask().WaitAsync(Patience));

        Assert.AreEqual(2, app.ProcessStopCount);
    }

    [TestMethod]
    public void SharedPendingSignalsReadsTheShdPndMaskOfAProcStatusText()
    {
        const string status = "Name:\tDotTui.TestHost\nSigPnd:\t0000000000000000\nShdPnd:\t0000000000040000\nSigBlk:\t0000000000000000\n";
        Assert.AreEqual(1UL << 18, DotTui.Terminal.Native.ProcessGroup.SharedPendingSignals(status), "SIGSTOP is signal 19, bit 18");
        Assert.AreEqual(0UL, DotTui.Terminal.Native.ProcessGroup.SharedPendingSignals("Name:\tx\nShdPnd:\t0000000000000000\n"));
        Assert.AreEqual(0UL, DotTui.Terminal.Native.ProcessGroup.SharedPendingSignals("Name:\tx\n"), "a status text with no ShdPnd line reads as nothing pending");
    }
}
