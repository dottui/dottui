// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Runtime.InteropServices;

using DotTui;
namespace DotTui.Audio;

/// <summary>WAVEFORMATEXTENSIBLE speaker-position bits identifying each channel in an
/// <see cref="AudioFormat.ChannelMask"/>. A valid format has between 1 and 8 bits set, matching its
/// channel count; channels interleave in ascending bit order.</summary>
[Flags]
public enum SpeakerMask : uint
{
    /// <summary>No speaker positions assigned; the channel layout is unlabeled.</summary>
    None = 0,
    /// <summary>Front-left speaker.</summary>
    FrontLeft = 1,
    /// <summary>Front-right speaker.</summary>
    FrontRight = 2,
    /// <summary>Front-center speaker.</summary>
    FrontCenter = 4,
    /// <summary>Low-frequency effects (subwoofer) channel.</summary>
    LowFrequency = 8,
    /// <summary>Rear-left speaker.</summary>
    BackLeft = 16,
    /// <summary>Rear-right speaker.</summary>
    BackRight = 32,
    /// <summary>Rear-center speaker.</summary>
    BackCenter = 256,
    /// <summary>Side-left speaker.</summary>
    SideLeft = 512,
    /// <summary>Side-right speaker.</summary>
    SideRight = 1024
}
/// <summary>The sample rate, channel count and speaker layout of a PCM stream. Valid formats have
/// 8,000-192,000 Hz and 1-8 channels; a non-empty <see cref="ChannelMask"/> must set exactly
/// <see cref="Channels"/> bits.</summary>
public readonly record struct AudioFormat
{
    /// <summary>The sample rate in Hz.</summary>
    public int SampleRate { get; }
    /// <summary>The number of interleaved channels.</summary>
    public int Channels { get; }
    /// <summary>The speaker layout, or <see cref="SpeakerMask.None"/> for an unlabeled layout.</summary>
    public SpeakerMask ChannelMask { get; }
    /// <summary>Creates a format, validating <paramref name="sampleRate"/>, <paramref name="channels"/>
    /// and <paramref name="channelMask"/> against each other.</summary>
    /// <exception cref="AudioFormatException">The rate or channel count is out of range, or the mask's
    /// bit count does not match <paramref name="channels"/>.</exception>
    public AudioFormat(int sampleRate, int channels, SpeakerMask channelMask) { if (sampleRate is < 8_000 or > 192_000 || channels is < 1 or > 8) throw new AudioFormatException("Audio format rate/channels are outside supported bounds."); if (channelMask != SpeakerMask.None && BitOperations.PopCount((uint)channelMask) != channels) throw new AudioFormatException("Channel mask does not match channel count."); SampleRate = sampleRate; Channels = channels; ChannelMask = channelMask; }
}
/// <summary>A readable PCM stream: decoders, in-memory buffers and native/FFmpeg sources all implement
/// this to be played through an <see cref="AudioEngine"/>.</summary>
public interface IAudioSource : IAsyncDisposable
{
    /// <summary>The stream's sample rate, channel count and speaker layout.</summary>
    AudioFormat Format { get; }
    /// <summary>Whether <see cref="SeekAsync"/> is supported.</summary>
    bool CanSeek { get; }
    /// <summary>The total frame count, or <see langword="null"/> if unknown (e.g. a live/streaming source).</summary>
    long? LengthFrames { get; }
    /// <summary>Reads up to a full <paramref name="interleavedSamples"/> buffer of frames, returning the
    /// number of frames actually read. Zero means end of stream.</summary>
    ValueTask<int> ReadFramesAsync(Memory<float> interleavedSamples, CancellationToken cancellationToken = default);
    /// <summary>Seeks to <paramref name="frame"/>.</summary>
    /// <exception cref="NotSupportedException"><see cref="CanSeek"/> is <see langword="false"/>.</exception>
    ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default);
}
/// <summary>A writable PCM destination: native device backends and <see cref="MemoryAudioSink"/>
/// implement this to consume the frames an <see cref="AudioEngine"/> mixes.</summary>
public interface IAudioSink : IAsyncDisposable
{
    /// <summary>The format frames must be supplied in.</summary>
    AudioFormat Format { get; }
    /// <summary>Writes the entire supplied frame region, or throws.</summary>
    ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default);
}
/// <summary>An <see cref="IAudioSource"/> over an already-decoded, caller-provided block of interleaved
/// PCM samples held entirely in memory.</summary>
public sealed class PcmSource : IAudioSource
{
    private readonly ReadOnlyMemory<float> _samples; private int _frame;
    /// <inheritdoc/>
    public AudioFormat Format { get; }
    /// <inheritdoc/>
    public bool CanSeek => true;
    /// <inheritdoc/>
    public long? LengthFrames => _samples.Length / Format.Channels;
    /// <summary>Wraps <paramref name="samples"/> as a source, without copying them.</summary>
    /// <exception cref="ArgumentException"><paramref name="samples"/>'s length is not a multiple of
    /// <paramref name="format"/>'s channel count.</exception>
    public PcmSource(AudioFormat format, ReadOnlyMemory<float> samples) { Format = format; if (samples.Length % format.Channels != 0) throw new ArgumentException("Sample count must be a multiple of channels."); _samples = samples; }
    /// <inheritdoc/>
    public ValueTask<int> ReadFramesAsync(Memory<float> destination, CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); if (destination.Length % Format.Channels != 0) throw new ArgumentException(); var available = Math.Min(destination.Length / Format.Channels, (int)LengthFrames!.Value - _frame); if (available <= 0) return ValueTask.FromResult(0); _samples.Span.Slice(_frame * Format.Channels, available * Format.Channels).CopyTo(destination.Span); _frame += available; return ValueTask.FromResult(available); }
    /// <inheritdoc/>
    public ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); _frame = checked((int)Math.Clamp(frame, 0, LengthFrames!.Value)); return ValueTask.CompletedTask; }
    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
