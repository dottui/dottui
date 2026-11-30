// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
public sealed class PngDecoderTests
{
    // NOTE: new ImageDecodeOptions() does NOT apply the primary constructor's default values for a
    // record struct (parameterless `new()` binds to the implicit zero-initializing struct ctor), so
    // every option set below is constructed explicitly.
    private static readonly ImageDecodeOptions DefaultOptions = new() { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 };

    private static byte[] Trim(ImageFrame frame) => frame.Pixels.Span[..(frame.Width * frame.Height * 4)].ToArray();

    [TestMethod]
    public void CanDecodeRecognizesSignatureOnly()
    {
        var decoder = new PngDecoder();
        Assert.IsTrue(decoder.CanDecode(PngTestBuilder.Signature));
        Assert.IsFalse(decoder.CanDecode("GIF89a"u8.ToArray()));
        Assert.IsFalse(decoder.CanDecode(new byte[3]));
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task DecodesNonInterlacedTruecolorAlpha()
    {
        byte[] pixels =
        [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 128, 10, 20, 30, 0,
        ];
        var png = PngTestBuilder.BuildRgba(2, 2, pixels, interlace: false);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        Assert.AreEqual(1, source.FrameCount);
        Assert.AreEqual(2, source.Width);
        Assert.AreEqual(2, source.Height);
        var frame = await source.GetFrameAsync(0);
        CollectionAssert.AreEqual(pixels, Trim(frame));
    }

    [TestMethod]
    public async Task DecodesGrayscaleBitDepth1WithScaling()
    {
        // A 2x1 grayscale image: pixel 0 = sample 0 (black), pixel 1 = sample 1 (white at depth 1).
        var packedRow = new byte[] { 0b0100_0000 }; // MSB-first: sample0=0, sample1=1, rest padding.
        var png = PngTestBuilder.BuildRaw(2, 1, bitDepth: 1, colorType: 0, interlace: false, [0], [packedRow]);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        var frame = await source.GetFrameAsync(0);
        var pixels = Trim(frame);
        Assert.AreEqual(0, pixels[0]); Assert.AreEqual(0, pixels[1]); Assert.AreEqual(0, pixels[2]); Assert.AreEqual(255, pixels[3]);
        Assert.AreEqual(255, pixels[4]); Assert.AreEqual(255, pixels[5]); Assert.AreEqual(255, pixels[6]); Assert.AreEqual(255, pixels[7]);
    }

    [TestMethod]
    public async Task DecodesPaletteImageWithTrnsTransparency()
    {
        // 2-color palette: index0 = opaque red, index1 = green but made fully transparent via tRNS.
        byte[] palette = [255, 0, 0, 0, 255, 0];
        byte[] trns = [255, 0]; // index0 opaque, index1 transparent
        var packedRow = new byte[] { 0b0100_0000 }; // 2 pixels, 1 bit each: index0=0, index1=1
        var png = PngTestBuilder.BuildRaw(2, 1, bitDepth: 1, colorType: 3, interlace: false, [0], [packedRow], palette: palette, trns: trns);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        var frame = await source.GetFrameAsync(0);
        var pixels = Trim(frame);
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255 }, pixels[..4]);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 0 }, pixels[4..8]);
    }

    [TestMethod]
    public async Task DecodesAdam7InterlacedImageIdenticalToNonInterlaced()
    {
        const int w = 8, h = 8;
        var pixels = new byte[w * h * 4];
        var rng = new Random(7);
        rng.NextBytes(pixels);
        for (var i = 0; i < w * h; i++) pixels[i * 4 + 3] = 255; // fully opaque so no blending ambiguity

        var plain = PngTestBuilder.BuildRgba(w, h, pixels, interlace: false);
        var interlaced = PngTestBuilder.BuildRgba(w, h, pixels, interlace: true);

        var decoder = new PngDecoder();
        using var msPlain = new MemoryStream(plain);
        using var msInter = new MemoryStream(interlaced);
        var srcPlain = await decoder.DecodeAsync(msPlain, DefaultOptions);
        var srcInter = await decoder.DecodeAsync(msInter, DefaultOptions);
        var framePlain = await srcPlain.GetFrameAsync(0);
        var frameInter = await srcInter.GetFrameAsync(0);
        CollectionAssert.AreEqual(Trim(framePlain), Trim(frameInter));
        CollectionAssert.AreEqual(pixels, Trim(frameInter));
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task RejectsCorruptedCrc()
    {
        var png = PngTestBuilder.BuildRgba(2, 2, new byte[2 * 2 * 4], interlace: false);
        // IHDR chunk occupies bytes [8, 33): 4(len)+4(type)+13(data)+4(crc) = 25 bytes -> IDAT starts at 33.
        // Corrupt the first byte of the IDAT chunk's CRC field (4 bytes before the end of the IDAT chunk
        // is unknown without knowing its length, so instead corrupt a data byte and rely on the CRC check).
        var idatChunkStart = 33;
        var idatDataStart = idatChunkStart + 8; // length(4) + type(4)
        png[idatDataStart] ^= 0xFF;

        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, DefaultOptions).AsTask());
        Assert.AreEqual("bad-crc", ex.Code);
        Assert.AreEqual(idatChunkStart, ex.Offset);
    }

    [TestMethod]
    public async Task RejectsImagesExceedingPixelBudget()
    {
        var png = PngTestBuilder.BuildRgba(16, 16, new byte[16 * 16 * 4], interlace: false);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var options = new ImageDecodeOptions { MaxDecodedPixels = 100, MaxLiveBytes = 134_217_728 };
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, options).AsTask());
        Assert.AreEqual("pixel-budget-exceeded", ex.Code);
    }

    [TestMethod]
    public async Task RejectsAnimationsExceedingLiveByteBudget()
    {
        const int w = 4, h = 4;
        var red = SolidRgba(w, h, 255, 0, 0, 255);
        var blue = SolidRgba(w, h, 0, 0, 255, 255);
        var png = PngTestBuilder.BuildApng(w, h,
        [
            (0, 0, w, h, dispose: 0, blend: 0, red),
            (0, 0, w, h, dispose: 0, blend: 0, blue),
        ]);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        // Each composited frame is w*h*4 = 64 bytes; budget less than 2 frames' worth must fail.
        var options = new ImageDecodeOptions { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 100 };
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, options).AsTask());
        Assert.AreEqual("live-bytes-exceeded", ex.Code);
    }

    [TestMethod]
    public async Task DecodesApngPreviousDisposalRestoresPriorCanvasState()
    {
        const int w = 4, h = 4;
        var fullRed = SolidRgba(w, h, 255, 0, 0, 255);
        var green2x2 = SolidRgba(2, 2, 0, 255, 0, 255);
        var blue2x2 = SolidRgba(2, 2, 0, 0, 255, 255);

        var png = PngTestBuilder.BuildApng(w, h,
        [
            (0, 0, w, h, dispose: 0 /* none */, blend: 0 /* source */, fullRed),
            (0, 0, 2, 2, dispose: 2 /* previous */, blend: 0 /* source */, green2x2),
            (2, 2, 2, 2, dispose: 0 /* none */, blend: 0 /* source */, blue2x2),
        ]);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        Assert.AreEqual(3, source.FrameCount);

        var frame1 = Trim(await source.GetFrameAsync(1));
        // Frame 1's own snapshot must show green in the (0,0)-(1,1) region before disposal is applied.
        Assert.AreEqual(0, frame1[PixelOffset(w, 0, 0) + 0]);
        Assert.AreEqual(255, frame1[PixelOffset(w, 0, 0) + 1]);

        var frame2 = Trim(await source.GetFrameAsync(2));
        // Frame 1's PREVIOUS disposal must have restored (0,0)-(1,1) back to the frame-0 red before
        // frame 2 was composited; frame 2 itself only touches (2,2)-(3,3).
        Assert.AreEqual(255, frame2[PixelOffset(w, 0, 0) + 0]);
        Assert.AreEqual(0, frame2[PixelOffset(w, 0, 0) + 1]);
        Assert.AreEqual(0, frame2[PixelOffset(w, 2, 2) + 0]);
        Assert.AreEqual(255, frame2[PixelOffset(w, 2, 2) + 2]);
        Assert.AreEqual(255, frame2[PixelOffset(w, 2, 2) + 3]);
    }

    [TestMethod]
    public async Task DecodesApngBackgroundDisposalClearsRegion()
    {
        const int w = 4, h = 4;
        var fullRed = SolidRgba(w, h, 255, 0, 0, 255);
        var blue2x2 = SolidRgba(2, 2, 0, 0, 255, 255);
        var green2x2 = SolidRgba(2, 2, 0, 255, 0, 255);

        var png = PngTestBuilder.BuildApng(w, h,
        [
            (0, 0, w, h, dispose: 0, blend: 0, fullRed),
            (0, 0, 2, 2, dispose: 1 /* background */, blend: 0, blue2x2),
            (0, 0, 2, 2, dispose: 0, blend: 0, green2x2),
        ]);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        var frame2 = Trim(await source.GetFrameAsync(2));
        // Frame 2 overwrites the region directly (blend=source) so it should be pure green regardless
        // of disposal, proving the BACKGROUND clear from frame 1 did not leak stale blue into it.
        Assert.AreEqual(0, frame2[PixelOffset(w, 0, 0) + 0]);
        Assert.AreEqual(255, frame2[PixelOffset(w, 0, 0) + 1]);
        Assert.AreEqual(0, frame2[PixelOffset(w, 0, 0) + 2]);
    }

    [TestMethod]
    public async Task DecodesApngOverBlendAlphaComposites()
    {
        const int w = 2, h = 2;
        var opaqueRed = SolidRgba(w, h, 255, 0, 0, 255);
        var halfGreen = SolidRgba(w, h, 0, 255, 0, 128);

        var png = PngTestBuilder.BuildApng(w, h,
        [
            (0, 0, w, h, dispose: 0, blend: 0 /* source */, opaqueRed),
            (0, 0, w, h, dispose: 0, blend: 1 /* over */, halfGreen),
        ]);
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var source = await decoder.DecodeAsync(ms, DefaultOptions);
        var frame1 = Trim(await source.GetFrameAsync(1));
        // out = src*srcA + dst*dstA*(1-srcA) all over 255, alpha out = srcA + dstA*(1-srcA)/255 = 255.
        var expectedG = (byte)((255 * 128 + 0 * 255 * (255 - 128) / 255) / 255);
        var expectedR = (byte)((0 * 128 + 255 * 255 * (255 - 128) / 255) / 255);
        Assert.AreEqual(expectedR, frame1[0]);
        Assert.AreEqual(expectedG, frame1[1]);
        Assert.AreEqual(255, frame1[3]);
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task InflateFarExceedingTheDeclaredFrameSizeThrowsInsteadOfAllocatingUnbounded()
    {
        var png = BuildMinimalRgba8x8WithRawIdat(CompressZeros(64 * 1024 * 1024));
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, DefaultOptions).AsTask());
        Assert.AreEqual("inflate-overflow", ex.Code);
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task ApngFdatInflateFarExceedingItsFctlFrameSizeThrowsInsteadOfAllocatingUnbounded()
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), 8);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), 8);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;

        static byte[] Fctl(uint seq, int w, int h)
        {
            var d = new byte[26];
            BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(0, 4), seq);
            BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(4, 4), (uint)w);
            BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(8, 4), (uint)h);
            BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(12, 4), 0);
            BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(16, 4), 0);
            BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(20, 2), 1);
            BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(22, 2), 10);
            d[24] = 0; d[25] = 0;
            return d;
        }

        var actl = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(actl.AsSpan(0, 4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(actl.AsSpan(4, 4), 0);
        var frame0Compressed = CompressZeros(8 * (1 + 8 * 4));
        var bomb = CompressZeros(64 * 1024 * 1024);
        var fdatPayload = new byte[4 + bomb.Length];
        BinaryPrimitives.WriteUInt32BigEndian(fdatPayload.AsSpan(0, 4), 2);
        bomb.CopyTo(fdatPayload, 4);

        using var builder = new MemoryStream();
        builder.Write(PngTestBuilder.Signature);
        PngTestBuilder.WriteChunk(builder, "IHDR", ihdr);
        PngTestBuilder.WriteChunk(builder, "acTL", actl);
        PngTestBuilder.WriteChunk(builder, "fcTL", Fctl(0, 8, 8));
        PngTestBuilder.WriteChunk(builder, "IDAT", frame0Compressed);
        PngTestBuilder.WriteChunk(builder, "fcTL", Fctl(1, 8, 8));
        PngTestBuilder.WriteChunk(builder, "fdAT", fdatPayload);
        PngTestBuilder.WriteChunk(builder, "IEND", []);

        var decoder = new PngDecoder();
        using var ms = new MemoryStream(builder.ToArray());
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, DefaultOptions).AsTask());
        Assert.AreEqual("inflate-overflow", ex.Code);
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task InflateProducingFewerBytesThanDeclaredDimensionsRequireThrowsTruncatedScanlines()
    {
        var png = BuildMinimalRgba8x8WithRawIdat(CompressZeros(100));
        var decoder = new PngDecoder();
        using var ms = new MemoryStream(png);
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(() => decoder.DecodeAsync(ms, DefaultOptions).AsTask());
        Assert.AreEqual("truncated-scanlines", ex.Code);
    }


    private static int PixelOffset(int width, int x, int y) => (y * width + x) * 4;

    private static byte[] SolidRgba(int w, int h, byte r, byte g, byte b, byte a)
    {
        var result = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            result[i * 4] = r; result[i * 4 + 1] = g; result[i * 4 + 2] = b; result[i * 4 + 3] = a;
        }
        return result;
    }
    private static byte[] CompressZeros(int count)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(new byte[count], 0, count);
        return ms.ToArray();
    }

    private static byte[] BuildMinimalRgba8x8WithRawIdat(byte[] idatCompressed)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), 8);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), 8);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        using var ms = new MemoryStream();
        ms.Write(PngTestBuilder.Signature);
        PngTestBuilder.WriteChunk(ms, "IHDR", ihdr);
        PngTestBuilder.WriteChunk(ms, "IDAT", idatCompressed);
        PngTestBuilder.WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }
}

