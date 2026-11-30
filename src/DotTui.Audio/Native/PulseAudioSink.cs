// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace DotTui.Audio.Pulse;

/// <summary>
/// PulseAudio (<c>libpulse-simple.so.0</c>) backed <see cref="IAudioSink"/> factory for Linux. Also
/// reaches PipeWire through <c>pipewire-pulse</c> and WSLg's PulseServer. The server resamples and
/// remixes, so the sink's format is exactly the requested one.
/// </summary>
internal static class PulseAudioSink
{
    private const int PaSampleFloat32Le = 5;
    private const int PaStreamPlayback = 1;

    /// <summary>Attempts to open the default PulseAudio server and sink for <paramref name="options"/>.</summary>
    public static bool TryOpen(AudioOptions options, out IAudioSink? sink, out string? reason)
        => TryOpen(null, null, options, out sink, out reason);

    /// <summary>Attempts to open the named server/sink (<see langword="null"/> = libpulse defaults).</summary>
    internal static unsafe bool TryOpen(string? server, string? sinkName, AudioOptions options, out IAudioSink? sink, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(options);
        sink = null;
        if (!OperatingSystem.IsLinux())
        {
            reason = "The PulseAudio backend is only available on Linux.";
            return false;
        }

        if (!TryBuildChannelMap(options.Format, out var map, out reason)) return false;

        var format = options.Format;
        var spec = new PulseNative.PaSampleSpec
        {
            Format = PaSampleFloat32Le,
            Rate = (uint)format.SampleRate,
            Channels = (byte)format.Channels,
        };
        var latencyFrames = Math.Clamp((long)options.BlockFrames * 4, format.SampleRate / 100, format.SampleRate);
        var attr = new PulseNative.PaBufferAttr
        {
            MaxLength = uint.MaxValue,
            TLength = (uint)(latencyFrames * format.Channels * sizeof(float)),
            PreBuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = uint.MaxValue,
        };

        nint handle;
        var error = 0;
        try
        {
            handle = PulseNative.pa_simple_new(server, AppDomain.CurrentDomain.FriendlyName, PaStreamPlayback, sinkName, "DotTui audio", &spec, &map, &attr, &error);
        }
        catch (DllNotFoundException ex)
        {
            reason = $"libpulse-simple.so.0 could not be loaded: {ex.Message}";
            return false;
        }
        catch (EntryPointNotFoundException ex)
        {
            reason = $"libpulse-simple.so.0 is missing an expected export: {ex.Message}";
            return false;
        }

        if (handle == 0)
        {
            reason = $"pa_simple_new('{server ?? "default"}') failed: {DescribeError(error)}";
            return false;
        }

        sink = new NativePulseSink(handle, format);
        reason = null;
        return true;
    }

    /// <summary>Translates <paramref name="format"/>'s layout into a PulseAudio channel map.</summary>
    internal static bool TryBuildChannelMap(AudioFormat format, out PulseNative.PaChannelMap map, out string? reason)
    {
        map = default;
        reason = null;
        map.Channels = (byte)format.Channels;
        var count = 0;
        if (format.ChannelMask == SpeakerMask.None)
        {
            if (format.Channels == 1)
            {
                SetPosition(ref map, count++, 0);
            }
            else if (format.Channels == 2)
            {
                SetPosition(ref map, count++, 1);
                SetPosition(ref map, count++, 2);
            }
            else
            {
                reason = $"PulseAudio cannot map an unlabelled {format.Channels}-channel layout; supply an explicit SpeakerMask.";
                return false;
            }

            return true;
        }

        var mask = (uint)format.ChannelMask;
        while (mask != 0)
        {
            var bit = (uint)1 << BitOperations.TrailingZeroCount(mask);
            mask &= ~bit;
            var position = (SpeakerMask)bit switch
            {
                SpeakerMask.FrontLeft => 1,
                SpeakerMask.FrontRight => 2,
                SpeakerMask.FrontCenter => 3,
                SpeakerMask.LowFrequency => 7,
                SpeakerMask.BackLeft => 5,
                SpeakerMask.BackRight => 6,
                SpeakerMask.BackCenter => 4,
                SpeakerMask.SideLeft => 10,
                SpeakerMask.SideRight => 11,
                _ => -1,
            };
            if (position < 0)
            {
                reason = $"PulseAudio cannot represent speaker bit 0x{bit:X}.";
                return false;
            }

            SetPosition(ref map, count++, position);
        }

        return true;
    }

    private static unsafe void SetPosition(ref PulseNative.PaChannelMap map, int index, int position)
    {
        fixed (int* p = map.Map) p[index] = position;
    }