/// <summary>An <see cref="IAudioSink"/> that accumulates written frames in memory. A deterministic,
/// offline utility for tests and capture - never substituted silently in place of a missing native
/// device.</summary>
public sealed class MemoryAudioSink : IAudioSink
{
    private readonly List<float> _samples = [];
    /// <inheritdoc/>
    public AudioFormat Format { get; }
    /// <summary>The interleaved samples written so far, normalized to [-1, 1] with non-finite input
    /// samples recorded as zero.</summary>
    public IReadOnlyList<float> Samples => _samples;
    /// <summary>Creates a sink that accepts frames in <paramref name="format"/>.</summary>
    public MemoryAudioSink(AudioFormat format) => Format = format;
    /// <inheritdoc/>
    public ValueTask WriteFramesAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); if (samples.Length % Format.Channels != 0) throw new ArgumentException(); foreach (var s in samples.Span) _samples.Add(float.IsFinite(s) ? Math.Clamp(s, -1, 1) : 0); return ValueTask.CompletedTask; }
    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
/// <summary>Decodes RIFF/RF64 WAVE PCM and IEEE float samples, including WAVEFORMATEXTENSIBLE channel
/// masks. Nonfinite samples become zero and finite values are clamped to [-1, 1].</summary>
public sealed class WavDecoder : IAudioSource
{
    private readonly PcmSource _source;
    private WavDecoder(PcmSource source) => _source = source;

