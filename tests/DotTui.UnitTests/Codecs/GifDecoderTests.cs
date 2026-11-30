// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
public sealed class GifDecoderTests
{
    // ImageDecodeOptions is a record struct whose primary-constructor defaults do not apply to
    // `new ImageDecodeOptions()` (parameterless construction zero-initializes the struct instead),
    // so every test below constructs the budget explicitly.
    private static readonly ImageDecodeOptions DefaultOptions = new() { MaxDecodedPixels = 16_777_216, MaxLiveBytes = 134_217_728 };

    private static void WriteU16(List<byte> b, int v) { b.Add((byte)(v & 0xFF)); b.Add((byte)((v >> 8) & 0xFF)); }

    private static void WriteHeader(List<byte> b) => b.AddRange("GIF89a"u8.ToArray());

    private static void WriteLogicalScreenDescriptor(List<byte> b, int width, int height, int globalTableColorCount, byte backgroundIndex = 0)
    {
        WriteU16(b, width);
        WriteU16(b, height);
        var sizeField = (int)Math.Log2(globalTableColorCount) - 1; // colorCount = 2 << sizeField
        b.Add((byte)(0x80 | (sizeField & 0x07))); // global color table present
        b.Add(backgroundIndex);
        b.Add(0); // pixel aspect ratio
    }

    private static void WriteColorTable(List<byte> b, params (byte R, byte G, byte B)[] colors)
    {
        foreach (var c in colors) { b.Add(c.R); b.Add(c.G); b.Add(c.B); }
    }

    private static void WriteGraphicControlExtension(List<byte> b, int disposalMethod, bool transparentFlag, byte transparentIndex, int delayCs)
    {
        b.Add(0x21); b.Add(0xF9);
        b.Add(4); // block size
        b.Add((byte)(((disposalMethod & 0x07) << 2) | (transparentFlag ? 1 : 0)));
        WriteU16(b, delayCs);
        b.Add(transparentIndex);
        b.Add(0); // terminator
    }

    private static void WriteImageDescriptor(List<byte> b, int left, int top, int width, int height, bool interlaced = false)
    {
        b.Add(0x2C);
        WriteU16(b, left); WriteU16(b, top); WriteU16(b, width); WriteU16(b, height);
        b.Add((byte)(interlaced ? 0x40 : 0x00)); // no local color table
    }

