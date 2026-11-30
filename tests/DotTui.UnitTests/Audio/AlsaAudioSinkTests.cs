// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Audio;
using DotTui.Audio.Alsa;

namespace DotTui.UnitTests.Audio;

// AlsaAudioSink talks to libasound.so.2, which IS present in this Linux sandbox - unlike the
// WinMM/AudioQueue backends this one is genuinely exercisable end-to-end. This sandbox has no
// real sound card (no /proc/asound, no cards under /dev/snd beyond the kernel timer device, no
// running PipeWire/PulseAudio daemon), confirmed by direct inspection before writing these
// assertions, so ALSA's "default" PCM route negotiates open() successfully (lazy) but fails at
// snd_pcm_set_params with ENOENT since there is no backing hardware/server. ALSA's own "null"
// PCM plugin, however, is a real software-only device that opens, negotiates, and accepts
// written frames purely inside libasound with no external dependency - it is used below to
// exercise the full real P/Invoke path (open -> set_params -> worker-thread writei/poll loop ->
// close) without fabricating or mocking anything. No claim of physical audio output is made
// anywhere in this file.
[TestClass]
public sealed class AlsaAudioSinkTests
{
    [TestMethod]
    public void TryOpenRejectsNullOptions()
        => Assert.ThrowsExactly<ArgumentNullException>(() => AlsaAudioSink.TryOpen(null!, out _, out _));

    [TestMethod]
    public void TryOpenFailsWithReasonForNonexistentDevice()
    {
        // A device name that cannot possibly resolve to a real or virtual PCM must fail
        // snd_pcm_open itself (ALSA returns -ENOENT, "Unknown PCM ...") - never crash, never
        // fabricate a working sink.
        var opened = AlsaAudioSinkTestAccess.TryOpen("dot-tui-definitely-not-a-device-xyz-987", new AudioOptions(), out var sink, out var reason);

        Assert.IsFalse(opened);
        Assert.IsNull(sink);
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "snd_pcm_open");
    }

    [TestMethod]
    public async Task NullDeviceRoundTripWritesFramesWithoutThrowing()
    {
        // ALSA's built-in "null" plugin is a genuine PCM device (not a DotTui fake): it
        // performs real hw_params negotiation and really accepts snd_pcm_writei calls, it just
        // discards the audio instead of feeding a physical DAC. Verified directly against
        // libasound before writing this test (open+set_params+writei all return success/full
        // frame counts for "null" in this exact sandbox).
        var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        var options = new AudioOptions { Format = format, BlockFrames = 480 };

        var opened = AlsaAudioSinkTestAccess.TryOpen("null", options, out var sink, out var reason);
        Assert.IsTrue(opened, $"Expected the ALSA 'null' plugin to open in this sandbox; reason: {reason}");
        Assert.IsNotNull(sink);
        Assert.AreEqual(format, sink!.Format);

        try
        {
            // A short 10ms silent block, plus a low-amplitude sine "tone" block, both as real
            // interleaved stereo float32 frames written through the worker thread's native
            // snd_pcm_writei/poll retry loop.
            var silence = new float[480 * 2];
            await sink.WriteFramesAsync(silence);

            var tone = new float[480 * 2];
            for (var i = 0; i < 480; i++)
            {
                var sample = 0.1f * MathF.Sin(2 * MathF.PI * 440 * i / 48000f);
                tone[i * 2] = sample;
                tone[i * 2 + 1] = sample;
            }
            await sink.WriteFramesAsync(tone);
        }
        finally
        {
            await sink.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task DefaultDeviceReportsHonestAvailability()
    {
        // The public two-argument TryOpen used by AudioEngine.OpenAsync. This sandbox has no
        // real playback backend for the "default" route, so this is expected to return false
        // with a non-null reason here - but the assertion is written to hold either way, so it
        // stays truthful on a host that does have a real default device.
        var opened = AlsaAudioSink.TryOpen(new AudioOptions(), out var sink, out var reason);
        if (opened)
        {
            Assert.IsNotNull(sink);
            try
            {
                await sink!.WriteFramesAsync(new float[960]);
            }
            finally
            {
                await sink.DisposeAsync();
            }
        }
        else
        {
            Assert.IsNull(sink);
            Assert.IsNotNull(reason);
        }
    }

    [TestMethod]
    public async Task WriteFramesAsyncRejectsSampleCountNotMultipleOfChannels()
    {
        var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        var opened = AlsaAudioSinkTestAccess.TryOpen("null", new AudioOptions { Format = format }, out var sink, out var reason);
        Assert.IsTrue(opened, $"Expected the ALSA 'null' plugin to open in this sandbox; reason: {reason}");
        try
        {
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => sink!.WriteFramesAsync(new float[3]).AsTask());
        }
        finally
        {
            await sink!.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task WriteFramesAsyncThrowsAfterDispose()
    {
        var format = new AudioFormat(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
        var opened = AlsaAudioSinkTestAccess.TryOpen("null", new AudioOptions { Format = format }, out var sink, out var reason);
        Assert.IsTrue(opened, $"Expected the ALSA 'null' plugin to open in this sandbox; reason: {reason}");
        await sink!.DisposeAsync();

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => sink.WriteFramesAsync(new float[4]).AsTask());
    }
}

/// <summary>Thin reflection-free accessor exposing the internal device-name overload of
/// <c>AlsaAudioSink.TryOpen</c> to tests via the assembly's <c>InternalsVisibleTo</c> grant.</summary>
file static class AlsaAudioSinkTestAccess
{
    public static bool TryOpen(string device, AudioOptions options, out IAudioSink? sink, out string? reason)
        => DotTui.Audio.Alsa.AlsaAudioSink.TryOpen(device, options, out sink, out reason);
}
