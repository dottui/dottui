// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
[TestCategory("acceptance:image-resample-lanczos")]
public sealed class LanczosResampleTests
{
    private static byte[] Fill(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var i = (y * width + x) * 4;
                rgba[i] = r; rgba[i + 1] = g; rgba[i + 2] = b; rgba[i + 3] = a;
            }
        return rgba;
    }

    private static PixelSurface Lanczos(byte[] source, int sw, int sh, int dw, int dh)
    {
        var dest = new PixelSurface(dw, dh);
        RasterCanvas.Resample(source, sw, new Rect(0, 0, sw, sh), dest, new Rect(0, 0, dw, dh), ResampleFilter.Lanczos3);
        return dest;
    }

    [TestMethod]
    public void ConstantOpaqueImageStaysConstantWhenDownscaledAndUpscaled()
    {
        var source = Fill(16, 16, (_, _) => (200, 100, 50, 255));
        foreach (var (w, h) in new[] { (4, 4), (5, 7), (40, 33), (16, 16) })
        {
            using var result = Lanczos(source, 16, 16, w, h);
            var pixels = result.Pixels.Span;
            for (var i = 0; i < w * h; i++)
            {
                Assert.AreEqual(200, pixels[i * 4], $"R at {i} for {w}x{h}");
                Assert.AreEqual(100, pixels[i * 4 + 1], $"G at {i} for {w}x{h}");
                Assert.AreEqual(50, pixels[i * 4 + 2], $"B at {i} for {w}x{h}");
                Assert.AreEqual(255, pixels[i * 4 + 3], $"A at {i} for {w}x{h}");
            }
        }
    }

    [TestMethod]
    public void ConstantTranslucentImageKeepsItsColourAndAlpha()
    {
        var source = Fill(12, 12, (_, _) => (30, 220, 140, 128));
        using var result = Lanczos(source, 12, 12, 3, 3);
        var pixels = result.Pixels.Span;
        for (var i = 0; i < 9; i++)
        {
            Assert.AreEqual(30, pixels[i * 4]);
            Assert.AreEqual(220, pixels[i * 4 + 1]);
            Assert.AreEqual(140, pixels[i * 4 + 2]);
            Assert.AreEqual(128, pixels[i * 4 + 3]);
        }
    }

    [TestMethod]
    public void HardBlackWhiteEdgeDownscaledFourTimesIsMonotonicAcrossTheEdgeAndClamped()
    {
        // 64x8 source: columns 0..31 black, 32..63 white; 4x downscale to 16x2 puts the edge at output x = 8.
        var source = Fill(64, 8, (x, _) => x < 32 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255));
        using var result = Lanczos(source, 64, 8, 16, 2);
        for (var y = 0; y < 2; y++)
        {
            var row = result.GetRow(y).ToArray();
            int Value(int x) => row[x * 4];

            // Pixels 3.5 output pixels or more from the edge lie outside the kernel: exactly flat.
            for (var x = 0; x <= 4; x++) Assert.AreEqual(0, Value(x), $"dark plateau x={x}");
            for (var x = 11; x < 16; x++) Assert.AreEqual(255, Value(x), $"light plateau x={x}");

            // Across the edge itself (pixels within 1.5 output pixels of it) the response rises monotonically.
            // Farther out the filter's genuine sidelobes ring by a few levels; they are clamped, never wrapped.
            for (var x = 6; x < 9; x++) Assert.IsLessThanOrEqualTo(Value(x + 1), Value(x), $"monotonic at x={x}");
            Assert.IsLessThanOrEqualTo(12, Value(5), "first sidelobe stays dark");
            Assert.IsGreaterThanOrEqualTo(243, Value(10), "first sidelobe stays light");
            Assert.IsGreaterThan(Value(7), Value(8), "the edge pixels straddle the step");

            // Grey channels agree and alpha stays opaque.
            for (var x = 0; x < 16; x++)
            {
                Assert.AreEqual(row[x * 4], row[x * 4 + 1]);
                Assert.AreEqual(row[x * 4], row[x * 4 + 2]);
                Assert.AreEqual(255, row[x * 4 + 3]);
            }
        }
    }

    [TestMethod]
    public void TwoTimesUpscaleOfAOnePixelCheckerStaysInsideTheSourceRange()
    {
        var source = Fill(8, 8, (x, y) => ((x + y) % 2 == 0) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255));
        using var result = Lanczos(source, 8, 8, 16, 16);
        for (var dy = 0; dy < 16; dy++)
        {
            var row = result.GetRow(dy);
            for (var dx = 0; dx < 16; dx++)
            {
                // The source pixel nearest to this output pixel's centre decides which half of the range it lands in.
                var nx = Math.Clamp((int)Math.Round(dx / 2.0 - 0.25), 0, 7);
                var ny = Math.Clamp((int)Math.Round(dy / 2.0 - 0.25), 0, 7);
                var bright = (nx + ny) % 2 == 0;
                var v = row[dx * 4];
                Assert.AreEqual(255, row[dx * 4 + 3]);
                if (bright) Assert.IsGreaterThanOrEqualTo(128, (int)v, $"bright at {dx},{dy}");
                else Assert.IsLessThanOrEqualTo(127, (int)v, $"dark at {dx},{dy}");
            }
        }
    }

    [TestMethod]
    public void TransparentTexelsDoNotTintOpaqueNeighbours()
    {
        // Left half opaque red; right half fully transparent with a bright green RGB that must not bleed.
        var source = Fill(32, 8, (x, _) => x < 16 ? ((byte)255, (byte)0, (byte)0, (byte)255) : ((byte)0, (byte)255, (byte)0, (byte)0));
        using var result = Lanczos(source, 32, 8, 8, 2);
        var row = result.GetRow(0);
        var sawPartialAlpha = false;
        for (var x = 0; x < 8; x++)
        {
            var a = row[x * 4 + 3];
            if (a == 0) continue;
            if (a < 255) sawPartialAlpha = true;
            Assert.AreEqual(0, row[x * 4 + 1], $"green bled into x={x}");
            Assert.AreEqual(255, row[x * 4], $"red at x={x}");
        }
        Assert.IsTrue(sawPartialAlpha, "the edge should produce partial alpha");
        Assert.AreEqual(255, row[3]);
        Assert.AreEqual(0, row[7 * 4 + 3]);
    }

    [TestMethod]
    public void ResampleWritesOnlyTheDestinationRectangleFromTheSourceRectangle()
    {
        // 8x8 source: left 4 columns red, right 4 columns blue. Resample the right half into a 2x2 hole of a 6x6 surface.
        var source = Fill(8, 8, (x, _) => x < 4 ? ((byte)255, (byte)0, (byte)0, (byte)255) : ((byte)0, (byte)0, (byte)255, (byte)255));
        using var dest = new PixelSurface(6, 6);
        dest.Clear(9, 9, 9, 9);
        RasterCanvas.Resample(source, 8, new Rect(4, 0, 4, 8), dest, new Rect(2, 2, 2, 2), ResampleFilter.Lanczos3);
        for (var y = 0; y < 6; y++)
            for (var x = 0; x < 6; x++)
            {
                var p = dest.GetRow(y).Slice(x * 4, 4);
                if (x is 2 or 3 && y is 2 or 3) CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255 }, p.ToArray(), $"inside {x},{y}");
                else CollectionAssert.AreEqual(new byte[] { 9, 9, 9, 9 }, p.ToArray(), $"outside {x},{y}");
            }
    }
}