    /// <summary>Reads all of <paramref name="input"/> and decodes it as a WAV file.</summary>
    /// <exception cref="InvalidDataException"><paramref name="input"/> is not a supported RIFF/RF64 WAVE stream or is truncated.</exception>
    public static async ValueTask<WavDecoder> OpenAsync(Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var memory = new MemoryStream();
        await input.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        var data = memory.ToArray();
        if (data.Length < 12) throw new InvalidDataException("Not a RIFF/WAVE stream.");

        var magic = Encoding.ASCII.GetString(data, 0, 4);
        var isRf64 = magic == "RF64";
        if (!isRf64 && magic != "RIFF") throw new InvalidDataException("Not a RIFF/WAVE stream.");
        if (Encoding.ASCII.GetString(data, 8, 4) != "WAVE") throw new InvalidDataException("Not a RIFF/WAVE stream.");

        var offset = 12;
        long ds64DataSize = -1;
        if (isRf64)
        {
            if ((long)offset + 8 > data.Length || Encoding.ASCII.GetString(data, offset, 4) != "ds64")
                throw new InvalidDataException("RF64 stream is missing its mandatory ds64 chunk.");
            var ds64Length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4, 4));
            var ds64End = (long)offset + 8 + ds64Length;
            if (ds64Length < 28 || ds64End + (ds64Length & 1) > data.Length)
                throw new InvalidDataException("Truncated ds64 chunk.");
            ds64DataSize = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset + 16, 8));
            offset = checked((int)(ds64End + (ds64Length & 1)));
        }

        ushort format = 0, channels = 0, bits = 0;
        var rate = 0;
        uint channelMask = 0;
        var dataOffset = -1;
        var dataLength = 0;
        while ((long)offset + 8 <= data.Length)
        {
            var id = Encoding.ASCII.GetString(data, offset, 4);
            var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4, 4));
            var isUnknownRf64DataSize = isRf64 && id == "data" && unchecked((uint)length) == 0xFFFFFFFFu;
            var chunkEnd = (long)offset + 8 + length;
            if (!isUnknownRf64DataSize && (length < 0 || chunkEnd > data.Length))
                throw new InvalidDataException("Truncated WAV chunk.");

            if (id == "fmt ")
            {
                if (length < 16) throw new InvalidDataException("Truncated fmt chunk.");
                var formatOffset = offset + 8;
                format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(formatOffset, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(formatOffset + 2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(formatOffset + 4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(formatOffset + 14, 2));
                if (format == 0xFFFE)
                {
                    if (length < 40) throw new InvalidDataException("Truncated WAVEFORMATEXTENSIBLE chunk.");
                    channelMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(formatOffset + 20, 4));
                    format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(formatOffset + 24, 2));
                }
            }
            else if (id == "data")
            {
                dataOffset = offset + 8;
                if (isUnknownRf64DataSize)
                {
                    if (ds64DataSize < 0 || ds64DataSize > int.MaxValue || ds64DataSize > data.Length - dataOffset)
                        throw new InvalidDataException("ds64 dataSize is out of bounds for this stream.");
                    dataLength = (int)ds64DataSize;
                }
                else
                {
                    dataLength = length;
                }
                break;
            }

            var nextOffset = chunkEnd + (length & 1);
            if (length < 0 || nextOffset > data.Length) throw new InvalidDataException("Truncated WAV chunk.");
            offset = (int)nextOffset;
        }

        if (format is not (1 or 3) || dataOffset < 0)
            throw new InvalidDataException("Unsupported WAV format.");
        if (channels is < 1 or > 8 || rate is < 8_000 or > 192_000)
            throw new InvalidDataException("WAV sample rate or channel count is outside supported bounds.");
        if (channelMask != 0 && BitOperations.PopCount(channelMask) != channels)
            throw new InvalidDataException("WAVEFORMATEXTENSIBLE channel mask does not match the channel count.");

        var validWidth = format == 1 ? bits is 8 or 16 or 24 or 32 : bits is 32 or 64;
        if (!validWidth) throw new InvalidDataException("Unsupported sample width.");
        var bytesPerSample = bits / 8;
        var bytesPerFrame = channels * bytesPerSample;
        if (dataLength % bytesPerFrame != 0) throw new InvalidDataException("WAV data ends with an incomplete frame.");

        var samples = new float[dataLength / bytesPerSample];
        var position = dataOffset;
        for (var i = 0; i < samples.Length; i++)
        {
            var sample = bits switch
            {
                8 when format == 1 => (data[position++] - 128) / 128f,
                16 when format == 1 => Read16(data, ref position),
                24 when format == 1 => Read24(data, ref position) / 8388608f,
                32 when format == 1 => Read32Pcm(data, ref position),
                32 when format == 3 => Read32Float(data, ref position),
                64 when format == 3 => Read64Float(data, ref position),
                _ => throw new InvalidDataException("Unsupported sample width.")
            };
            samples[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f;
        }

        var mask = channelMask != 0
            ? (SpeakerMask)channelMask
            : channels == 1 ? SpeakerMask.FrontCenter
            : channels == 2 ? SpeakerMask.FrontLeft | SpeakerMask.FrontRight
            : SpeakerMask.None;
        return new WavDecoder(new PcmSource(new AudioFormat(rate, channels, mask), samples));
    }

    private static int Read24(byte[] data, ref int position)
    {
        var value = data[position] | data[position + 1] << 8 | data[position + 2] << 16;
        position += 3;
        return (value & 0x800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

    private static float Read16(byte[] data, ref int position)
    {
        var value = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(position, 2)) / 32768f;
        position += 2;
        return value;
    }

    private static float Read32Pcm(byte[] data, ref int position)
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position, 4)) / 2147483648f;
        position += 4;
        return value;
    }

    private static float Read32Float(byte[] data, ref int position)
    {
        var value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position, 4)));
        position += 4;
        return value;
    }

    private static float Read64Float(byte[] data, ref int position)
    {
        var value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(position, 8)));
        position += 8;
        return double.IsFinite(value) ? (float)Math.Clamp(value, -1d, 1d) : 0f;
    }

    /// <inheritdoc/>
    public AudioFormat Format => _source.Format;
    /// <inheritdoc/>
    public bool CanSeek => _source.CanSeek;
    /// <inheritdoc/>
    public long? LengthFrames => _source.LengthFrames;
    /// <inheritdoc/>
    public ValueTask<int> ReadFramesAsync(Memory<float> samples, CancellationToken token = default) => _source.ReadFramesAsync(samples, token);
    /// <inheritdoc/>
    public ValueTask SeekAsync(long frame, CancellationToken token = default) => _source.SeekAsync(frame, token);
    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _source.DisposeAsync();
}
/// <summary>Configuration for opening an <see cref="AudioEngine"/>: requested format, voice limit and
/// mix block size. The native device may negotiate a different rate; <see cref="AudioEngine.Format"/>
/// exposes what was actually opened.</summary>
public sealed record AudioOptions
{
    /// <summary>The requested output format. Defaults to 48,000 Hz stereo.</summary>
    public AudioFormat Format { get; init; } = new(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
    /// <summary>The maximum number of simultaneously playing voices. Defaults to 32.</summary>
    public int MaxVoices { get; init; } = 32;
    /// <summary>The number of frames mixed and written per callback. Defaults to 1,024.</summary>
    public int BlockFrames { get; init; } = 1024;
    /// <summary>The output backend to open. An explicit value opens only that backend and never falls back.</summary>
    public AudioBackend Backend { get; init; } = AudioBackend.Default;
}
/// <summary>The native output backend used by an <see cref="AudioEngine"/>.</summary>
public enum AudioBackend
{
    /// <summary>Linux tries <see cref="PulseAudio"/> then <see cref="Alsa"/>; Windows uses
    /// <see cref="WinMm"/>; macOS uses <see cref="AudioQueue"/>.</summary>
    Default = 0,
    /// <summary>ALSA (<c>libasound.so.2</c>), Linux only.</summary>
    Alsa,
    /// <summary>PulseAudio (<c>libpulse-simple.so.0</c>), Linux only. Also reaches PipeWire via pipewire-pulse.</summary>
    PulseAudio,
    /// <summary>Windows Multimedia (WinMM), Windows only.</summary>
    WinMm,
    /// <summary>Core Audio AudioQueue, macOS only.</summary>
    AudioQueue
}
/// <summary>The lifecycle state of an <see cref="AudioEngine"/>.</summary>
public enum AudioEngineState
{
    /// <summary>The engine has an open device and worker, and can play voices.</summary>
    Open,
    /// <summary>The worker's device use faulted (e.g. device loss); call
    /// <see cref="AudioEngine.ReopenAsync"/> to recover.</summary>
    Faulted,
    /// <summary>The engine has been disposed and can no longer be used.</summary>
    Disposed
}

/// <summary>A single source currently playing (or paused/stopped) through an <see cref="AudioEngine"/>.
/// Returned by <see cref="AudioEngine.Play"/>; exposes gain, pan, transport control and
/// completion/error events, all delivered off the device callback.</summary>
public sealed class Voice
{
    internal readonly IAudioSource Source;
    internal readonly AudioFormat SourceFormat;
    internal readonly Resampler? Resampler;
    internal readonly float[]? DownmixMatrix;
    internal float[] ReadBuffer = Array.Empty<float>();
    internal float[] ResampledBuffer = Array.Empty<float>();
    internal bool Ended;
    internal float[]? LastMixFrames;
    internal int LastMixFrameCount = -1;
    internal int LastMixSourceChannels;
    internal Exception? LastMixError;
    internal volatile bool Paused;
    internal volatile bool Stopped;
    private float _gain;
    private float _pan;

    internal Voice(IAudioSource source, float gain, float pan, Resampler? resampler, float[]? downmixMatrix)
    {
        Source = source;
        SourceFormat = source.Format;
        Resampler = resampler;
        DownmixMatrix = downmixMatrix;
        Gain = gain;
        Pan = pan;
    }

