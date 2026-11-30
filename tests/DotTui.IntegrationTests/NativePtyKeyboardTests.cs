// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text;
using DotTui.Terminal.Pty;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.IntegrationTests;

/// <summary>Runs the real <c>DotTui.TestHost</c> application on a real pseudo-terminal while this test plays the terminal emulator: it answers the capability queries, sees the Kitty
/// keyboard flags pushed and popped, and sends key-release reports late, after the pop, the way a slow link delivers them. Nothing is mocked; it passes only where the operating
/// system provides a Unix PTY.</summary>
[TestClass]
[TestCategory("acceptance:exit-input-drain")]
public sealed class NativePtyKeyboardTests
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

        public async Task WaitForAsync(string expected)
        {
            var deadline = Stopwatch.StartNew();
            while (!Text.Contains(expected, StringComparison.Ordinal))
            {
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

    /// <summary>The release of the quit key: the report that arrives after the flags are popped.</summary>
    private const string StrayReport = Esc + "[113;1:3u";

    private static async Task<(string HostExit, string Left, string Output)> RunAsync(string kittyFlags, bool drain)
    {
        // After the host exits, the shell reads whatever is still waiting on its terminal and prints it in caret notation. It asks for exactly the report's length: macOS has bash 3.2, which drops a
        // partial read when `read -t` times out (bash 4.0 and later keep it), so asking for more would show an empty result whether or not the report was there.
        var script = $"'{TestHostPath()}'; echo \"HOST_EXIT=$?\"; IFS= read -r -t 2 -n {StrayReport.Length} left; echo \"LEFT=[$(printf %s \"$left\" | cat -v)]\"";
        var environment = new Dictionary<string, string?> { ["DOTTUI_TESTHOST_KITTY_FLAGS"] = kittyFlags };
        // The default drain ends after 50 ms of quiet, which a loaded machine can spend between the pop and this test's write. The wide window leaves time for the report to arrive, so a report left
        // for the shell means the drain did not read it. ExitDrainTests covers the default's length.
        environment["DOTTUI_TESTHOST_EXIT_DRAIN"] = drain ? "2000" : "none";
        await using var process = PseudoTerminalProcess.Start(new PtyStartInfo("/bin/bash", ["-c", script], new Size(80, 24)) { Environment = environment });
        var capture = new Capture(process.Stream);

        // The terminal answers the Kitty query and then DA1, the last query, as a real terminal answers in order.
        await capture.WaitForAsync($"{Esc}[c");
        await process.Stream.WriteAsync(Encoding.ASCII.GetBytes($"{Esc}[?0u{Esc}[?62;4c"));

        // Any key makes the application draw, which is when the flags are pushed.
        await Task.Delay(300);
        await process.Stream.WriteAsync(Encoding.ASCII.GetBytes($"{Esc}[97;1:1u"));
        await capture.WaitForAsync($"{Esc}[>{kittyFlags}u");

        // Quit, then let the release of the quit key arrive after the application has popped the flags: it is a report that was already in flight.
        await process.Stream.WriteAsync(Encoding.ASCII.GetBytes($"{Esc}[113;1:1u"));
        await capture.WaitForAsync($"{Esc}[<u");
        await Task.Delay(20);
        await process.Stream.WriteAsync(Encoding.ASCII.GetBytes(StrayReport));

        await process.WaitForExitAsync().WaitAsync(Patience);
        await capture.Completed.WaitAsync(Patience);
        var output = capture.Text;
        var hostExit = System.Text.RegularExpressions.Regex.Match(output, @"HOST_EXIT=\d+").Value;
        var left = System.Text.RegularExpressions.Regex.Matches(output, @"LEFT=\[[^\]]*\]").LastOrDefault()?.Value ?? "";
        return (hostExit, left, output);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task FlagsArePushedOnceAndPoppedOnceAndTheDrainLeavesNoBytesForTheShell()
    {
        RequireUnix();
        var (hostExit, left, output) = await RunAsync(kittyFlags: "3", drain: true);

        Assert.AreEqual("HOST_EXIT=0", hostExit, output.Replace(Esc, "ESC"));
        Assert.AreEqual(1, Count(output, $"{Esc}[>3u"), "the configured flags (disambiguate + event types) are pushed once");
        Assert.AreEqual(1, Count(output, $"{Esc}[<u"), "and popped once");
        Assert.IsLessThan(output.IndexOf($"{Esc}[<u", StringComparison.Ordinal), output.IndexOf($"{Esc}[>3u", StringComparison.Ordinal));
        Assert.AreEqual("LEFT=[]", left, "the release report that arrived after the pop was consumed by the drain, not left for the shell");
    }

    [TestMethod]
    [TestCategory("native-pty")]
    public async Task WithoutTheDrainALateReleaseReachesTheShell()
    {
        RequireUnix();
        var (hostExit, left, output) = await RunAsync(kittyFlags: "3", drain: false);

        Assert.AreEqual("HOST_EXIT=0", hostExit, output.Replace(Esc, "ESC"));
        StringAssert.Contains(left, "^[[113;1:3u", "control: with ExitInputDrain.None the stray report is exactly what the shell would read, so the passing test above proves the drain");
    }
}