/// <summary>
/// Byte-for-byte PNG/APNG synthesizer used only by tests, so decoder tests do not depend on any
/// external PNG fixture files (none exist in this repo). Deliberately independent of the production
/// decoder's internals (own CRC32, own Adam7 scatter, own chunk writer) so it acts as an oracle rather
/// than a mirror of the code under test.
/// </summary>
internal static class PngTestBuilder
{
    public static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] BuildRgba(int width, int height, byte[] pixelsRgba, bool interlace)
    {
        var idat = interlace ? EncodeAdam7Rgba(width, height, pixelsRgba) : EncodeNonInterlacedRgba(width, height, pixelsRgba);
        using var ms = new MemoryStream();
        ms.Write(Signature);
        WriteIhdr(ms, width, height, bitDepth: 8, colorType: 6, interlace ? (byte)1 : (byte)0);
        WriteChunk(ms, "IDAT", ZlibCompress(idat));
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    /// <summary>Builds a PNG from already-filtered (filter type 0 for every row), non-interlaced scanline
    /// bytes, for exercising bit depths/color types below 8bpp-RGBA (grayscale, palette).</summary>
    public static byte[] BuildRaw(int width, int height, byte bitDepth, byte colorType, bool interlace, byte[] filterTypesPerRow, byte[][] packedRows, byte[]? palette = null, byte[]? trns = null)
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(filterTypesPerRow[y]);
            raw.Write(packedRows[y]);
        }
        using var ms = new MemoryStream();
        ms.Write(Signature);
        WriteIhdr(ms, width, height, bitDepth, colorType, interlace ? (byte)1 : (byte)0);
        if (palette is not null) WriteChunk(ms, "PLTE", palette);
        if (trns is not null) WriteChunk(ms, "tRNS", trns);
        WriteChunk(ms, "IDAT", ZlibCompress(raw.ToArray()));
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    public static byte[] BuildApng(int canvasWidth, int canvasHeight, IReadOnlyList<(int X, int Y, int W, int H, byte dispose, byte blend, byte[] Rgba)> frames)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        WriteIhdr(ms, canvasWidth, canvasHeight, bitDepth: 8, colorType: 6, interlace: 0);
        WriteChunk(ms, "acTL", BuildActl(frames.Count, 0));
        uint seq = 0;
        for (var i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            WriteChunk(ms, "fcTL", BuildFctl(seq++, f.W, f.H, f.X, f.Y, f.dispose, f.blend));
            var compressed = ZlibCompress(EncodeNonInterlacedRgba(f.W, f.H, f.Rgba));
            if (i == 0)
            {
                WriteChunk(ms, "IDAT", compressed);
            }
            else
            {
                var withSeq = new byte[4 + compressed.Length];
                BinaryPrimitives.WriteUInt32BigEndian(withSeq.AsSpan(0, 4), seq++);
                compressed.CopyTo(withSeq, 4);
                WriteChunk(ms, "fdAT", withSeq);
            }
        }
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static byte[] EncodeNonInterlacedRgba(int w, int h, byte[] rgba)
    {
        var rowBytes = w * 4;
        var result = new byte[h * (1 + rowBytes)];
        for (var y = 0; y < h; y++)
        {
            var dst = y * (1 + rowBytes);
            result[dst] = 0; // filter: None
            Array.Copy(rgba, y * rowBytes, result, dst + 1, rowBytes);
        }
        return result;
    }

    private static byte[] EncodeAdam7Rgba(int w, int h, byte[] rgba)
    {
        (int Sx, int Sy, int Stx, int Sty)[] passes =
        [
            (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
        ];
        using var buffer = new MemoryStream();
        foreach (var (sx, sy, stx, sty) in passes)
        {
            var pw = w <= sx ? 0 : (w - sx + stx - 1) / stx;
            var ph = h <= sy ? 0 : (h - sy + sty - 1) / sty;
            if (pw == 0 || ph == 0) continue;
            for (var py = 0; py < ph; py++)
            {
                buffer.WriteByte(0); // filter: None
                for (var px = 0; px < pw; px++)
                {
                    var srcX = sx + px * stx;
                    var srcY = sy + py * sty;
                    var srcOff = (srcY * w + srcX) * 4;
                    buffer.Write(rgba, srcOff, 4);
                }
            }
        }
        return buffer.ToArray();
    }

    private static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    private static void WriteIhdr(MemoryStream ms, int w, int h, byte bitDepth, byte colorType, byte interlace)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0, 4), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), (uint)h);
        data[8] = bitDepth; data[9] = colorType; data[10] = 0; data[11] = 0; data[12] = interlace;
        WriteChunk(ms, "IHDR", data);
    }

    private static byte[] BuildActl(int numFrames, int numPlays)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0, 4), (uint)numFrames);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), (uint)numPlays);
        return data;
    }

    private static byte[] BuildFctl(uint seq, int w, int h, int x, int y, byte dispose, byte blend)
    {
        var data = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8, 4), (uint)h);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12, 4), (uint)x);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16, 4), (uint)y);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(22, 2), 10);
        data[24] = dispose; data[25] = blend;
        return data;
    }

    internal static void WriteChunk(MemoryStream ms, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        ms.Write(lenBuf);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        ms.Write(typeBytes);
        ms.Write(data);
        var crcInput = new byte[4 + data.Length];
        typeBytes.CopyTo(crcInput, 0);
        data.CopyTo(crcInput, 4);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, Crc32(crcInput));
        ms.Write(crcBuf);
    }

    private static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFFu;
    }
}
