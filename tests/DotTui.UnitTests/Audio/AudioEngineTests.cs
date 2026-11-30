// SPDX-License-Identifier: MIT

using DotTui.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class AudioEngineTests
{
    private static readonly AudioFormat Stereo48k = new(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task PlayHonorsConfiguredMaxVoicesNotHardcodedThirtyTwo()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 2 });
        engine.Play(new PcmSource(Stereo48k, new float[] { 0f, 0f }));
        engine.Play(new PcmSource(Stereo48k, new float[] { 0f, 0f }));
        Assert.ThrowsExactly<DotTui.Audio.AudioVoiceLimitException>(() => engine.Play(new PcmSource(Stereo48k, new float[] { 0f, 0f })));
    }

    [TestMethod]
    public async Task PerVoiceGainAndPanMeasurablyChangeMixedOutput()
    {
        var lowGain = await MixOneStereoFrameAsync(gain: 0.25f, pan: 0f);
        var highGain = await MixOneStereoFrameAsync(gain: 1f, pan: 0f);
        Assert.IsTrue(highGain[0] > lowGain[0] * 3f, $"higher gain must produce measurably larger amplitude: low={lowGain[0]}, high={highGain[0]}");

        var leftPanned = await MixOneStereoFrameAsync(gain: 1f, pan: -1f);
        var rightPanned = await MixOneStereoFrameAsync(gain: 1f, pan: 1f);
        Assert.IsTrue(leftPanned[0] > 0f, "pan=-1 should leave audible energy in the left channel");
        Assert.IsTrue(leftPanned[1] < 1e-4f, $"pan=-1 should silence the right channel, got {leftPanned[1]}");
        Assert.IsTrue(rightPanned[1] > 0f, "pan=1 should leave audible energy in the right channel");
        Assert.IsTrue(rightPanned[0] < 1e-4f, $"pan=1 should silence the left channel, got {rightPanned[0]}");
    }

    private static async Task<float[]> MixOneStereoFrameAsync(float gain, float pan)
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 1 });
        var source = new PcmSource(Stereo48k, new float[] { 0.8f, 0.8f }); // one stereo frame
        engine.Play(source, gain, pan);
        var output = new float[2];
        await engine.MixAsync(output);
        return output;
    }

    [TestMethod]
    public async Task MonoDownmixToStereoProducesEqualEnergyBothChannels()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 1 });
        var monoFormat = new AudioFormat(48000, 1, SpeakerMask.FrontCenter);
        var source = new PcmSource(monoFormat, new float[] { 0.6f, 0.6f, 0.6f, 0.6f }); // 4 mono frames
        engine.Play(source);

        var output = new float[8]; // 4 stereo frames
        await engine.MixAsync(output);

        for (var i = 0; i < 4; i++)
        {
            var l = output[i * 2];
            var r = output[(i * 2) + 1];
            Assert.AreEqual(l, r, 1e-5f, "a mono source downmixed to stereo must place equal energy in both channels");
            Assert.IsTrue(l > 0f, "the downmixed signal must be audible");
        }
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task ResamplingHalfRateSourceProducesDoubleOutputFrameCountAndPreservesImpulseTiming()
    {
        var engineFormat = new AudioFormat(48000, 1, SpeakerMask.FrontCenter);
        var sourceFormat = new AudioFormat(24000, 1, SpeakerMask.FrontCenter); // half the engine's rate
        const int sourceFrames = 60;
        const int impulseIndex = 20;
        var samples = new float[sourceFrames];
        samples[impulseIndex] = 1f;

        await using var engine = new AudioEngine(new AudioOptions { Format = engineFormat, MaxVoices = 1 });
        var voice = engine.Play(new PcmSource(sourceFormat, samples));
        var completed = false;
        voice.Completed += () => completed = true;

        const int blockFrames = 32;
        var block = new float[blockFrames];
        var totalOutputFrames = 0;
        var peakIndex = -1;
        var peakValue = 0f;
        for (var iter = 0; iter < 20 && !completed; iter++)
        {
            await engine.MixAsync(block);
            for (var i = 0; i < blockFrames; i++)
            {
                var v = Math.Abs(block[i]);
                if (v > peakValue) { peakValue = v; peakIndex = totalOutputFrames + i; }
            }
            totalOutputFrames += blockFrames;
        }

        Assert.IsTrue(completed, "a finite PcmSource must complete draining within the iteration budget");
        // A half-rate source resampled up to the engine's rate must yield ~2x as many output frames.
        var expectedOutputFrames = sourceFrames * 2;
        Assert.IsTrue(Math.Abs(totalOutputFrames - expectedOutputFrames) <= blockFrames,
            $"expected roughly {expectedOutputFrames} output frames (in blocks of {blockFrames}), drained after {totalOutputFrames}");
        // The impulse's energy must reappear near 2x its original index (pitch/timing preserved),
        // allowing slack for the resampler's inherent filter alignment.
        Assert.IsTrue(Math.Abs(peakIndex - (impulseIndex * 2)) <= 20,
            $"expected the resampled impulse peak near output frame {impulseIndex * 2}, found it at {peakIndex}");
        Assert.IsTrue(peakValue > 0.1f, "the resampled impulse must retain measurable energy");
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task MixAsyncDoesNotAllocateAfterWarmup()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 1 });
        engine.Play(new EndlessSource(Stereo48k, 0.25f)); // never completes during the measured window
        var buffer = new float[512]; // 256 stereo frames

        await engine.MixAsync(buffer); // warm up every reusable buffer to its steady-state size
        GC.Collect();
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 500; i++) await engine.MixAsync(buffer);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(allocated < buffer.Length * 500,
            $"500 warmed-up MixAsync calls allocated {allocated} bytes - a per-call `new float[]` (the pre-fix bug) would allocate roughly {(long)buffer.Length * 500 * sizeof(float)} bytes here.");
    }

    private sealed class EndlessSource(AudioFormat format, float value) : IAudioSource
    {
        public AudioFormat Format { get; } = format;
        public bool CanSeek => false;
        public long? LengthFrames => null;

        public ValueTask<int> ReadFramesAsync(Memory<float> destination, CancellationToken cancellationToken = default)
        {
            destination.Span.Fill(value);
            return ValueTask.FromResult(destination.Length / Format.Channels);
        }

        public ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task CompletedFiresAfterTheFinishedVoiceIsAlreadyRemovedSoAReplacementCanBePlayedImmediately()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 1 });
        var voice = engine.Play(new PcmSource(Stereo48k, new float[] { 0.5f, 0.5f }));
        DotTui.Audio.AudioVoiceLimitException? caught = null;
        voice.Completed += () =>
        {
            try { engine.Play(new PcmSource(Stereo48k, new float[] { 0f, 0f })); }
            catch (DotTui.Audio.AudioVoiceLimitException ex) { caught = ex; }
        };

        var output = new float[2];
        await engine.MixAsync(output);
        await engine.MixAsync(output);

        Assert.IsNull(caught,
            "Completed must fire only after the finished voice has been removed, so its handler can immediately play a replacement.");
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task ACompletedHandlerThatMixesAgainDoesNotLoseTheOtherVoicesEvents()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 2 });
        var first = engine.Play(new PcmSource(Stereo48k, new float[] { 0.5f, 0.5f }));
        var second = engine.Play(new PcmSource(Stereo48k, new float[] { 0.5f, 0.5f }));
        var secondCompleted = false;
        // A handler pulling the next block synchronously re-enters MixAsync during the outer call's dispatch.
        first.Completed += () => engine.MixAsync(new float[2]).AsTask().GetAwaiter().GetResult();
        second.Completed += () => secondCompleted = true;

        var output = new float[2];
        await engine.MixAsync(output);
        await engine.MixAsync(output);

        Assert.IsTrue(secondCompleted, "a nested MixAsync from one voice's Completed handler must not drop or corrupt the other voices' pending events.");
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task ErrorFiresAfterTheFailedVoiceIsAlreadyRemovedSoAReplacementCanBePlayedImmediately()
    {
        await using var engine = new AudioEngine(new AudioOptions { Format = Stereo48k, MaxVoices = 1 });
        var voice = engine.Play(new ThrowingSource(Stereo48k));
        DotTui.Audio.AudioVoiceLimitException? caught = null;
        voice.Error += _ =>
        {
            try { engine.Play(new PcmSource(Stereo48k, new float[] { 0f, 0f })); }
            catch (DotTui.Audio.AudioVoiceLimitException ex) { caught = ex; }
        };

        var output = new float[2];
        await engine.MixAsync(output);

        Assert.IsNull(caught,
            "Error must fire only after the failed voice has been removed, so its handler can immediately play a replacement.");
    }

    [TestMethod]
    public void DefaultBackendOnLinuxTriesPulseAudioThenAlsa()
    {
        if (!OperatingSystem.IsLinux()) Assert.Inconclusive("Linux-only candidate order.");
        CollectionAssert.AreEqual(new[] { AudioBackend.PulseAudio, AudioBackend.Alsa }, AudioEngine.ResolveCandidates(AudioBackend.Default));
        CollectionAssert.AreEqual(new[] { AudioBackend.Alsa }, AudioEngine.ResolveCandidates(AudioBackend.Alsa));
    }

    [TestMethod]
    public async Task ExplicitForeignBackendFailsWithoutFallback()
    {
        if (!OperatingSystem.IsLinux()) Assert.Inconclusive("Needs a non-Windows host to reject WinMM.");
        var ex = await Assert.ThrowsExactlyAsync<AudioUnavailableException>(async () =>
            await AudioEngine.OpenAsync(new AudioOptions { Backend = AudioBackend.WinMm }));
        Assert.AreEqual("WinMM", ex.Backend);
        StringAssert.Contains(ex.Message, "requires Windows");
    }

    private sealed class ThrowingSource(AudioFormat format) : IAudioSource
    {
        public AudioFormat Format { get; } = format;
        public bool CanSeek => false;
        public long? LengthFrames => null;

        public ValueTask<int> ReadFramesAsync(Memory<float> destination, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Injected read failure.");

        public ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
