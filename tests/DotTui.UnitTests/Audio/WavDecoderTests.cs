// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using DotTui.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Audio;

[TestClass]
public sealed class WavDecoderTests
{
    private static byte[] BuildRiffWav(int sampleRate, ushort channels, ushort bits, ushort formatTag, ReadOnlySpan<byte> sampleBytes)
    {
        var blockAlign = (ushort)(channels * (bits / 8));
        var byteRate = sampleRate * blockAlign;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(4 + 8 + 16 + 8 + sampleBytes.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write(formatTag);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write(bits);
        w.Write("data"u8);
        w.Write(sampleBytes.Length);
        w.Write(sampleBytes);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildExtensibleRiffWav(int sampleRate, ushort channels, ushort bits, ushort effectiveFormatTag, uint channelMask, ReadOnlySpan<byte> sampleBytes)
    {
        var blockAlign = (ushort)(channels * (bits / 8));
        var byteRate = sampleRate * blockAlign;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(4 + 8 + 40 + 8 + sampleBytes.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(40);
        w.Write((ushort)0xFFFE);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write(bits);
        w.Write((ushort)22);
        w.Write(bits);
        w.Write(channelMask);
        w.Write(effectiveFormatTag);
        w.Write((ushort)0x0000);
        w.Write((ushort)0x0000); // SubFormat GUID Data2
        w.Write((ushort)0x0010);
        w.Write(new byte[] { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 });
        w.Write("data"u8);
        w.Write(sampleBytes.Length);
        w.Write(sampleBytes);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildRf64Wav(int sampleRate, ushort channels, ushort bits, ushort formatTag, ReadOnlySpan<byte> sampleBytes, bool includeDs64 = true)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RF64"u8);
        w.Write(unchecked((int)0xFFFFFFFF));
        w.Write("WAVE"u8);
        if (includeDs64)
        {
            w.Write("ds64"u8);
            w.Write(28);
            w.Write((long)0);
            w.Write((long)sampleBytes.Length);
            w.Write((long)(sampleBytes.Length / (channels * (bits / 8))));
            w.Write(0);
        }
        var blockAlign = (ushort)(channels * (bits / 8));
        var byteRate = sampleRate * blockAlign;
        w.Write("fmt "u8);
        w.Write(16);
        w.Write(formatTag);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write(bits);
        w.Write("data"u8);
        w.Write(unchecked((int)0xFFFFFFFF));
        w.Write(sampleBytes);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] EncodeFloat32(ReadOnlySpan<float> samples)
    {
        var bytes = new byte[samples.Length * 4];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), BitConverter.SingleToInt32Bits(samples[i]));
        return bytes;
    }

    private static byte[] EncodeFloat64(ReadOnlySpan<float> samples)
    {
        var bytes = new byte[samples.Length * 8];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 8, 8), BitConverter.DoubleToInt64Bits(samples[i]));
        return bytes;
    }

    private static byte[] EncodePcm16(ReadOnlySpan<short> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), samples[i]);
        return bytes;
    }

    private static async Task<float[]> ReadAllSamplesAsync(WavDecoder decoder)
    {
        var frames = (int)decoder.LengthFrames!.Value;
        var buffer = new float[frames * decoder.Format.Channels];
        var read = await decoder.ReadFramesAsync(buffer);
        Assert.AreEqual(frames, read);
        return buffer;
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task Float32SamplesAreSanitisedToFiniteClampedValues()
    {
        var samples = new float[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2.0f, -3.0f, 0.5f };
        var wav = BuildRiffWav(48000, 1, 32, 3, EncodeFloat32(samples));

        var decoder = await WavDecoder.OpenAsync(new MemoryStream(wav));

        CollectionAssert.AreEqual(new float[] { 0f, 0f, 0f, 1f, -1f, 0.5f }, await ReadAllSamplesAsync(decoder));
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task Float64SamplesAreSanitisedToFiniteClampedValues()
    {
        var samples = new float[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2.0f, -3.0f, 0.5f };
        var wav = BuildRiffWav(48000, 1, 64, 3, EncodeFloat64(samples));

        var decoder = await WavDecoder.OpenAsync(new MemoryStream(wav));

        CollectionAssert.AreEqual(new float[] { 0f, 0f, 0f, 1f, -1f, 0.5f }, await ReadAllSamplesAsync(decoder));
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task Rf64StreamsRequireADs64ChunkAndThenDecodeLikeEquivalentRiff()
    {
        var samples = new float[] { 0.5f, 0.25f, -0.75f, 1f, -1f, 0f };
        var sampleBytes = EncodeFloat32(samples);

        var riff = await WavDecoder.OpenAsync(new MemoryStream(BuildRiffWav(48000, 1, 32, 3, sampleBytes)));
        var rf64 = await WavDecoder.OpenAsync(new MemoryStream(BuildRf64Wav(48000, 1, 32, 3, sampleBytes)));
        Assert.AreEqual(riff.Format, rf64.Format);
        CollectionAssert.AreEqual(await ReadAllSamplesAsync(riff), await ReadAllSamplesAsync(rf64));

        var withoutDs64 = BuildRf64Wav(48000, 1, 16, 1, EncodePcm16(new short[] { 0, 0 }), includeDs64: false);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WavDecoder.OpenAsync(new MemoryStream(withoutDs64)).AsTask());
    }

    [TestMethod]
    [TestCategory("acceptance:audio-core")]
    public async Task WaveFormatExtensibleChannelMaskIsHonouredAndAPopcountMismatchIsRejected()
    {
        var mask = SpeakerMask.FrontLeft | SpeakerMask.FrontRight | SpeakerMask.FrontCenter;
        var samples = new short[] { 16384, 8192, -24576 };
        var decoder = await WavDecoder.OpenAsync(new MemoryStream(BuildExtensibleRiffWav(48000, 3, 16, 1, (uint)mask, EncodePcm16(samples))));
        Assert.AreEqual(mask, decoder.Format.ChannelMask);

        var mismatchedMask = SpeakerMask.FrontLeft | SpeakerMask.FrontRight;
        var mismatched = BuildExtensibleRiffWav(48000, 3, 16, 1, (uint)mismatchedMask, EncodePcm16(new short[] { 0, 0, 0 }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WavDecoder.OpenAsync(new MemoryStream(mismatched)).AsTask());
    }
}
