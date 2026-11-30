// SPDX-License-Identifier: MIT

namespace DotTui.Graphics;

/// <summary>
/// Separable two-pass Lanczos resampling (a = 3) of straight-alpha RGBA8 rasters. Colour is filtered
/// premultiplied by alpha and unpremultiplied afterwards, so transparent texels never tint their
/// neighbours. The kernel support grows with the downscale factor (a box of source pixels contributes to
/// each output pixel), weights are normalised to 1 per output coordinate, and each channel is rounded and
/// clamped to 0-255.
/// </summary>
internal static class Lanczos
{
    private const int Lobes = 3;

    /// <summary>The source taps contributing to every output coordinate along one axis.</summary>
    private readonly record struct Contributions(int[] Start, int[] Count, int[] Offset, float[] Weights, int MaxTaps);

    public static void Resample(ReadOnlySpan<byte> source, int sourceStrideWidth, Rect srcRect, PixelSurface dest, Rect dstRect)
    {
        if (dstRect.Width <= 0 || dstRect.Height <= 0 || srcRect.Width <= 0 || srcRect.Height <= 0) return;

        var horizontal = BuildContributions(srcRect.Width, dstRect.Width);
        var vertical = BuildContributions(srcRect.Height, dstRect.Height);
        var sourceStrideBytes = sourceStrideWidth * 4;
        var rowFloats = dstRect.Width * 4;

        // Horizontally filtered source rows (premultiplied colour, then alpha) live in a ring sized for the
        // widest vertical window; destination rows advance monotonically so each source row is filtered once.
        var ring = new float[vertical.MaxTaps][];
        var ringRow = new int[vertical.MaxTaps];
        for (var i = 0; i < ring.Length; i++) { ring[i] = new float[rowFloats]; ringRow[i] = -1; }

        for (var dy = 0; dy < dstRect.Height; dy++)
        {
            var first = vertical.Start[dy];
            var count = vertical.Count[dy];
            var weightsOffset = vertical.Offset[dy];
            for (var j = 0; j < count; j++)
            {
                var sourceRow = first + j;
                var slot = sourceRow % ring.Length;
                if (ringRow[slot] == sourceRow) continue;
                FilterRow(source.Slice((srcRect.Y + sourceRow) * sourceStrideBytes + srcRect.X * 4, srcRect.Width * 4), horizontal, ring[slot]);
                ringRow[slot] = sourceRow;
            }

            var destRow = dest.GetRow(dstRect.Y + dy).Slice(dstRect.X * 4, rowFloats);
            for (var dx = 0; dx < dstRect.Width; dx++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (var j = 0; j < count; j++)
                {
                    var w = vertical.Weights[weightsOffset + j];
                    var line = ring[(first + j) % ring.Length];
                    var i = dx * 4;
                    r += line[i] * w; g += line[i + 1] * w; b += line[i + 2] * w; a += line[i + 3] * w;
                }
                WritePixel(destRow.Slice(dx * 4, 4), r, g, b, a);
            }
        }
    }

    private static void FilterRow(ReadOnlySpan<byte> row, Contributions horizontal, float[] output)
    {
        for (var dx = 0; dx < horizontal.Start.Length; dx++)
        {
            var start = horizontal.Start[dx];
            var count = horizontal.Count[dx];
            var offset = horizontal.Offset[dx];
            float r = 0, g = 0, b = 0, a = 0;
            for (var j = 0; j < count; j++)
            {
                var w = horizontal.Weights[offset + j];
                var p = (start + j) * 4;
                var alpha = row[p + 3];
                var scaled = w * (alpha / 255f);
                r += row[p] * scaled; g += row[p + 1] * scaled; b += row[p + 2] * scaled; a += alpha * w;
            }
            var o = dx * 4;
            output[o] = r; output[o + 1] = g; output[o + 2] = b; output[o + 3] = a;
        }
    }

    private static void WritePixel(Span<byte> pixel, float r, float g, float b, float a)
    {
        var alpha = Math.Clamp(a, 0f, 255f);
        var alphaByte = (byte)MathF.Round(alpha);
        if (alphaByte == 0)
        {
            pixel[0] = 0; pixel[1] = 0; pixel[2] = 0; pixel[3] = 0;
            return;
        }
        var unpremultiply = 255f / alpha;
        pixel[0] = ToByte(r * unpremultiply);
        pixel[1] = ToByte(g * unpremultiply);
        pixel[2] = ToByte(b * unpremultiply);
        pixel[3] = alphaByte;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    private static Contributions BuildContributions(int sourceSize, int destSize)
    {
        var scale = (double)sourceSize / destSize;
        var filterScale = Math.Max(1.0, scale);
        var support = Lobes * filterScale;
        var maxTaps = (int)Math.Ceiling(support * 2) + 2;

        var start = new int[destSize];
        var count = new int[destSize];
        var offset = new int[destSize];
        var weights = new float[(long)destSize * maxTaps];
        var used = 0;
        var widest = 1;

        for (var d = 0; d < destSize; d++)
        {
            // Source pixel i has its centre at i + 0.5; it contributes when it lies inside the kernel support.
            var centre = (d + 0.5) * scale;
            var lo = Math.Max(0, (int)Math.Ceiling(centre - support - 0.5));
            var hi = Math.Min(sourceSize - 1, (int)Math.Floor(centre + support - 0.5));
            if (hi < lo) { lo = hi = Math.Clamp((int)Math.Floor(centre), 0, sourceSize - 1); }

            var sum = 0.0;
            offset[d] = used;
            start[d] = lo;
            count[d] = hi - lo + 1;
            for (var i = lo; i <= hi; i++)
            {
                var w = Kernel((i + 0.5 - centre) / filterScale);
                weights[used + i - lo] = (float)w;
                sum += w;
            }
            if (Math.Abs(sum) < 1e-12)
            {
                // Degenerate window (every tap on a kernel zero): fall back to the nearest source pixel.
                var nearest = Math.Clamp((int)Math.Floor(centre), lo, hi);
                for (var i = lo; i <= hi; i++) weights[used + i - lo] = i == nearest ? 1f : 0f;
            }
            else
            {
                for (var i = lo; i <= hi; i++) weights[used + i - lo] = (float)(weights[used + i - lo] / sum);
            }
            used += count[d];
            widest = Math.Max(widest, count[d]);
        }

        return new Contributions(start, count, offset, weights, widest);
    }

    private static double Kernel(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9) return 1.0;
        if (x >= Lobes) return 0.0;
        var px = Math.PI * x;
        return Lobes * Math.Sin(px) * Math.Sin(px / Lobes) / (px * px);
    }
}
