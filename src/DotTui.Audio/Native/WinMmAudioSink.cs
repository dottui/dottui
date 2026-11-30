// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Runtime.InteropServices;

using DotTui.Audio;

namespace DotTui.Audio.WinMm;

// P/Invoke declarations and playback logic for the classic Win32 "waveOut" API (winmm.dll).
// Compiles on every OS (these are just extern signatures plus managed buffer/ring-buffer
// bookkeeping); WinMmAudioSink.TryOpen only ever calls into winmm.dll/kernel32.dll when
// RuntimeInformation.IsOSPlatform(OSPlatform.Windows) is true, so this file is inert (and safe
// to load) on non-Windows hosts. Struct layouts (WAVEFORMATEX at 18 bytes packed on 2-byte
// boundaries, WAVEHDR in natural pointer-sized layout) mirror the documented Win32 ABI from
// mmsystem.h/mmreg.h. Unverifiable against a real audio device on this Linux sandbox; the
// managed-only logic (struct layout, format negotiation fallback, PCM16 conversion) is covered
// by tests/DotTui.UnitTests/Audio/WinMmAudioSinkTests.cs. Native execution requires a Windows
// CI runner, which this sandbox does not provide.
internal static partial class WinMmAudioSink
{
    private const string WinMm = "winmm.dll";
    private const string Kernel32 = "kernel32.dll";

    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatIeeeFloat = 3;
    private const uint CallbackEvent = 0x00050000;
    private const uint WaveMapper = unchecked((uint)-1);
    private const uint MmsyserrNoerror = 0;
    private const uint WhdrDone = 0x00000001;

    private const int RingSize = 3;
    private const long MaxWaitMilliseconds = 10_000;
    private const uint PollTimeoutMilliseconds = 200;

    // Win32 WAVEFORMATEX (mmreg.h). The Windows SDK packs this structure on 2-byte boundaries so
    // its 18-byte size exactly matches the 'fmt ' sub-chunk layout used on the wire/in RIFF WAVE
    // files (16 bytes of PCMWAVEFORMAT plus the trailing cbSize field) - a naive 4-byte-aligned
    // layout would silently pad the struct to 20 bytes and desynchronize every field after
    // AvgBytesPerSec from what waveOutOpen expects.
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    // Win32 WAVEHDR (mmsystem.h). Field order (pointer, two DWORDs, pointer, two DWORDs, two
    // pointers) is exactly the order the SDK header uses, which already avoids any padding on
    // both 32- and 64-bit Windows under default alignment - no explicit Pack is needed here.
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    [LibraryImport(WinMm)]
    private static partial uint waveOutOpen(out nint hwo, uint uDeviceID, in WaveFormatEx pwfx, nint dwCallback, nint dwInstance, uint fdwOpen);

    [LibraryImport(WinMm)]
    private static partial uint waveOutPrepareHeader(nint hwo, nint pwh, uint cbwh);

    [LibraryImport(WinMm)]
    private static partial uint waveOutUnprepareHeader(nint hwo, nint pwh, uint cbwh);

    [LibraryImport(WinMm)]
    private static partial uint waveOutWrite(nint hwo, nint pwh, uint cbwh);

    [LibraryImport(WinMm)]
    private static partial uint waveOutReset(nint hwo);

    [LibraryImport(WinMm)]
    private static partial uint waveOutClose(nint hwo);