    // Trivial LZW encoder: emits each palette index as a literal root code (no real dictionary
    // matching), mirroring the decoder's own dictionary-growth/"early change" code-size bookkeeping
    // bit-for-bit so encoder and decoder stay in sync without needing genuine LZW compression.
    private static byte[] EncodeLzw(int minCodeSize, ReadOnlySpan<byte> indices)
    {
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var codeSize = minCodeSize + 1;
        var avail = endCode + 1;
        var bitBuffer = 0;
        var bitCount = 0;
        var bytes = new List<byte>();

        void WriteCode(int code, int bits)
        {
            bitBuffer |= code << bitCount;
            bitCount += bits;
            while (bitCount >= 8)
            {
                bytes.Add((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        WriteCode(clearCode, codeSize);
        var oldCode = -1;
        foreach (var index in indices)
        {
            WriteCode(index, codeSize);
            if (oldCode != -1 && avail < 4096)
            {
                avail++;
                if (avail == (1 << codeSize) - 1 && codeSize < 12) codeSize++;
            }
            oldCode = index;
        }
        WriteCode(endCode, codeSize);
        if (bitCount > 0) bytes.Add((byte)(bitBuffer & 0xFF));
        return bytes.ToArray();
    }

    private static void WriteImageData(List<byte> b, int minCodeSize, byte[] indices)
    {
        b.Add((byte)minCodeSize);
        var encoded = EncodeLzw(minCodeSize, indices);
        var offset = 0;
        while (offset < encoded.Length)
        {
            var chunk = Math.Min(255, encoded.Length - offset);
            b.Add((byte)chunk);
            b.AddRange(encoded.AsSpan(offset, chunk).ToArray());
            offset += chunk;
        }
        b.Add(0); // terminator
    }

    private static void WriteTrailer(List<byte> b) => b.Add(0x3B);

    private static void AssertPixel(ReadOnlySpan<byte> px, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        var i = (y * width + x) * 4;
        Assert.AreEqual(r, px[i], $"R at ({x},{y})");
        Assert.AreEqual(g, px[i + 1], $"G at ({x},{y})");
        Assert.AreEqual(b, px[i + 2], $"B at ({x},{y})");
        Assert.AreEqual(a, px[i + 3], $"A at ({x},{y})");
    }

    [TestMethod]
    public async Task DecodesSingleFrameTwoColorCheckerboard()
    {
        var b = new List<byte>();
        WriteHeader(b);
        WriteLogicalScreenDescriptor(b, 2, 2, globalTableColorCount: 2);
        WriteColorTable(b, (255, 0, 0), (0, 0, 255)); // index 0 = red, index 1 = blue
        WriteImageDescriptor(b, 0, 0, 2, 2);
        WriteImageData(b, minCodeSize: 2, indices: [0, 1, 1, 0]);
        WriteTrailer(b);
        var data = b.ToArray();

        var decoder = new GifDecoder();
        Assert.IsTrue(decoder.CanDecode(data.AsSpan(0, 6)));
        using var stream = new MemoryStream(data);
        using var source = await decoder.DecodeAsync(stream, DefaultOptions);
        Assert.AreEqual(1, source.FrameCount);
        Assert.AreEqual(2, source.Width);
        Assert.AreEqual(2, source.Height);

        using var frame = await source.GetFrameAsync(0);
        var px = frame.Pixels.Span;
        AssertPixel(px, 2, 0, 0, 255, 0, 0, 255);
        AssertPixel(px, 2, 1, 0, 0, 0, 255, 255);
        AssertPixel(px, 2, 0, 1, 0, 0, 255, 255);
        AssertPixel(px, 2, 1, 1, 255, 0, 0, 255);
    }

    [TestMethod]
    [TestCategory("acceptance:image-codecs")]
    public async Task ComposesTwoFrameAnimationWithDisposalToBackground()
    {
        var b = new List<byte>();
        WriteHeader(b);
        WriteLogicalScreenDescriptor(b, 2, 2, globalTableColorCount: 2);
        WriteColorTable(b, (255, 0, 0), (0, 0, 255)); // 0 = red, 1 = blue

        // Frame 0: solid red covering the whole canvas, disposal method 2 (restore to background)
        // so its footprint is cleared to transparent before frame 1 is drawn.
        WriteGraphicControlExtension(b, disposalMethod: 2, transparentFlag: false, transparentIndex: 0, delayCs: 10);
        WriteImageDescriptor(b, 0, 0, 2, 2);
        WriteImageData(b, minCodeSize: 2, indices: [0, 0, 0, 0]);

        // Frame 1: a single blue pixel at the top-left only.
        WriteImageDescriptor(b, 0, 0, 1, 1);
        WriteImageData(b, minCodeSize: 2, indices: [1]);

        WriteTrailer(b);

        var decoder = new GifDecoder();
        using var stream = new MemoryStream(b.ToArray());
        using var source = await decoder.DecodeAsync(stream, DefaultOptions);
        Assert.AreEqual(2, source.FrameCount);

        using (var frame0 = await source.GetFrameAsync(0))
        {
            var px = frame0.Pixels.Span;
            AssertPixel(px, 2, 0, 0, 255, 0, 0, 255);
            AssertPixel(px, 2, 1, 0, 255, 0, 0, 255);
            AssertPixel(px, 2, 0, 1, 255, 0, 0, 255);
            AssertPixel(px, 2, 1, 1, 255, 0, 0, 255);
        }
        using (var frame1 = await source.GetFrameAsync(1))
        {
            var px = frame1.Pixels.Span;
            AssertPixel(px, 2, 0, 0, 0, 0, 255, 255); // blue, drawn by frame 1
            AssertPixel(px, 2, 1, 0, 0, 0, 0, 0);       // disposed to background -> transparent
            AssertPixel(px, 2, 0, 1, 0, 0, 0, 0);
            AssertPixel(px, 2, 1, 1, 0, 0, 0, 0);
        }
    }

    [TestMethod]
    public async Task TruncatedLzwStreamThrowsImageDecodeExceptionWithOffset()
    {
        var b = new List<byte>();
        WriteHeader(b);
        WriteLogicalScreenDescriptor(b, 4, 4, globalTableColorCount: 2);
        WriteColorTable(b, (255, 0, 0), (0, 0, 255));
        WriteImageDescriptor(b, 0, 0, 4, 4);
        b.Add(2); // minCodeSize
        b.Add(10); // sub-block declares 10 bytes of LZW data...
        b.Add(0x00); b.Add(0x00); b.Add(0x00); // ...but only 3 are actually present before EOF (no terminator, no trailer)

        var decoder = new GifDecoder();
        using var stream = new MemoryStream(b.ToArray());
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, DefaultOptions));
        Assert.IsTrue(ex.Offset >= 0);
    }

    [TestMethod]
    public async Task ExceedingMaxDecodedPixelsThrowsBeforeDecoding()
    {
        var b = new List<byte>();
        WriteHeader(b);
        WriteLogicalScreenDescriptor(b, 100, 100, globalTableColorCount: 2); // 10,000 pixels declared, then EOF
        // Deliberately nothing else in the stream: the pixel-budget check must fire from the logical
        // screen descriptor alone, before any color table/image data is ever read.

        var decoder = new GifDecoder();
        using var stream = new MemoryStream(b.ToArray());
        var options = new ImageDecodeOptions { MaxDecodedPixels = 50, MaxLiveBytes = 134_217_728 };
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, options));
        Assert.IsTrue(ex.Offset >= 0);
    }

    [TestMethod]
    public async Task InvalidColorIndexThrowsImageDecodeException()
    {
        var b = new List<byte>();
        WriteHeader(b);
        WriteLogicalScreenDescriptor(b, 2, 2, globalTableColorCount: 2); // only indices 0-1 are valid
        WriteColorTable(b, (255, 0, 0), (0, 0, 255));
        WriteImageDescriptor(b, 0, 0, 2, 2);
        // minCodeSize 3 permits root codes up to 7, but the color table only defines 2 entries: index 5
        // is a structurally valid LZW code and an invalid color-table reference.
        WriteImageData(b, minCodeSize: 3, indices: [0, 5, 0, 0]);
        WriteTrailer(b);

        var decoder = new GifDecoder();
        using var stream = new MemoryStream(b.ToArray());
        var ex = await Assert.ThrowsExactlyAsync<ImageDecodeException>(async () => await decoder.DecodeAsync(stream, DefaultOptions));
        Assert.IsTrue(ex.Offset >= 0);
    }
}
