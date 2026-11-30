// SPDX-License-Identifier: MIT

using System.Collections.Generic;
using System;
using DotTui;
using DotTui.Styling;

namespace DotTui.Graphics.Presenters;

/// <summary>Rendering strategy for <see cref="BlocksPresenter"/>. <see cref="Auto"/> resolves to
/// <see cref="Quadrant"/> whenever color is available, and resolves to <see cref="Monochrome"/>
/// automatically whenever the resolved <see cref="ColorMode"/> is <see cref="ColorMode.None"/> -
/// regardless of the explicitly requested mode, since a terminal that cannot paint color cannot
/// honor a two-colored Half/Quadrant cell at all.</summary>
public enum BlocksMode
{
    /// <summary>Resolves to <see cref="Quadrant"/> when color is available, otherwise <see cref="Monochrome"/>.</summary>
    Auto,
    /// <summary>Two vertically-stacked half-block glyphs per cell, each independently colored.</summary>
    HalfBlock,
    /// <summary>Four quadrant glyphs per cell (2x2), each independently colored.</summary>
    Quadrant,
    /// <summary>A single density glyph per cell, using only the default foreground/background colors.</summary>
    Monochrome,
    /// <summary>Six sextant sub-cells per cell (2x3), two colours per cell. Requires a font with Unicode 13 "Symbols for Legacy Computing"; opt-in only.</summary>
    Sextant,
    /// <summary>Eight octant sub-cells per cell (2x4), two colours per cell. Requires a font with Unicode 16 octants (U+1CD00-U+1CDE5); opt-in only.</summary>
    Octant,
    /// <summary>Eight braille dots per cell (2x4); dots take the foreground colour and gaps the background. Widely supported fonts; dotted rather than solid appearance; opt-in only.</summary>
    Braille
}

/// <summary>Universal cell-fallback image presenter: downsamples a <see cref="PixelLease"/>'s RGBA8
/// straight-alpha raster directly into styled terminal cells via <see cref="FrameLayerContext.PaintFallback"/>.
/// Unlike the pixel-protocol presenters (Kitty/Sixel/iTerm2) this never emits raw escape sequences to the
/// transport and requires no capability negotiation - it is always available and is the fallback of last
/// resort (registered under <see cref="PresenterId"/>, a child of the generic "dot-tui.images" namespace
/// every <see cref="PixelLease"/> reports as its own <see cref="IFrameLayer.PresenterId"/>).
///
/// <para>Implements <see cref="ICellFallbackPresenter"/>: since it renders any submitted layer purely as
/// cells regardless of the layer's own <see cref="IFrameLayer.PresenterId"/>, it is the presenter a
/// <see cref="TerminalSession"/> frame transaction routes an overlapping cross-protocol layer group to
/// (see <see cref="TerminalSession.RegisterPresenter"/>) - registering this presenter is how an
/// application guarantees an overlapping image always renders as something rather than nothing.</para>
///
/// <para>Sampling: each target cell covers the slice of the lease's raster that the cell's position maps to,
/// using the lease's own <see cref="PixelLease.PixelWidth"/>/<see cref="PixelLease.PixelHeight"/>, so the
/// presenter never needs to know the cell size the producer rendered at. A raster that does not divide evenly
/// into the cell grid (or is smaller than it) is still sampled correctly, with every cell covering at least one
/// pixel. Pixels are averaged in linear light (alpha-weighted); sub-pixels with under 50% coverage render as the
/// terminal default background, and fully transparent cells are left unpainted.</para></summary>
///
public sealed class BlocksPresenter : ICellFallbackPresenter
{
    /// <summary>This presenter's registration id: <c>"dot-tui.images.blocks"</c>.</summary>
    public const string PresenterId = "dot-tui.images.blocks";
    /// <inheritdoc/>
    public string Id => PresenterId;

    private readonly BlocksMode _mode;
    private readonly Func<ColorMode> _colorMode;
    private readonly Func<TerminalCapabilities>? _capabilities;

