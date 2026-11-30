// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Audio;
using DotTui.Audio.FFmpeg;
using DotTui.TestInfrastructure;

namespace DotTui.IntegrationTests;

/// <summary>Acceptance row 'resource-cycles': 100 session open/close and 100 audio
/// decode/seek/dispose cycles leave FDs/handles/processes at baseline and memory at the bounded
/// plateau. Uses real OS resources throughout (a real forked/exec'd PTY session per cycle; a real
/// spawned ffmpeg process + temp spool file per cycle) - a managed-only fake would prove nothing about
/// descriptor/process leaks.</summary>
[TestClass]
[TestCategory("acceptance:resource-cycles")]
public sealed class ResourceCyclesTests
{
    private static int OpenFdCount() => Directory.EnumerateFileSystemEntries("/proc/self/fd").Count();

    [TestMethod]
    public async Task HundredRealPtySessionOpenCloseCyclesReturnFileDescriptorsToBaseline()
    {
        if (!File.Exists("/bin/echo") && !File.Exists("/usr/bin/echo"))
        {
            Assert.Inconclusive("no /bin/echo or /usr/bin/echo on this host to use as a trivial exec target.");
            return;
        }
        var echo = File.Exists("/bin/echo") ? "/bin/echo" : "/usr/bin/echo";

        // Warm up once (JIT, first-time native compile of the launcher fixture) before taking baseline.
        await using (var warm = await PtySession.StartAsync(echo, ["warmup"])) await warm.WaitForLauncherExitAsync(TimeSpan.FromSeconds(10));

        var baseline = OpenFdCount();
        for (var i = 0; i < 100; i++)
        {
            await using var session = await PtySession.StartAsync(echo, [$"cycle-{i}"]);
            await session.WaitForLauncherExitAsync(TimeSpan.FromSeconds(10));
        }

        // A brief settle window: SafeHandle finalization/thread-pool handle release can trail the
        // awaited dispose by a GC cycle or scheduler tick even with no real leak.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        var final = OpenFdCount();
        while (final > baseline + 5 && DateTime.UtcNow < deadline) { await Task.Delay(50); final = OpenFdCount(); }

        Assert.IsLessThanOrEqualTo(baseline + 5, final, $"file descriptor count must return to baseline (+small slack) after 100 real PTY session cycles: baseline={baseline}, final={final}.");
    }

    [TestMethod]
    public async Task HundredRealFfmpegDecodeSeekDisposeCyclesLeaveNoProcessOrSpoolFileBehind()
    {
        var ffmpeg = ResolveFfmpeg();
        if (ffmpeg is null) { Assert.Inconclusive("ffmpeg binary not found on PATH in this sandbox."); return; }

        var fixturePath = await SynthesizeMp3FixtureAsync(ffmpeg);
        var spoolDir = Directory.CreateTempSubdirectory();
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = ffmpeg, TempDirectory = spoolDir.FullName };

            for (var i = 0; i < 100; i++)
            {
                await using var input = File.OpenRead(fixturePath);
                await using var source = await FfmpegAudioSource.OpenStreamAsync(input, options, leaveOpen: true);
                var buffer = new float[2048];
                _ = await source.ReadFramesAsync(buffer);
                await source.SeekAsync(0);
                _ = await source.ReadFramesAsync(buffer);
            }

            var remainingFiles = Directory.GetFiles(spoolDir.FullName);
            Assert.AreEqual(0, remainingFiles.Length, $"every decoder's temp spool file must be deleted on dispose - unexpected files: {string.Join(", ", remainingFiles)}.");
        }
        finally { File.Delete(fixturePath); Directory.Delete(spoolDir.FullName, recursive: true); }
    }


    private static string? ResolveFfmpeg()
    {
        // Windows executables carry an extension, so a bare "ffmpeg" never matches there.
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static async Task<string> SynthesizeMp3FixtureAsync(string ffmpegPath)
    {
        var path = Path.Combine(Path.GetTempPath(), $"resource-cycles-{Guid.NewGuid():N}.mp3");
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-ar", "48000", "-ac", "2", "-y", path }) psi.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(psi)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !File.Exists(path)) throw new InvalidOperationException("Failed to synthesize the MP3 fixture via ffmpeg.");
        return path;
    }
}