    /// <summary>The linear gain applied to this voice. Must be finite and non-negative.</summary>
    public float Gain { get => _gain; set => _gain = ValidateGain(value); }
    /// <summary>The stereo balance, from -1 (full left) to 1 (full right), applied as equal-power pan.</summary>
    public float Pan { get => _pan; set => _pan = ValidatePan(value); }

    /// <summary>Raised once, on the mixing call that first drains the source (never mid-callback).</summary>
    public event Action? Completed;
    /// <summary>Raised once if reading the underlying source throws; the voice is then removed.</summary>
    public event Action<Exception>? Error;

    /// <summary>Pauses the voice, preserving its current position.</summary>
    public void Pause() => Paused = true;
    /// <summary>Resumes a paused voice.</summary>
    public void Resume() => Paused = false;

    /// <summary>Stops the voice. Rewinds a seekable source to frame 0 and resets voice/resampler state,
    /// matching "stop rewinds seekable sources and resets voice state"; a non-seekable source is simply
    /// marked stopped and removed on the next mix pass.</summary>
    public void Stop()
    {
        Stopped = true;
        if (Source.CanSeek)
        {
            try
            {
                Source.SeekAsync(0).AsTask().GetAwaiter().GetResult();
                Resampler?.Reset();
                Ended = false;
            }
            catch { /* best-effort rewind; the voice is still marked stopped and removed either way */ }
        }
    }

    /// <summary>Seeks the voice's source to <paramref name="frame"/> and resets resampler state.</summary>
    public async ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default)
    {
        await Source.SeekAsync(frame, cancellationToken).ConfigureAwait(false);
        Resampler?.Reset();
        Ended = false;
    }

    internal void RaiseCompleted() => Completed?.Invoke();
    internal void RaiseError(Exception error) => Error?.Invoke(error);

    internal static float ValidateGain(float value)
    {
        if (!float.IsFinite(value) || value < 0f) throw new ArgumentOutOfRangeException(nameof(value), "Gain must be finite and non-negative.");
        return value;
    }

    internal static float ValidatePan(float value)
    {
        if (!float.IsFinite(value) || value < -1f || value > 1f) throw new ArgumentOutOfRangeException(nameof(value), "Pan must be within [-1, 1].");
        return value;
    }
}

/// <summary>32-tap windowed-sinc polyphase resampler (1,024 phases) converting one voice's native
/// sample rate to the engine's mix rate. Maintains a persistent buffer of already-fetched source
/// frames addressed by absolute position, so <see cref="PlanRead"/> only ever requests the
/// incremental new frames beyond what a previous call's look-ahead already buffered (never re-reading
/// the same source data twice), and compacts away the prefix no future call could still need after
/// each <see cref="Produce"/>, so the buffer's size stabilizes instead of growing without bound. The
/// kernel table is built once per instance (cutoff narrowed below Nyquist when downsampling, to
/// attenuate aliasing) and its 32 coefficients are normalized to unity gain per phase.</summary>
internal sealed class Resampler
{
    private const int Taps = 32;
    private const int Half = Taps / 2;
    private const int Phases = 1024;

    private readonly int _channels;
    private readonly double _step; // source frames advanced per output frame (sourceRate / targetRate)
    private readonly float[][] _kernel;

    // `_buffer` holds every source frame currently known to still be needed: absolute source-frame
    // index `_baseIndex` maps to `_buffer[0]`, through `_baseIndex + _count - 1` at `_buffer[_count-1]`.
    // Each Produce call compacts away the prefix no future call could still need (anything before
    // floor(_absPos) - Half), so the buffer's size stabilizes once warmed instead of growing forever -
    // and, critically, PlanRead only ever requests the *incremental* new frames beyond what this
    // buffer already holds, never re-reading frames a previous call already fetched as look-ahead.
    private float[] _buffer = Array.Empty<float>();
    private int _count;
    private long _baseIndex;
    private double _absPos; // absolute, continuous source-frame position of the next output sample
    private int _pendingAdditional;
    private bool _sourceExhausted;
    private double _totalRealFrames = double.PositiveInfinity; // finite once exhaustion is detected

    public Resampler(int sourceRate, int targetRate, int channels)
    {
        _channels = channels;
        _step = sourceRate / (double)targetRate;
        var cutoff = Math.Min(1.0, targetRate / (double)sourceRate);
        _kernel = BuildKernel(cutoff);
    }

    public void Reset()
    {
        _count = 0;
        _baseIndex = 0;
        _absPos = 0;
        _pendingAdditional = 0;
        _sourceExhausted = false;
        _totalRealFrames = double.PositiveInfinity;
    }