    [LibraryImport(Kernel32, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateEventW(nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport(Kernel32, SetLastError = true)]
    private static partial uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    /// <summary>
    /// Attempts to open the default Windows waveOut device for <paramref name="options"/>. Tries
    /// IEEE-float samples first (avoids a resampling/quantization pass on the hot path) and falls
    /// back to 16-bit PCM if the driver rejects the float format. Returns <see langword="false"/>
    /// with a non-null <paramref name="reason"/> - never throws - when unavailable, including when
    /// called on a non-Windows platform.
    /// </summary>
    public static bool TryOpen(AudioOptions options, out IAudioSink? sink, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(options);
        sink = null;

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            reason = $"WinMM playback requires Windows; the current platform is '{RuntimeInformation.OSDescription}'.";
            return false;
        }

        if (TryOpenNative(options.Format, options.BlockFrames, preferFloat: true, out var floatSink, out var floatFailure))
        {
            sink = floatSink;
            reason = null;
            return true;
        }

        if (TryOpenNative(options.Format, options.BlockFrames, preferFloat: false, out var pcmSink, out var pcmFailure))
        {
            sink = pcmSink;
            reason = null;
            return true;
        }

        reason = $"waveOutOpen rejected 32-bit IEEE-float ({floatFailure}) and its 16-bit PCM fallback ({pcmFailure}).";
        return false;
    }

    private static bool TryOpenNative(AudioFormat format, int blockFrames, bool preferFloat, out WinMmSink? sink, out string reason)
    {
        sink = null;
        var bitsPerSample = (ushort)(preferFloat ? 32 : 16);
        var blockAlign = checked((ushort)(format.Channels * (bitsPerSample / 8)));
        var wfx = new WaveFormatEx
        {
            FormatTag = preferFloat ? WaveFormatIeeeFloat : WaveFormatPcm,
            Channels = checked((ushort)format.Channels),
            SamplesPerSec = checked((uint)format.SampleRate),
            AvgBytesPerSec = checked((uint)format.SampleRate * blockAlign),
            BlockAlign = blockAlign,
            BitsPerSample = bitsPerSample,
            Size = 0,
        };

        var eventHandle = CreateEventW(0, bManualReset: false, bInitialState: false, lpName: null);
        if (eventHandle == 0)
        {
            reason = $"CreateEventW failed with Win32 error {Marshal.GetLastWin32Error()}.";
            return false;
        }

        var openResult = waveOutOpen(out var device, WaveMapper, in wfx, eventHandle, dwInstance: 0, CallbackEvent);
        if (openResult != MmsyserrNoerror)
        {
            CloseHandle(eventHandle);
            reason = $"waveOutOpen returned MMRESULT {openResult}.";
            return false;
        }

        try
        {
            sink = new WinMmSink(device, eventHandle, format, preferFloat, Math.Max(1, blockFrames));
        }
        catch (Exception ex)
        {
            waveOutClose(device);
            CloseHandle(eventHandle);
            reason = ex.Message;
            return false;
        }

        reason = "";
        return true;
    }

    /// <summary>
    /// Converts one linear PCM sample in [-1, 1] to a signed 16-bit sample, clamping out-of-range
    /// (including infinite) input and rounding to the nearest integer away from zero, treating NaN
    /// as silence. Uses the standard asymmetric scale (multiply negative samples by 32768, positive
    /// by 32767) so both -1.0 and +1.0 map to valid, non-overflowing <see cref="short"/> extremes.
    /// </summary>
    internal static short ConvertFloatToPcm16(float sample)
    {
        if (float.IsNaN(sample)) return 0;
        var clamped = Math.Clamp(sample, -1f, 1f);
        var scaled = clamped < 0 ? clamped * 32768f : clamped * 32767f;
        return (short)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }

    // Owns one open waveOut device plus a small ring of persistently-prepared WAVEHDR buffers.
    // Buffers are prepared once at construction and reused for the device's lifetime (writing a
    // new payload into an already-prepared header and re-calling waveOutWrite is the documented
    // WinMM idiom - only the final teardown unprepares them), so a steady stream of
    // WriteFramesAsync calls costs one managed conversion pass plus one unmanaged copy per chunk,
    // not a prepare/unprepare pair.
    private sealed class WinMmSink : IAudioSink
    {
        private readonly nint _device;
        private readonly nint _event;
        private readonly bool _useFloat;
        private readonly int _bytesPerSample;
        private readonly int _bufferCapacityBytes;
        private readonly nint[] _headers = new nint[RingSize];
        private readonly nint[] _data = new nint[RingSize];
        private readonly bool[] _queued = new bool[RingSize];
        private int _next;
        private bool _disposed;

        public AudioFormat Format { get; }

        internal WinMmSink(nint device, nint eventHandle, AudioFormat format, bool useFloat, int blockFrames)
        {
            _device = device;
            _event = eventHandle;
            Format = format;
            _useFloat = useFloat;
            _bytesPerSample = useFloat ? 4 : 2;
            _bufferCapacityBytes = blockFrames * format.Channels * _bytesPerSample;

            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            for (var i = 0; i < RingSize; i++)
            {
                _data[i] = Marshal.AllocHGlobal(_bufferCapacityBytes);
                var headerPtr = Marshal.AllocHGlobal((int)headerSize);
                var header = new WaveHdr { Data = _data[i], BufferLength = (uint)_bufferCapacityBytes };
                Marshal.StructureToPtr(header, headerPtr, fDeleteOld: false);
                _headers[i] = headerPtr;

                var prepareResult = waveOutPrepareHeader(_device, headerPtr, headerSize);
                if (prepareResult != MmsyserrNoerror)
                    throw new AudioUnavailableException("WinMM", $"waveOutPrepareHeader returned MMRESULT {prepareResult}.");
            }
        }

        public async ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (interleavedSamples.Length % Format.Channels != 0)
                throw new ArgumentException("Sample count must be a multiple of the channel count.", nameof(interleavedSamples));

            var maxFramesPerBuffer = _bufferCapacityBytes / (Format.Channels * _bytesPerSample);
            var totalFrames = interleavedSamples.Length / Format.Channels;
            var offsetFrames = 0;
            while (offsetFrames < totalFrames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunkFrames = Math.Min(maxFramesPerBuffer, totalFrames - offsetFrames);
                var slot = _next;
                _next = (_next + 1) % RingSize;

                await WaitForSlotAsync(slot, cancellationToken).ConfigureAwait(false);
                WriteChunk(slot, interleavedSamples.Span.Slice(offsetFrames * Format.Channels, chunkFrames * Format.Channels));
                offsetFrames += chunkFrames;
            }
        }

        private void WriteChunk(int slot, ReadOnlySpan<float> chunk)
        {
            var headerPtr = _headers[slot];
            var header = Marshal.PtrToStructure<WaveHdr>(headerPtr);
            var byteLength = chunk.Length * _bytesPerSample;
            var payload = new byte[byteLength];
            if (_useFloat)
            {
                for (var i = 0; i < chunk.Length; i++)
                    BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(i * 4, 4), chunk[i]);
            }
            else
            {
                for (var i = 0; i < chunk.Length; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(i * 2, 2), ConvertFloatToPcm16(chunk[i]));
            }

            Marshal.Copy(payload, 0, header.Data, byteLength);
            header.BufferLength = (uint)byteLength;
            header.Flags &= ~WhdrDone;
            Marshal.StructureToPtr(header, headerPtr, fDeleteOld: false);

            var writeResult = waveOutWrite(_device, headerPtr, (uint)Marshal.SizeOf<WaveHdr>());
            if (writeResult != MmsyserrNoerror)
                throw new IOException($"waveOutWrite returned MMRESULT {writeResult}.");
            _queued[slot] = true;
        }

        private async ValueTask WaitForSlotAsync(int slot, CancellationToken cancellationToken)
        {
            if (!_queued[slot]) return;
            var deadline = Environment.TickCount64 + MaxWaitMilliseconds;
            while (true)
            {
                var header = Marshal.PtrToStructure<WaveHdr>(_headers[slot]);
                if ((header.Flags & WhdrDone) != 0)
                {
                    _queued[slot] = false;
                    return;
                }

                if (Environment.TickCount64 >= deadline)
                    throw new TimeoutException("Timed out waiting for a WinMM wave-out buffer to finish playing.");
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Run(() => WaitForSingleObject(_event, PollTimeoutMilliseconds), cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;

            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            waveOutReset(_device);
            for (var i = 0; i < RingSize; i++)
            {
                waveOutUnprepareHeader(_device, _headers[i], headerSize);
                Marshal.FreeHGlobal(_headers[i]);
                Marshal.FreeHGlobal(_data[i]);
            }

            waveOutClose(_device);
            CloseHandle(_event);
            return ValueTask.CompletedTask;
        }
    }
}
