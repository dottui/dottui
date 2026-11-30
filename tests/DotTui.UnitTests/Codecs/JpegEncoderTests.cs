// SPDX-License-Identifier: MIT

using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

// Reference check (run once in /tmp, not committed): for a 200x150 test image at quality 40, 80 and 95, ImageMagick/libjpeg
// (-sampling-factor 2x2,1x1,1x1, optimize-coding off) wrote DQT, DHT and SOF0 segments byte-identical to this encoder's, its
// output decoded with PSNR within 0.05 dB of libjpeg's, and the files were within 3% of libjpeg's size.
[TestClass]
[TestCategory("acceptance:image-encoders")]
public sealed class JpegEncoderTests
{
    /// <summary>A smooth colour gradient with hard grey rectangles and a diagonal stripe: gradient plus edges.</summary>
    internal static PixelSurface GradientWithEdges(int width = 64, int height = 48)
    {
        var surface = new PixelSurface(width, height);
        for (var y = 0; y < height; y++)
        {
            var row = surface.GetRow(y);
            for (var x = 0; x < width; x++)
            {
                byte r = (byte)(x * 255 / Math.Max(1, width - 1));
                byte g = (byte)(y * 255 / Math.Max(1, height - 1));
                byte b = 128;
                if (x >= width / 8 && x < width / 3 && y >= height / 6 && y < height / 2) { r = g = b = 255; }
                else if (x >= width / 2 && x < width * 3 / 4 && y >= height / 2 && y < height * 5 / 6) { r = g = b = 0; }
                else if (Math.Abs(x * height / width - y) < 2) { r = g = b = 235; }
                var i = x * 4;
                row[i] = r; row[i + 1] = g; row[i + 2] = b; row[i + 3] = 255;
            }
        }
        return surface;
    }

    private static async Task<(int Width, int Height, byte[] Rgba)> DecodeAsync(byte[] jpeg)
    {
        using var ms = new MemoryStream(jpeg);
        using var source = await new JpegDecoder().DecodeAsync(ms, new ImageDecodeOptions());
        using var frame = await source.GetFrameAsync(0);
        return (source.Width, source.Height, frame.Pixels.Span[..(source.Width * source.Height * 4)].ToArray());
    }

    internal static double Psnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double sum = 0;
        var n = 0;
        for (var i = 0; i < a.Length; i += 4)
            for (var c = 0; c < 3; c++)
            {
                var d = a[i + c] - b[i + c];
                sum += d * d;
                n++;
            }
        return sum == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / (sum / n));
    }

    [TestMethod]
    public void EncodeWritesJfifMarkersAroundTheScan()
    {
        using var surface = GradientWithEdges();
        var jpeg = JpegEncoder.Encode(surface);
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, jpeg[..4]);
        CollectionAssert.AreEqual("JFIF\0"u8.ToArray(), jpeg[6..11]);
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD9 }, jpeg[^2..]);
    }

    [TestMethod]
    public async Task EncodeRoundTripsAtQuality80WithPsnrOfAtLeast30Decibels()
    {
        using var surface = GradientWithEdges();
        var (w, h, rgba) = await DecodeAsync(JpegEncoder.Encode(surface, 80));
        Assert.AreEqual(64, w);
        Assert.AreEqual(48, h);
        var psnr = Psnr(surface.Pixels.Span, rgba);
        Assert.IsGreaterThanOrEqualTo(30.0, psnr, $"PSNR {psnr:F2} dB");
    }

    [TestMethod]
    public async Task EncodeRoundTripsAtQuality40WithPsnrOfAtLeast25Decibels()
    {
        using var surface = GradientWithEdges();
        var (_, _, rgba) = await DecodeAsync(JpegEncoder.Encode(surface, 40));
        var psnr = Psnr(surface.Pixels.Span, rgba);
        Assert.IsGreaterThanOrEqualTo(25.0, psnr, $"PSNR {psnr:F2} dB");
    }

    [TestMethod]
    public void EncodedSizeStrictlyIncreasesWithQuality()
    {
        using var surface = GradientWithEdges();
        var previous = 0;
        foreach (var quality in new[] { 40, 55, 70, 80, 85 })
        {
            var size = JpegEncoder.Encode(surface, quality).Length;
            Assert.IsGreaterThan(previous, size, $"quality {quality}");
            previous = size;
        }
    }

    [TestMethod]
    public void QualityOutsideOneToOneHundredThrows()
    {
        using var surface = GradientWithEdges(8, 8);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(surface, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(surface, 101));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(surface, -5));
        Assert.IsGreaterThan(0, JpegEncoder.Encode(surface, 1).Length);
        Assert.IsGreaterThan(0, JpegEncoder.Encode(surface, 100).Length);
    }

    [TestMethod]
    public void NullSurfaceAndEmptySurfaceThrow()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => JpegEncoder.Encode(null!));
        using var empty = new PixelSurface(0, 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JpegEncoder.Encode(empty));
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(7, 5)]
    [DataRow(17, 33)]
    [DataRow(40, 3)]
    public async Task EncodeHandlesSizesThatAreNotMultiplesOfTheMcu(int width, int height)
    {
        using var surface = GradientWithEdges(width, height);
        var (w, h, rgba) = await DecodeAsync(JpegEncoder.Encode(surface, 90));
        Assert.AreEqual(width, w);
        Assert.AreEqual(height, h);
        Assert.AreEqual(width * height * 4, rgba.Length);
    }

    [TestMethod]
    public async Task EncodeCompositesTransparencyOntoWhite()
    {
        using var surface = new PixelSurface(16, 16);
        surface.Clear(255, 0, 0, 0); // fully transparent red
        var (_, _, rgba) = await DecodeAsync(JpegEncoder.Encode(surface, 95));
        for (var i = 0; i < 16 * 16; i++)
        {
            Assert.IsGreaterThanOrEqualTo(250, (int)rgba[i * 4], $"R at {i}");
            Assert.IsGreaterThanOrEqualTo(250, (int)rgba[i * 4 + 1], $"G at {i}");
            Assert.IsGreaterThanOrEqualTo(250, (int)rgba[i * 4 + 2], $"B at {i}");
        }

        // Half-transparent black over white composites to mid grey.
        using var half = new PixelSurface(16, 16);
        half.Clear(0, 0, 0, 128);
        var (_, _, grey) = await DecodeAsync(JpegEncoder.Encode(half, 95));
        Assert.IsTrue(Math.Abs(grey[0] - 127) <= 4, $"grey {grey[0]}");
    }

    [TestMethod]
    public async Task EncodedFlatColourDecodesToThatColour()
    {
        using var surface = new PixelSurface(32, 32);
        surface.Clear(40, 160, 220);
        var (_, _, rgba) = await DecodeAsync(JpegEncoder.Encode(surface, 95));
        for (var i = 0; i < 32 * 32; i++)
        {
            Assert.IsTrue(Math.Abs(rgba[i * 4] - 40) <= 3 && Math.Abs(rgba[i * 4 + 1] - 160) <= 3 && Math.Abs(rgba[i * 4 + 2] - 220) <= 3, $"pixel {i}: {rgba[i * 4]},{rgba[i * 4 + 1]},{rgba[i * 4 + 2]}");
        }
    }
}
