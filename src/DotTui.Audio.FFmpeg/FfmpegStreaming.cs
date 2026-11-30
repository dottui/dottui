// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DotTui.Internal;

namespace DotTui.Audio.FFmpeg;

/// <summary>Options controlling how <see cref="FfmpegStreamingAudioSource"/> locates and invokes the
/// user-installed ffmpeg executable and how much decoded audio it buffers.</summary>
public sealed record FfmpegStreamOptions
{
    /// <summary>Absolute path to the user-installed ffmpeg executable.</summary>
    public required string ExecutablePath { get; init; }
    /// <summary>Maximum time to wait for the one-off <c>-version</c>/<c>-decoders</c> probe. Defaults to 5 seconds.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Maximum time from opening until the preroll is satisfied. Defaults to 15 seconds.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Decoded audio buffered before <see cref="FfmpegStreamingAudioSource.OpenAsync"/> returns;
    /// <see cref="TimeSpan.Zero"/> means the first decoded chunk. Defaults to 1 second.</summary>
    public TimeSpan PrerollDuration { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Capacity of the decoded-audio ring; ffmpeg stdout is back-pressured beyond it. Defaults to 30 seconds.</summary>
    public TimeSpan BufferAhead { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Maximum number of trailing stderr characters retained for diagnostics. Defaults to 64 KiB.</summary>
    public int MaxDiagnosticBytes { get; init; } = 64 * 1024;
    /// <summary>HTTP request headers sent for <c>http</c>/<c>https</c> inputs. A <c>User-Agent</c> entry is
    /// passed via <c>-user_agent</c>.</summary>
    public IReadOnlyDictionary<string, string> HttpHeaders { get; init; } = new Dictionary<string, string>();
}

/// <summary>An <see cref="IAudioSource"/> that streams audio from a file, http or https URI through a
/// user-installed ffmpeg process, decoding incrementally into a bounded ring buffer. Playback can start
/// once a short preroll is buffered; seeking restarts ffmpeg at the target with an input-side seek.</summary>
public sealed class FfmpegStreamingAudioSource : IAudioSource
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int ChunkBytes = 64 * 1024;

    private static readonly AudioFormat OutputFormat = new(SampleRate, Channels, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);

    private readonly Lock _gate = new();
    private readonly FfmpegStreamOptions _options;
    private readonly FfmpegContainer _container;
    private readonly Uri _input;
    private readonly float[] _ring;
    private readonly long _prerollSamples;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _restart = new(0, 1);
    private readonly TaskCompletionSource _preroll = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _pump = Task.CompletedTask;

    private int _head;
    private int _count;
    private int _generation;
    private long _startFrame;
    private long _position;
    private long? _length;
    private bool _ended;
    private bool _buffering;
    private bool _disposed;
    private Exception? _fault;
    private Process? _process;
    private TaskCompletionSource? _spaceWaiter;

    private FfmpegStreamingAudioSource(Uri input, FfmpegContainer container, FfmpegStreamOptions options)
    {
        _input = input;
        _container = container;
        _options = options;
        var samples = (int)(SampleRate * Channels * options.BufferAhead.TotalSeconds) & ~1;
        _ring = new float[samples];
        _prerollSamples = (long)(options.PrerollDuration.TotalSeconds * SampleRate) * Channels;
    }

    /// <summary>Validates the input, probes ffmpeg, starts decoding and waits for the preroll to be buffered.</summary>
    /// <param name="input">Absolute <c>file</c>, <c>http</c> or <c>https</c> URI.</param>
    /// <param name="container">Container the caller declares the input to be; ffmpeg's format whitelist enforces it.</param>
    /// <param name="options">Executable location, buffering and header options.</param>
    /// <param name="cancellationToken">Token observed while opening.</param>
    /// <returns>A source positioned at frame 0 with at least the preroll buffered.</returns>
    /// <exception cref="ArgumentException">An argument or option is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="container"/> is unsupported.</exception>
    /// <exception cref="AudioDecoderUnavailableException">ffmpeg cannot be probed, lacks a decoder, or a file input does not match the declared container.</exception>
    /// <exception cref="FfmpegProcessException">The input is a symbolic link, or ffmpeg failed or produced no output.</exception>
    /// <exception cref="TimeoutException">The preroll was not satisfied within <see cref="FfmpegStreamOptions.OpenTimeout"/>.</exception>
    public static async ValueTask<FfmpegStreamingAudioSource> OpenAsync(Uri input, FfmpegContainer container, FfmpegStreamOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        if (!input.IsAbsoluteUri || (input.Scheme != Uri.UriSchemeFile && input.Scheme != Uri.UriSchemeHttp && input.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Streaming input must be an absolute file, http or https URI.", nameof(input));
        if (!FfmpegAudioSource.RequiredDecoders.ContainsKey(container))
            throw new ArgumentOutOfRangeException(nameof(container), container, "Unsupported container.");
        if (!Path.IsPathFullyQualified(options.ExecutablePath)) throw new ArgumentException("ExecutablePath must be absolute.", nameof(options));
        if (options.BufferAhead < TimeSpan.FromSeconds(1)) throw new ArgumentException("BufferAhead must be at least 1 second.", nameof(options));
        if (options.PrerollDuration < TimeSpan.Zero || options.PrerollDuration > options.BufferAhead)
            throw new ArgumentException("PrerollDuration must be between zero and BufferAhead.", nameof(options));
        if (options.OpenTimeout <= TimeSpan.Zero) throw new ArgumentException("OpenTimeout must be positive.", nameof(options));
        foreach (var (name, value) in options.HttpHeaders)
        {
            if (name.Length == 0 || name.AsSpan().IndexOfAny(':', '\r', '\n') >= 0)
                throw new ArgumentException($"Invalid HTTP header name '{name}'.", nameof(options));
            if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
                throw new ArgumentException($"Invalid HTTP header value for '{name}'.", nameof(options));
        }
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Streaming PCM requires a little-endian platform.");

        if (input.Scheme == Uri.UriSchemeFile)
        {
            var full = Path.GetFullPath(input.LocalPath);
            if (!File.Exists(full) || (File.GetAttributes(full) & FileAttributes.Directory) != 0)
                throw new FileNotFoundException("FFmpeg input must be a regular file.", full);
            if (PathSafety.IsSymlink(full))
                throw new FfmpegProcessException("input", 0, $"FFmpeg input must not be a symbolic link: {full}");
            var header = new byte[16];
            int read;
            await using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                read = await fs.ReadAsync(header.AsMemory(0, 16), cancellationToken);
            if (FfmpegAudioSource.SniffContainer(header.AsSpan(0, read)) != container)
                throw new AudioDecoderUnavailableException(options.ExecutablePath, container.ToString(), "container-mismatch");
        }

        var probe = await FfmpegAudioSource.ProbeAsync(options.ExecutablePath, options.ProbeTimeout, cancellationToken);
        if (!FfmpegAudioSource.HasRequiredDecoder(container, probe.Decoders))
            throw new AudioDecoderUnavailableException(options.ExecutablePath, container.ToString(), string.Join("|", FfmpegAudioSource.RequiredDecoders[container]));

        var source = new FfmpegStreamingAudioSource(input, container, options);
        source._pump = Task.Run(() => source.PumpAsync(source._cts.Token));
        try
        {
            await source._preroll.Task.WaitAsync(options.OpenTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            await source.DisposeAsync();
            throw new TimeoutException($"FFmpeg produced no PCM output within {options.OpenTimeout} of process start.");
        }
        catch
        {
            await source.DisposeAsync();
            throw;
        }
        return source;
    }

    /// <summary>Builds the sandboxed ffmpeg argv for a streaming decode starting at <paramref name="startSeconds"/>.</summary>
    internal static string[] BuildStreamingArguments(FfmpegContainer container, Uri input, IReadOnlyDictionary<string, string> headers, double startSeconds)
    {
        if (!FfmpegAudioSource.RequiredDecoders.TryGetValue(container, out var decoders))
            throw new ArgumentOutOfRangeException(nameof(container), container, "Unsupported container.");
        var isFile = input.Scheme == Uri.UriSchemeFile;
        var isHttp = input.Scheme == Uri.UriSchemeHttp || input.Scheme == Uri.UriSchemeHttps;
        var protocols = input.Scheme switch
        {
            "file" => "file",
            "http" => "http,tcp",
            "https" => "https,tls,tcp",
            _ => throw new ArgumentException("Streaming input must be an absolute file, http or https URI.", nameof(input)),
        };
        var args = new List<string>
        {
            "-nostdin", "-hide_banner", "-loglevel", "error",
            "-xerror",
            "-err_detect", "crccheck+bitstream+buffer+explode",
            "-protocol_whitelist", protocols,
            "-format_whitelist", FfmpegAudioSource.FormatWhitelist[container],
            "-codec_whitelist", string.Join(",", decoders),
        };
        if (container == FfmpegContainer.M4a) args.AddRange(["-enable_drefs", "0", "-use_absolute_path", "0"]);
        if (isHttp) args.AddRange(["-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_on_network_error", "1", "-reconnect_delay_max", "5"]);

        string? userAgent = null;
        var rest = new System.Text.StringBuilder();
        foreach (var (name, value) in headers)
        {
            if (string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase)) userAgent = value;
            else rest.Append(name).Append(": ").Append(value).Append("\r\n");
        }
        if (userAgent is not null) args.AddRange(["-user_agent", userAgent]);
        if (rest.Length > 0) args.AddRange(["-headers", rest.ToString()]);
        if (startSeconds > 0) args.AddRange(["-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", isFile ? input.LocalPath : input.AbsoluteUri]);
        args.AddRange(["-map", "0:a:0", "-vn", "-sn", "-dn", "-ac", "2", "-ar", "48000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"]);
        return [.. args];
    }

    /// <inheritdoc/>
    public AudioFormat Format => OutputFormat;
    /// <inheritdoc/>
    public bool CanSeek => true;
    /// <summary>Total length in frames, or <see langword="null"/> until a decode has reached successful end of stream.</summary>
    public long? LengthFrames { get { lock (_gate) return _length; } }
    /// <summary>Frames actually delivered by <see cref="ReadFramesAsync"/> (silence padding excluded); set to the target by <see cref="SeekAsync"/>.</summary>
    public long PositionFrames { get { lock (_gate) return _position; } }
    /// <summary><see langword="true"/> when the last read had to pad with silence before end of stream.</summary>
    public bool IsBuffering { get { lock (_gate) return _buffering; } }

    /// <inheritdoc/>
    public ValueTask<int> ReadFramesAsync(Memory<float> interleavedSamples, CancellationToken cancellationToken = default)
    {
        var requested = interleavedSamples.Length / Channels;
        var span = interleavedSamples.Span;
        TaskCompletionSource? wake;
        int result;
        lock (_gate)
        {
            if (_disposed) return new ValueTask<int>(0);
            if (_fault is not null) throw _fault;
            var n = Math.Min(requested, _count / Channels);
            var samples = n * Channels;
            var first = Math.Min(samples, _ring.Length - _head);
            _ring.AsSpan(_head, first).CopyTo(span);
            _ring.AsSpan(0, samples - first).CopyTo(span[first..]);
            _head = (_head + samples) % _ring.Length;
            _count -= samples;
            _position += n;
            wake = _spaceWaiter;
            _spaceWaiter = null;
            if (n == requested) { _buffering = false; result = n; }
            else if (_ended && _count == 0) { _buffering = false; result = n; }
            else
            {
                span[samples..(requested * Channels)].Clear();
                _buffering = true;
                result = requested;
            }
        }
        wake?.TrySetResult();
        return new ValueTask<int>(result);
    }

    /// <inheritdoc/>
    public ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        Process? process;
        TaskCompletionSource? wake;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _generation++;
            _startFrame = _position = frame;
            _head = _count = 0;
            _ended = false;
            _buffering = false;
            _fault = null;
            process = _process;
            _process = null;
            wake = _spaceWaiter;
            _spaceWaiter = null;
        }
        wake?.TrySetResult();
        try { process?.Kill(true); } catch { }
        try { _restart.Release(); } catch (SemaphoreFullException) { }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        Process? process;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            process = _process;
            _process = null;
        }
        _cts.Cancel();
        try { process?.Kill(true); } catch { }
        try { await _pump; } catch (OperationCanceledException) { }
        _preroll.TrySetCanceled();
        _cts.Dispose();
        _restart.Dispose();
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int gen;
                long start;
                lock (_gate) { gen = _generation; start = _startFrame; }
                await RunGenerationAsync(gen, start, ct);
                while (true)
                {
                    lock (_gate) { if (_generation != gen) break; }
                    await _restart.WaitAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunGenerationAsync(int gen, long start, CancellationToken ct)
    {
        Process? process = null;
        var exe = _options.ExecutablePath;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in BuildStreamingArguments(_container, _input, _options.HttpHeaders, start / (double)SampleRate)) psi.ArgumentList.Add(arg);
            process = new Process { StartInfo = psi };
            bool started;
            try { started = process.Start(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                started = false;
            }
            if (!started)
            {
                Fault(gen, new AudioDecoderUnavailableException(exe, _container.ToString(), "start"));
                return;
            }
            bool stale;
            lock (_gate)
            {
                stale = gen != _generation;
                if (!stale) _process = process;
            }
            if (stale) return;

            var stderr = FfmpegAudioSource.DrainStderrBoundedAsync(process.StandardError, _options.MaxDiagnosticBytes, ct);
            var stdout = process.StandardOutput.BaseStream;
            var buffer = new byte[ChunkBytes + 8];
            var carry = 0;
            long frames = 0;
            while (true)
            {
                int n;
                try { n = await stdout.ReadAsync(buffer.AsMemory(carry, ChunkBytes), ct); }
                catch (IOException) { break; }
                if (n == 0) break;
                var total = carry + n;
                var aligned = total - total % 8;
                if (aligned > 0)
                {
                    if (!await CommitAsync(gen, buffer, aligned, ct)) return;
                    frames += aligned / 8;
                }
                carry = total - aligned;
                if (carry > 0) Buffer.BlockCopy(buffer, aligned, buffer, 0, carry);
            }
            await process.WaitForExitAsync(ct);
            var tail = await stderr;
            var exit = process.ExitCode;
            lock (_gate)
            {
                if (gen != _generation) return;
                if (exit != 0) _fault = new FfmpegProcessException("decode", exit, tail);
                else if (frames == 0 && start == 0) _fault = new FfmpegProcessException("output", 0, "FFmpeg produced no PCM output.");
                else
                {
                    _ended = true;
                    _length = start + frames;
                }
                if (_fault is not null) _preroll.TrySetException(_fault);
                else _preroll.TrySetResult();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Fault(gen, ex);
        }
        finally
        {
            if (process is not null)
            {
                lock (_gate) { if (ReferenceEquals(_process, process)) _process = null; }
                await FfmpegAudioSource.KillAndReapAsync(process);
                process.Dispose();
            }
        }
    }

    private void Fault(int gen, Exception ex)
    {
        lock (_gate)
        {
            if (gen != _generation) return;
            _fault = ex;
            _preroll.TrySetException(ex);
        }
    }

    // Copies `byteCount` aligned bytes into the ring, blocking (stdout backpressure) while it is full.
    // Returns false when the generation went stale, in which case the chunk is discarded.
    private async ValueTask<bool> CommitAsync(int gen, byte[] buffer, int byteCount, CancellationToken ct)
    {
        while (true)
        {
            TaskCompletionSource? wait = null;
            lock (_gate)
            {
                if (gen != _generation || _disposed) return false;
                var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, byteCount));
                if (_ring.Length - _count >= samples.Length)
                {
                    var tailIndex = (_head + _count) % _ring.Length;
                    var first = Math.Min(samples.Length, _ring.Length - tailIndex);
                    samples[..first].CopyTo(_ring.AsSpan(tailIndex));
                    samples[first..].CopyTo(_ring);
                    _count += samples.Length;
                    if (_count >= _prerollSamples) _preroll.TrySetResult();
                    return true;
                }
                wait = _spaceWaiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            await wait.Task.WaitAsync(ct);
        }
    }
}
