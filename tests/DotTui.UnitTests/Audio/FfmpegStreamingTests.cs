// SPDX-License-Identifier: MIT

using System.Diagnostics;
using DotTui.Audio.FFmpeg;

namespace DotTui.UnitTests.Audio;

[TestClass]
public sealed class FfmpegStreamingTests
{
    private static readonly string? FfmpegPath = ResolveFfmpeg();
    private static readonly Dictionary<string, string> NoHeaders = new();

    private static string? ResolveFfmpeg()
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static int IndexOf(string[] args, string value) => Array.IndexOf(args, value);

    // ---- Argument builder (no process) ----

    [TestMethod]
    public void HttpsInputUsesNarrowProtocolWhitelistAndReconnects()
    {
        var args = FfmpegStreamingAudioSource.BuildStreamingArguments(FfmpegContainer.M4a, new Uri("https://example.test/a.m4a"), NoHeaders, 0);
        Assert.AreEqual("https,tls,tcp", args[IndexOf(args, "-protocol_whitelist") + 1]);
        Assert.IsTrue(args.Contains("-reconnect"));
        Assert.IsTrue(args.Contains("-reconnect_streamed"));
        Assert.AreEqual("mov", args[IndexOf(args, "-format_whitelist") + 1]);
        Assert.AreEqual("https://example.test/a.m4a", args[IndexOf(args, "-i") + 1]);
    }

    [TestMethod]
    public void FileInputUsesFileOnlyWhitelistAndNoReconnect()
    {
        var path = Path.GetFullPath("track.m4a");
        var args = FfmpegStreamingAudioSource.BuildStreamingArguments(FfmpegContainer.M4a, new Uri(path), NoHeaders, 0);
        Assert.AreEqual("file", args[IndexOf(args, "-protocol_whitelist") + 1]);
        Assert.IsFalse(args.Contains("-reconnect"));
        Assert.AreEqual(path, args[IndexOf(args, "-i") + 1]);
    }

    [TestMethod]
    public void StartOffsetIsInputSideSeekAndOmittedAtZero()
    {
        var uri = new Uri("http://example.test/a.m4a");
        var seeking = FfmpegStreamingAudioSource.BuildStreamingArguments(FfmpegContainer.M4a, uri, NoHeaders, 12.5);
        var ss = IndexOf(seeking, "-ss");
        Assert.AreEqual("12.5", seeking[ss + 1]);
        Assert.AreEqual("-i", seeking[ss + 2]);
        Assert.AreEqual("http,tcp", seeking[IndexOf(seeking, "-protocol_whitelist") + 1]);
        Assert.IsFalse(FfmpegStreamingAudioSource.BuildStreamingArguments(FfmpegContainer.M4a, uri, NoHeaders, 0).Contains("-ss"));
    }

    [TestMethod]
    public void UserAgentGoesToDedicatedFlagAndOtherHeadersAreCrlfJoined()
    {
        var headers = new Dictionary<string, string> { ["user-agent"] = "UA/1", ["Accept"] = "*/*", ["Referer"] = "https://r.test/" };
        var args = FfmpegStreamingAudioSource.BuildStreamingArguments(FfmpegContainer.M4a, new Uri("https://example.test/a.m4a"), headers, 0);
        Assert.AreEqual("UA/1", args[IndexOf(args, "-user_agent") + 1]);
        Assert.AreEqual("Accept: */*\r\nReferer: https://r.test/\r\n", args[IndexOf(args, "-headers") + 1]);
    }

