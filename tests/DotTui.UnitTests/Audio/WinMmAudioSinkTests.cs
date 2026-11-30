// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Audio;
using DotTui.Audio.WinMm;

namespace DotTui.UnitTests.Audio;

// WinMmAudioSink talks to Windows' classic waveOut API (winmm.dll), which does not exist on this
// Linux sandbox. These tests exercise only the platform-independent managed logic: the native
// WAVEFORMATEX struct's field layout, TryOpen's honest non-Windows failure path, and the
// float32-to-PCM16 sample conversion math. Real waveOutOpen/waveOutWrite device behavior is
// unprovisioned here and is not asserted anywhere below.
[TestClass]
public sealed class WinMmAudioSinkTests
{
    [TestMethod]
    public void WaveFormatExMatchesWin32AbiLayout()
    {
        // <mmreg.h> WAVEFORMATEX is packed on 2-byte boundaries so its size is exactly 18 bytes
        // (16-byte PCMWAVEFORMAT plus the trailing cbSize field), matching the RIFF WAVE 'fmt '
        // sub-chunk layout it mirrors. A naive 4-byte-aligned layout would pad this to 20 bytes
        // and desynchronize every field from AvgBytesPerSec onward from what waveOutOpen expects.
        Assert.AreEqual(18, Marshal.SizeOf<WinMmAudioSink.WaveFormatEx>());
        Assert.AreEqual(0, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.FormatTag)));
        Assert.AreEqual(2, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.Channels)));
        Assert.AreEqual(4, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.SamplesPerSec)));
        Assert.AreEqual(8, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.AvgBytesPerSec)));
        Assert.AreEqual(12, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.BlockAlign)));
        Assert.AreEqual(14, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.BitsPerSample)));
        Assert.AreEqual(16, (int)Marshal.OffsetOf<WinMmAudioSink.WaveFormatEx>(nameof(WinMmAudioSink.WaveFormatEx.Size)));
    }

    [TestMethod]
    public void TryOpenFailsHonestlyOnNonWindowsSandbox()
    {
        // This sandbox is Linux; winmm.dll does not exist here. TryOpen must report failure with
        // a non-null explanatory reason - never a P/Invoke crash, never a fabricated working sink.
        Assert.IsFalse(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "This test assumes a non-Windows CI/sandbox host.");

        var opened = WinMmAudioSink.TryOpen(new AudioOptions(), out var sink, out var reason);

        Assert.IsFalse(opened);
        Assert.IsNull(sink);
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "Windows");
    }

    [TestMethod] public void TryOpenRejectsNullOptions() => Assert.ThrowsExactly<ArgumentNullException>(() => WinMmAudioSink.TryOpen(null!, out _, out _));

    [TestMethod]
    public void ConvertFloatToPcm16MapsUnitRangeToShortExtremes()
    {
        Assert.AreEqual((short)0, WinMmAudioSink.ConvertFloatToPcm16(0f));
        Assert.AreEqual(short.MaxValue, WinMmAudioSink.ConvertFloatToPcm16(1f));
        Assert.AreEqual(short.MinValue, WinMmAudioSink.ConvertFloatToPcm16(-1f));
        Assert.AreEqual((short)16384, WinMmAudioSink.ConvertFloatToPcm16(0.5f));
        Assert.AreEqual((short)-16384, WinMmAudioSink.ConvertFloatToPcm16(-0.5f));
    }

    [TestMethod]
    public void ConvertFloatToPcm16ClampsOutOfRangeAndNonFiniteInput()
    {
        // Out-of-range and non-finite samples must clamp/zero rather than overflow a short or
        // propagate NaN/Infinity into the native buffer.
        Assert.AreEqual(short.MaxValue, WinMmAudioSink.ConvertFloatToPcm16(2.5f));
        Assert.AreEqual(short.MinValue, WinMmAudioSink.ConvertFloatToPcm16(-3f));
        Assert.AreEqual((short)0, WinMmAudioSink.ConvertFloatToPcm16(float.NaN));
        Assert.AreEqual(short.MaxValue, WinMmAudioSink.ConvertFloatToPcm16(float.PositiveInfinity));
        Assert.AreEqual(short.MinValue, WinMmAudioSink.ConvertFloatToPcm16(float.NegativeInfinity));
    }
}
