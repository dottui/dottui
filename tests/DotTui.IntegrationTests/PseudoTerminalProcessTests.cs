// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DotTui.Terminal.Pty;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.IntegrationTests;

/// <summary>Runs real children on real pseudo-terminals: nothing is mocked, so these only pass where the operating system provides a PTY (Unix) or ConPTY (Windows).</summary>
[TestClass]
[TestCategory("acceptance:pty-process")]
public sealed class PseudoTerminalProcessTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>Collects everything a process writes so a test can wait for text rather than sleep.</summary>
    private sealed class Capture
    {
        private readonly StringBuilder _text = new();
        private readonly Task _pump;

        public Capture(Stream stream) => _pump = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            var decoder = Encoding.UTF8.GetDecoder();
            var chars = new char[4096];
            while (true)
            {
                int n;
                try { n = await stream.ReadAsync(buffer); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { return; }
                if (n == 0) return;
                var count = decoder.GetChars(buffer, 0, n, chars, 0);
                lock (_text) _text.Append(chars, 0, count);
            }
        });

        public string Text { get { lock (_text) return _text.ToString(); } }

        public Task Completed => _pump;

        public async Task WaitForAsync(string expected)
        {
            var deadline = Stopwatch.StartNew();
            while (!Text.Contains(expected, StringComparison.Ordinal))
            {
                if (deadline.Elapsed > Patience) Assert.Fail($"Timed out waiting for '{expected}'. Output so far: {Text}");
                await Task.Delay(10);
            }
        }
    }

    private static void RequireUnix()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Inconclusive("Needs a Unix pseudo-terminal.");
    }

    private static PtyStartInfo Sh(string script, Size? size = null) =>
        new("/bin/sh", ["-c", script], size ?? new Size(80, 24));

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task ChildSeesAControllingTerminalOfTheRequestedSizeAndTerm()
    {
        RequireUnix();
        await using var process = PseudoTerminalProcess.Start(Sh("tty; stty size; echo $TERM"));
        var capture = new Capture(process.Stream);

        var exit = await process.WaitForExitAsync().WaitAsync(Patience);
        await capture.Completed.WaitAsync(Patience);

        Assert.AreEqual(0, exit);
        StringAssert.Contains(capture.Text, OperatingSystem.IsMacOS() ? "/dev/ttys" : "/dev/pts/", "tty should name the pseudo-terminal slave.");
        StringAssert.Contains(capture.Text, "24 80", "stty size prints rows then columns.");
        StringAssert.Contains(capture.Text, "xterm-256color");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task ResizeIsVisibleToTheRunningChild()
    {
        RequireUnix();
        await using var process = PseudoTerminalProcess.Start(Sh("echo ready; read line; stty size"));
        var capture = new Capture(process.Stream);
        await capture.WaitForAsync("ready");

        process.Resize(new Size(100, 30));
        await process.Stream.WriteAsync("\n"u8.ToArray());

        await capture.WaitForAsync("30 100");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task ExitCodeAndSignalDeathAreReported()
    {
        RequireUnix();
        await using var normal = PseudoTerminalProcess.Start(Sh("exit 7"));
        Assert.AreEqual(7, await normal.WaitForExitAsync().WaitAsync(Patience));

        await using var killed = PseudoTerminalProcess.Start(Sh("kill -9 $$"));
        Assert.AreEqual(128 + 9, await killed.WaitForExitAsync().WaitAsync(Patience));
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task CtrlCOnTheMasterInterruptsTheForegroundJob()
    {
        RequireUnix();
        await using var process = PseudoTerminalProcess.Start(Sh("echo ready; sleep 100"));
        var capture = new Capture(process.Stream);
        await capture.WaitForAsync("ready");

        await process.Stream.WriteAsync(new byte[] { 0x03 });

        var exit = await process.WaitForExitAsync().WaitAsync(Patience);
        Assert.AreNotEqual(0, exit, "SIGINT from the line discipline should have ended the shell and its sleep.");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task DisposeKillsAChildThatIgnoresHangup()
    {
        RequireUnix();
        var process = PseudoTerminalProcess.Start(Sh("trap '' HUP; echo ready; while :; do sleep 1; done"));
        var capture = new Capture(process.Stream);
        await capture.WaitForAsync("ready");
        var pid = process.ProcessId;

        var watch = Stopwatch.StartNew();
        await process.DisposeAsync();
        watch.Stop();

        Assert.IsTrue(process.WaitForExitAsync().IsCompletedSuccessfully, "Dispose should wait for the child to be reaped.");
        Assert.AreEqual(128 + 9, await process.WaitForExitAsync(), "SIGHUP was ignored, so SIGKILL must have ended it.");
        Assert.IsTrue(watch.Elapsed >= TimeSpan.FromSeconds(1.5), $"SIGKILL should only follow a ~2 s grace period, took {watch.Elapsed}.");
        if (OperatingSystem.IsLinux()) Assert.IsFalse(Directory.Exists($"/proc/{pid}"), "The child must be gone (reaped) after DisposeAsync.");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task DisposeEndsAChildThatHonoursHangupPromptly()
    {
        RequireUnix();
        var process = PseudoTerminalProcess.Start(Sh("echo ready; sleep 100"));
        var capture = new Capture(process.Stream);
        await capture.WaitForAsync("ready");

        var watch = Stopwatch.StartNew();
        await process.DisposeAsync();

        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"SIGHUP should be enough, took {watch.Elapsed}.");
        Assert.IsTrue(process.WaitForExitAsync().IsCompleted);
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task EnvironmentOverridesRemovalsAndWorkingDirectoryApply()
    {
        RequireUnix();
        var info = Sh("echo \"foo=$FOO home=${HOME-unset} term=$TERM\"; pwd") with
        {
            WorkingDirectory = "/tmp",
            Environment = new Dictionary<string, string?> { ["FOO"] = "bar", ["HOME"] = null, ["TERM"] = "vt100" },
        };
        await using var process = PseudoTerminalProcess.Start(info);
        var capture = new Capture(process.Stream);

        await process.WaitForExitAsync().WaitAsync(Patience);
        await capture.Completed.WaitAsync(Patience);

        StringAssert.Contains(capture.Text, "foo=bar home=unset term=vt100");
        // pwd prints the physical directory: on macOS /tmp is a symbolic link to /private/tmp.
        var physicalTmp = Directory.ResolveLinkTarget("/tmp", returnFinalTarget: true)?.FullName ?? "/tmp";
        StringAssert.Contains(capture.Text, "\n" + physicalTmp);
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public void StartingAMissingProgramThrowsWin32Exception()
    {
        RequireUnix();
        var e = Assert.ThrowsExactly<Win32Exception>(() => PseudoTerminalProcess.Start(new PtyStartInfo("/definitely/not/here", [], new Size(80, 24))));
        StringAssert.Contains(e.Message, "/definitely/not/here");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task ReadReportsEndOfStreamAfterTheChildExits()
    {
        RequireUnix();
        await using var process = PseudoTerminalProcess.Start(Sh("echo done"));
        var capture = new Capture(process.Stream);

        await capture.Completed.WaitAsync(Patience);

        StringAssert.Contains(capture.Text, "done");
    }

    // Not executable on this repository's Linux development host; it runs in the windows-2022 and win-arm64 lanes of native.yml.
    [TestMethod]
    [TestCategory("native-pty")]
    public async Task WindowsConPtyRunsCmdAndReturnsItsOutputAndExitCode()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Inconclusive("Needs Windows ConPTY."); return; }
        await using var process = PseudoTerminalProcess.Start(new PtyStartInfo("cmd.exe", ["/c", "echo hi & exit 3"], new Size(80, 24)));
        var capture = new Capture(process.Stream);

        await capture.WaitForAsync("hi");

        Assert.AreEqual(3, await process.WaitForExitAsync().WaitAsync(Patience));
    }
}