    /// <param name="mode">Requested rendering strategy. Overridden to <see cref="BlocksMode.Monochrome"/>
    /// whenever the resolved color mode is <see cref="ColorMode.None"/>.</param>
    /// <param name="colorMode">Resolves the terminal's negotiated color depth. Defaults to always reporting
    /// <see cref="ColorMode.TrueColor"/>. A returned <see cref="ColorMode.Auto"/> is further resolved via
    /// <paramref name="capabilities"/>'s <see cref="TerminalCapabilities.TrueColor"/> field.</param>
    /// <param name="capabilities">Optional live terminal capability snapshot, consulted for
    /// <see cref="TerminalCapabilities.TrueColor"/> when <paramref name="colorMode"/> reports <see cref="ColorMode.Auto"/>.</param>
    public BlocksPresenter(BlocksMode mode = BlocksMode.Auto, Func<ColorMode>? colorMode = null, Func<TerminalCapabilities>? capabilities = null)
    {
        _mode = mode;
        _colorMode = colorMode ?? (() => ColorMode.TrueColor);
        _capabilities = capabilities;
    }

    /// <summary>Downsamples every <see cref="PixelLease"/> in <paramref name="layers"/> directly into
    /// styled fallback cells via <see cref="FrameLayerContext.PaintFallback"/>.</summary>
    public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers)
    {
        var colorMode = ResolveColorMode();
        var mode = colorMode == ColorMode.None ? BlocksMode.Monochrome : _mode == BlocksMode.Auto ? BlocksMode.Quadrant : _mode;
        foreach (var layer in layers)
        {
            if (layer is PixelLease lease) RenderLease(context, lease, mode, colorMode);
        }
    }

    /// <inheritdoc/>
    public void Commit() { }
    /// <inheritdoc/>
    public void Invalidate() { }
    /// <inheritdoc/>
    public void Dispose() { }

    private ColorMode ResolveColorMode()
    {
        var configured = _colorMode();
        if (configured != ColorMode.Auto) return configured;
        var caps = _capabilities?.Invoke();
        return caps?.TrueColor switch
        {
            CapabilityState.Supported => ColorMode.TrueColor,
            CapabilityState.Unsupported => ColorMode.Ansi256,
            _ => ColorMode.TrueColor,
        };
    }

    private static void RenderLease(scoped FrameLayerContext context, PixelLease lease, BlocksMode mode, ColorMode colorMode)
    {
        var leaseArea = lease.Area;
        if (leaseArea.Width <= 0 || leaseArea.Height <= 0) return;
        var area = leaseArea.Intersect(context.Area);
        if (area.IsEmpty) return;

        var pixels = lease.Pixels.Span;
        var rasterWidth = lease.PixelWidth;
        var rasterHeight = lease.PixelHeight;
        for (var cy = area.Y; cy < area.Bottom; cy++)
        {
            var (py, cellPixelHeight) = CellSpan(cy - leaseArea.Y, leaseArea.Height, rasterHeight);
            for (var cx = area.X; cx < area.Right; cx++)
            {
                var (px, cellPixelWidth) = CellSpan(cx - leaseArea.X, leaseArea.Width, rasterWidth);
                if (TryRenderCell(pixels, rasterWidth, px, py, cellPixelWidth, cellPixelHeight, mode, colorMode, cx, cy, out var glyph, out var style))
                    context.PaintFallback(new Rect(cx, cy, 1, 1), new StyledText(glyph, style));
            }
        }
    }

    /// <summary>The pixel range [start, start + length) that cell <paramref name="index"/> of <paramref name="cells"/>
    /// covers along a <paramref name="pixels"/>-long raster axis: proportional, at least one pixel, never past the end.</summary>
    private static (int Start, int Length) CellSpan(int index, int cells, int pixels)
    {
        var start = Math.Min(pixels - 1, (int)((long)index * pixels / cells));
        var end = Math.Max(start + 1, (int)((long)(index + 1) * pixels / cells));
        return (start, Math.Min(end, pixels) - start);
    }

    private static (int Cols, int Rows) Grid(BlocksMode mode) => mode switch
    {
        BlocksMode.HalfBlock => (1, 2),
        BlocksMode.Quadrant => (2, 2),
        BlocksMode.Sextant => (2, 3),
        BlocksMode.Octant or BlocksMode.Braille => (2, 4),
        _ => (1, 1),
    };

    private static string[] GlyphTable(BlocksMode mode) => mode switch
    {
        BlocksMode.HalfBlock => HalfBlockGlyphs,
        BlocksMode.Sextant => SextantGlyphs,
        BlocksMode.Octant => OctantGlyphs,
        BlocksMode.Braille => BrailleGlyphs,
        _ => QuadrantGlyphs,
    };

    // Bit index is row * 2 + col. Masks 0, 21 (left column), 42 (right column) and 63 reuse Block Elements glyphs;
    // the remaining 60 are U+1FB00..U+1FB3B in mask order.
    private static readonly string[] SextantGlyphs = BuildSextantGlyphs();

    private static string[] BuildSextantGlyphs()
    {
        var table = new string[64];
        for (var m = 0; m < 64; m++)
        {
            table[m] = m switch
            {
                0 => " ",
                21 => "\u258C",
                42 => "\u2590",
                63 => "\u2588",
                _ => char.ConvertFromUtf32(0x1FB00 + m - 1 - (m > 21 ? 1 : 0) - (m > 42 ? 1 : 0)),
            };
        }
        return table;
    }

    // Bit index is row * 2 + col. Exceptions reuse older glyphs (Block Elements, Legacy Computing); every other
    // mask takes consecutive code points from U+1CD00 in ascending mask order (230 glyphs, U+1CD00..U+1CDE5).
    private static readonly string[] OctantGlyphs = BuildOctantGlyphs();

    private static string[] BuildOctantGlyphs()
    {
        var exceptions = new Dictionary<int, int>
        {
            [0] = 0x20,
            [1] = 0x1CEA8,
            [2] = 0x1CEAB,
            [3] = 0x1FB82,
            [5] = 0x2598,
            [10] = 0x259D,
            [15] = 0x2580,
            [20] = 0x1FBE6,
            [40] = 0x1FBE7,
            [63] = 0x1FB85,
            [64] = 0x1CEA3,
            [80] = 0x2596,
            [85] = 0x258C,
            [90] = 0x259E,
            [95] = 0x259B,
            [128] = 0x1CEA0,
            [160] = 0x2597,
            [165] = 0x259A,
            [170] = 0x2590,
            [175] = 0x259C,
            [192] = 0x2582,
            [240] = 0x2584,
            [245] = 0x2599,
            [250] = 0x259F,
            [252] = 0x2586,
            [255] = 0x2588,
        };
        var table = new string[256];
        var rank = 0;
        for (var m = 0; m < 256; m++)
            table[m] = char.ConvertFromUtf32(exceptions.TryGetValue(m, out var cp) ? cp : 0x1CD00 + rank++);
        return table;
    }

    // Braille dot bit for sub-pixel bit b (row = b / 2, col = b % 2).
    private static readonly int[] BrailleDotBits = [0, 3, 1, 4, 2, 5, 6, 7];
    private static readonly string[] BrailleGlyphs = BuildBrailleGlyphs();

    private static string[] BuildBrailleGlyphs()
    {
        var table = new string[256];
        for (var m = 0; m < 256; m++)
        {
            var dots = 0;
            for (var b = 0; b < 8; b++)
                if ((m >> b & 1) != 0) dots |= 1 << BrailleDotBits[b];
            table[m] = char.ConvertFromUtf32(0x2800 + dots);
        }
        return table;
    }

    private const double OpacityThreshold = 0.5;

    private static readonly double[] SrgbToLinear = BuildSrgbToLinear();

    private static double[] BuildSrgbToLinear()
    {
        var table = new double[256];
        for (var v = 0; v < 256; v++)
        {
            var c = v / 255.0;
            table[v] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return table;
    }

    private static byte LinearToSrgb(double l)
    {
        l = Math.Clamp(l, 0.0, 1.0);
        var c = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Floor(c * 255 + 0.5), 0, 255);
    }

    /// <summary>Alpha-weighted linear-light mean colour of a pixel block, plus its mean alpha (coverage).</summary>
    private static (double R, double G, double B, double Coverage) SampleBlock(ReadOnlySpan<byte> pixels, int rasterWidth, int x0, int y0, int width, int height)
    {
        double r = 0, g = 0, b = 0, sumA = 0; var count = 0;
        for (var y = y0; y < y0 + height; y++)
        {
            var rowBase = y * rasterWidth;
            for (var x = x0; x < x0 + width; x++)
            {
                var i = (rowBase + x) * 4;
                var a = pixels[i + 3] / 255.0;
                r += SrgbToLinear[pixels[i]] * a; g += SrgbToLinear[pixels[i + 1]] * a; b += SrgbToLinear[pixels[i + 2]] * a;
                sumA += a;
                count++;
            }
        }
        return sumA > 0 ? (r / sumA, g / sumA, b / sumA, sumA / count) : (0, 0, 0, 0);
    }

    private static double Luminance((byte R, byte G, byte B) c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static readonly string[] HalfBlockGlyphs = [" ", "\u2580", "\u2584", "\u2588"];

    // Indexed by a 4-bit mask (bit0=TL, bit1=TR, bit2=BL, bit3=BR) of which quadrants are foreground-colored.
    private static readonly string[] QuadrantGlyphs =
    [
        " ", "\u2598", "\u259D", "\u2580",
        "\u2596", "\u258C", "\u259E", "\u259B",
        "\u2597", "\u259A", "\u2590", "\u259C",
        "\u2584", "\u2599", "\u259F", "\u2588",
    ];

    /// <summary>Linear-light mean of the samples (3 doubles per sub-pixel) selected by <paramref name="mask"/>, sRGB-encoded.</summary>
    private static (byte R, byte G, byte B) MeanColour(ReadOnlySpan<double> linear, int n, int mask)
    {
        double r = 0, g = 0, b = 0; var count = 0;
        for (var i = 0; i < n; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            r += linear[i * 3]; g += linear[i * 3 + 1]; b += linear[i * 3 + 2]; count++;
        }
        return count == 0 ? ((byte)0, (byte)0, (byte)0) : (LinearToSrgb(r / count), LinearToSrgb(g / count), LinearToSrgb(b / count));
    }

    /// <summary>Sum of squared distances of the samples to their group means for the partition <paramref name="mask"/> / complement.</summary>
    private static double PartitionError(ReadOnlySpan<double> e, int n, int mask)
    {
        Span<double> sum = stackalloc double[6];
        Span<double> sq = stackalloc double[2];
        Span<int> cnt = stackalloc int[2];
        for (var i = 0; i < n; i++)
        {
            var g = (mask >> i & 1) == 0 ? 1 : 0;
            var r = e[i * 3]; var gg = e[i * 3 + 1]; var b = e[i * 3 + 2];
            sum[g * 3] += r; sum[g * 3 + 1] += gg; sum[g * 3 + 2] += b;
            sq[g] += r * r + gg * gg + b * b;
            cnt[g]++;
        }
        var error = 0.0;
        for (var g = 0; g < 2; g++)
        {
            if (cnt[g] == 0) continue;
            error += sq[g] - (sum[g * 3] * sum[g * 3] + sum[g * 3 + 1] * sum[g * 3 + 1] + sum[g * 3 + 2] * sum[g * 3 + 2]) / cnt[g];
        }
        return error;
    }

    private static bool TryRenderCell(ReadOnlySpan<byte> pixels, int rasterWidth, int px, int py, int cellW, int cellH, BlocksMode mode, ColorMode colorMode, int cellX, int cellY, out string glyph, out Style style)
    {
        glyph = " ";
        style = Style.Default;
        if (mode == BlocksMode.Monochrome)
        {
            var s = SampleBlock(pixels, rasterWidth, px, py, cellW, cellH);
            if (s.Coverage < OpacityThreshold) return false;
            var level = Math.Clamp((int)Math.Round(Luminance((LinearToSrgb(s.R), LinearToSrgb(s.G), LinearToSrgb(s.B))) * 4), 0, 4);
            glyph = DensityGlyphs[level];
            style = new Style(Color.Default, Color.Default);
            return true;
        }

        var (cols, rows) = Grid(mode);
        var n = cols * rows;
        var full = (1 << n) - 1;
        Span<double> lin = stackalloc double[n * 3];
        Span<double> e = stackalloc double[n * 3];
        var opaque = 0;
        for (var sy = 0; sy < rows; sy++)
        {
            var (y0, h) = CellSpan(sy, rows, cellH);
            for (var sx = 0; sx < cols; sx++)
            {
                var (x0, w) = CellSpan(sx, cols, cellW);
                var c = SampleBlock(pixels, rasterWidth, px + x0, py + y0, w, h);
                var bit = sy * cols + sx;
                var k = bit * 3;
                lin[k] = c.R; lin[k + 1] = c.G; lin[k + 2] = c.B;
                e[k] = LinearToSrgb(c.R); e[k + 1] = LinearToSrgb(c.G); e[k + 2] = LinearToSrgb(c.B);
                if (c.Coverage >= OpacityThreshold) opaque |= 1 << bit;
            }
        }

        if (opaque == 0) return false;
        var table = GlyphTable(mode);
        if (opaque != full)
        {
            var only = MeanColour(lin, n, opaque);
            glyph = table[opaque];
            style = new Style(QuantizeDithered(colorMode, only, cellX, cellY), Color.Default);
            return true;
        }

        var best = PartitionError(e, n, full);
        var m = full;
        for (var cand = 1; cand < full; cand += 2)
        {
            var error = PartitionError(e, n, cand);
            if (error < best - 1e-9) { best = error; m = cand; }
        }

        var fgBytes = MeanColour(lin, n, m);
        if (m == full)
        {
            glyph = table[full];
            style = new Style(QuantizeDithered(colorMode, fgBytes, cellX, cellY), QuantizeDithered(colorMode, fgBytes, cellX + 2, cellY + 2));
            return true;
        }
        var bgBytes = MeanColour(lin, n, full ^ m);
        if (Luminance(bgBytes) > Luminance(fgBytes))
        {
            (fgBytes, bgBytes) = (bgBytes, fgBytes);
            m = full ^ m;
        }
        glyph = table[m];
        style = new Style(QuantizeDithered(colorMode, fgBytes, cellX, cellY), QuantizeDithered(colorMode, bgBytes, cellX + 2, cellY + 2));
        return true;
    }

    private static readonly int[] Bayer4 = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    /// <summary>Quantises <paramref name="c"/> after adding a 4x4 Bayer offset keyed by absolute cell position, so
    /// low-colour palettes approximate in-between tones deterministically (stable frame to frame). TrueColor and
    /// None are not dithered.</summary>
    private static Color QuantizeDithered(ColorMode mode, (byte R, byte G, byte B) c, int x, int y)
    {
        double spread = mode switch { ColorMode.Ansi256 => 40, ColorMode.Ansi16 => 85, _ => 0 };
        if (spread == 0) return ColorQuantizer.QuantizeRgb(mode, c.R, c.G, c.B);
        var t = (Bayer4[(y & 3) * 4 + (x & 3)] + 0.5) / 16.0 - 0.5;
        var offset = t * spread;
        return ColorQuantizer.QuantizeRgb(mode, Offset(c.R, offset), Offset(c.G, offset), Offset(c.B, offset));

        static byte Offset(byte v, double d) => (byte)Math.Clamp((int)Math.Round(v + d), 0, 255);
    }

    private static readonly string[] DensityGlyphs = [" ", "\u2591", "\u2592", "\u2593", "\u2588"];
}
