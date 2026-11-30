// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
public sealed class BmpDecoderTests
{
    private static void WriteU16(List<byte> b, ushort v) { b.Add((byte)(v & 0xFF)); b.Add((byte)(v >> 8)); }
    private static void WriteU32(List<byte> b, uint v) { b.Add((byte)(v & 0xFF)); b.Add((byte)((v >> 8) & 0xFF)); b.Add((byte)((v >> 16) & 0xFF)); b.Add((byte)((v >> 24) & 0xFF)); }
    private static void WriteI32(List<byte> b, int v) => WriteU32(b, unchecked((uint)v));

    // 2x2, bottom-up, 24bpp BI_RGB. Top row (dest y=0): red, green. Bottom row (dest y=1): blue, white.
    // Bottom-up storage means the file stores the bottom row first.
    private static byte[] Build24BitBmp()
    {
        var b = new List<byte>();
        b.Add((byte)'B'); b.Add((byte)'M');
        WriteU32(b, 0); // file size placeholder, unchecked by decoder
        WriteU32(b, 0); // reserved
        WriteU32(b, 54); // offBits = 14 file header + 40 DIB header, no palette for >8bpp
        WriteU32(b, 40); // biSize
        WriteI32(b, 2); // width
        WriteI32(b, 2); // height (positive => bottom-up)
        WriteU16(b, 1); // planes
        WriteU16(b, 24); // bitCount
        WriteU32(b, 0); // compression BI_RGB
        WriteU32(b, 0); // imageSize
        WriteI32(b, 0); WriteI32(b, 0); // ppm
        WriteU32(b, 0); WriteU32(b, 0); // colors used/important
        // row 0 (bottom, stored first): blue, white in BGR
        b.AddRange([255, 0, 0]);       // blue -> B=255,G=0,R=0
        b.AddRange([255, 255, 255]);   // white
        b.AddRange([0, 0]);            // pad 6 bytes -> 8
        // row 1 (top, stored second): red, green in BGR
        b.AddRange([0, 0, 255]);       // red -> B=0,G=0,R=255
        b.AddRange([0, 255, 0]);       // green
        b.AddRange([0, 0]);            // pad
        return b.ToArray();
    }

    // 2x2, bottom-up, 16bpp BI_BITFIELDS (565). Top row: pure red, pure green. Bottom row: pure blue, black.
    private static byte[] Build16BitBitfieldsBmp()
    {
        var b = new List<byte>();
        b.Add((byte)'B'); b.Add((byte)'M');
        WriteU32(b, 0);
        WriteU32(b, 0);
        WriteU32(b, 66); // offBits = 14 + 40 + 12 (masks)
        WriteU32(b, 40); // biSize (BITMAPINFOHEADER + external bitfield masks)
        WriteI32(b, 2);
        WriteI32(b, 2);
        WriteU16(b, 1);
        WriteU16(b, 16);
        WriteU32(b, 3); // BI_BITFIELDS
        WriteU32(b, 0);
        WriteI32(b, 0); WriteI32(b, 0);
        WriteU32(b, 0); WriteU32(b, 0);
        WriteU32(b, 0xF800); // red mask
        WriteU32(b, 0x07E0); // green mask
        WriteU32(b, 0x001F); // blue mask
        // row 0 (bottom, stored first): blue(0x001F), black(0x0000)
        WriteU16(b, 0x001F);
        WriteU16(b, 0x0000);
        // row 1 (top, stored second): red(0xF800), green(0x07E0)
        WriteU16(b, 0xF800);
        WriteU16(b, 0x07E0);
        return b.ToArray();
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task Decodes24BitUncompressedWithBottomUpRowOrder()
    {
        var decoder = new BmpDecoder();
        var data = Build24BitBmp();
        Assert.IsTrue(decoder.CanDecode(data.AsSpan(0, 16)));
        using var stream = new MemoryStream(data);
        using var source = await decoder.DecodeAsync(stream, new ImageDecodeOptions { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 });
        Assert.AreEqual(2, source.Width);
        Assert.AreEqual(2, source.Height);
        using var frame = await source.GetFrameAsync(0);
        var px = frame.Pixels.Span;
        AssertPixel(px, 2, 0, 0, 255, 0, 0, 255); // top-left: red
        AssertPixel(px, 2, 1, 0, 0, 255, 0, 255); // top-right: green
        AssertPixel(px, 2, 0, 1, 0, 0, 255, 255); // bottom-left: blue
        AssertPixel(px, 2, 1, 1, 255, 255, 255, 255); // bottom-right: white
    }

    [TestMethod]
    public async Task Decodes16BitBitfieldsWithCorrectChannelScaling()
    {
        var decoder = new BmpDecoder();
        var data = Build16BitBitfieldsBmp();
        using var stream = new MemoryStream(data);
        using var source = await decoder.DecodeAsync(stream, new ImageDecodeOptions { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 });
        using var frame = await source.GetFrameAsync(0);
        var px = frame.Pixels.Span;
        AssertPixel(px, 2, 0, 0, 255, 0, 0, 255); // top-left: pure red (5-bit -> 8-bit scaled)
        AssertPixel(px, 2, 1, 0, 0, 255, 0, 255); // top-right: pure green (6-bit -> 8-bit scaled)
        AssertPixel(px, 2, 0, 1, 0, 0, 255, 255); // bottom-left: pure blue
        AssertPixel(px, 2, 1, 1, 0, 0, 0, 255);   // bottom-right: black
    }

    [TestMethod]
    public async Task TruncatedPixelDataThrowsImageDecodeExceptionWithOffset()
    {
        var decoder = new BmpDecoder();
        var full = Build24BitBmp();
        var truncated = full[..(full.Length - 4)];
        using var stream = new MemoryStream(truncated);
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, new ImageDecodeOptions { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 }));
        Assert.IsTrue(ex.Offset >= 0);
    }

    [TestMethod]
    public async Task ExceedingMaxDecodedPixelsThrowsBeforeAllocating()
    {
        var decoder = new BmpDecoder();
        var data = Build24BitBmp(); // 2x2 = 4 pixels
        using var stream = new MemoryStream(data);
        var options = new ImageDecodeOptions { MaxDecodedPixels = 3 };
        await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, options));
    }

    [TestMethod]
    public async Task RleCompressionIsRejectedAsUnsupported()
    {
        var decoder = new BmpDecoder();
        var data = Build24BitBmp();
        // Flip bitCount to 8 and compression to BI_RLE8 (1) so the structural shape stays parseable
        // up to the point compression is inspected.
        data[28] = 8; data[29] = 0; // bitCount = 8
        data[30] = 1; data[31] = 0; data[32] = 0; data[33] = 0; // compression = BI_RLE8
        using var stream = new MemoryStream(data);
        await Assert.ThrowsExactlyAsync<UnsupportedImageFormatException>(async () => await decoder.DecodeAsync(stream, new ImageDecodeOptions { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 }));
    }

    private static void AssertPixel(ReadOnlySpan<byte> px, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        var i = (y * width + x) * 4;
        Assert.AreEqual(r, px[i], $"R at ({x},{y})");
        Assert.AreEqual(g, px[i + 1], $"G at ({x},{y})");
        Assert.AreEqual(b, px[i + 2], $"B at ({x},{y})");
        Assert.AreEqual(a, px[i + 3], $"A at ({x},{y})");
    }
}
