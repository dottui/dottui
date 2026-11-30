// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DotTui.Audio;
using DotTui.Internal;

namespace DotTui.Audio.FFmpeg;

/// <summary>Options controlling how <see cref="FfmpegAudioSource"/> locates and invokes the
/// user-installed ffmpeg executable. No ffmpeg binary is bundled or downloaded automatically.</summary>
public sealed record FfmpegDecoderOptions
{
    /// <summary>Absolute path to the user-installed ffmpeg executable.</summary>
    public required string ExecutablePath { get; init; }
    /// <summary>Maximum time to wait for the one-off <c>-version</c>/<c>-decoders</c> probe, which is
    /// cached per executable. Defaults to 5 seconds.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Maximum time to wait between the decode process starting and the first PCM byte
    /// becoming available on its stdout. Bounds a hang at process start independently of
    /// <see cref="ReadTimeout"/>, which bounds the whole decode read. Defaults to 10 seconds.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Maximum time to wait for the decode process to finish writing PCM output. Defaults to
    /// 30 seconds.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Maximum number of bytes accepted from a caller-supplied stream in
    /// <see cref="FfmpegAudioSource.OpenStreamAsync"/> before decoding is aborted. Defaults to 1 GiB.</summary>
    public long MaxInputBytes { get; init; } = 1L << 30;
    /// <summary>Maximum number of decoded PCM bytes held in memory for one source. Decoding stops with an
    /// <see cref="FfmpegProcessException"/> when the output passes it, so a small file that expands a great deal cannot use up memory.
    /// Defaults to 1 GiB, about 46 minutes of 48 kHz stereo float. Must be between 8 and <see cref="Array.MaxLength"/>.</summary>
    public long MaxDecodedBytes { get; init; } = 1L << 30;
    /// <summary>Maximum number of trailing stderr bytes retained for diagnostics when a decode fails.
    /// Defaults to 64 KiB.</summary>
    public int MaxDiagnosticBytes { get; init; } = 64 * 1024;
    /// <summary>Directory used to spool a caller-supplied stream to disk before decoding, or
    /// <see langword="null"/> to use the OS temp directory.</summary>
    public string? TempDirectory { get; init; }
}

/// <summary>Sniffed container family, detected from a bounded prefix of file bytes (never the file extension).</summary>
public enum FfmpegContainer
{
    /// <summary>The sniffed byte prefix did not match any supported container.</summary>
    Unsupported,
    /// <summary>MPEG-1/2 Layer III audio, detected via an ID3 tag or a raw MP3 frame sync.</summary>
    Mp3,
    /// <summary>Native FLAC stream, detected via the <c>fLaC</c> magic.</summary>
    Flac,
    /// <summary>Ogg container carrying Vorbis or Opus audio, detected via the <c>OggS</c> magic.</summary>
    Ogg,
    /// <summary>Raw ADTS AAC bitstream, detected via an MPEG audio frame sync with a reserved layer field.</summary>
    AdtsAac,
    /// <summary>ISO base media file (M4A/MP4) container carrying AAC audio, detected via an <c>ftyp</c> box.</summary>
    M4a,
}

/// <summary>An <see cref="IAudioSource"/> that decodes MP3, FLAC, Ogg Vorbis, Ogg Opus, AAC/ADTS and
/// AAC/M4A by shelling out to a user-installed ffmpeg executable (see <see cref="FfmpegDecoderOptions"/>);
/// decoded PCM is buffered fully in memory and served through an internal PCM source. No ffmpeg binary
/// is bundled or downloaded automatically.</summary>
public class FfmpegAudioSource : IAudioSource
{
    // Decoder implementation names ffmpeg must expose for a given container. Also doubles as the
    // (intentionally literal) -codec_whitelist value for that container.
    internal static readonly IReadOnlyDictionary<FfmpegContainer, string[]> RequiredDecoders = new Dictionary<FfmpegContainer, string[]>
    {
        [FfmpegContainer.Mp3] = ["mp3", "mp3float"],
        [FfmpegContainer.Flac] = ["flac"],
        [FfmpegContainer.Ogg] = ["vorbis", "libvorbis", "opus", "libopus"],
        [FfmpegContainer.AdtsAac] = ["aac", "aac_fixed"],
        [FfmpegContainer.M4a] = ["aac", "aac_fixed"],
    };

    internal static readonly IReadOnlyDictionary<FfmpegContainer, string> FormatWhitelist = new Dictionary<FfmpegContainer, string>
    {
        [FfmpegContainer.Mp3] = "mp3",
        [FfmpegContainer.Flac] = "flac",
        [FfmpegContainer.Ogg] = "ogg",
        [FfmpegContainer.AdtsAac] = "aac",
        [FfmpegContainer.M4a] = "mov",
    };

