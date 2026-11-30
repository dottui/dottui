// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
public sealed class QoiDecoderTests
{
    private static readonly ImageDecodeOptions DefaultOptions = new() { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 };

    private static void WriteU32Be(List<byte> b, uint v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }

    private static List<byte> BuildHeader(uint width, uint height, byte channels, byte colorspace)
    {
        var b = new List<byte> { (byte)'q', (byte)'o', (byte)'i', (byte)'f' };
        WriteU32Be(b, width);
        WriteU32Be(b, height);
        b.Add(channels);
        b.Add(colorspace);
        return b;
    }

    private static void AddEndMarker(List<byte> b)
    {
        for (var i = 0; i < 7; i++) b.Add(0);
        b.Add(1);
    }

    // 7x1 image exercising RGB, RGBA, INDEX, DIFF and RUN chunk tags in one stream.
    // Pixel sequence (all opaque unless noted):
    //  0: red (255,0,0,255) via QOI_OP_RGB
    //  1: red with alpha 128 (255,0,0,128) via QOI_OP_RGBA
    //  2: QOI_OP_INDEX referencing pixel 0's running-array slot (red, alpha 255)
    //  3: QOI_OP_DIFF from pixel 2 (red): dr=-1,dg=0,db=0 -> (254,0,0,255)
    //  4/5/6: QOI_OP_RUN, run length 3, repeating pixel 3's color for the remaining 3 pixels
    private static byte[] BuildMixedChunkQoi()
    {
        var b = BuildHeader(7, 1, 4, 0);
        // pixel 0: QOI_OP_RGB red
        b.Add(0xFE); b.Add(255); b.Add(0); b.Add(0);
        // pixel 1: QOI_OP_RGBA red, alpha 128
        b.Add(0xFF); b.Add(255); b.Add(0); b.Add(0); b.Add(128);
        // pixel 2: QOI_OP_INDEX -> running-array slot of pixel 0's color (red, alpha 255)
        // hash(255,0,0,255) = (255*3 + 0*5 + 0*7 + 255*11) & 0x3F
        var hash = (255 * 3 + 0 * 5 + 0 * 7 + 255 * 11) & 0x3F;
        b.Add((byte)hash);
        // pixel 3: QOI_OP_DIFF from pixel 2 (red,255,0,0,255): dr=-1,dg=0,db=0 -> (254,0,0,255)
        // tag = 0b01_xx_yy_zz where xx=dr+2=1,yy=dg+2=2,zz=db+2=2
        b.Add((byte)(0b01_000000 | (1 << 4) | (2 << 2) | 2));
        // pixels 4,5,6: QOI_OP_RUN, run length 3 (tag value = 3-1=2)
        b.Add((byte)(0b11_000000 | 2));
        AddEndMarker(b);
        return b.ToArray();
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task DecodesRgbRgbaIndexDiffAndRunChunks()
    {
        var decoder = new QoiDecoder();
        var data = BuildMixedChunkQoi();
        Assert.IsTrue(decoder.CanDecode(data.AsSpan(0, 4)));
        using var stream = new MemoryStream(data);
        using var source = await decoder.DecodeAsync(stream, DefaultOptions);
        Assert.AreEqual(7, source.Width);
        Assert.AreEqual(1, source.Height);
        using var frame = await source.GetFrameAsync(0);
        var px = frame.Pixels.Span;
        AssertPixel(px, 0, 255, 0, 0, 255);   // QOI_OP_RGB
        AssertPixel(px, 1, 255, 0, 0, 128);   // QOI_OP_RGBA
        AssertPixel(px, 2, 255, 0, 0, 255);   // QOI_OP_INDEX -> back to opaque red
        AssertPixel(px, 3, 254, 0, 0, 255);   // QOI_OP_DIFF
        AssertPixel(px, 4, 254, 0, 0, 255);   // QOI_OP_RUN (1st repeat)
    }

    [TestMethod]
    public async Task RunChunkRepeatsPreviousPixelForFullRunLength()
    {
        var decoder = new QoiDecoder();
        var data = BuildMixedChunkQoi();
        using var stream = new MemoryStream(data);
        using var source = await decoder.DecodeAsync(stream, DefaultOptions);
        using var frame = await source.GetFrameAsync(0);
        var px = frame.Pixels.Span;
        // Run chunk covers pixels 4, 5, and 6 - all 3 repeats of pixel 3's diff-produced color.
        AssertPixel(px, 4, 254, 0, 0, 255);
        AssertPixel(px, 5, 254, 0, 0, 255);
        AssertPixel(px, 6, 254, 0, 0, 255);
    }

    [TestMethod]
    public async Task TruncatedChunkStreamThrowsImageDecodeExceptionWithOffset()
    {
        var decoder = new QoiDecoder();
        var full = BuildMixedChunkQoi();
        // Cut off mid-stream, well before the pixel count is satisfied and before the end marker.
        var truncated = full[..15];
        using var stream = new MemoryStream(truncated);
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, DefaultOptions));
        Assert.IsTrue(ex.Offset >= 0);
    }

    [TestMethod]
    public async Task MissingEndMarkerThrowsImageDecodeException()
    {
        var decoder = new QoiDecoder();
        // 1x1 opaque red pixel via QOI_OP_RGB, but no end marker appended at all.
        var b = BuildHeader(1, 1, 4, 0);
        b.Add(0xFE); b.Add(255); b.Add(0); b.Add(0);
        using var stream = new MemoryStream(b.ToArray());
        await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, DefaultOptions));
    }

    [TestMethod]
    public async Task CorruptEndMarkerThrowsImageDecodeException()
    {
        var decoder = new QoiDecoder();
        var b = BuildHeader(1, 1, 4, 0);
        b.Add(0xFE); b.Add(255); b.Add(0); b.Add(0);
        for (var i = 0; i < 7; i++) b.Add(0);
        b.Add(0); // should be 1 - corrupt terminator
        using var stream = new MemoryStream(b.ToArray());
        await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, DefaultOptions));
    }

    [TestMethod]
    public async Task ExceedingMaxDecodedPixelsThrowsBeforeAllocating()
    {
        var decoder = new QoiDecoder();
        var b = BuildHeader(5, 1, 4, 0);
        b.Add(0xFE); b.Add(255); b.Add(0); b.Add(0);
        for (var i = 0; i < 7; i++) b.Add(0);
        b.Add(1);
        using var stream = new MemoryStream(b.ToArray());
        var options = new ImageDecodeOptions { MaxDecodedPixels = 3 };
        await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, options));
    }

    private static void AssertPixel(ReadOnlySpan<byte> px, int x, byte r, byte g, byte b, byte a)
    {
        var i = x * 4;
        Assert.AreEqual(r, px[i], $"R at x={x}");
        Assert.AreEqual(g, px[i + 1], $"G at x={x}");
        Assert.AreEqual(b, px[i + 2], $"B at x={x}");
        Assert.AreEqual(a, px[i + 3], $"A at x={x}");
    }
}
