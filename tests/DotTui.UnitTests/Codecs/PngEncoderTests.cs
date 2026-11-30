// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.IO.Compression;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
[TestCategory("acceptance:image-encoders")]
public sealed class PngEncoderTests
{
    private static byte[] Pattern(int width, int height)
    {
        // Gradients (favour Sub/Up/Average/Paeth) over a noisy band (favours None), with varying alpha.
        var rgba = new byte[width * height * 4];
        var rng = new Random(1234);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                if (y % 7 == 3)
                {
                    rgba[i] = (byte)rng.Next(256); rgba[i + 1] = (byte)rng.Next(256); rgba[i + 2] = (byte)rng.Next(256); rgba[i + 3] = (byte)rng.Next(256);
                }
                else
                {
                    rgba[i] = (byte)(x * 255 / Math.Max(1, width - 1));
                    rgba[i + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
                    rgba[i + 2] = (byte)((x + y) & 0xFF);
                    rgba[i + 3] = (byte)(255 - (x ^ y) % 64);
                }
            }
        return rgba;
    }

    private static async Task<byte[]> DecodeAsync(byte[] png, int width, int height)
    {
        using var ms = new MemoryStream(png);
        using var source = await new PngDecoder().DecodeAsync(ms, new ImageDecodeOptions());
        Assert.AreEqual(width, source.Width);
        Assert.AreEqual(height, source.Height);
        using var frame = await source.GetFrameAsync(0);
        return frame.Pixels.Span[..(width * height * 4)].ToArray();
    }

    /// <summary>Inflates the single IDAT chunk and returns the filter type byte of every scanline.</summary>
    private static byte[] FilterTypes(byte[] png, int width, int height)
    {
        var idat = new MemoryStream();
        var pos = 8;
        while (pos < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos, 4));
            var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            if (type == "IDAT") idat.Write(png, pos + 8, length);
            pos += 12 + length;
        }
        idat.Position = 0;
        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress)) zlib.CopyTo(inflated);
        var raw = inflated.ToArray();
        var stride = width * 4 + 1;
        Assert.AreEqual(stride * height, raw.Length);
        var types = new byte[height];
        for (var y = 0; y < height; y++) types[y] = raw[y * stride];
        return types;
    }

    [TestMethod]
    public async Task EncodeRoundTripsThroughPngDecoderWithDefaultOptions()
    {
        var rgba = Pattern(37, 29);
        var png = PngEncoder.Encode(rgba, 37, 29);
        CollectionAssert.AreEqual(rgba, await DecodeAsync(png, 37, 29));
    }

    [TestMethod]
    public async Task EncodeRoundTripsWithNoFilterAndFastestCompression()
    {
        var rgba = Pattern(16, 40);
        var png = PngEncoder.Encode(rgba, 16, 40, new PngEncodeOptions { AdaptiveFilter = false, Compression = CompressionLevel.Fastest });
        CollectionAssert.AreEqual(rgba, await DecodeAsync(png, 16, 40));
        CollectionAssert.AreEqual(new byte[40], FilterTypes(png, 16, 40));
    }

    [TestMethod]
    public async Task EncodeAcceptsAPixelSurface()
    {
        using var surface = new PixelSurface(5, 3);
        for (var y = 0; y < 3; y++)
            for (var x = 0; x < 5; x++)
            {
                var row = surface.GetRow(y);
                row[x * 4] = (byte)(x * 50); row[x * 4 + 1] = (byte)(y * 90); row[x * 4 + 2] = 7; row[x * 4 + 3] = 200;
            }
        var png = PngEncoder.Encode(surface);
        CollectionAssert.AreEqual(surface.Pixels.Span.ToArray(), await DecodeAsync(png, 5, 3));
    }

    [TestMethod]
    public void AdaptiveFilteringUsesMoreThanOneFilterAndShrinksSmoothImages()
    {
        const int w = 64, h = 64;
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                rgba[i] = (byte)(x * 4); rgba[i + 1] = (byte)(y * 4); rgba[i + 2] = (byte)(x + y); rgba[i + 3] = 255;
            }
        var plain = PngEncoder.Encode(rgba, w, h, new PngEncodeOptions { AdaptiveFilter = false, Compression = CompressionLevel.Optimal });
        var adaptive = PngEncoder.Encode(rgba, w, h, new PngEncodeOptions { AdaptiveFilter = true, Compression = CompressionLevel.Optimal });
        Assert.IsLessThan(plain.Length, adaptive.Length);
        Assert.IsGreaterThan(0, FilterTypes(adaptive, w, h).Count(t => t != 0));

        var mixed = FilterTypes(PngEncoder.Encode(Pattern(48, 48), 48, 48), 48, 48);
        Assert.IsGreaterThan(1, mixed.Distinct().Count());
    }

    [TestMethod]
    public void EncodeRejectsALengthThatIsNotWidthTimesHeightTimesFour()
    {
        Assert.ThrowsExactly<ArgumentException>(() => PngEncoder.Encode(new byte[15], 2, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PngEncoder.Encode(new byte[17], 2, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PngEncoder.Encode(new byte[12], 2, 2, new PngEncodeOptions { AdaptiveFilter = false }));
    }

    [TestMethod]
    public void EncodeRejectsNonPositiveDimensions()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PngEncoder.Encode(ReadOnlySpan<byte>.Empty, 0, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PngEncoder.Encode(ReadOnlySpan<byte>.Empty, 1, 0));
        Assert.ThrowsExactly<ArgumentNullException>(() => PngEncoder.Encode((PixelSurface)null!));
    }
}