    internal static string DescribeError(int error)
    {
        try
        {
            // pa_strerror returns a static string that must not be freed; read it as a raw pointer
            // (see AlsaAudioSink.DescribeError for why a marshalled string return is unsafe).
            var ptr = PulseNative.pa_strerror(error);
            var message = ptr == 0 ? null : Marshal.PtrToStringUTF8(ptr);
            return string.IsNullOrEmpty(message) ? $"error {error}" : $"{message} ({error})";
        }
        catch (DllNotFoundException)
        {
            return $"error {error}";
        }
        catch (EntryPointNotFoundException)
        {
            return $"error {error}";
        }
    }
}

/// <summary>The <see cref="IAudioSink"/> backed by an open <c>pa_simple</c> playback stream.</summary>
internal sealed class NativePulseSink : IAudioSink
{
    private readonly nint _handle;
    private readonly Channel<WriteJob> _jobs;
    private readonly Thread _worker;
    private volatile bool _closed;

    public AudioFormat Format { get; }

    internal NativePulseSink(nint handle, AudioFormat format)
    {
        _handle = handle;
        Format = format;
        _jobs = Channel.CreateBounded<WriteJob>(new BoundedChannelOptions(4)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DotTui.Audio.Pulse" };
        _worker.Start();
    }

    public async ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Format.Channels <= 0 || interleavedSamples.Length % Format.Channels != 0)
            throw new ArgumentException("Sample count must be a multiple of the format's channel count.", nameof(interleavedSamples));

        var frameCount = interleavedSamples.Length / Format.Channels;
        if (frameCount == 0) return;

        var buffer = ArrayPool<float>.Shared.Rent(interleavedSamples.Length);
        interleavedSamples.Span.CopyTo(buffer);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new WriteJob(buffer, frameCount, completion, cancellationToken);
        try
        {
            await _jobs.Writer.WriteAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            ArrayPool<float>.Shared.Return(buffer);
            throw new ObjectDisposedException(nameof(NativePulseSink));
        }
        catch
        {
            ArrayPool<float>.Shared.Return(buffer);
            throw;
        }

        await completion.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _jobs.Writer.TryComplete();
        var joined = await Task.Run(() => _worker.Join(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        // If the worker is still inside a blocking pa_simple_write, freeing would be a use-after-free:
        // leak the handle instead. pa_simple_drain is deliberately not called so dispose never waits
        // for queued audio.
        if (joined) PulseNative.pa_simple_free(_handle);
    }

    private void WorkerLoop()
    {
        var reader = _jobs.Reader;
        while (true)
        {
            WriteJob? job;
            try
            {
                if (!reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult()) break;
                if (!reader.TryRead(out job)) continue;
            }
            catch
            {
                break;
            }

            try
            {
                Write(job.Buffer, job.FrameCount, job.CancellationToken);
                job.Completion.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                job.Completion.TrySetCanceled(job.CancellationToken.IsCancellationRequested ? job.CancellationToken : default);
            }
            catch (Exception ex)
            {
                job.Completion.TrySetException(ex);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(job.Buffer);
            }
        }
    }

    private unsafe void Write(float[] buffer, int frameCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_closed) throw new OperationCanceledException("The PulseAudio sink was disposed.");

        var error = 0;
        int result;
        fixed (float* p = buffer)
        {
            result = PulseNative.pa_simple_write(_handle, p, (nuint)((long)frameCount * Format.Channels * sizeof(float)), &error);
        }

        if (result < 0) throw new IOException($"pa_simple_write failed: {PulseAudioSink.DescribeError(error)}");
    }

    private sealed class WriteJob(float[] buffer, int frameCount, TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        public float[] Buffer { get; } = buffer;
        public int FrameCount { get; } = frameCount;
        public TaskCompletionSource Completion { get; } = completion;
        public CancellationToken CancellationToken { get; } = cancellationToken;
    }
}

/// <summary>Minimal <c>libpulse-simple.so.0</c>/<c>libpulse.so.0</c> P/Invoke surface.</summary>
internal static unsafe partial class PulseNative
{
    private const string LibPulseSimple = "libpulse-simple.so.0";
    private const string LibPulse = "libpulse.so.0";

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaSampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaBufferAttr
    {
        public uint MaxLength;
        public uint TLength;
        public uint PreBuf;
        public uint MinReq;
        public uint FragSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct PaChannelMap
    {
        public byte Channels;
        public fixed int Map[32];

        public readonly int PositionAt(int index)
        {
            fixed (int* p = Map) return p[index];
        }
    }

    [LibraryImport(LibPulseSimple, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint pa_simple_new(string? server, string name, int dir, string? dev, string streamName, PaSampleSpec* ss, PaChannelMap* map, PaBufferAttr* attr, int* error);

    [LibraryImport(LibPulseSimple)]
    internal static partial int pa_simple_write(nint s, void* data, nuint bytes, int* error);

    [LibraryImport(LibPulseSimple)]
    internal static partial void pa_simple_free(nint s);

    [LibraryImport(LibPulse)]
    internal static partial nint pa_strerror(int error);
}
