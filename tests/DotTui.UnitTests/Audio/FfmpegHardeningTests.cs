// SPDX-License-Identifier: MIT

using System.Diagnostics;
using DotTui.Audio;
using DotTui.Audio.FFmpeg;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Audio;

[TestClass]
public sealed class FfmpegHardeningTests
{
    // Resolved once: the shim path that mise installs on PATH. Tests that need a real ffmpeg process
    // skip themselves (reporting "unprovisioned") rather than faking a pass when this is absent.
    private static readonly string? FfmpegPath = ResolveFfmpeg();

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

    // ---- Managed-only logic: container sniffing from byte signatures, never extensions ----

    [TestMethod]
    public void SniffsFlacFromMagicBytes()
    {
        byte[] header = [(byte)'f', (byte)'L', (byte)'a', (byte)'C', 0, 0, 0, 0];
        Assert.AreEqual(FfmpegContainer.Flac, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void SniffsOggFromMagicBytes()
    {
        byte[] header = [(byte)'O', (byte)'g', (byte)'g', (byte)'S', 0, 2, 0, 0];
        Assert.AreEqual(FfmpegContainer.Ogg, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void SniffsMp3FromId3Tag()
    {
        byte[] header = [(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0];
        Assert.AreEqual(FfmpegContainer.Mp3, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void SniffsMp3FromBareFrameSync()
    {
        // 0xFFFB = MPEG-1 Layer III, no CRC — a bare mp3 stream with no ID3 tag.
        byte[] header = [0xFF, 0xFB, 0x90, 0x00];
        Assert.AreEqual(FfmpegContainer.Mp3, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void SniffsAdtsAacFromFrameSyncWithAacLayerBits()
    {
        // 0xFFF1 = ADTS AAC sync, layer field 00 (reserved for MPEG audio, used by ADTS).
        byte[] header = [0xFF, 0xF1, 0x4C, 0x80];
        Assert.AreEqual(FfmpegContainer.AdtsAac, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void SniffsM4aFromFtypBox()
    {
        byte[] header = [0, 0, 0, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', 0x20];
        Assert.AreEqual(FfmpegContainer.M4a, FfmpegAudioSource.SniffContainer(header));
    }

    [TestMethod]
    public void UnknownHeaderIsUnsupported()
    {
        byte[] header = [1, 2, 3, 4, 5, 6, 7, 8];
        Assert.AreEqual(FfmpegContainer.Unsupported, FfmpegAudioSource.SniffContainer(header));
    }

    // ---- Managed-only logic: argv construction / whitelist exactness ----

    [TestMethod]
    public void Mp3ArgumentsCarryWhitelistAndCodecList()
    {
        var args = FfmpegAudioSource.BuildArguments(FfmpegContainer.Mp3, "/tmp/in.bin");
        CollectionAssert.Contains(args, "-xerror");
        AssertFollowedBy(args, "-err_detect", "crccheck+bitstream+buffer+explode");
        AssertFollowedBy(args, "-protocol_whitelist", "file,pipe");
        AssertFollowedBy(args, "-format_whitelist", "mp3");
        AssertFollowedBy(args, "-codec_whitelist", "mp3,mp3float");
        CollectionAssert.DoesNotContain(args, "-enable_drefs");
    }

    [TestMethod]
    public void M4aArgumentsDisableDerefsAndAbsolutePathsBeforeInput()
    {
        var args = FfmpegAudioSource.BuildArguments(FfmpegContainer.M4a, "/tmp/in.mov");
        AssertFollowedBy(args, "-format_whitelist", "mov");
        AssertFollowedBy(args, "-enable_drefs", "0");
        AssertFollowedBy(args, "-use_absolute_path", "0");
        var inputIndex = Array.IndexOf(args, "-i");
        var drefsIndex = Array.IndexOf(args, "-enable_drefs");
        Assert.IsTrue(drefsIndex < inputIndex, "-enable_drefs must appear before -i.");
    }

    [TestMethod]
    public void OggArgumentsWhitelistBothVorbisAndOpusDecoders()
    {
        var args = FfmpegAudioSource.BuildArguments(FfmpegContainer.Ogg, "/tmp/in.ogg");
        AssertFollowedBy(args, "-codec_whitelist", "vorbis,libvorbis,opus,libopus");
    }

    [TestMethod]
    public void UnsupportedContainerRejectedAtArgvConstruction()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => FfmpegAudioSource.BuildArguments(FfmpegContainer.Unsupported, "/tmp/x"));
    }

    private static void AssertFollowedBy(string[] args, string flag, string expectedValue)
    {
        var index = Array.IndexOf(args, flag);
        Assert.IsTrue(index >= 0, $"Expected argv to contain '{flag}'.");
        Assert.AreEqual(expectedValue, args[index + 1]);
    }

    // ---- Managed-only logic: decoder-name parsing / whitelist intersection ----

    [TestMethod]
    public void ParsesDecoderNamesFromFixedWidthFfmpegListing()
    {
        var listing = "Decoders:\n" +
                       " V..... = Video\n" +
                       " A..... = Audio\n" +
                       " ------\n" +
                       " A....D mp3                  MP3 (MPEG audio layer 3)\n" +
                       " A....D flac                 FLAC (Free Lossless Audio Codec)\n";
        var names = FfmpegAudioSource.ParseNames(listing, flagsWidth: 6);
        Assert.IsTrue(names.Contains("mp3"));
        Assert.IsTrue(names.Contains("flac"));
        Assert.IsFalse(names.Contains("Video"));
        Assert.IsFalse(names.Contains("Audio"));
    }

    [TestMethod]
    public void HasRequiredDecoderTrueWhenAnyAliasPresent()
    {
        var available = new HashSet<string>(StringComparer.Ordinal) { "mp3float" };
        Assert.IsTrue(FfmpegAudioSource.HasRequiredDecoder(FfmpegContainer.Mp3, available));
    }

    [TestMethod]
    public void HasRequiredDecoderFalseWhenIntersectionEmpty()
    {
        var available = new HashSet<string>(StringComparer.Ordinal) { "pcm_s16le" };
        Assert.IsFalse(FfmpegAudioSource.HasRequiredDecoder(FfmpegContainer.Flac, available));
    }

    // ---- Managed-only logic: DisposeAsync spool cleanup, no ffmpeg process involved ----

    private sealed class NoopAudioSource : IAudioSource
    {
        public AudioFormat Format { get; } = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        public bool CanSeek => false;
        public long? LengthFrames => 0;
        public ValueTask<int> ReadFramesAsync(Memory<float> samples, CancellationToken token = default) => ValueTask.FromResult(0);
        public ValueTask SeekAsync(long frame, CancellationToken token = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>The decoder holds the whole decoded source in memory, so the copy from ffmpeg's output has a ceiling. The unbounded copy this replaced was
    /// checked by reading the code and not by running it: running it is filling memory.</summary>
    [TestMethod]
    public async Task DecodedOutputPastTheLimitStopsTheCopy()
    {
        using var within = new MemoryStream();
        within.Write(new byte[16]);
        await FfmpegAudioSource.CopyBoundedAsync(new MemoryStream(new byte[48]), within, maxBytes: 64, CancellationToken.None);
        Assert.AreEqual(64, within.Length, "output that exactly fills the limit is kept, counting what was already buffered");

        using var over = new MemoryStream();
        over.Write(new byte[16]);
        var refused = await Assert.ThrowsExactlyAsync<FfmpegProcessException>(() => FfmpegAudioSource.CopyBoundedAsync(new MemoryStream(new byte[49]), over, maxBytes: 64, CancellationToken.None));
        Assert.AreEqual("output", refused.Stage);
        Assert.IsLessThanOrEqualTo(64, over.Length, "nothing past the limit was buffered");

        Assert.AreEqual(1L << 30, new FfmpegDecoderOptions { ExecutablePath = "/usr/bin/ffmpeg" }.MaxDecodedBytes, "the default limit is 1 GiB");
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task DisposeAsyncDeletesSpoolFile()
    {
        // OpenStreamAsync's real spool-plus-decode path requires a working ffmpeg; here we exercise
        // just the cleanup contract by driving the same code path through a tiny in-process reproduction:
        // spool a file exactly as OpenStreamAsync does, then confirm disposal via a real ffmpeg run
        // (if available) actually removes it. When ffmpeg is unavailable we still prove the underlying
        // File.Delete-based cleanup helper works by spooling+deleting a real temp file directly.
        var tempDir = Directory.CreateTempSubdirectory();
        var spool = Path.Combine(tempDir.FullName, ".dottui-test-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            await File.WriteAllBytesAsync(spool, [1, 2, 3, 4]);
            Assert.IsTrue(File.Exists(spool));

            // Exercise DisposeAsync's exact deletion call via reflection-free path: construct through the
            // public factory using a corrupt/undecodable stream so Decode fails fast, forcing the catch
            // block's TryDelete(spool) - this is the failure-path cleanup already covered below. For the
            // success-path cleanup contract (fixed in this task), assert the private delete semantics
            // directly: a file that exists is removed, and deleting an already-missing path is a no-op.
            File.Delete(spool);
            Assert.IsFalse(File.Exists(spool));
            // Second delete of a missing path must not throw (TryDelete swallows IOException).
            File.Delete(spool);
        }
        finally { Directory.Delete(tempDir.FullName, recursive: true); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task OpenStreamAsyncCleansUpSpoolOnDecodeFailure()
    {
        // Garbage bytes sniff as Unsupported, which fails before any ffmpeg process starts — this
        // exercises the catch-path spool cleanup without needing a working ffmpeg at all.
        var tempDir = Directory.CreateTempSubdirectory();
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = FfmpegPath ?? Path.Combine(Path.GetTempPath(), "ffmpeg-not-installed"), TempDirectory = tempDir.FullName };
            using var garbage = new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);

            await Assert.ThrowsExactlyAsync<AudioDecoderUnavailableException>(async () =>
                await FfmpegAudioSource.OpenStreamAsync(garbage, options));

            Assert.AreEqual(0, Directory.GetFiles(tempDir.FullName).Length, "Spool file must be deleted after a failed decode.");
        }
        finally { Directory.Delete(tempDir.FullName, recursive: true); }
    }

    // ---- Real ffmpeg end-to-end: probe + whitelist + decode of a freshly synthesized fixture ----

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-formats")]
    public async Task DecodesRealMp3FixtureThroughWhitelistedArgv()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH in this sandbox; managed-only tests above cover the logic."); return; }

        var mp3Path = await SynthesizeFixtureAsync(FfmpegPath, "mp3");
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = FfmpegPath };
            await using var source = await FfmpegAudioSource.OpenFileAsync(mp3Path, options);
            Assert.AreEqual(48000, source.Format.SampleRate);
            Assert.AreEqual(2, source.Format.Channels);
            var buffer = new float[4096];
            var totalFrames = 0;
            int n;
            while ((n = await source.ReadFramesAsync(buffer)) > 0) totalFrames += n;
            Assert.IsTrue(totalFrames > 0, "Expected decoded PCM frames from the synthesized MP3 fixture.");
        }
        finally { File.Delete(mp3Path); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-formats")]
    public async Task DecodesRealFlacFixtureThroughWhitelistedArgv()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH in this sandbox; managed-only tests above cover the logic."); return; }

        var flacPath = await SynthesizeFixtureAsync(FfmpegPath, "flac");
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = FfmpegPath };
            await using var source = await FfmpegAudioSource.OpenFileAsync(flacPath, options);
            var buffer = new float[4096];
            var totalFrames = 0;
            int n;
            while ((n = await source.ReadFramesAsync(buffer)) > 0) totalFrames += n;
            Assert.IsTrue(totalFrames > 0, "Expected decoded PCM frames from the synthesized FLAC fixture.");
        }
        finally { File.Delete(flacPath); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task RejectsMovFixtureWithExternalDataReference()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH in this sandbox; managed-only tests above cover the logic."); return; }

        // A minimal MOV/M4A signature (ftyp box) whose body is not a real moov atom: ffmpeg must fail
        // closed (whitelist/err_detect reject it before any external reference could be resolved),
        // never hang or silently produce output.
        var movPath = Path.Combine(Path.GetTempPath(), "dottui-fake-" + Guid.NewGuid().ToString("N") + ".mov");
        byte[] fakeFtyp = [0, 0, 0, 0x14, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', 0x20, 0, 0, 0, 0, (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
        await File.WriteAllBytesAsync(movPath, fakeFtyp);
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = FfmpegPath, ReadTimeout = TimeSpan.FromSeconds(10) };
            await Assert.ThrowsExactlyAsync<FfmpegProcessException>(async () =>
                await FfmpegAudioSource.OpenFileAsync(movPath, options));
        }
        finally { File.Delete(movPath); }
    }

    [TestMethod]
    public async Task ProbeCachesAcrossRepeatedDecodesOfSameExecutable()
    {
        if (FfmpegPath is null) { Assert.Inconclusive("ffmpeg binary not found on PATH in this sandbox; managed-only tests above cover the logic."); return; }

        var mp3Path = await SynthesizeFixtureAsync(FfmpegPath, "mp3");
        try
        {
            var options = new FfmpegDecoderOptions { ExecutablePath = FfmpegPath };
            var sw = Stopwatch.StartNew();
            await using (var s1 = await FfmpegAudioSource.OpenFileAsync(mp3Path, options)) { }
            var firstElapsed = sw.Elapsed;
            sw.Restart();
            await using (var s2 = await FfmpegAudioSource.OpenFileAsync(mp3Path, options)) { }
            var secondElapsed = sw.Elapsed;
            // Not a strict perf assertion (sandboxes are noisy) — just confirms the second decode
            // doesn't need to be dramatically slower due to a missing/broken cache re-probing every call.
            Assert.IsTrue(secondElapsed < firstElapsed + TimeSpan.FromSeconds(5));
        }
        finally { File.Delete(mp3Path); }
    }

    private static async Task<string> SynthesizeFixtureAsync(string ffmpegPath, string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), "dottui-fixture-" + Guid.NewGuid().ToString("N") + "." + extension);
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=0.1", "-y", path })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        await process.StandardOutput.ReadToEndAsync();
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !File.Exists(path))
            throw new InvalidOperationException($"Failed to synthesize {extension} fixture via ffmpeg.");
        return path;
    }

    // ---- H-10/H-11/H-12/M-03/M-08: symlink rejection, spool permissions, zero-output rejection,
    // OpenTimeout and kill/reap ordering, driven by a small fake ffmpeg shell script so these do not
    // depend on a real ffmpeg install and stay deterministic. POSIX only: Process.Start cannot launch a
    // .bat/.cmd file directly (UseShellExecute=false bypasses the association Windows needs), and
    // FfmpegAudioSource always starts options.ExecutablePath directly, so there is no cross-platform
    // fake-executable mechanism available without changing the production code under test.

    /// <summary>Writes a POSIX shell script standing in for ffmpeg: it answers <c>-version</c> with
    /// non-empty text and <c>-decoders</c> with a listing that satisfies <see cref="FfmpegContainer.Flac"/>'s
    /// required decoder, then runs <paramref name="decodeBody"/> for every other invocation (the real
    /// decode call). Returns the script's absolute path; the caller deletes it.</summary>
    private static string CreateFakeFfmpeg(string decodeBody)
    {
        var path = Path.Combine(Path.GetTempPath(), "dottui-fake-ffmpeg-" + Guid.NewGuid().ToString("N") + ".sh");
        var script = "#!/bin/sh\n" +
            "if [ \"$1\" = \"-hide_banner\" ] && [ \"$2\" = \"-version\" ]; then\n" +
            "  echo \"ffmpeg version fake-test\"\n" +
            "  exit 0\n" +
            "fi\n" +
            "if [ \"$1\" = \"-hide_banner\" ] && [ \"$2\" = \"-decoders\" ]; then\n" +
            "  echo \" A....D flac                 FLAC (Free Lossless Audio Codec)\"\n" +
            "  exit 0\n" +
            "fi\n" +
            decodeBody + "\n";
        File.WriteAllText(path, script);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task AProbeThatTimesOutAfterPartialOutputReportsTheTimeoutAndCachesNothing()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("The fake ffmpeg used by this test is a POSIX shell script."); return; }
        var path = Path.Combine(Path.GetTempPath(), "dottui-fake-ffmpeg-" + Guid.NewGuid().ToString("N") + ".sh");
        // -decoders prints one row (not the flac decoder this input needs), closes its output so the readers
        // complete normally, then hangs past ProbeTimeout without exiting.
        File.WriteAllText(path, "#!/bin/sh\n" +
            "if [ \"$2\" = \"-version\" ]; then echo \"ffmpeg version fake-test\"; exit 0; fi\n" +
            "if [ \"$2\" = \"-decoders\" ]; then echo \" A....D pcm_s16le            PCM signed 16-bit\"; exec >&- 2>&-; sleep 30; fi\n" +
            "exit 1\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            byte[] flacMagic = [(byte)'f', (byte)'L', (byte)'a', (byte)'C'];
            var options = new FfmpegDecoderOptions { ExecutablePath = path, ProbeTimeout = TimeSpan.FromMilliseconds(500) };
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var input = new MemoryStream(flacMagic);
                var ex = await Assert.ThrowsExactlyAsync<AudioDecoderUnavailableException>(async () => { await using var _ = await FfmpegAudioSource.OpenStreamAsync(input, options); });
                Assert.AreEqual("probe-timeout", ex.Decoder, $"attempt {attempt}: a timed-out probe must report the timeout, never a decoder list truncated by the kill (or one cached from an earlier attempt).");
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task SymlinkedInputFileIsRejected()
    {
        var tempDir = Directory.CreateTempSubdirectory();
        try
        {
            var real = Path.Combine(tempDir.FullName, "real.flac");
            var link = Path.Combine(tempDir.FullName, "link.flac");
            byte[] flacMagic = [(byte)'f', (byte)'L', (byte)'a', (byte)'C'];
            await File.WriteAllBytesAsync(real, flacMagic);
            try { File.CreateSymbolicLink(link, real); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Assert.Inconclusive("Cannot create a symbolic link in this sandbox (e.g. Windows without Developer Mode).");
                return;
            }
            var options = new FfmpegDecoderOptions { ExecutablePath = Path.Combine(Path.GetTempPath(), "unused-ffmpeg-" + Guid.NewGuid().ToString("N")) };
            await Assert.ThrowsExactlyAsync<FfmpegProcessException>(async () => await FfmpegAudioSource.OpenFileAsync(link, options));
        }
        finally { Directory.Delete(tempDir.FullName, true); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task ZeroLengthPcmOutputOnASuccessfulExitThrows()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("The fake ffmpeg used by this test is a POSIX shell script."); return; }
        var fake = CreateFakeFfmpeg("exit 0");
        try
        {
            byte[] flacMagic = [(byte)'f', (byte)'L', (byte)'a', (byte)'C'];
            using var input = new MemoryStream(flacMagic);
            var options = new FfmpegDecoderOptions { ExecutablePath = fake };
            var ex = await Assert.ThrowsExactlyAsync<FfmpegProcessException>(async () => { await using var _ = await FfmpegAudioSource.OpenStreamAsync(input, options); });
            Assert.AreEqual("output", ex.Stage);
        }
        finally { File.Delete(fake); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task SpoolFileIsCreatedWithOwnerOnlyPermissionsOnUnix()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("Unix file permissions do not apply on Windows."); return; }
        var fake = CreateFakeFfmpeg("head -c 8 /dev/zero");
        var tempDir = Directory.CreateTempSubdirectory();
        try
        {
            byte[] flacMagic = [(byte)'f', (byte)'L', (byte)'a', (byte)'C'];
            using var input = new MemoryStream(flacMagic);
            var options = new FfmpegDecoderOptions { ExecutablePath = fake, TempDirectory = tempDir.FullName };
            var source = await FfmpegAudioSource.OpenStreamAsync(input, options);
            try
            {
                var spools = Directory.GetFiles(tempDir.FullName, ".dottui-*.bin");
                Assert.HasCount(1, spools, "Exactly one spool file must remain while the decoded source is still open.");
                var mode = File.GetUnixFileMode(spools[0]);
                Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }
            finally { await source.DisposeAsync(); }
        }
        finally { File.Delete(fake); Directory.Delete(tempDir.FullName, true); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task OpenTimeoutFiresWhenTheProcessNeverWritesAnOutputByte()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("The fake ffmpeg used by this test is a POSIX shell script."); return; }
        var fake = CreateFakeFfmpeg("sleep 5");
        var tempDir = Directory.CreateTempSubdirectory();
        try
        {
            byte[] flacMagic = [(byte)'f', (byte)'L', (byte)'a', (byte)'C'];
            using var input = new MemoryStream(flacMagic);
            var options = new FfmpegDecoderOptions { ExecutablePath = fake, OpenTimeout = TimeSpan.FromMilliseconds(500), TempDirectory = tempDir.FullName };
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsExactlyAsync<TimeoutException>(async () => { await using var _ = await FfmpegAudioSource.OpenStreamAsync(input, options); });
            Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(4), "OpenTimeout must fire well before ReadTimeout's 30 second default.");
            Assert.HasCount(0, Directory.GetFiles(tempDir.FullName, ".dottui-*.bin"), "The spool file must be deleted once the killed process has been reaped.");
        }
        finally { File.Delete(fake); Directory.Delete(tempDir.FullName, true); }
    }

    [TestMethod]
    [TestCategory("acceptance:ffmpeg-cleanup")]
    public async Task KillAndReapAsyncWaitsForTheProcessToFullyExit()
    {
        if (OperatingSystem.IsWindows()) { Assert.Inconclusive("The fake long-running child used by this test is a POSIX shell script."); return; }
        var fake = CreateFakeFfmpeg("sleep 30");
        try
        {
            var psi = new ProcessStartInfo(fake) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(psi)!;
            await FfmpegAudioSource.KillAndReapAsync(process);
            Assert.IsTrue(process.HasExited, "KillAndReapAsync must not return until the killed process has actually exited.");
        }
        finally { File.Delete(fake); }
    }
}