    private static float[][] BuildKernel(double cutoff)
    {
        var table = new float[Phases][];
        for (var p = 0; p < Phases; p++)
        {
            var frac = p / (double)Phases;
            var coeffs = new float[Taps];
            double sum = 0;
            for (var k = 0; k < Taps; k++)
            {
                var x = (k - Half - frac) * cutoff;
                var sinc = x == 0 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
                var window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (k + 0.5) / Taps); // Hann
                var c = cutoff * sinc * window;
                coeffs[k] = (float)c;
                sum += c;
            }
            if (sum != 0) for (var k = 0; k < Taps; k++) coeffs[k] = (float)(coeffs[k] / sum);
            table[p] = coeffs;
        }
        return table;
    }

    /// <summary>Returns how many *new* source frames the caller must read (via the voice's source) into
    /// <see cref="RentReadTarget"/> before calling <see cref="Produce"/> to fill an <paramref
    /// name="outFrameCount"/>-frame output block. Only ever the incremental amount beyond what is
    /// already buffered from a previous call's look-ahead.</summary>
    public int PlanRead(int outFrameCount)
    {
        var lastPos = _absPos + (outFrameCount - 1) * _step;
        var maxNeededAbsIndex = (long)Math.Floor(lastPos) + Half + 1; // furthest tap (k=Taps-1) reaches baseIndex+(Taps-1-Half), plus rounding margin
        var haveUpTo = _baseIndex + _count - 1;
        var additional = (int)Math.Max(0, maxNeededAbsIndex - haveUpTo);
        _pendingAdditional = additional;
        if (additional > 0)
        {
            var required = (_count + additional) * _channels;
            if (_buffer.Length < required)
            {
                var grown = new float[required];
                Array.Copy(_buffer, grown, _count * _channels);
                _buffer = grown;
            }
        }
        return additional;
    }

    public Memory<float> RentReadTarget() => _buffer.AsMemory(_count * _channels, _pendingAdditional * _channels);

    /// <summary>Produces exactly <paramref name="outFrameCount"/> resampled frames (interleaved, source
    /// channel count) into <paramref name="output"/>, given that <paramref name="framesRead"/> new
    /// frames were actually read into <see cref="RentReadTarget"/> (may be less than planned at
    /// end-of-stream). Returns false once this was the final block containing any real signal - i.e.
    /// once the source is known exhausted AND playback has advanced past its last real sample.</summary>
    public bool Produce(int framesRead, Span<float> output, int outFrameCount)
    {
        var channels = _channels;
        if (framesRead < _pendingAdditional)
        {
            Array.Clear(_buffer, (_count + framesRead) * channels, (_pendingAdditional - framesRead) * channels);
            if (!_sourceExhausted)
            {
                _sourceExhausted = true;
                _totalRealFrames = _baseIndex + _count + framesRead;
            }
        }
        _count += _pendingAdditional;

        for (var i = 0; i < outFrameCount; i++)
        {
            var pos = _absPos + i * _step;
            var baseIndex = (long)Math.Floor(pos);
            var frac = pos - baseIndex;
            var phase = Math.Min(Phases - 1, (int)(frac * Phases));
            var coeffs = _kernel[phase];
            for (var c = 0; c < channels; c++)
            {
                double acc = 0;
                for (var k = 0; k < Taps; k++)
                {
                    var localIdx = baseIndex + (k - Half) - _baseIndex;
                    var sample = localIdx >= 0 && localIdx < _count ? _buffer[localIdx * channels + c] : 0f;
                    acc += coeffs[k] * sample;
                }
                output[i * channels + c] = (float)acc;
            }
        }

        _absPos += outFrameCount * _step;

        var newBase = Math.Max(_baseIndex, (long)Math.Floor(_absPos) - Half);
        var drop = (int)(newBase - _baseIndex);
        if (drop > 0)
        {
            var remaining = Math.Max(0, _count - drop);
            if (remaining > 0) Array.Copy(_buffer, drop * channels, _buffer, 0, remaining * channels);
            _count = remaining;
            _baseIndex = newBase;
        }

        return !(_sourceExhausted && _absPos >= _totalRealFrames);
    }
}

