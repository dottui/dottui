// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DotTui.Terminal.Pty;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.IntegrationTests;

/// <summary>Runs the real <c>DotTui.TestHost</c> as a foreground job of a real interactive shell on a real pseudo-terminal, presses Ctrl+Z in it (the host calls <c>SuspendProcessAsync</c>), and checks what a
/// user would see: the terminal modes unwound, the shell reporting a stopped job, <c>fg</c> continuing it, and everything restored and repainted. Nothing is mocked; it passes only where the operating system
/// provides a Unix PTY and a shell with job control.</summary>
[TestClass]
[TestCategory("acceptance:app-suspend")]
public sealed class NativePtySuspendTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private const string Esc = "\x1b";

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

        /// <summary>Waits for <paramref name="expected"/> to appear at or after <paramref name="from"/>, and returns the index just past it.</summary>
        public async Task<int> WaitForAsync(string expected, int from = 0)
        {
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                var at = Text.IndexOf(expected, from, StringComparison.Ordinal);
                if (at >= 0) return at + expected.Length;
                if (deadline.Elapsed > Patience) Assert.Fail($"Timed out waiting for '{expected.Replace(Esc, "ESC")}'. Output so far: {Text.Replace(Esc, "ESC")}");
                await Task.Delay(10);
            }
        }
    }

    private static void RequireUnix()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Inconclusive("Needs a Unix pseudo-terminal.");
    }

    private static string TestHostPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Could not locate the repository root to find DotTui.TestHost.");
        var candidate = Path.Combine(dir.FullName, "tests", "DotTui.TestHost", "bin", "Release", "net10.0", "DotTui.TestHost");
        if (!File.Exists(candidate))
            throw new InvalidOperationException($"{candidate} not found; build tests/DotTui.TestHost (dotnet build -c Release) before running native PTY tests.");
        return candidate;
    }

    private static Task SendAsync(PseudoTerminalProcess process, string text) => process.Stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

    /// <summary>The state letter in <c>/proc/&lt;pid&gt;/stat</c> (Linux): <c>T</c> is stopped, <c>S</c> sleeping, <c>R</c> running.</summary>
    private static char ProcessState(int pid)
    {
        var stat = File.ReadAllText($"/proc/{pid}/stat");
        return stat[(stat.LastIndexOf(')') + 2)..][0];
    }

    private static int Count(string text, string needle, int from = 0)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, from, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public Task CtrlZStopsTheJobAndFgRestoresTheModesAndTheScreen() => SuspendAndResumeAsync(launcher: "");

    /// <summary>Regression: the host stopped its group and then raised a second SIGSTOP on the calling thread.
    /// When the first stop landed before the second was raised, the second fired after <c>fg</c> and the job
    /// stopped again at once. On one processor that ordering is the usual one, so the host is pinned to one.</summary>
    [TestMethod]
    [TestCategory("native-pty")]
    public Task CtrlZThenFgResumesOnceWhenTheHostHasOneProcessor()
    {
        if (!OperatingSystem.IsLinux()) Assert.Inconclusive("Pins the host with taskset, which is Linux-only.");
        var taskset = new[] { "/usr/bin/taskset", "/bin/taskset" }.FirstOrDefault(File.Exists);
        if (taskset is null) Assert.Inconclusive("taskset is not installed.");
        var allowed = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Cpus_allowed_list:", StringComparison.Ordinal));
        var processor = Regex.Match(allowed, @"\d+").Value;
        return SuspendAndResumeAsync(launcher: $"{taskset} -c {processor} ");
    }

    private static async Task SuspendAndResumeAsync(string launcher)
    {
        RequireUnix();
        var host = launcher + "'" + TestHostPath() + "'";
        await using var process = PseudoTerminalProcess.Start(new PtyStartInfo("/bin/bash", ["--norc", "--noprofile", "-i"], new Size(80, 24)) { Environment = new Dictionary<string, string?> { ["PS1"] = "SHELL> " } });
        var capture = new Capture(process.Stream);

        // The host is a foreground job of an interactive shell, like a program the user started.
        await SendAsync(process, $"{host}\r");
        var queried = await capture.WaitForAsync($"{Esc}[c");
        await SendAsync(process, $"{Esc}[?0u{Esc}[?62;4c"); // the Kitty query and DA1, the last query, answered in order
        await capture.WaitForAsync("DotTui TestHost ready");
        await Task.Delay(300);
        await SendAsync(process, $"{Esc}[97;1:1u"); // a key makes the next frame push the Kitty flags
        var flagsPushed = await capture.WaitForAsync($"{Esc}[>1u", queried);
        var altScreenEntered = capture.Text.IndexOf($"{Esc}[?1049h", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, altScreenEntered, "the host entered the alternate screen");

        // Ctrl+Z: the host unwinds its modes, then stops its own process group.
        await SendAsync(process, $"{Esc}[122;5u");
        var unwound = await capture.WaitForAsync($"{Esc}[?1049l", flagsPushed);
        Assert.IsGreaterThanOrEqualTo(0, capture.Text.IndexOf($"{Esc}[<u", flagsPushed, StringComparison.Ordinal), "the Kitty flags were popped before the screen was handed back");
        var stopped = await capture.WaitForAsync("Stopped", unwound);

        // The shell reports a stopped job, and the kernel agrees: the host is in state T and writes nothing more.
        await SendAsync(process, "echo HOSTPID=$(jobs -p)END\r");
        var pidText = Regex.Match(capture.Text[stopped..], @"HOSTPID=(\d+)END");
        for (var i = 0; i < 500 && !pidText.Success; i++) { await Task.Delay(10); pidText = Regex.Match(capture.Text[stopped..], @"HOSTPID=(\d+)END"); }
        Assert.IsTrue(pidText.Success, capture.Text.Replace(Esc, "ESC"));
        var hostPid = int.Parse(pidText.Groups[1].Value);
        if (OperatingSystem.IsLinux()) Assert.AreEqual('T', ProcessState(hostPid), "the host process is stopped (SIGSTOP), not merely idle");
        Assert.AreEqual(0, Count(capture.Text, $"{Esc}[?1049h", unwound), "no screen is drawn while the job is stopped");

        // fg sends SIGCONT: the host re-enters raw mode, enables its modes again and repaints in full.
        var before = capture.Text.Length;
        await SendAsync(process, "fg\r");
        var restored = await capture.WaitForAsync($"{Esc}[?1049h", before);
        await capture.WaitForAsync("RESUMED stopped=True", restored);
        var afterResume = capture.Text[before..];
        foreach (var mode in new[] { $"{Esc}[?1006h", $"{Esc}[?1003h", $"{Esc}[?1004h", $"{Esc}[?2004h" })
            StringAssert.Contains(afterResume, mode, $"{mode.Replace(Esc, "ESC")} must be enabled again after the resume");
        StringAssert.Contains(afterResume, $"{Esc}[>1u", "the Kitty flags are pushed again with the repaint");
        if (OperatingSystem.IsLinux()) Assert.AreNotEqual('T', ProcessState(hostPid), "SIGCONT resumed the host");

        // The resumed host still takes input, and quitting returns the terminal to the shell.
        await SendAsync(process, $"{Esc}[113;1:1u");
        await capture.WaitForAsync($"{Esc}[?1049l", restored);
        await Task.Delay(100);
        await SendAsync(process, "echo HOSTDONE\r");
        await capture.WaitForAsync("HOSTDONE", restored);
        await SendAsync(process, "exit\r");
        await process.WaitForExitAsync().WaitAsync(Patience);
        await capture.Completed.WaitAsync(Patience);
    }
}