    [TestMethod]
    public async Task HeaderValueWithNewlineIsRejectedBeforeAnyProcessStarts()
    {
        var options = new FfmpegStreamOptions
        {
            ExecutablePath = Path.GetFullPath("unused-ffmpeg"),
            HttpHeaders = new Dictionary<string, string> { ["X-Test"] = "a\nb: c" },
        };
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await FfmpegStreamingAudioSource.OpenAsync(new Uri("https://example.test/a.m4a"), FfmpegContainer.M4a, options));
    }

    [TestMethod]
    public async Task UnsupportedSchemeIsRejected()
    {
        var options = new FfmpegStreamOptions { ExecutablePath = Path.GetFullPath("unused-ffmpeg") };
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await FfmpegStreamingAudioSource.OpenAsync(new Uri("ftp://example.test/a.m4a"), FfmpegContainer.M4a, options));
    }

    // ---- Real ffmpeg ----

    private static async Task<string> SynthesizeAsync(string ffmpegPath, string extension, string codec)
    {
        var path = Path.Combine(Path.GetTempPath(), "dottui-stream-fixture-" + Guid.NewGuid().ToString("N") + "." + extension);
        var psi = new ProcessStartInfo(ffmpegPath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:a", codec, "-b:a", "128k", "-y", path })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        await process.StandardOutput.ReadToEndAsync();
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !File.Exists(path)) throw new InvalidOperationException($"Failed to synthesize {extension} fixture.");
        return path;
    }

    private static async Task DrainAsync(FfmpegStreamingAudioSource source, int maxFrames = int.MaxValue)
    {
        var buffer = new float[1024 * 2];
        var delivered = 0;
        var deadline = Stopwatch.StartNew();
        while (delivered < maxFrames)
        {
            Assert.IsLessThan(10_000, deadline.ElapsedMilliseconds, "Drain guard exceeded.");
            var n = await source.ReadFramesAsync(buffer);
            if (n == 0) return;
            delivered += n;
            if (source.IsBuffering) await Task.Delay(5);
        }
    }

    [TestMethod]
    public async Task DecodesWholeFileAndReportsLength()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH."); return; }
        var path = await SynthesizeAsync(FfmpegPath, "m4a", "aac");
        try
        {
            await using var source = await FfmpegStreamingAudioSource.OpenAsync(new Uri(path), FfmpegContainer.M4a, new FfmpegStreamOptions { ExecutablePath = FfmpegPath });
            await DrainAsync(source);
            Assert.IsGreaterThanOrEqualTo(144000 - 4096, source.PositionFrames);
            Assert.IsLessThanOrEqualTo(144000 + 4096, source.PositionFrames);
            Assert.AreEqual(source.PositionFrames, source.LengthFrames);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public async Task SeekRestartsDecodeAtTarget()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH."); return; }
        var path = await SynthesizeAsync(FfmpegPath, "m4a", "aac");
        try
        {
            await using var source = await FfmpegStreamingAudioSource.OpenAsync(new Uri(path), FfmpegContainer.M4a, new FfmpegStreamOptions { ExecutablePath = FfmpegPath });
            await DrainAsync(source, 24000);
            await source.SeekAsync(96000);
            Assert.AreEqual(96000, source.PositionFrames);
            await DrainAsync(source);
            var after = source.PositionFrames - 96000;
            Assert.IsGreaterThanOrEqualTo(48000 - 4096, after);
            Assert.IsLessThanOrEqualTo(48000 + 4096, after);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public async Task ContainerMismatchIsRejected()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH."); return; }
        var path = await SynthesizeAsync(FfmpegPath, "mp3", "libmp3lame");
        try
        {
            var ex = await Assert.ThrowsExactlyAsync<AudioDecoderUnavailableException>(async () =>
                await FfmpegStreamingAudioSource.OpenAsync(new Uri(path), FfmpegContainer.M4a, new FfmpegStreamOptions { ExecutablePath = FfmpegPath }));
            Assert.AreEqual("container-mismatch", ex.Decoder);
        }
        finally { File.Delete(path); }
    }

    // ---- Fake ffmpeg (POSIX shell) ----

    private static string CreateFake(string decodeBody)
    {
        var path = Path.Combine(Path.GetTempPath(), "dottui-fake-stream-ffmpeg-" + Guid.NewGuid().ToString("N") + ".sh");
        File.WriteAllText(path, "#!/bin/sh\n" +
            "if [ \"$1\" = \"-hide_banner\" ] && [ \"$2\" = \"-version\" ]; then echo \"ffmpeg version fake-test\"; exit 0; fi\n" +
            "if [ \"$1\" = \"-hide_banner\" ] && [ \"$2\" = \"-decoders\" ]; then echo \" A....D aac                  AAC\"; exit 0; fi\n" +
            decodeBody + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static string CreateM4aStub()
    {
        var path = Path.Combine(Path.GetTempPath(), "dottui-stub-" + Guid.NewGuid().ToString("N") + ".m4a");
        byte[] bytes = [0, 0, 0, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', (byte)' ', 0, 0, 0, 0, 0, 0, 0, 0];
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [TestMethod]
    public async Task StarvedBufferPadsSilenceInsteadOfEnding()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("POSIX shell fake."); return; }
        var fake = CreateFake("head -c 8000 /dev/zero; sleep 5");
        var input = CreateM4aStub();
        try
        {
            await using var source = await FfmpegStreamingAudioSource.OpenAsync(new Uri(input), FfmpegContainer.M4a,
                new FfmpegStreamOptions { ExecutablePath = fake, PrerollDuration = TimeSpan.Zero });
            var n = await source.ReadFramesAsync(new float[2048 * 2]);
            Assert.AreEqual(2048, n);
            Assert.AreEqual(1000, source.PositionFrames);
            Assert.IsTrue(source.IsBuffering);
        }
        finally { File.Delete(fake); File.Delete(input); }
    }

    [TestMethod]
    public async Task NonZeroExitSurfacesAsProcessException()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("POSIX shell fake."); return; }
        var fake = CreateFake("head -c 16000 /dev/zero; exit 3");
        var input = CreateM4aStub();
        try
        {
            await using var source = await FfmpegStreamingAudioSource.OpenAsync(new Uri(input), FfmpegContainer.M4a,
                new FfmpegStreamOptions { ExecutablePath = fake, PrerollDuration = TimeSpan.Zero });
            var buffer = new float[512 * 2];
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                Assert.IsLessThan(5000, deadline.ElapsedMilliseconds, "Fault never surfaced.");
                try { await source.ReadFramesAsync(buffer); }
                catch (FfmpegProcessException ex) { Assert.AreEqual(3, ex.ExitCode); return; }
                await Task.Delay(5);
            }
        }
        finally { File.Delete(fake); File.Delete(input); }
    }

    [TestMethod]
    public async Task OpenTimeoutThrowsWhenNoOutputArrives()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("POSIX shell fake."); return; }
        var fake = CreateFake("sleep 5");
        var input = CreateM4aStub();
        try
        {
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsExactlyAsync<TimeoutException>(async () =>
                await FfmpegStreamingAudioSource.OpenAsync(new Uri(input), FfmpegContainer.M4a,
                    new FfmpegStreamOptions { ExecutablePath = fake, OpenTimeout = TimeSpan.FromMilliseconds(200) }));
            Assert.IsLessThan(3000, sw.ElapsedMilliseconds);
        }
        finally { File.Delete(fake); File.Delete(input); }
    }

    [TestMethod]
    public async Task DisposeKillsAndReapsTheChildProcess()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("POSIX shell fake."); return; }
        var pidFile = Path.Combine(Path.GetTempPath(), "dottui-pid-" + Guid.NewGuid().ToString("N"));
        var fake = CreateFake($"echo $$ > '{pidFile}'; head -c 8 /dev/zero; sleep 30");
        var input = CreateM4aStub();
        try
        {
            var source = await FfmpegStreamingAudioSource.OpenAsync(new Uri(input), FfmpegContainer.M4a,
                new FfmpegStreamOptions { ExecutablePath = fake, PrerollDuration = TimeSpan.Zero });
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            await source.DisposeAsync();
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.HasExited) return;
                }
                catch (ArgumentException) { return; }
                Assert.IsLessThan(6000, deadline.ElapsedMilliseconds, "Child still running after dispose.");
                await Task.Delay(50);
            }
        }
        finally { File.Delete(fake); File.Delete(input); File.Delete(pidFile); }
    }
}
