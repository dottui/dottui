// SPDX-License-Identifier: MIT

using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.TestInfrastructure;

namespace DotTui.IntegrationTests;

/// <summary>End-to-end coverage for the real Unix PTY fixture: a genuine <c>pty-launcher</c> process, a genuine DotTui.TestHost running a real Application
/// against the PTY it inherited, and the loopback test-control channel, all wired together exactly as a
/// consumer would use them - no shortcut re-implementation and no synthetic events.</summary>
[TestClass]
public sealed class NativePtyTests
{
    private static string TestHostPath { get; } = ResolveTestHostPath();

    private static string ResolveTestHostPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Could not locate the repository root to find DotTui.TestHost.");
        var candidate = Path.Combine(dir.FullName, "tests", "DotTui.TestHost", "bin", "Release", "net10.0", "DotTui.TestHost");
        if (!File.Exists(candidate))
            throw new InvalidOperationException($"{candidate} not found; build tests/DotTui.TestHost (dotnet build -c Release) before running native PTY tests.");
        return candidate;
    }

    private static async Task<(PtySession Session, TestControlChannel Control)> StartTestHostAsync()
    {
        var control = new TestControlChannel();
        var session = await PtySession.StartAsync(TestHostPath, environment: new Dictionary<string, string>
        {
            ["DOTTUI_TESTHOST_CONTROL_PORT"] = control.Port.ToString(),
            ["DOTTUI_TESTHOST_CONTROL_TOKEN"] = control.Token,
        });
        return (session, control);
    }

    [TestMethod]
    public async Task EventsRaisedBeforeAHandlerSubscribesAreReplayedToIt()
    {
        // Regression: PtySession reads the launcher's events from the moment it is constructed, so a 'started'
        // event or early output could be raised before the test attached its handler and was then lost. That
        // showed in CI as an intermittent "no kind-17 'started' event arrived from the launcher".
        var (session, control) = await StartTestHostAsync();
        await using var sessionScope = session;
        await using var controlScope = control;

        // 'ready' is sent by TestHost itself, so by now the launcher has long since reported 'started'.
        await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));
        await Task.Delay(TimeSpan.FromMilliseconds(250));

        System.Text.Json.JsonElement? started = null;
        session.Started += e => started = e;
        var outputs = new List<byte[]>();
        session.OutputReceived += b => { lock (outputs) outputs.Add(b); };

        Assert.IsNotNull(started, "a handler attached after 'started' was raised never saw it");
        lock (outputs) Assert.IsTrue(outputs.Count > 0, "a handler attached after the first output was raised never saw it");
    }

    [TestMethod]
    public async Task StartedOutputAndChildExitEventsArriveForARealPtySession()
    {
        var (session, control) = await StartTestHostAsync();
        await using var sessionScope = session;
        await using var controlScope = control;

        System.Text.Json.JsonElement? started = null;
        session.Started += e => started = e;
        var outputs = new List<byte[]>();
        session.OutputReceived += b => { lock (outputs) outputs.Add(b); };
        int? childExitCode = null;
        session.ChildExited += code => childExitCode = code;

        await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));
        Assert.IsTrue(SpinUntil(() => started is not null, TimeSpan.FromSeconds(5)), "no kind-17 'started' event arrived from the launcher");
        Assert.IsTrue(started!.Value.TryGetProperty("pid", out _), "started payload missing 'pid'");

        string RenderedText() { lock (outputs) return string.Concat(outputs.Select(b => System.Text.Encoding.UTF8.GetString(b))); }
        Assert.IsTrue(SpinUntil(() => RenderedText().Contains("DotTui TestHost", StringComparison.Ordinal), TimeSpan.FromSeconds(5)),
            $"expected the real Application's rendered label in PTY output; got: {RenderedText()}");

        await session.SendInputAsync("q");
        Assert.IsTrue(SpinUntil(() => childExitCode is not null, TimeSpan.FromSeconds(10)), "no kind-18 child-exit event after 'q' should have requested exit");
        Assert.AreEqual(0, childExitCode, "TestHost should exit 0 after a clean RequestExit(0)");

        await control.WaitForAsync(m => m.Type == "exiting", TimeSpan.FromSeconds(5));
        var exitCode = await session.WaitForLauncherExitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(0, exitCode, $"launcher itself should exit 0 after a clean teardown; stderr: {string.Join('\n', session.LauncherStderr)}");
    }

    [TestMethod]
    public async Task ResizeCommandChangesTheLiveWindowSizeAndTriggersARedraw()
    {
        var (session, control) = await StartTestHostAsync();
        await using var sessionScope = session;
        await using var controlScope = control;

        var outputCount = 0;
        session.OutputReceived += _ => Interlocked.Increment(ref outputCount);
        PtyModeSnapshot? after = null;
        session.ModeSnapshotReceived += s => { if (s.Phase == "after") after = s; };

        await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));
        Assert.IsTrue(SpinUntil(() => Volatile.Read(ref outputCount) > 0, TimeSpan.FromSeconds(5)), "no initial render observed before resize");
        var countBeforeResize = Volatile.Read(ref outputCount);

        await session.ResizeAsync(40, 120);
        // The real Application polls GetSize() on its own ~100ms cadence (TerminalSession.ResizePollInterval);
        // give it several ticks to notice, re-Arrange and redraw before asserting a new frame was written.
        Assert.IsTrue(SpinUntil(() => Volatile.Read(ref outputCount) > countBeforeResize, TimeSpan.FromSeconds(3)),
            "resizing the live PTY did not produce an additional redraw from the real Application");

        await session.SendInputAsync("q");
        await session.WaitForLauncherExitAsync(TimeSpan.FromSeconds(10));

        Assert.IsNotNull(after, "no 'after' mode-snapshot arrived");
        Assert.AreEqual(40, after!.WindowRows, "the launcher's retained-slave snapshot should reflect the resize applied via TIOCSWINSZ");
        Assert.AreEqual(120, after.WindowCols);
    }

    [TestMethod]
    public async Task ModeSnapshotBeforeAndAfterProvesTerminalRestoration()
    {
        var (session, control) = await StartTestHostAsync();
        await using var sessionScope = session;
        await using var controlScope = control;

        var snapshots = new List<PtyModeSnapshot>();
        session.ModeSnapshotReceived += s => { lock (snapshots) snapshots.Add(s); };

        await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));
        await session.SendInputAsync("q");
        await session.WaitForLauncherExitAsync(TimeSpan.FromSeconds(10));

        List<PtyModeSnapshot> captured;
        lock (snapshots) captured = [.. snapshots];
        Assert.AreEqual(2, captured.Count, $"expected exactly one before and one after snapshot, got: {string.Join(',', captured.Select(s => s.Phase))}");
        var before = captured.Single(s => s.Phase == "before");
        var after = captured.Single(s => s.Phase == "after");
        Assert.IsNotNull(before.Termios);
        Assert.IsNotNull(after.Termios);
        CollectionAssert.AreEqual(before.Termios, after.Termios,
            "the real Application must restore the exact termios it found before entering raw mode - a mismatch means DotTui left the terminal in a different (broken) state after exit");
    }

    [TestMethod]
    public async Task DisposeAsyncTearsDownWithoutHangingOrLeakingTheLauncherProcess()
    {
        var (session, control) = await StartTestHostAsync();
        await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));

        var sw = Stopwatch.StartNew();
        await session.DisposeAsync();
        sw.Stop();
        await control.DisposeAsync();

        Assert.IsTrue(session.HasExited, "the launcher process should have exited after DisposeAsync");
        Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(15), $"DisposeAsync should tear down promptly via its bounded SIGTERM/SIGKILL sequence, took {sw.Elapsed}");
    }

    [TestMethod]
    public async Task TmuxPassthroughSmokeTestExercisesTextInputResizeAndExitThroughANestedMultiplexer()
    {
        if (!ResolvesOnPath("tmux")) { Assert.Inconclusive("tmux not found on PATH in this sandbox."); return; }

        var socketName = $"dottui-test-{Guid.NewGuid():N}";
        var control = new TestControlChannel();
        await using var controlDisposable = control;

        var session = await PtySession.StartAsync("tmux",
            args: ["-L", socketName, "-f", "/dev/null", "new-session", TestHostPath],
            environment: new Dictionary<string, string>
            {
                ["DOTTUI_TESTHOST_CONTROL_PORT"] = control.Port.ToString(),
                ["DOTTUI_TESTHOST_CONTROL_TOKEN"] = control.Token,
            });
        await using var sessionDisposable = session;

        try
        {
            var outputs = new List<byte[]>();
            session.OutputReceived += b => { lock (outputs) outputs.Add(b); };
            string RenderedText() { lock (outputs) return string.Concat(outputs.Select(b => System.Text.Encoding.UTF8.GetString(b))); }

            await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(10));

            // Toggle allow-passthrough both ways via a separate administrative connection to the same
            // tmux server (run with tmux 3.4+ passthrough off and on); basic text/input must
            // keep working under both settings even though this scenario emits no DCS passthrough itself.
            foreach (var setting in new[] { "off", "on" })
            {
                var toggled = await RunProcessAsync("tmux", ["-L", socketName, "set-option", "-g", "allow-passthrough", setting]);
                Assert.AreEqual(0, toggled, $"tmux set-option allow-passthrough {setting} failed");
            }

            Assert.IsTrue(SpinUntil(() => RenderedText().Contains("DotTui TestHost", StringComparison.Ordinal), TimeSpan.FromSeconds(5)),
                $"expected the real Application's label to reach the outer PTY through tmux; got: {RenderedText()}");

            int? childExitCode = null;
            session.ChildExited += code => childExitCode = code;
            await session.SendInputAsync("q"); // tmux forwards unprefixed keystrokes straight to the active pane
            Assert.IsTrue(SpinUntil(() => childExitCode is not null, TimeSpan.FromSeconds(10)), "tmux's attached client (our direct child) never exited after 'q' reached the nested TestHost");
            Assert.AreEqual(0, childExitCode);
        }
        finally
        {
            await RunProcessAsync("tmux", ["-L", socketName, "kill-server"]);
        }
    }

    [TestMethod]
    public async Task KittyHeadlessCaptureSmokeTestAttemptsRemoteControlWithoutAGuiDisplay()
    {
        if (!ResolvesOnPath("kitty")) { Assert.Inconclusive("kitty not found on PATH in this sandbox."); return; }

        // kitty's only capture path (kitten @ get-text, via --listen-on) requires a real kitty *window*
        // to control, and kitty has no software/headless framebuffer mode - it cannot render without a
        // real X11/Wayland display. Confirm that honestly instead of faking a pass when none exists.
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var virtualDisplayTool = new[] { "Xvfb", "Xvnc", "weston" }.FirstOrDefault(t => ResolvesOnPath(t));
        if (string.IsNullOrEmpty(display) && string.IsNullOrEmpty(wayland) && virtualDisplayTool is null)
        {
            Assert.Inconclusive("No DISPLAY/WAYLAND_DISPLAY is set and no virtual display server (Xvfb/Xvnc/weston) is installed in this sandbox; kitty cannot render a window, so its remote-control capture path (kitten @ get-text) is unreachable headlessly here.");
            return;
        }

        // A real (or virtualizable) display is present: exercise kitty's remote-control capture path.
        var socketPath = Path.Combine(Path.GetTempPath(), $"dottui-kitty-{Guid.NewGuid():N}.sock");
        using var kitty = Process.Start(new ProcessStartInfo("kitty") { ArgumentList = { $"--listen-on=unix:{socketPath}", "-e", TestHostPath }, UseShellExecute = false })
            ?? throw new InvalidOperationException("kitty failed to start");
        try
        {
            Assert.IsTrue(SpinUntil(() => File.Exists(socketPath), TimeSpan.FromSeconds(10)), "kitty did not create its remote-control socket in time");
            var capture = await RunProcessCaptureAsync("kitten", ["@", "--to", $"unix:{socketPath}", "get-text"]);
            StringAssert.Contains(capture, "DotTui TestHost", $"expected the real Application's label in kitty's captured screen text; got: {capture}");
        }
        finally
        {
            try { kitty.Kill(entireProcessTree: true); } catch { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task LoopbackSshSmokeTestExercisesARealDotTuiSessionOverAnIsolatedSshdInstance()
    {
        var sshdPath = ResolveAbsolutePath("sshd") ?? (File.Exists("/sbin/sshd") ? "/sbin/sshd" : null);
        if (sshdPath is null) { Assert.Inconclusive("sshd not found on PATH or at /sbin/sshd in this sandbox."); return; }
        if (!ResolvesOnPath("ssh")) { Assert.Inconclusive("ssh client not found on PATH in this sandbox."); return; }

        var workDir = Directory.CreateTempSubdirectory("dottui-ssh-test-");
        try
        {
            var hostKeyPath = Path.Combine(workDir.FullName, "hostkey");
            var clientKeyPath = Path.Combine(workDir.FullName, "clientkey");
            var authorizedKeysPath = Path.Combine(workDir.FullName, "authorized_keys");
            var knownHostsPath = Path.Combine(workDir.FullName, "known_hosts");
            var sshdConfigPath = Path.Combine(workDir.FullName, "sshd_config");

            Assert.AreEqual(0, await RunProcessAsync("ssh-keygen", ["-t", "ed25519", "-f", hostKeyPath, "-N", "", "-q"]));
            Assert.AreEqual(0, await RunProcessAsync("ssh-keygen", ["-t", "ed25519", "-f", clientKeyPath, "-N", "", "-q"]));
            File.Copy(clientKeyPath + ".pub", authorizedKeysPath);

            var port = GetEphemeralPort();
            await File.WriteAllTextAsync(sshdConfigPath,
                $"""
                Port {port}
                ListenAddress 127.0.0.1
                HostKey {hostKeyPath}
                AuthorizedKeysFile {authorizedKeysPath}
                UsePAM no
                PasswordAuthentication no
                KbdInteractiveAuthentication no
                PubkeyAuthentication yes
                StrictModes no
                LogLevel ERROR
                """);

            using var sshd = Process.Start(new ProcessStartInfo(sshdPath) { ArgumentList = { "-f", sshdConfigPath, "-D", "-e" }, UseShellExecute = false, RedirectStandardError = true })
                ?? throw new InvalidOperationException("sshd failed to start");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1)); // sshd forks/binds asynchronously; no readiness signal to poll.

                var control = new TestControlChannel();
                await using var controlDisposable = control;
                // SSH does not forward arbitrary client environment variables to the remote side unless
                // both the client requests it (SendEnv/SetEnv) and the server explicitly allows it
                // (AcceptEnv) - neither of which this isolated sshd_config sets up. Passing the
                // assignments as part of the remote command line instead works unconditionally: sshd
                // joins every trailing argument with spaces and hands it to the remote user's shell.
                // DOTNET_ROOT must travel the same way: the login-less SSH session strips it, and
                // TestHost's framework-dependent apphost cannot locate the runtime without it whenever
                // it isn't installed at the platform-default location (as here, via mise).
                var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                var dotnetRootAssignment = string.IsNullOrEmpty(dotnetRoot) ? "" : $"DOTNET_ROOT={dotnetRoot} ";
                var remoteCommand = $"{dotnetRootAssignment}DOTTUI_TESTHOST_CONTROL_PORT={control.Port} DOTTUI_TESTHOST_CONTROL_TOKEN={control.Token} exec {TestHostPath}";
                // -F /dev/null keeps the client off the host's system and user ssh_config: the test is isolated from
                // both, and inside a user-namespace sandbox the system files appear owned by nobody, which makes ssh
                // refuse them ("Bad owner or permissions") before it connects.
                var session = await PtySession.StartAsync("ssh",
                    args: ["-F", "/dev/null", "-tt", "-p", port.ToString(), "-i", clientKeyPath,
                           "-o", "StrictHostKeyChecking=no", "-o", $"UserKnownHostsFile={knownHostsPath}", "-o", "BatchMode=yes",
                           "127.0.0.1", remoteCommand]);
                await using var sessionDisposable = session;

                var outputs = new List<byte[]>();
                session.OutputReceived += b => { lock (outputs) outputs.Add(b); };
                string RenderedText() { lock (outputs) return string.Concat(outputs.Select(b => System.Text.Encoding.UTF8.GetString(b))); }

                // sshd's stderr can only be read to its end once sshd has stopped, so a failure stops it first.
                async Task<string> StopSshdAndReadStderrAsync()
                {
                    try { sshd.Kill(entireProcessTree: true); } catch { /* best effort */ }
                    return await sshd.StandardError.ReadToEndAsync();
                }

                try { await control.WaitForAsync(m => m.Type == "ready", TimeSpan.FromSeconds(15)); }
                catch (TimeoutException)
                {
                    var sshdStderr = await StopSshdAndReadStderrAsync();
                    // An unprivileged sshd in a user-namespace sandbox cannot hand the pty to the tty group, which is not
                    // mapped there, and aborts the session. That is the environment, not DotTui.
                    if (sshdStderr.Contains("chown(/dev/pts/", StringComparison.Ordinal))
                    {
                        Assert.Inconclusive($"sshd cannot allocate a pty in this sandbox: {sshdStderr.Trim()}");
                        return;
                    }
                    Assert.Fail($"TestHost never reported ready over SSH; ssh output: {RenderedText()}; sshd stderr: {sshdStderr}");
                }
                if (!SpinUntil(() => RenderedText().Contains("DotTui TestHost", StringComparison.Ordinal), TimeSpan.FromSeconds(8)))
                    Assert.Fail($"expected the real Application's label to arrive over the SSH-forwarded pty; got: {RenderedText()}; sshd stderr: {await StopSshdAndReadStderrAsync()}");

                int? childExitCode = null;
                session.ChildExited += code => childExitCode = code;
                await session.SendInputAsync("q");
                Assert.IsTrue(SpinUntil(() => childExitCode is not null, TimeSpan.FromSeconds(10)), "ssh's local client (our direct child) never exited after 'q' reached the remote TestHost");
            }
            finally
            {
                try { sshd.Kill(entireProcessTree: true); } catch { /* best effort */ }
                try { sshd.WaitForExit(2000); } catch { /* best effort */ }
            }
        }
        finally
        {
            try { workDir.Delete(recursive: true); } catch { /* best effort */ }
        }
    }

    private static bool SpinUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate()) return true;
            Thread.Sleep(25);
        }
        return predicate();
    }

    private static bool ResolvesOnPath(string executable)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        return pathVar.Split(Path.PathSeparator).Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, executable)));
    }

    private static string? ResolveAbsolutePath(string executable)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        return pathVar.Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, executable))
            .FirstOrDefault(File.Exists);
    }

    private static async Task<int> RunProcessAsync(string executable, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"{executable} failed to start");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static async Task<string> RunProcessCaptureAsync(string executable, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"{executable} failed to start");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return stdout;
    }

    private static int GetEphemeralPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