    private static readonly ConcurrentDictionary<string, ProbeResult> ProbeCache = new();

    private readonly PcmSource _inner;
    private readonly string? _spool;

    private FfmpegAudioSource(PcmSource inner, string? spool) { _inner = inner; _spool = spool; }

    /// <summary>Sniffs, probes and decodes the audio file at <paramref name="path"/> in full via
    /// ffmpeg, buffering the resulting PCM in memory.</summary>
    /// <param name="path">Path to the input file.</param>
    /// <param name="options">Executable location and process limits.</param>
    /// <param name="cancellationToken">Token observed while probing and decoding.</param>
    /// <returns>An <see cref="IAudioSource"/> over the decoded PCM.</returns>
    /// <exception cref="FileNotFoundException"><paramref name="path"/> does not refer to an existing
    /// regular file.</exception>
    /// <exception cref="AudioDecoderUnavailableException">The container could not be sniffed, or
    /// ffmpeg lacks a required decoder.</exception>
    /// <exception cref="FfmpegProcessException"><paramref name="path"/> is a symbolic link, ffmpeg
    /// produced zero bytes of PCM output on an otherwise successful exit, the ffmpeg process exited
    /// with a non-zero code, or it produced malformed output.</exception>
    public static async ValueTask<IAudioSource> OpenFileAsync(string path, FfmpegDecoderOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        Validate(options);
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) || (File.GetAttributes(full) & FileAttributes.Directory) != 0)
            throw new FileNotFoundException("FFmpeg input must be a regular file.", full);
        if (PathSafety.IsSymlink(full))
            throw new FfmpegProcessException("input", 0, $"FFmpeg input must not be a symbolic link: {full}");
        byte[] header;
        await using (var probe = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            header = new byte[16];
            var read = await probe.ReadAsync(header.AsMemory(0, 16), cancellationToken);
            if (read < header.Length) Array.Resize(ref header, Math.Max(read, 0));
        }
        return await Decode(full, header, options, cancellationToken);
    }

    /// <summary>Spools <paramref name="stream"/> to a temporary file, then sniffs, probes and decodes
    /// it via ffmpeg, buffering the resulting PCM in memory.</summary>
    /// <param name="stream">The input stream to spool and decode.</param>
    /// <param name="options">Executable location and process limits.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after
    /// spooling; otherwise it is disposed.</param>
    /// <param name="cancellationToken">Token observed while spooling, probing and decoding.</param>
    /// <returns>An <see cref="IAudioSource"/> over the decoded PCM.</returns>
    /// <exception cref="InvalidDataException"><paramref name="stream"/> exceeded
    /// <see cref="FfmpegDecoderOptions.MaxInputBytes"/>.</exception>
    /// <exception cref="AudioDecoderUnavailableException">The container could not be sniffed, or
    /// ffmpeg lacks a required decoder.</exception>
    /// <exception cref="FfmpegProcessException">ffmpeg produced zero bytes of PCM output on an
    /// otherwise successful exit, the ffmpeg process exited with a non-zero code, or it produced
    /// malformed output.</exception>
    public static async ValueTask<IAudioSource> OpenStreamAsync(Stream stream, FfmpegDecoderOptions options, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Validate(options);
        var dir = Path.GetFullPath(options.TempDirectory ?? Path.GetTempPath());
        Directory.CreateDirectory(dir);
        var spool = Path.Combine(dir, ".dottui-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var header = new byte[16];
            var headerLength = 0;
            var spoolOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.SequentialScan,
            };
            if (!OperatingSystem.IsWindows()) spoolOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(spool, spoolOptions))
            {
                var buffer = new byte[65536];
                long total = 0;
                int n;
                while ((n = await stream.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    total += n;
                    if (total > options.MaxInputBytes) throw new InvalidDataException("FFmpeg input limit exceeded.");
                    if (headerLength < header.Length)
                    {
                        var take = Math.Min(header.Length - headerLength, n);
                        Buffer.BlockCopy(buffer, 0, header, headerLength, take);
                        headerLength += take;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, n), cancellationToken);
                }
            }
            if (!leaveOpen) await stream.DisposeAsync();
            if (headerLength < header.Length) Array.Resize(ref header, headerLength);
            return await Decode(spool, header, options, cancellationToken, spool);
        }
        catch
        {
            TryDelete(spool);
            if (!leaveOpen) await stream.DisposeAsync();
            throw;
        }
    }

    /// <summary>Detects the container family from a bounded byte prefix. Never trusts a file extension.</summary>
    internal static FfmpegContainer SniffContainer(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4 && header[0] == (byte)'f' && header[1] == (byte)'L' && header[2] == (byte)'a' && header[3] == (byte)'C')
            return FfmpegContainer.Flac;
        if (header.Length >= 4 && header[0] == (byte)'O' && header[1] == (byte)'g' && header[2] == (byte)'g' && header[3] == (byte)'S')
            return FfmpegContainer.Ogg;
        if (header.Length >= 3 && header[0] == (byte)'I' && header[1] == (byte)'D' && header[2] == (byte)'3')
            return FfmpegContainer.Mp3;
        if (header.Length >= 2 && header[0] == 0xFF && (header[1] & 0xE0) == 0xE0)
        {
            // MPEG audio frame sync (0xFFEx). Layer field (bits 1-2 of byte1): "01" = Layer III (MP3);
            // "00" is reserved for MPEG audio but is how ADTS AAC's sync word overlaps this range.
            var layer = (header[1] >> 1) & 0x3;
            return layer == 0 ? FfmpegContainer.AdtsAac : FfmpegContainer.Mp3;
        }
        if (header.Length >= 8 && header[4] == (byte)'f' && header[5] == (byte)'t' && header[6] == (byte)'y' && header[7] == (byte)'p')
            return FfmpegContainer.M4a;
        return FfmpegContainer.Unsupported;
    }

    /// <summary>Builds the sandboxed ffmpeg argv for the given sniffed container and input path.</summary>
    internal static string[] BuildArguments(FfmpegContainer container, string path)
    {
        if (!RequiredDecoders.TryGetValue(container, out var decoders))
            throw new ArgumentOutOfRangeException(nameof(container), container, "Unsupported container.");
        var args = new List<string>
        {
            "-nostdin", "-hide_banner", "-loglevel", "error",
            "-xerror",
            "-err_detect", "crccheck+bitstream+buffer+explode",
            "-protocol_whitelist", "file,pipe",
            "-format_whitelist", FormatWhitelist[container],
            "-codec_whitelist", string.Join(",", decoders),
        };
        if (container == FfmpegContainer.M4a)
        {
            args.Add("-enable_drefs");
            args.Add("0");
            args.Add("-use_absolute_path");
            args.Add("0");
        }
        args.AddRange(["-i", path, "-map", "0:a:0", "-vn", "-sn", "-dn", "-ac", "2", "-ar", "48000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"]);
        return [.. args];
    }

    /// <summary>True when at least one decoder implementation required for <paramref name="container"/> is present.</summary>
    internal static bool HasRequiredDecoder(FfmpegContainer container, IReadOnlySet<string> availableDecoders)
    {
        if (!RequiredDecoders.TryGetValue(container, out var required)) return false;
        foreach (var name in required)
            if (availableDecoders.Contains(name)) return true;
        return false;
    }

    internal sealed record ProbeResult(HashSet<string> Decoders);

    internal static async ValueTask<ProbeResult> ProbeAsync(string executablePath, TimeSpan probeTimeout, CancellationToken token)
    {
        string key;
        try
        {
            var fi = new FileInfo(executablePath);
            key = $"{executablePath}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
        }
        catch (IOException)
        {
            key = executablePath;
        }
        if (ProbeCache.TryGetValue(key, out var cached)) return cached;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(probeTimeout);
        string version, decoders;
        try
        {
            version = await RunProbeAsync(executablePath, "-version", cts.Token);
            decoders = await RunProbeAsync(executablePath, "-decoders", cts.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new AudioDecoderUnavailableException(executablePath, "n/a", "probe-timeout");
        }
        if (string.IsNullOrWhiteSpace(version))
            throw new AudioDecoderUnavailableException(executablePath, "n/a", "-version");

        var result = new ProbeResult(ParseNames(decoders, flagsWidth: 6));
        ProbeCache[key] = result;
        return result;
    }

    private static async Task<string> RunProbeAsync(string executablePath, string flag, CancellationToken token)
    {
        var psi = new ProcessStartInfo(executablePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add(flag);
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new AudioDecoderUnavailableException(executablePath, "n/a", "probe-start");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            await KillAndReapAsync(process);
            // The killed process's pipes close, so the readers may complete with truncated output. Observe
            // them, then rethrow: a partial decoder list must never be returned (and cached) as the probe.
            try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { }
            throw;
        }
        // ffmpeg writes -decoders/-version output to stdout; some builds emit informational text to
        // stderr too, so concatenate both rather than assuming a single stream carries everything.
        return (await stdout) + "\n" + (await stderr);
    }

    /// <summary>Parses the fixed-width "flags name description" rows ffmpeg emits for -decoders/-formats.</summary>
    internal static HashSet<string> ParseNames(string output, int flagsWidth)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in output.Split('\n'))
        {
            if (rawLine.Length <= flagsWidth + 2) continue;
            if (rawLine[0] != ' ') continue;
            var rest = rawLine[(flagsWidth + 1)..].TrimStart();
            if (rest.Length == 0) continue;
            var end = rest.IndexOf(' ');
            var name = end < 0 ? rest : rest[..end];
            if (name.Length == 0 || name == "=") continue;
            names.Add(name);
        }
        return names;
    }

    private static async ValueTask<IAudioSource> Decode(string path, byte[] header, FfmpegDecoderOptions options, CancellationToken token, string? spool = null)
    {
        var container = SniffContainer(header);
        if (container == FfmpegContainer.Unsupported)
            throw new AudioDecoderUnavailableException(options.ExecutablePath, "unsupported", "container-sniff");

        var probe = await ProbeAsync(options.ExecutablePath, options.ProbeTimeout, token);
        if (!HasRequiredDecoder(container, probe.Decoders))
            throw new AudioDecoderUnavailableException(options.ExecutablePath, container.ToString(), string.Join("|", RequiredDecoders[container]));

        var psi = new ProcessStartInfo(options.ExecutablePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in BuildArguments(container, path)) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        readCts.CancelAfter(options.ReadTimeout);
        try
        {
            if (!process.Start()) throw new AudioDecoderUnavailableException(options.ExecutablePath, container.ToString(), "start");
            var stderrTask = DrainStderrBoundedAsync(process.StandardError, options.MaxDiagnosticBytes, readCts.Token);
            using var ms = new MemoryStream();
            var firstChunk = new byte[81920];
            int firstRead;
            using (var openCts = CancellationTokenSource.CreateLinkedTokenSource(readCts.Token))
            {
                openCts.CancelAfter(options.OpenTimeout);
                try
                {
                    firstRead = await process.StandardOutput.BaseStream.ReadAsync(firstChunk, openCts.Token);
                }
                catch (OperationCanceledException) when (openCts.IsCancellationRequested && !readCts.IsCancellationRequested)
                {
                    throw new TimeoutException($"FFmpeg produced no PCM output within {options.OpenTimeout} of process start.");
                }
            }
            if (firstRead > 0) ms.Write(firstChunk, 0, firstRead);
            await CopyBoundedAsync(process.StandardOutput.BaseStream, ms, options.MaxDecodedBytes, readCts.Token);
            await process.WaitForExitAsync(readCts.Token);
            var diagnostic = await stderrTask;
            if (process.ExitCode != 0) throw new FfmpegProcessException("decode", process.ExitCode, diagnostic);
            var bytes = ms.ToArray();
            if (bytes.Length == 0) throw new FfmpegProcessException("output", process.ExitCode, "FFmpeg produced no PCM output.");
            if (bytes.Length % 8 != 0) throw new FfmpegProcessException("output", process.ExitCode, "Incomplete float frame.");
            var samples = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            return new FfmpegAudioSource(new PcmSource(new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight), samples), spool);
        }
        catch (OperationCanceledException) when (readCts.IsCancellationRequested)
        {
            await KillAndReapAsync(process);
            TryDelete(spool);
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw new TimeoutException($"FFmpeg read exceeded {options.ReadTimeout}.");
        }
        catch
        {
            await KillAndReapAsync(process);
            TryDelete(spool);
            throw;
        }
    }

    /// <summary>
    /// Drains stderr concurrently with the stdout PCM copy (so a paused/slow PCM consumer can never
    /// deadlock the child on a full stderr pipe buffer), retaining only the final <paramref name="maxBytes"/>
    /// characters for diagnostics.
    /// </summary>
    internal static async Task<string> DrainStderrBoundedAsync(StreamReader reader, int maxBytes, CancellationToken token)
    {
        var chunk = new char[4096];
        var tail = new StringBuilder();
        while (true)
        {
            int n;
            try { n = await reader.ReadAsync(chunk, token); }
            catch (OperationCanceledException) { break; }
            if (n == 0) break;
            tail.Append(chunk, 0, n);
            if (tail.Length > maxBytes) tail.Remove(0, tail.Length - maxBytes);
        }
        return tail.ToString();
    }

    private static void Validate(FfmpegDecoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Path.IsPathFullyQualified(options.ExecutablePath)) throw new ArgumentException("ExecutablePath must be absolute.", nameof(options));
        if (options.MaxDecodedBytes < 8 || options.MaxDecodedBytes > Array.MaxLength) throw new ArgumentException($"MaxDecodedBytes must be between 8 and {Array.MaxLength}.", nameof(options));
    }

    /// <summary>Copies <paramref name="source"/> to the end into <paramref name="destination"/>, and stops with an <see cref="FfmpegProcessException"/> as soon as
    /// <paramref name="destination"/> would hold more than <paramref name="maxBytes"/>. What was already in <paramref name="destination"/> counts.</summary>
    internal static async Task CopyBoundedAsync(Stream source, MemoryStream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (destination.Length + read > maxBytes) throw new FfmpegProcessException("output", 0, $"Decoded audio exceeds MaxDecodedBytes={maxBytes}.");
                destination.Write(chunk, 0, read);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(chunk); }
    }

    // Kills `process`'s entire tree if it has not already exited, then waits up to 5 seconds for it to
    // actually finish exiting before returning. A caller-owned resource such as the input spool must
    // never be deleted while the killed process might still hold it open (a sharing violation on
    // Windows; a silent ordering miss on Unix, where unlinking an open file is always permitted). The
    // bounded wait's own timeout is swallowed: a process still running 5 seconds after being killed will
    // not exit any sooner for a caller that waits longer. Internal (not private) so it is directly
    // unit-testable, matching this file's existing convention for SniffContainer/BuildArguments/
    // ParseNames/HasRequiredDecoder.
    internal static async ValueTask KillAndReapAsync(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); } catch { }
        try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch { }
    }

    /// <inheritdoc/>
    public AudioFormat Format => _inner.Format;
    /// <inheritdoc/>
    public bool CanSeek => true;
    /// <inheritdoc/>
    public long? LengthFrames => _inner.LengthFrames;
    /// <inheritdoc/>
    public ValueTask<int> ReadFramesAsync(Memory<float> samples, CancellationToken token = default) => _inner.ReadFramesAsync(samples, token);
    /// <inheritdoc/>
    public ValueTask SeekAsync(long frame, CancellationToken token = default) => _inner.SeekAsync(frame, token);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync();
        TryDelete(_spool);
    }
}

