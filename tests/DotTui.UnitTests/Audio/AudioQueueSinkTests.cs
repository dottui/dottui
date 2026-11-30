// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Audio;
using DotTui.Audio.CoreAudio;

namespace DotTui.UnitTests.Audio;

// AudioQueueSink talks to macOS's AudioToolbox framework, which does not exist on this Linux
// sandbox. These tests exercise only the platform-independent managed logic: the native struct's
// field layout, the format/buffer-size math, and TryOpen's honest non-macOS failure path. Real
// AudioQueue enqueue/playback behavior is unprovisioned here and is not asserted anywhere below.
[TestClass]
public sealed class AudioQueueSinkTests
{
    [TestMethod]
    public void AudioStreamBasicDescriptionMatchesNativeLayout()
    {
        // <CoreAudioTypes.h>: Float64 mSampleRate; UInt32 x8. Sequential, no padding.
        Assert.AreEqual(40, Marshal.SizeOf<AudioStreamBasicDescription>());
        Assert.AreEqual(0, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.SampleRate)));
        Assert.AreEqual(8, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.FormatId)));
        Assert.AreEqual(12, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.FormatFlags)));
        Assert.AreEqual(16, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.BytesPerPacket)));
        Assert.AreEqual(20, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.FramesPerPacket)));
        Assert.AreEqual(24, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.BytesPerFrame)));
        Assert.AreEqual(28, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.ChannelsPerFrame)));
        Assert.AreEqual(32, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.BitsPerChannel)));
        Assert.AreEqual(36, (int)Marshal.OffsetOf<AudioStreamBasicDescription>(nameof(AudioStreamBasicDescription.Reserved)));
    }

    [TestMethod]
    public void BuildStreamDescriptionDescribesPackedInterleavedFloat32()
    {
        var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        var asbd = AudioQueueAudioSink.BuildStreamDescription(format);

        Assert.AreEqual(48000d, asbd.SampleRate);
        Assert.AreEqual(0x6C70636Du, asbd.FormatId); // 'lpcm'
        Assert.AreEqual(0b1001u, asbd.FormatFlags); // IsFloat (1<<0) | IsPacked (1<<3)
        Assert.AreEqual(2u, asbd.ChannelsPerFrame);
        Assert.AreEqual(32u, asbd.BitsPerChannel);
        Assert.AreEqual(1u, asbd.FramesPerPacket);
        Assert.AreEqual(8u, asbd.BytesPerFrame); // 2 channels * 4 bytes/float
        Assert.AreEqual(8u, asbd.BytesPerPacket); // 1 frame/packet * BytesPerFrame
        Assert.AreEqual(0u, asbd.Reserved);
    }

    [TestMethod]
    public void BuildStreamDescriptionScalesBytesPerFrameWithChannelCount()
    {
        var mono = AudioQueueAudioSink.BuildStreamDescription(new AudioFormat(44100, 1, SpeakerMask.FrontCenter));
        var surround = AudioQueueAudioSink.BuildStreamDescription(new AudioFormat(44100, 6,
            SpeakerMask.FrontLeft | SpeakerMask.FrontRight | SpeakerMask.FrontCenter | SpeakerMask.LowFrequency | SpeakerMask.BackLeft | SpeakerMask.BackRight));

        Assert.AreEqual(4u, mono.BytesPerFrame);
        Assert.AreEqual(24u, surround.BytesPerFrame);
        Assert.AreEqual(mono.BytesPerFrame, mono.BytesPerPacket);
        Assert.AreEqual(surround.BytesPerFrame, surround.BytesPerPacket);
    }

    [TestMethod]
    public void ComputeBufferByteSizeMultipliesFramesByChannelsAndSampleWidth()
    {
        var stereo = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        Assert.AreEqual(8192u, AudioQueueAudioSink.ComputeBufferByteSize(stereo, 1024));

        var mono = new AudioFormat(48000, 1, SpeakerMask.FrontCenter);
        Assert.AreEqual(4096u, AudioQueueAudioSink.ComputeBufferByteSize(mono, 1024));
    }

    [TestMethod]
    public void ComputeBufferByteSizeRejectsNonPositiveBlockFrames()
    {
        var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AudioQueueAudioSink.ComputeBufferByteSize(format, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AudioQueueAudioSink.ComputeBufferByteSize(format, -1));
    }

    [TestMethod]
    public void TryOpenFailsHonestlyOnNonMacOsSandbox()
    {
        // This sandbox is Linux; AudioToolbox.framework does not exist here. TryOpen must report
        // failure with a non-null explanatory reason rather than fabricating a working sink.
        Assert.IsFalse(RuntimeInformation.IsOSPlatform(OSPlatform.OSX), "This test assumes a non-macOS CI/sandbox host.");

        var opened = AudioQueueSink.TryOpen(new AudioOptions(), out var sink, out var reason);

        Assert.IsFalse(opened);
        Assert.IsNull(sink);
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "macOS");
    }

    [TestMethod] public void TryOpenRejectsNullOptions() => Assert.ThrowsExactly<ArgumentNullException>(() => AudioQueueSink.TryOpen(null!, out _, out _));
}