/// <summary>A PCM mixer that plays any number of <see cref="IAudioSource"/> voices through a native
/// output device, resampling and downmixing each voice to the engine's negotiated
/// <see cref="AudioFormat"/> as needed. Opening never silently falls back to an in-memory sink; a
/// missing/unavailable device surfaces as <see cref="AudioUnavailableException"/>.</summary>
public sealed class AudioEngine : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly List<Voice> _voices = [];
    private readonly int _maxVoices;
    private readonly AudioOptions _options;
    private Voice[] _voiceSnapshot = Array.Empty<Voice>();
    private float[] _mixScratch = Array.Empty<float>();
    private IAudioSink? _sink;
    private Task? _worker;
    private CancellationTokenSource? _workerCts;

    /// <summary>The format actually negotiated with the native device (may differ from the requested
    /// <see cref="AudioOptions.Format"/>).</summary>
    public AudioFormat Format { get; private set; }
    /// <summary>The backend actually opened; <see cref="AudioBackend.Default"/> until a device has been opened.</summary>
    public AudioBackend Backend { get; private set; }
    /// <summary>The number of buffer underruns: mix blocks where the native device could not be fed in
    /// time, so silence was output instead.</summary>
    public int Underruns { get; private set; }
    /// <summary>The engine's current lifecycle state.</summary>
    public AudioEngineState State { get; private set; } = AudioEngineState.Open;
    /// <summary>Raised once when the worker driving a native sink faults (e.g. device loss); the engine
    /// moves to <see cref="AudioEngineState.Faulted"/> and stays there until <see cref="ReopenAsync"/>.</summary>
    public event Action? Faulted;

    /// <summary>Creates an engine configured by <paramref name="options"/>, without opening a device.
    /// Use <see cref="OpenAsync"/> to open a device and start mixing.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/>'s
    /// <see cref="AudioOptions.MaxVoices"/> is not positive.</exception>
    public AudioEngine(AudioOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxVoices <= 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxVoices must be positive.");
        Format = options.Format;
        _maxVoices = options.MaxVoices;
        _options = options;
    }

    /// <summary>Opens a native device and starts a background worker that mixes into and writes through
    /// it. By default Linux tries PulseAudio then ALSA, Windows uses WinMM and macOS uses AudioQueue;
    /// <see cref="AudioOptions.Backend"/> forces a single backend. Throws
    /// <see cref="AudioUnavailableException"/> with the native reason(s) on failure or on an unsupported
    /// platform - it never silently substitutes <see cref="MemoryAudioSink"/>.</summary>
    public static async ValueTask<AudioEngine> OpenAsync(AudioOptions options, CancellationToken cancellationToken = default)
    {
        var engine = new AudioEngine(options);
        await engine.OpenBackendAsync(cancellationToken).ConfigureAwait(false);
        return engine;
    }

    /// <summary>Recreates the native device after the engine has moved to <see
    /// cref="AudioEngineState.Faulted"/> (e.g. device loss). Never retried automatically.</summary>
    public async ValueTask ReopenAsync(CancellationToken cancellationToken = default)
    {
        if (State != AudioEngineState.Faulted) throw new InvalidOperationException("ReopenAsync is only valid while the engine is Faulted.");
        await StopWorkerAsync().ConfigureAwait(false);
        await OpenBackendAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The ordered backends tried for <paramref name="requested"/> on the current OS.</summary>
    internal static AudioBackend[] ResolveCandidates(AudioBackend requested)
    {
        if (requested != AudioBackend.Default) return [requested];
        if (OperatingSystem.IsLinux()) return [AudioBackend.PulseAudio, AudioBackend.Alsa];
        if (OperatingSystem.IsWindows()) return [AudioBackend.WinMm];
        if (OperatingSystem.IsMacOS()) return [AudioBackend.AudioQueue];
        return [];
    }

    private static string BackendName(AudioBackend backend) => backend switch
    {
        AudioBackend.PulseAudio => "PulseAudio",
        AudioBackend.Alsa => "ALSA",
        AudioBackend.WinMm => "WinMM",
        AudioBackend.AudioQueue => "AudioQueue",
        _ => "Unknown",
    };

    private static bool TryOpenBackend(AudioBackend backend, AudioOptions options, out IAudioSink? sink, out string? reason)
    {
        switch (backend)
        {
            case AudioBackend.PulseAudio: return DotTui.Audio.Pulse.PulseAudioSink.TryOpen(options, out sink, out reason);
            case AudioBackend.Alsa: return DotTui.Audio.Alsa.AlsaAudioSink.TryOpen(options, out sink, out reason);
            case AudioBackend.WinMm: return DotTui.Audio.WinMm.WinMmAudioSink.TryOpen(options, out sink, out reason);
            case AudioBackend.AudioQueue: return DotTui.Audio.CoreAudio.AudioQueueSink.TryOpen(options, out sink, out reason);
            default:
                sink = null;
                reason = "unknown backend";
                return false;
        }
    }

    private async ValueTask OpenBackendAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = ResolveCandidates(_options.Backend);
        if (candidates.Length == 0)
            throw new AudioUnavailableException("Unknown", "No native audio backend is implemented for this platform.");

        IAudioSink? sink = null;
        AudioBackend opened = AudioBackend.Default;
        var failures = new List<string>(candidates.Length);
        string? lastReason = null;
        foreach (var candidate in candidates)
        {
            if (TryOpenBackend(candidate, _options, out sink, out var reason))
            {
                opened = candidate;
                break;
            }

            sink = null;
            lastReason = reason;
            failures.Add($"{BackendName(candidate)}: {reason ?? "unavailable"}");
        }

        if (opened == AudioBackend.Default)
        {
            if (candidates.Length == 1)
                throw new AudioUnavailableException(BackendName(candidates[0]), lastReason ?? $"no {BackendName(candidates[0])} device is available");
            throw new AudioUnavailableException(string.Join("+", candidates.Select(BackendName)), string.Join("; ", failures));
        }

        if (sink is null) throw new AudioUnavailableException(BackendName(opened), "the backend reported a successful open without providing a sink.");
        Backend = opened;
        Format = sink.Format;
        _sink = sink;
        _workerCts = new CancellationTokenSource();
        State = AudioEngineState.Open;
        _worker = Task.Run(() => RunWorkerAsync(sink, _workerCts.Token));
    }

    private async Task RunWorkerAsync(IAudioSink sink, CancellationToken token)
    {
        var buffer = new float[_options.BlockFrames * Format.Channels];
        try
        {
            while (!token.IsCancellationRequested)
            {
                await MixAsync(buffer, token).ConfigureAwait(false);
                await sink.WriteFramesAsync(buffer, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via StopWorkerAsync/DisposeAsync/ReopenAsync.
        }
        catch (Exception)
        {
            State = AudioEngineState.Faulted;
            Faulted?.Invoke();
        }
    }

    /// <summary>Starts playing <paramref name="source"/> at default gain and pan. Equivalent to
    /// <see cref="Play"/> with its default arguments.</summary>
    public void AddVoice(IAudioSource source) => Play(source);

    /// <summary>Starts playing <paramref name="source"/> and returns a handle for controlling it. Resamples
    /// automatically when the source's sample rate differs from <see cref="Format"/>, and downmixes
    /// automatically when its channel count differs. Throws <see cref="AudioVoiceLimitException"/> instead
    /// of silently stealing a voice once <see cref="AudioOptions.MaxVoices"/> playing voices already exist.</summary>
    public Voice Play(IAudioSource source, float gain = 1f, float pan = 0f)
    {
        ArgumentNullException.ThrowIfNull(source);
        var validGain = Voice.ValidateGain(gain);
        var validPan = Voice.ValidatePan(pan);
        lock (_gate)
        {
            if (State == AudioEngineState.Disposed) throw new ObjectDisposedException(nameof(AudioEngine));
            if (_voices.Count >= _maxVoices) throw new AudioVoiceLimitException();
            var resampler = source.Format.SampleRate != Format.SampleRate ? new Resampler(source.Format.SampleRate, Format.SampleRate, source.Format.Channels) : null;
            var downmix = BuildDownmixMatrix(source.Format, Format);
            var voice = new Voice(source, validGain, validPan, resampler, downmix);
            _voices.Add(voice);
            return voice;
        }
    }

    /// <summary>Mixes every playing voice into <paramref name="output"/>, one full block. Reads voices
    /// concurrently, then mixes and clamps synchronously so no awaited span crosses a suspension point,
    /// then removes and disposes any voice that finished or errored during this call. Returns the
    /// largest frame count any voice produced.</summary>
    public async ValueTask<int> MixAsync(Memory<float> output, CancellationToken cancellationToken = default)
    {
        if (output.Length % Format.Channels != 0) throw new ArgumentException("Output length must be a multiple of the engine's channel count.", nameof(output));
        if (State == AudioEngineState.Disposed) throw new ObjectDisposedException(nameof(AudioEngine));
        var channels = Format.Channels;
        var frameCount = output.Length / channels;

        int voiceCount;
        lock (_gate)
        {
            if (_voiceSnapshot.Length < _voices.Count) _voiceSnapshot = new Voice[_voices.Count];
            _voices.CopyTo(_voiceSnapshot);
            voiceCount = _voices.Count;
        }
        if (voiceCount == 0) { output.Span.Clear(); return 0; }

        // Phase 1: async reads only. Each voice's produced frames are stashed on the Voice itself
        // (LastMixFrames/LastMixFrameCount) rather than threaded through as a Span parameter/local,
        // because a Span cannot be held live across an `await`.
        var maxFrames = 0;
        for (var vi = 0; vi < voiceCount; vi++)
        {
            var voice = _voiceSnapshot[vi];
            voice.LastMixError = null;
            voice.LastMixFrameCount = -1;
            if (voice.Paused) continue;
            try
            {
                var (produced, frames, sourceChannels) = await ReadVoiceAsync(voice, frameCount, cancellationToken).ConfigureAwait(false);
                voice.LastMixFrames = frames;
                voice.LastMixFrameCount = produced;
                voice.LastMixSourceChannels = sourceChannels;
                maxFrames = Math.Max(maxFrames, produced);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                voice.LastMixError = ex;
            }
        }

        // Phase 2: synchronous span-based mixing. Capture notifications here, but raise them only after
        // Phase 3 removes and disposes finished voices so handlers can safely call back into the engine.
        // Both lists are per call, allocated only when a voice finishes: a Completed/Error handler may call
        // MixAsync again, and a shared field would be cleared under this call's own dispatch loop.
        List<Voice>? finished = null;
        List<(Voice Voice, Exception? Error)>? events = null;
        {
            if (_mixScratch.Length < output.Length) _mixScratch = new float[output.Length];
            var mix = _mixScratch.AsSpan(0, output.Length);
            mix.Clear();
            for (var vi = 0; vi < voiceCount; vi++)
            {
                var voice = _voiceSnapshot[vi];
                if (voice.LastMixError is { } error)
                {
                    (events ??= []).Add((voice, error));
                    (finished ??= []).Add(voice);
                    continue;
                }
                if (voice.LastMixFrameCount < 0) continue;
                ApplyVoice(voice, voice.LastMixFrames!, voice.LastMixSourceChannels, mix, channels, frameCount);
                if (voice.Stopped || voice.Ended)
                {
                    (events ??= []).Add((voice, null));
                    (finished ??= []).Add(voice);
                }
            }
            for (var i = 0; i < mix.Length; i++) output.Span[i] = Math.Clamp(mix[i], -1f, 1f);
        }

        // Phase 3: remove finished voices before dispatching user callbacks.
        if (finished is not null)
        {
            lock (_gate) foreach (var voice in finished) _voices.Remove(voice);
            foreach (var voice in finished) await voice.Source.DisposeAsync().ConfigureAwait(false);
        }

        if (events is not null)
        {
            foreach (var (voice, error) in events)
            {
                if (error is not null) voice.RaiseError(error);
                else voice.RaiseCompleted();
            }
        }

        return maxFrames;
    }

    private static async ValueTask<(int FramesRead, float[] Frames, int SourceChannels)> ReadVoiceAsync(Voice voice, int frameCount, CancellationToken cancellationToken)
    {
        var sourceChannels = voice.SourceFormat.Channels;
        if (voice.Resampler is { } resampler)
        {
            var neededNew = resampler.PlanRead(frameCount);
            var newRead = neededNew > 0 ? await voice.Source.ReadFramesAsync(resampler.RentReadTarget(), cancellationToken).ConfigureAwait(false) : 0;
            if (voice.ResampledBuffer.Length < frameCount * sourceChannels) voice.ResampledBuffer = new float[frameCount * sourceChannels];
            var more = resampler.Produce(newRead, voice.ResampledBuffer.AsSpan(0, frameCount * sourceChannels), frameCount);
            if (!more) voice.Ended = true;
            return (frameCount, voice.ResampledBuffer, sourceChannels);
        }
        else
        {
            if (voice.ReadBuffer.Length < frameCount * sourceChannels) voice.ReadBuffer = new float[frameCount * sourceChannels];
            var n = await voice.Source.ReadFramesAsync(voice.ReadBuffer.AsMemory(0, frameCount * sourceChannels), cancellationToken).ConfigureAwait(false);
            if (n < frameCount) Array.Clear(voice.ReadBuffer, n * sourceChannels, (frameCount - n) * sourceChannels);
            if (n == 0) voice.Ended = true;
            return (n, voice.ReadBuffer, sourceChannels);
        }
    }

    /// <summary>Applies per-voice gain, the channel-mask-aware downmix matrix (identity when channel
    /// counts already match), and an equal-power balance/pan across the first two (L/R) mix channels,
    /// accumulating into <paramref name="mix"/>. Allocation-free.</summary>
    private static void ApplyVoice(Voice voice, float[] frames, int sourceChannels, Span<float> mix, int channels, int frameCount)
    {
        var gain = voice.Gain;
        float lGain = 1f, rGain = 1f;
        if (channels == 2)
        {
            var angle = (voice.Pan + 1f) * (Math.PI / 4);
            lGain = (float)Math.Cos(angle);
            rGain = (float)Math.Sin(angle);
        }
        var matrix = voice.DownmixMatrix;
        for (var i = 0; i < frameCount; i++)
        {
            var srcBase = i * sourceChannels;
            var dstBase = i * channels;
            for (var c = 0; c < channels; c++)
            {
                double v;
                if (matrix is null)
                {
                    v = c < sourceChannels ? frames[srcBase + c] : 0d;
                }
                else
                {
                    v = 0d;
                    var row = c * sourceChannels;
                    for (var sc = 0; sc < sourceChannels; sc++) v += matrix[row + sc] * frames[srcBase + sc];
                }
                v *= gain;
                if (channels == 2) v *= c == 0 ? lGain : rGain;
                mix[dstBase + c] += (float)v;
            }
        }
    }

    /// <summary>Builds a channel-mask-aware downmix matrix (row = engine channel, column = source
    /// channel) when the voice's channel count differs from the engine's; returns null for an identity
    /// passthrough when counts already match (ascending speaker-bit interleave order already lines up).
    /// Center/surround source channels contribute at -3 dB; LFE is omitted by default.</summary>
    private static float[]? BuildDownmixMatrix(AudioFormat source, AudioFormat engine)
    {
        if (source.Channels == engine.Channels) return null;

        var sourceMask = source.ChannelMask;
        if (sourceMask == SpeakerMask.None)
        {
            sourceMask = source.Channels switch
            {
                1 => SpeakerMask.FrontCenter,
                2 => SpeakerMask.FrontLeft | SpeakerMask.FrontRight,
                _ => SpeakerMask.None, // unlabeled multichannel layout: contribute nothing rather than guess
            };
        }
        var speakers = EnumerateSpeakers(sourceMask, source.Channels);
        var matrix = new float[engine.Channels * source.Channels];
        const float centerGain = 0.70710678f; // -3 dB equal-power contribution

        if (engine.Channels == 2)
        {
            for (var sc = 0; sc < speakers.Count; sc++)
            {
                switch (speakers[sc])
                {
                    case SpeakerMask.LowFrequency:
                        break; // LFE omitted by default
                    case SpeakerMask.FrontLeft:
                        matrix[(0 * source.Channels) + sc] = 1f;
                        break;
                    case SpeakerMask.FrontRight:
                        matrix[(1 * source.Channels) + sc] = 1f;
                        break;
                    case SpeakerMask.BackLeft:
                    case SpeakerMask.SideLeft:
                        matrix[(0 * source.Channels) + sc] = centerGain;
                        break;
                    case SpeakerMask.BackRight:
                    case SpeakerMask.SideRight:
                        matrix[(1 * source.Channels) + sc] = centerGain;
                        break;
                    case SpeakerMask.FrontCenter:
                    case SpeakerMask.BackCenter:
                        matrix[(0 * source.Channels) + sc] = centerGain;
                        matrix[(1 * source.Channels) + sc] = centerGain;
                        break;
                }
            }
        }
        else
        {
            var activeCount = 0;
            foreach (var s in speakers) if (s != SpeakerMask.LowFrequency) activeCount++;
            var weight = activeCount > 0 ? 1f / activeCount : 0f;
            for (var sc = 0; sc < speakers.Count; sc++)
            {
                if (speakers[sc] == SpeakerMask.LowFrequency) continue;
                for (var ec = 0; ec < engine.Channels; ec++) matrix[(ec * source.Channels) + sc] = weight;
            }
        }
        return matrix;
    }

    private static List<SpeakerMask> EnumerateSpeakers(SpeakerMask mask, int channels)
    {
        var speakers = new List<SpeakerMask>(channels);
        for (var bit = 1u; bit != 0 && speakers.Count < channels; bit <<= 1)
        {
            if (((uint)mask & bit) != 0) speakers.Add((SpeakerMask)bit);
        }
        return speakers;
    }

    private async ValueTask StopWorkerAsync()
    {
        if (_workerCts is null) return;
        _workerCts.Cancel();
        if (_worker is not null)
        {
            try { await _worker.ConfigureAwait(false); }
            catch { /* worker already reports faults via State/Faulted */ }
        }
        _workerCts.Dispose();
        _workerCts = null;
        _worker = null;
    }

    /// <summary>Stops the worker, disposes the sink and every remaining voice's source, and moves the
    /// engine to <see cref="AudioEngineState.Disposed"/>. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (State == AudioEngineState.Disposed) return;
        await StopWorkerAsync().ConfigureAwait(false);
        if (_sink is not null)
        {
            await _sink.DisposeAsync().ConfigureAwait(false);
            _sink = null;
        }
        Voice[] voices;
        lock (_gate) { voices = _voices.ToArray(); _voices.Clear(); }
        foreach (var v in voices) await v.Source.DisposeAsync().ConfigureAwait(false);
        State = AudioEngineState.Disposed;
    }
}
/// <summary>Thrown when an <see cref="AudioFormat"/> or <see cref="AudioEngine"/> configuration
/// specifies a sample rate, channel count or channel mask outside supported bounds.</summary>
public sealed class AudioFormatException : ArgumentException
{
    /// <summary>Creates the exception with <paramref name="message"/> describing the invalid format.</summary>
    public AudioFormatException(string message) : base(message) { }
}
/// <summary>Thrown by <see cref="AudioEngine.Play"/> when the engine already has
/// <see cref="AudioOptions.MaxVoices"/> voices playing; the engine never silently steals a voice.</summary>
public sealed class AudioVoiceLimitException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public AudioVoiceLimitException() : base("The audio voice limit has been reached.") { }
}
/// <summary>Thrown when no native audio backend could be opened for the current platform or device -
/// e.g. no ALSA/WinMM/AudioQueue device is available. The engine never falls back to a silent or
/// in-memory sink in place of a real device.</summary>
public sealed class AudioUnavailableException : InvalidOperationException
{
    /// <summary>The backend that was attempted (e.g. "ALSA", "WinMM", "AudioQueue").</summary>
    public string Backend { get; }
    /// <summary>The backend's native failure reason.</summary>
    public string NativeReason { get; }
    /// <summary>Creates the exception for a failed open of <paramref name="backend"/>, with
    /// <paramref name="reason"/> describing why.</summary>
    public AudioUnavailableException(string backend, string reason) : base($"{backend}: {reason}") { Backend = backend; NativeReason = reason; }
}