/// <summary>Thrown when the configured ffmpeg executable cannot be probed, or does not expose a
/// decoder implementation required for the sniffed container.</summary>
public sealed class AudioDecoderUnavailableException : InvalidOperationException
{
    /// <summary>Path to the ffmpeg executable that was probed or invoked.</summary>
    public string Executable { get; }
    /// <summary>The sniffed container family, or <c>"n/a"</c> if the failure occurred before a
    /// container was determined.</summary>
    public string Container { get; }
    /// <summary>The ffmpeg decoder implementation(s) that were required but unavailable, or the probe
    /// stage that failed (e.g. <c>"-version"</c>, <c>"probe-timeout"</c>).</summary>
    public string Decoder { get; }
    /// <summary>Creates the exception.</summary>
    /// <param name="executable">Path to the ffmpeg executable that was probed or invoked.</param>
    /// <param name="container">The sniffed container family, or <c>"n/a"</c> if unknown.</param>
    /// <param name="decoder">The unavailable decoder implementation(s) or failed probe stage.</param>
    public AudioDecoderUnavailableException(string executable, string container, string decoder) : base($"FFmpeg decoder unavailable: {decoder}")
    {
        Executable = executable; Container = container; Decoder = decoder;
    }
}

/// <summary>Thrown when the ffmpeg child process exits with a non-zero code, or produces output that
/// is not a valid interleaved 32-bit float PCM stream.</summary>
public sealed class FfmpegProcessException : InvalidOperationException
{
    /// <summary>The pipeline stage that failed (e.g. <c>"decode"</c> or <c>"output"</c>).</summary>
    public string Stage { get; }
    /// <summary>The ffmpeg process's exit code.</summary>
    public int ExitCode { get; }
    /// <summary>The trailing bytes of ffmpeg's stderr output, bounded by
    /// <see cref="FfmpegDecoderOptions.MaxDiagnosticBytes"/>.</summary>
    public string DiagnosticTail { get; }
    /// <summary>Creates the exception.</summary>
    /// <param name="stage">The pipeline stage that failed.</param>
    /// <param name="exitCode">The ffmpeg process's exit code.</param>
    /// <param name="diagnosticTail">The trailing bytes of ffmpeg's stderr output.</param>
    public FfmpegProcessException(string stage, int exitCode, string diagnosticTail) : base($"FFmpeg {stage} failed with exit code {exitCode}.")
    {
        Stage = stage; ExitCode = exitCode; DiagnosticTail = diagnosticTail;
    }
}
