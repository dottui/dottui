// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Audio;
using DotTui.Audio.Pulse;

namespace DotTui.UnitTests.Audio;

// Round-trip tests need a reachable PulseAudio server (pipewire-pulse or WSLg) and report
// Inconclusive when none exists. They only ever write silence: they reach a real speaker.
[TestClass]
public sealed class PulseAudioSinkTests
{
    [TestMethod]
    public void TryOpenRejectsNullOptions()
        => Assert.ThrowsExactly<ArgumentNullException>(() => PulseAudioSink.TryOpen(null!, out _, out _));

    [TestMethod]
    public void UnreachableServerFailsWithReason()
    {
        if (!OperatingSystem.IsLinux()) Assert.Inconclusive("Linux-only backend.");
        var opened = PulseAudioSink.TryOpen("unix:/nonexistent/dottui-test/pulse", null, new AudioOptions(), out var sink, out var reason);

        Assert.IsFalse(opened);
        Assert.IsNull(sink);
        Assert.IsNotNull(reason);
        if (reason.Contains("could not be loaded", StringComparison.Ordinal))
            Assert.Inconclusive($"libpulse-simple is not installed, so the unreachable-server path cannot be exercised: {reason}");
        StringAssert.Contains(reason, "pa_simple_new");
    }

    [TestMethod]
    public void ChannelMapFollowsCanonicalSpeakerOrder()
    {
        var surround = new AudioFormat(48000, 6, SpeakerMask.FrontLeft | SpeakerMask.FrontRight | SpeakerMask.FrontCenter | SpeakerMask.LowFrequency | SpeakerMask.BackLeft | SpeakerMask.BackRight);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 7, 5, 6 }, Positions(surround));
        CollectionAssert.AreEqual(new[] { 1, 2 }, Positions(new AudioFormat(48000, 2, SpeakerMask.None)));
        CollectionAssert.AreEqual(new[] { 0 }, Positions(new AudioFormat(48000, 1, SpeakerMask.None)));
    }

    [TestMethod]
    public void UnlabelledMultichannelLayoutIsRejected()
    {
        var ok = PulseAudioSink.TryBuildChannelMap(new AudioFormat(48000, 4, SpeakerMask.None), out _, out var reason);

        Assert.IsFalse(ok);
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "unlabelled");
    }

    [TestMethod, Timeout(10000)]
    public async Task DefaultServerRoundTripWritesFrames()
    {
        var options = new AudioOptions { BlockFrames = 480 };
        if (!PulseAudioSink.TryOpen(options, out var sink, out var reason))
        {
            Assert.Inconclusive($"No PulseAudio server reachable: {reason}");
            return;
        }

        try
        {
            Assert.AreEqual(options.Format, sink!.Format);
            var silence = new float[480 * options.Format.Channels];
            await sink.WriteFramesAsync(silence);
            await sink.WriteFramesAsync(silence);
        }
        finally
        {
            await sink!.DisposeAsync();
        }
    }

    [TestMethod, Timeout(10000)]
    public async Task WriteAfterDisposeThrows()
    {
        if (!PulseAudioSink.TryOpen(new AudioOptions { BlockFrames = 480 }, out var sink, out var reason))
        {
            Assert.Inconclusive($"No PulseAudio server reachable: {reason}");
            return;
        }

        await sink!.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await sink.WriteFramesAsync(new float[480 * 2]));
    }

    private static int[] Positions(AudioFormat format)
    {
        Assert.IsTrue(PulseAudioSink.TryBuildChannelMap(format, out var map, out var reason), reason);
        var result = new int[map.Channels];
        for (var i = 0; i < result.Length; i++) result[i] = map.PositionAt(i);
        return result;
    }
}
