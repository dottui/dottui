// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotTui.Audio.CoreAudio;

// CoreAudio's AudioStreamBasicDescription, verbatim field-for-field layout from
// <CoreAudioTypes.h>: Float64 + 8 x UInt32, sequential/packed, no padding on either
// 32- or 64-bit ABIs (all members are naturally aligned already).
[StructLayout(LayoutKind.Sequential)]
internal struct AudioStreamBasicDescription
{
    public double SampleRate;
    public uint FormatId;
    public uint FormatFlags;
    public uint BytesPerPacket;
    public uint FramesPerPacket;
    public uint BytesPerFrame;
    public uint ChannelsPerFrame;
    public uint BitsPerChannel;
    public uint Reserved;
}

// Mirrors <AudioQueue.h>'s AudioQueueBuffer. The three "const" native fields
// (capacity/data pointer/packet-description capacity) are set once by
// AudioQueueAllocateBuffer and are treated as read-only here.
[StructLayout(LayoutKind.Sequential)]
internal struct AudioQueueBuffer
{
    public uint AudioDataBytesCapacity;
    public IntPtr AudioData;
    public uint AudioDataByteSize;
    public IntPtr UserData;
    public uint PacketDescriptionCapacity;
    public IntPtr PacketDescriptions;
    public uint PacketDescriptionCount;
}

/// <summary>Thrown when a CoreAudio AudioQueue call returns a non-zero OSStatus.</summary>
internal sealed class AudioQueueCallException(string call, int status)
    : InvalidOperationException($"{call} failed with OSStatus {status} ({FourCc(status)}).")
{
    public string Call { get; } = call;
    public int Status { get; } = status;

    private static string FourCc(int status)
    {
        Span<byte> bytes = stackalloc byte[4];
        BitConverter.TryWriteBytes(bytes, status);
        // OSStatus four-char-codes are big-endian ASCII; render only if all bytes are printable.
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            var b = bytes[3 - i];
            if (b < 0x20 || b > 0x7E) return status.ToString();
            chars[i] = (char)b;
        }
        return new string(chars);
    }
}

internal static partial class AudioQueueNative
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";

    [LibraryImport(AudioToolbox)]
    internal static unsafe partial int AudioQueueNewOutput(
        AudioStreamBasicDescription* inFormat,
        delegate* unmanaged<IntPtr, IntPtr, IntPtr, void> inCallbackProc,
        IntPtr inUserData,
        IntPtr inCallbackRunLoop,
        IntPtr inCallbackRunLoopMode,
        uint inFlags,
        IntPtr* outAQ);

    [LibraryImport(AudioToolbox)]
    internal static unsafe partial int AudioQueueAllocateBuffer(IntPtr inAQ, uint inBufferByteSize, IntPtr* outBuffer);

    [LibraryImport(AudioToolbox)]
    internal static partial int AudioQueueEnqueueBuffer(IntPtr inAQ, IntPtr inBuffer, uint inNumPacketDescs, IntPtr inPacketDescs);

    [LibraryImport(AudioToolbox)]
    internal static partial int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);

    [LibraryImport(AudioToolbox)]
    internal static partial int AudioQueueStop(IntPtr inAQ, [MarshalAs(UnmanagedType.U1)] bool inImmediate);

    [LibraryImport(AudioToolbox)]
    internal static partial int AudioQueueDispose(IntPtr inAQ, [MarshalAs(UnmanagedType.U1)] bool inImmediate);

    [LibraryImport(AudioToolbox)]
    internal static partial int AudioQueueFreeBuffer(IntPtr inAQ, IntPtr inBuffer);
}

/// <summary>
/// macOS AudioQueue-backed <see cref="IAudioSink"/>. Opens an output AudioQueue configured for
/// packed 32-bit interleaved float PCM (matching the engine's internal mix format 1:1, so no
/// sample-format conversion is needed here - only buffering/enqueueing).
/// </summary>
internal sealed class AudioQueueAudioSink : IAudioSink, IAsyncDisposable
{
    // Triple-buffered: enough to keep the queue fed while a buffer is in flight with the OS,
    // without unbounded latency.
    private const int BufferCount = 3;

    private readonly GCHandle _selfHandle;
    private readonly IntPtr _queue;
    private readonly IntPtr[] _buffers;
    private readonly uint _bufferByteSize;
    private readonly BlockingCollection<IntPtr> _freeBuffers = new(new ConcurrentQueue<IntPtr>());
    private bool _disposed;

    public AudioFormat Format { get; }

    private AudioQueueAudioSink(AudioFormat format, int blockFrames)
    {
        Format = format;
        var asbd = BuildStreamDescription(format);
        _bufferByteSize = ComputeBufferByteSize(format, blockFrames);
        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);

        unsafe
        {
            IntPtr queue;
            var status = AudioQueueNative.AudioQueueNewOutput(
                &asbd,
                &OutputCallback,
                GCHandle.ToIntPtr(_selfHandle),
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                &queue);
            if (status != 0)
            {
                _selfHandle.Free();
                throw new AudioQueueCallException(nameof(AudioQueueNative.AudioQueueNewOutput), status);
            }
            _queue = queue;

            _buffers = new IntPtr[BufferCount];
            for (var i = 0; i < BufferCount; i++)
            {
                IntPtr buffer;
                status = AudioQueueNative.AudioQueueAllocateBuffer(_queue, _bufferByteSize, &buffer);
                if (status != 0)
                {
                    AudioQueueNative.AudioQueueDispose(_queue, true);
                    _selfHandle.Free();
                    throw new AudioQueueCallException(nameof(AudioQueueNative.AudioQueueAllocateBuffer), status);
                }
                _buffers[i] = buffer;
                _freeBuffers.Add(buffer);
            }
        }

