// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text;
using DotTui.Terminal.Emulation;
using DotTui.Terminal.Pty;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.IntegrationTests;

/// <summary>Drives real shells through <see cref="EmbeddedProcess"/> and <see cref="TerminalView"/>: keys are encoded, written to a real pseudo-terminal, interpreted by a real child, and the child's reply is read back from its <see cref="TerminalScreen"/>.</summary>
[TestClass]
[TestCategory("acceptance:embedded-process")]
[TestCategory("native-pty")]
public sealed class EmbeddedProcessTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private static void RequireUnix()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Inconclusive("The shell scripts in these tests need a Unix /bin/sh.");
    }

    private static PtyStartInfo Sh(string script, Size size) => new("/bin/sh", ["-c", script], size);

    private static PtyStartInfo InteractiveSh(Size size) => new("/bin/sh", [], size)
    {
        Environment = new Dictionary<string, string?> { ["PS1"] = "PS> ", ["ENV"] = null, ["HISTFILE"] = null },
    };

    // A view with no flex growth is measured at zero height inside a column; real layouts give the terminal the space left over.
    private static TerminalView FillingView(EmbeddedProcess process) => new(process) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };

    private static List<string> Rows(TerminalScreen screen)
    {
        var cells = screen.Capture();
        var width = screen.Width;
        var rows = new List<string>();
        for (var y = 0; y < screen.Size.Height; y++)
            rows.Add(string.Concat(cells.Skip(y * width).Take(width).Select(c => c.Glyph)).TrimEnd());
        return rows;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string> describe)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > Patience) Assert.Fail($"Timed out. {describe()}");
            await Task.Delay(10);
        }
    }

    private static Task WaitForRowAsync(TerminalScreen screen, Func<string, bool> match, string what) =>
        WaitUntilAsync(() => Rows(screen).Any(match), () => $"Waiting for {what}. Screen:\n{string.Join('\n', Rows(screen))}");

    // BusyBox ash (the /bin/sh of Alpine and other musl systems) follows every prompt with a cursor-position
    // query and drops any input that reaches it in the same read as the screen's immediate reply. A person
    // never types that fast; a test does, so it lets the prompt settle before typing.
    private static readonly TimeSpan PromptSettle = TimeSpan.FromMilliseconds(250);

    private static async Task WaitForPromptAsync(TerminalScreen screen, Func<string, bool> match, string what)
    {
        await WaitForRowAsync(screen, match, what);
        await Task.Delay(PromptSettle);
    }

    [TestMethod]
    public async Task TypingEchoOkIntoAShellShowsOkOnTheScreen()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(InteractiveSh(new Size(60, 10)));
        await WaitForPromptAsync(process.Screen, r => r.StartsWith("PS>", StringComparison.Ordinal), "the shell prompt");

        await process.WriteInputAsync(Encoding.UTF8.GetBytes("echo ok\r"));

        await WaitForRowAsync(process.Screen, r => r == "ok", "a row containing only 'ok' (the command's output)");
    }

    [TestMethod]
    public async Task CompletionReportsTheExitCodeAfterOutputReachedTheScreen()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(Sh("echo goodbye; exit 5", new Size(40, 5)));

        var exit = await process.Completion.WaitAsync(Patience);

        Assert.AreEqual(5, exit);
        Assert.IsTrue(Rows(process.Screen).Any(r => r == "goodbye"), "output printed before exit must already be on the screen");
        Assert.IsTrue(process.Screen.IsDisconnected);
    }

    [TestMethod]
    public async Task WriteInputKeepsCallOrder()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(Sh("stty -echo; read line; echo \"got:$line\"", new Size(60, 5)));

        var writes = new List<ValueTask>();
        foreach (var ch in "abcdefghijklmnopqrstuvwxyz") writes.Add(process.WriteInputAsync(Encoding.ASCII.GetBytes(ch.ToString())));
        writes.Add(process.WriteInputAsync("\r"u8.ToArray()));
        foreach (var w in writes) await w;

        // Characters that arrive before `stty -echo` runs are still echoed, ahead of the reply on the same row.
        await WaitForRowAsync(process.Screen, r => r.EndsWith("got:abcdefghijklmnopqrstuvwxyz", StringComparison.Ordinal), "all 26 characters in order");
    }

    [TestMethod]
    public async Task TerminalViewForwardsKeysTextAndResizesTheChildToItsBounds()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(InteractiveSh(new Size(10, 3)));
        var view = FillingView(process);
        await using var app = new TestApplication(new Column([view]), new Size(50, 8));
        await app.PumpUntilIdleAsync();

        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(view, app.FocusedControl, "the view is focusable and takes focus");

        // Arrange resized the child's terminal to the view; ask the shell what size it sees.
        await WaitForPromptAsync(process.Screen, r => r.StartsWith("PS>", StringComparison.Ordinal), "the shell prompt");
        app.TypeText("stty size");
        app.SendKey(new KeyEvent(Key.Enter));
        await WaitForRowAsync(process.Screen, r => r == "8 50", "'stty size' to report the view's 8 rows by 50 columns");
        Assert.AreEqual(new Size(50, 8), process.Screen.Size);

        // Ctrl+C reaches the child as ETX and is turned into SIGINT by the line discipline: the shell stays alive and prompts again.
        app.TypeText("sleep 100");
        app.SendKey(new KeyEvent(Key.Enter));
        await Task.Delay(300);
        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "c"));
        // Typing before the shell has redrawn its prompt interleaves the echo with the prompt: wait for a bare prompt row first.
        await WaitForPromptAsync(process.Screen, r => r == "PS>", "the shell to prompt again after Ctrl+C interrupted sleep");
        app.TypeText("echo alive");
        app.SendKey(new KeyEvent(Key.Enter));
        await WaitForRowAsync(process.Screen, r => r == "alive", "the shell to survive Ctrl+C and run the next command");

        // The control paints the screen into the application's frame.
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
        var frame = app.CaptureFrame();
        var frameRows = Enumerable.Range(0, frame.Size.Height).Select(y => string.Concat(Enumerable.Range(0, frame.Size.Width).Select(x => frame[x, y].Glyph)).TrimEnd()).ToList();
        CollectionAssert.Contains(frameRows, "alive");
    }

    [TestMethod]
    public async Task BracketedPasteReachesAChildThatAskedForIt()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(Sh("printf '\\033[?2004h'; cat -v", new Size(60, 5)));
        var view = FillingView(process);
        await using var app = new TestApplication(new Column([view]), new Size(60, 5));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        await WaitUntilAsync(() => process.Screen.IsDecModeEnabled(2004), () => "Waiting for the child to enable bracketed paste");

        app.Paste("pasted");

        await WaitForRowAsync(process.Screen, r => r.Contains("^[[200~pasted^[[201~", StringComparison.Ordinal), "cat -v to show the bracketed paste markers");
    }

    [TestMethod]
    public async Task MouseReportsGoToAChildThatEnabledTrackingAtViewRelativeCells()
    {
        RequireUnix();
        await using var process = EmbeddedProcess.Start(Sh("printf '\\033[?1000h\\033[?1006h'; cat -v", new Size(60, 6)));
        var view = FillingView(process);
        await using var app = new TestApplication(new Column([new Label("header"), view]), new Size(60, 6));
        await app.PumpUntilIdleAsync();
        await WaitUntilAsync(() => process.Screen.IsDecModeEnabled(1006) && process.Screen.IsDecModeEnabled(1000), () => "Waiting for the child to enable mouse tracking");

        // Application row 2 is view row 1 (the label takes application row 0), which the child sees 1-based as row 2.
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(4, 2)));
        await app.PumpUntilIdleAsync();

        await WaitForRowAsync(process.Screen, r => r.Contains("^[[<0;5;2M", StringComparison.Ordinal), "cat -v to show the SGR press at column 5, row 2");
        Assert.AreSame(view, app.FocusedControl, "a press focuses the view even though the child consumed it");
    }

    [TestMethod]
    public async Task DisposeStopsTheChild()
    {
        RequireUnix();
        var process = EmbeddedProcess.Start(Sh("sleep 100", new Size(40, 5)));
        var pid = process.Process.ProcessId;

        await process.DisposeAsync();

        Assert.IsTrue(process.Completion.IsCompleted, "disposal waits for the child");
        if (OperatingSystem.IsLinux()) Assert.IsFalse(Directory.Exists($"/proc/{pid}"));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await process.WriteInputAsync("x"u8.ToArray()));
    }
}