        var startStatus = AudioQueueNative.AudioQueueStart(_queue, IntPtr.Zero);
        if (startStatus != 0)
        {
            AudioQueueNative.AudioQueueDispose(_queue, true);
            _selfHandle.Free();
            throw new AudioQueueCallException(nameof(AudioQueueNative.AudioQueueStart), startStatus);
        }
    }

    /// <summary>Builds the packed-float32-interleaved AudioStreamBasicDescription for <paramref name="format"/>.</summary>
    internal static AudioStreamBasicDescription BuildStreamDescription(AudioFormat format)
    {
        const uint kAudioFormatLinearPCM = 0x6C70636D; // 'lpcm'
        const uint kLinearPCMFormatFlagIsFloat = 1 << 0;
        const uint kLinearPCMFormatFlagIsPacked = 1 << 3;
        var bytesPerFrame = checked((uint)(sizeof(float) * format.Channels));
        return new AudioStreamBasicDescription
        {
            SampleRate = format.SampleRate,
            FormatId = kAudioFormatLinearPCM,
            FormatFlags = kLinearPCMFormatFlagIsFloat | kLinearPCMFormatFlagIsPacked,
            BytesPerPacket = bytesPerFrame,
            FramesPerPacket = 1,
            BytesPerFrame = bytesPerFrame,
            ChannelsPerFrame = checked((uint)format.Channels),
            BitsPerChannel = (uint)(sizeof(float) * 8),
            Reserved = 0,
        };
    }

    /// <summary>Byte size of one native AudioQueue buffer for <paramref name="blockFrames"/> frames.</summary>
    internal static uint ComputeBufferByteSize(AudioFormat format, int blockFrames)
    {
        if (blockFrames <= 0) throw new ArgumentOutOfRangeException(nameof(blockFrames));
        return checked((uint)(blockFrames * format.Channels * sizeof(float)));
    }

    [UnmanagedCallersOnly]
    private static void OutputCallback(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer)
    {
        if (inUserData == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(inUserData);
        if (handle.Target is AudioQueueAudioSink { _disposed: false } sink)
        {
            sink._freeBuffers.Add(inBuffer);
        }
    }

    public async ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AudioQueueAudioSink));
        if (interleavedSamples.Length % Format.Channels != 0) throw new ArgumentException("Sample count must be a multiple of channel count.", nameof(interleavedSamples));

        var samplesPerBuffer = (int)(_bufferByteSize / sizeof(float));
        var remaining = interleavedSamples;
        while (remaining.Length > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunkLength = Math.Min(samplesPerBuffer, remaining.Length);
            var chunk = remaining[..chunkLength];
            remaining = remaining[chunkLength..];

            var nativeBuffer = await Task.Run(() => _freeBuffers.Take(cancellationToken), cancellationToken).ConfigureAwait(false);

            unsafe
            {
                var bufferPtr = (AudioQueueBuffer*)nativeBuffer;
                var byteLength = chunk.Length * sizeof(float);
                var destination = new Span<byte>((void*)bufferPtr->AudioData, (int)bufferPtr->AudioDataBytesCapacity);
                MemoryMarshal.Cast<float, byte>(chunk.Span).CopyTo(destination);
                bufferPtr->AudioDataByteSize = (uint)byteLength;
            }

            var status = AudioQueueNative.AudioQueueEnqueueBuffer(_queue, nativeBuffer, 0, IntPtr.Zero);
            if (status != 0) throw new AudioQueueCallException(nameof(AudioQueueNative.AudioQueueEnqueueBuffer), status);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        AudioQueueNative.AudioQueueStop(_queue, true);
        AudioQueueNative.AudioQueueDispose(_queue, true);
        _freeBuffers.Dispose();
        if (_selfHandle.IsAllocated) _selfHandle.Free();
        return ValueTask.CompletedTask;
    }

    /// <summary>Opens a real AudioQueue output device for <paramref name="options"/>.</summary>
    public static AudioQueueAudioSink Open(AudioOptions options) => new(options.Format, options.BlockFrames);
}

/// <summary>
/// macOS CoreAudio AudioQueue backend factory. Real on macOS only: everywhere else
/// <see cref="TryOpen"/> reports <see langword="false"/> with an explanatory reason without
/// touching native code.
/// </summary>
internal static class AudioQueueSink
{
    public static bool TryOpen(AudioOptions options, out IAudioSink? sink, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(options);
        sink = null;

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            reason = "AudioQueue backend requires macOS (AudioToolbox.framework); this platform is not macOS.";
            return false;
        }

        try
        {
            sink = AudioQueueAudioSink.Open(options);
            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or AudioQueueCallException)
        {
            reason = $"AudioToolbox AudioQueue unavailable: {ex.Message}";
            return false;
        }
    }
}
