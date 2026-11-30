// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;

namespace DotTui.Graphics.Presenters;

/// <summary>
/// Deterministic median-cut RGB color quantizer. Builds a palette of at most <c>maxColors</c>
/// entries from a straight-alpha RGBA8 pixel buffer using the classic Heckbert median-cut algorithm:
/// distinct opaque colors are bucketed by population, the bucket with the largest pixel population is
/// repeatedly split along its widest channel (R, G, or B) at the count-weighted median, until either the
/// target palette size is reached or no bucket can be split further (every bucket holds one distinct
/// color). Each surviving bucket's palette entry is the population-weighted average of its members.
/// Pixels whose alpha is below <c>alphaThreshold</c> are treated as transparent: they never contribute to
/// the palette and are reported with a palette index of -1.
///
/// The base color ordering is sorted by (R, G, B) before bucketing so the result does not depend on
/// <see cref="Dictionary{TKey,TValue}"/> enumeration order - the algorithm is fully deterministic for a
/// given input and <c>maxColors</c>/<c>alphaThreshold</c>.
/// </summary>
public static class SixelColorQuantizer
{
    /// <summary>An RGB color used by <see cref="SixelColorQuantizer"/>'s palette.</summary>
    /// <param name="R">Red channel (0-255).</param>
    /// <param name="G">Green channel (0-255).</param>
    /// <param name="B">Blue channel (0-255).</param>
    public readonly record struct Rgb(byte R, byte G, byte B);

    /// <summary>The result of <see cref="SixelColorQuantizer.Quantize"/>: a palette and a per-pixel palette index.</summary>
    public readonly struct Result
    {
        /// <summary>Palette entries, at most the requested <c>maxColors</c> count.</summary>
        public Rgb[] Palette { get; }
        /// <summary>One entry per pixel (row-major), indexing into <see cref="Palette"/>, or -1 for a
        /// transparent pixel.</summary>
        public int[] PixelPaletteIndex { get; }
        internal Result(Rgb[] palette, int[] pixelPaletteIndex) { Palette = palette; PixelPaletteIndex = pixelPaletteIndex; }
    }

    /// <summary>Quantizes <paramref name="rgba"/> into a deterministic median-cut palette of at most
    /// <paramref name="maxColors"/> entries.</summary>
    /// <param name="rgba">A straight-alpha RGBA8 pixel buffer, row-major, at least <paramref name="width"/> * <paramref name="height"/> * 4 bytes.</param>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="maxColors">The maximum palette size, from 1 to 256.</param>
    /// <param name="alphaThreshold">Pixels with an alpha channel below this value are treated as transparent.</param>
    /// <returns>The quantized palette and per-pixel palette indices.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is negative, or <paramref name="maxColors"/> is outside 1-256.</exception>
    /// <exception cref="ArgumentException"><paramref name="rgba"/> is smaller than <paramref name="width"/> * <paramref name="height"/> * 4 bytes.</exception>
    public static Result Quantize(ReadOnlySpan<byte> rgba, int width, int height, int maxColors, byte alphaThreshold = 128)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (maxColors is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(maxColors), "Sixel supports at most 256 color registers.");
        var pixelCount = width * height;
        if (rgba.Length < pixelCount * 4) throw new ArgumentException("Pixel buffer is smaller than width*height*4 bytes.", nameof(rgba));

        // Pass 1: histogram distinct opaque colors and record each pixel's (unsorted) color index.
        var pixelColor = new int[pixelCount];
        var colorIndex = new Dictionary<Rgb, int>();
        var colors = new List<Rgb>();
        var counts = new List<int>();
        for (var i = 0; i < pixelCount; i++)
        {
            var o = i * 4;
            if (rgba[o + 3] < alphaThreshold) { pixelColor[i] = -1; continue; }
            var c = new Rgb(rgba[o], rgba[o + 1], rgba[o + 2]);
            if (!colorIndex.TryGetValue(c, out var idx))
            {
                idx = colors.Count;
                colorIndex.Add(c, idx);
                colors.Add(c);
                counts.Add(0);
            }
            counts[idx]++;
            pixelColor[i] = idx;
        }

        var n = colors.Count;
        if (n == 0) return new Result([], pixelColor);

        // Re-order distinct colors deterministically (R, G, B ascending) and remap pixel references.
        var order0 = new int[n];
        for (var i = 0; i < n; i++) order0[i] = i;
        Array.Sort(order0, (a, b) =>
        {
            var ca = colors[a]; var cb = colors[b];
            return ca.R != cb.R ? ca.R - cb.R : ca.G != cb.G ? ca.G - cb.G : ca.B - cb.B;
        });
        var sortedColors = new Rgb[n];
        var sortedCounts = new int[n];
        var remap = new int[n];
        for (var i = 0; i < n; i++) { sortedColors[i] = colors[order0[i]]; sortedCounts[i] = counts[order0[i]]; remap[order0[i]] = i; }
        for (var i = 0; i < pixelCount; i++) if (pixelColor[i] >= 0) pixelColor[i] = remap[pixelColor[i]];

        if (n <= maxColors) return new Result(sortedColors, pixelColor);

        // Median-cut bucketing over `order` ranges into `sortedColors`.
        var order = new int[n];
        for (var i = 0; i < n; i++) order[i] = i;
        var buckets = new List<(int Start, int End)> { (0, n) };

        while (buckets.Count < maxColors)
        {
            var chosen = -1; long bestPopulation = -1;
            for (var i = 0; i < buckets.Count; i++)
            {
                var (s, e) = buckets[i];
                if (e - s <= 1) continue;
                long population = 0;
                for (var k = s; k < e; k++) population += sortedCounts[order[k]];
                if (population > bestPopulation) { bestPopulation = population; chosen = i; }
            }
            if (chosen < 0) break; // every bucket is a single distinct color

            var (start, end) = buckets[chosen];
            byte minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
            for (var k = start; k < end; k++)
            {
                var c = sortedColors[order[k]];
                if (c.R < minR) minR = c.R; if (c.R > maxR) maxR = c.R;
                if (c.G < minG) minG = c.G; if (c.G > maxG) maxG = c.G;
                if (c.B < minB) minB = c.B; if (c.B > maxB) maxB = c.B;
            }
            var rangeR = maxR - minR; var rangeG = maxG - minG; var rangeB = maxB - minB;
            var channel = rangeR >= rangeG && rangeR >= rangeB ? 0 : rangeG >= rangeB ? 1 : 2;
            Comparison<int> byChannel = channel switch
            {
                0 => (a, b) => sortedColors[a].R.CompareTo(sortedColors[b].R),
                1 => (a, b) => sortedColors[a].G.CompareTo(sortedColors[b].G),
                _ => (a, b) => sortedColors[a].B.CompareTo(sortedColors[b].B),
            };
            Array.Sort(order, start, end - start, Comparer<int>.Create(byChannel));

            long total = 0;
            for (var k = start; k < end; k++) total += sortedCounts[order[k]];
            var half = total / 2;
            long acc = 0; var split = start + 1;
            for (var k = start; k < end; k++) { acc += sortedCounts[order[k]]; if (acc >= half) { split = k + 1; break; } }
            if (split <= start) split = start + 1;
            if (split >= end) split = end - 1;

            buckets.RemoveAt(chosen);
            buckets.Add((start, split));
            buckets.Add((split, end));
        }

        var palette = new Rgb[buckets.Count];
        var bucketOf = new int[n];
        for (var b = 0; b < buckets.Count; b++)
        {
            var (s, e) = buckets[b];
            long sumR = 0, sumG = 0, sumB = 0, sumCount = 0;
            for (var k = s; k < e; k++)
            {
                var c = sortedColors[order[k]]; var cnt = sortedCounts[order[k]];
                sumR += (long)c.R * cnt; sumG += (long)c.G * cnt; sumB += (long)c.B * cnt; sumCount += cnt;
                bucketOf[order[k]] = b;
            }
            palette[b] = sumCount == 0
                ? sortedColors[order[s]]
                : new Rgb(
                    (byte)Math.Clamp((sumR + sumCount / 2) / sumCount, 0, 255),
                    (byte)Math.Clamp((sumG + sumCount / 2) / sumCount, 0, 255),
                    (byte)Math.Clamp((sumB + sumCount / 2) / sumCount, 0, 255));
        }

        var finalIndex = new int[pixelCount];
        for (var i = 0; i < pixelCount; i++) finalIndex[i] = pixelColor[i] < 0 ? -1 : bucketOf[pixelColor[i]];
        return new Result(palette, finalIndex);
    }
}

/// <summary>
/// Encodes a quantized RGBA image into a DECSIXEL graphics sequence: a DCS introducer, an optional
/// raster-attributes command declaring the image's pixel size, one color-register definition per
/// palette entry (<c>#Pc;2;Pr;Pg;Pb</c>, color space 2 = RGB given as 0-100 percentages), then the
/// pixel data itself split into 6-row bands. Within a band, each color present is emitted as its own
/// pass over the full band width (`#Pc` selects the register, `$` returns to the start of the band for
/// the next color layer, `-` advances to the next band), with runs of identical sixel characters
/// collapsed via `!count char` repeat compression. The whole sequence is terminated by ST (`ESC \`).
/// </summary>
public static class SixelEncoder
{
    private const int RunLengthThreshold = 4; // "!4c" is no longer than "cccc"; breakeven at 4, wins beyond it.

    /// <summary>Encodes <paramref name="quantized"/> pixel data into a complete DECSIXEL graphics sequence.</summary>
    /// <param name="quantized">The quantized palette and per-pixel palette indices to encode.</param>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <returns>The ASCII-encoded DECSIXEL byte sequence, including the DCS introducer and ST terminator.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    public static byte[] Encode(SixelColorQuantizer.Result quantized, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(width <= 0 ? nameof(width) : nameof(height));
        var sb = new StringBuilder();
        sb.Append('\u001b').Append('P').Append("0;1q"); // DCS q: P1=0 default aspect, P2=1 unset pixels are transparent.
        sb.Append('"').Append("1;1;").Append(width).Append(';').Append(height); // raster attrs: square pixels, image size.

        var palette = quantized.Palette;
        for (var i = 0; i < palette.Length; i++)
        {
            var c = palette[i];
            var pr = (int)Math.Round(c.R / 255.0 * 100);
            var pg = (int)Math.Round(c.G / 255.0 * 100);
            var pb = (int)Math.Round(c.B / 255.0 * 100);
            sb.Append('#').Append(i).Append(";2;").Append(pr).Append(';').Append(pg).Append(';').Append(pb);
        }

        var pixels = quantized.PixelPaletteIndex;
        var bands = (height + 5) / 6;
        var present = new SortedSet<int>();
        for (var band = 0; band < bands; band++)
        {
            var rowStart = band * 6;
            var rowsInBand = Math.Min(6, height - rowStart);
            present.Clear();
            for (var y = 0; y < rowsInBand; y++)
                for (var x = 0; x < width; x++)
                {
                    var idx = pixels[(rowStart + y) * width + x];
                    if (idx >= 0) present.Add(idx);
                }

            var first = true;
            foreach (var colorIdx in present)
            {
                if (!first) sb.Append('$');
                first = false;
                sb.Append('#').Append(colorIdx);
                AppendBandRow(sb, pixels, colorIdx, width, rowStart, rowsInBand);
            }
            if (band < bands - 1) sb.Append('-');
        }

        sb.Append('\u001b').Append('\\');
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static void AppendBandRow(StringBuilder sb, int[] pixels, int colorIdx, int width, int rowStart, int rowsInBand)
    {
        char? runChar = null; var runCount = 0;
        for (var x = 0; x < width; x++)
        {
            var bits = 0;
            for (var r = 0; r < rowsInBand; r++)
                if (pixels[(rowStart + r) * width + x] == colorIdx) bits |= 1 << r;
            var c = (char)('?' + bits); // '?' (0x3F) = no rows set; up to '~' (0x7E) = all 6 rows set.
            if (runChar == c) { runCount++; continue; }
            FlushRun(sb, runChar, runCount);
            runChar = c; runCount = 1;
        }
        FlushRun(sb, runChar, runCount);
    }

    private static void FlushRun(StringBuilder sb, char? c, int count)
    {
        if (c is null || count == 0) return;
        if (count >= RunLengthThreshold) { sb.Append('!').Append(count).Append(c.Value); return; }
        for (var i = 0; i < count; i++) sb.Append(c.Value);
    }
}

/// <summary>
/// Sixel image presenter. Sixel has no retained-placement protocol like Kitty: there is nothing to
/// address for deletion or update-in-place, so this presenter simply re-quantizes and re-emits the
/// full raster for a layer's area whenever that layer's pixel content changes since the last committed
/// frame (tracked by an FNV-1a hash keyed by <see cref="IFrameLayer.Key"/>); an unchanged layer is
/// skipped entirely to avoid redundant output. A layer that disappears is dropped from the tracking
/// table (so a later re-add repaints from scratch); the terminal cells behind it are expected to be
/// naturally repainted by the ordinary cell diff once nothing keeps requesting the image there - Sixel
/// itself provides no way to erase a previously drawn raster short of overdrawing cell content.
///
/// <para><see cref="Prepare"/> writes every encoded sequence directly into the shared frame transaction
/// via <see cref="FrameLayerContext.WriteEpilogue"/> - never buffered for <see cref="Commit"/> to flush.
/// The per-key change-detection hash and the <see cref="CommittedOutput"/> region list are different:
/// they must reflect only frames that are *confirmed* to have reached the terminal, so <see cref="Prepare"/>
/// only stages their changes and <see cref="Commit"/> - called only once the transaction's write has
/// actually succeeded - is what applies them.</para>
/// </summary>
public sealed class SixelPresenter : IFrameLayerPresenter
{
    /// <summary>This presenter's registration id: <c>"dot-tui.images.sixel"</c>.</summary>
    public const string PresenterId = "dot-tui.images.sixel";

    /// <summary>A rendered sixel sequence for one layer, from the most recently committed frame.</summary>
    /// <param name="Area">The cell area the sequence targets.</param>
    /// <param name="Payload">The framed bytes (cursor move + DECSIXEL sequence) written to the terminal.</param>
    public readonly record struct PresentedRegion(Rect Area, ReadOnlyMemory<byte> Payload);

    private readonly int _maxColors;
    private readonly Dictionary<string, ulong> _lastHash = new();
    private readonly Dictionary<string, ulong> _pendingHash = new();
    private readonly List<string> _pendingStaleKeys = [];
    private List<PresentedRegion> _pending = [];
    private IReadOnlyList<PresentedRegion> _committed = [];
    private bool _disposed;

    /// <param name="maxColors">The maximum sixel color-register palette size, from 1 to 256.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxColors"/> is outside 1-256.</exception>
    public SixelPresenter(int maxColors = 256)
    {
        if (maxColors is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(maxColors));
        _maxColors = maxColors;
    }

    /// <inheritdoc/>
    public string Id => PresenterId;

    /// <summary>Regions written by the most recently committed frame, exposed for inspection/testing.</summary>
    public IReadOnlyList<PresentedRegion> CommittedOutput => _committed;

    /// <summary>Re-quantizes and re-encodes every changed <see cref="PixelLease"/> in <paramref name="layers"/>
    /// since the last committed frame directly into <paramref name="context"/>'s epilogue buffer, skipping
    /// layers whose pixel content is unchanged.</summary>
    public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pending = new List<PresentedRegion>();
        _pendingHash.Clear();
        _pendingStaleKeys.Clear();
        var seenKeys = new HashSet<string>();

        foreach (var layer in layers)
        {
            if (layer.PresenterId != PresenterId || layer is not PixelLease lease) continue;
            seenKeys.Add(lease.Key);
            context.Clear(lease.Area);

            // Sixel paints at the raster's native pixel size, so the lease's real dimensions are what the
            // terminal draws; the producer sizes the raster to the cell grid.
            var (pixelWidth, pixelHeight) = (lease.PixelWidth, lease.PixelHeight);

            var hash = Fnv1A(lease.Pixels.Span);
            if (_lastHash.TryGetValue(lease.Key, out var prior) && prior == hash) continue; // unchanged since last commit
            _pendingHash[lease.Key] = hash;

            var quantized = SixelColorQuantizer.Quantize(lease.Pixels.Span, pixelWidth, pixelHeight, _maxColors);
            var sixel = SixelEncoder.Encode(quantized, pixelWidth, pixelHeight);
            var framed = FrameWithCursorMove(lease.Area, sixel);
            context.WriteEpilogue(framed);
            pending.Add(new PresentedRegion(lease.Area, framed));
        }

        foreach (var key in _lastHash.Keys)
            if (!seenKeys.Contains(key)) _pendingStaleKeys.Add(key);

        _pending = pending;
    }

    /// <summary>Applies the change-detection hash updates staged by the most recent <see cref="Prepare"/>
    /// and publishes its regions as <see cref="CommittedOutput"/>, now that the transaction's write has
    /// actually succeeded.</summary>
    public void Commit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var key in _pendingStaleKeys) _lastHash.Remove(key);
        foreach (var (key, hash) in _pendingHash) _lastHash[key] = hash;
        _pendingStaleKeys.Clear();
        _pendingHash.Clear();
        _committed = _pending;
        _pending = [];
    }

    /// <inheritdoc/>
    public void Invalidate()
    {
        _lastHash.Clear();
        _pendingHash.Clear();
        _pendingStaleKeys.Clear();
        _pending = [];
        _committed = [];
    }

    /// <inheritdoc/>
    public void Dispose() => _disposed = true;

    /// <summary>Prepends a CUP (cursor-position) escape sequence moving to the layer's top-left cell
    /// (1-based, per ANSI CUP) so the sixel raster - which paints from the current cursor position -
    /// lands over the intended screen area.</summary>
    private static byte[] FrameWithCursorMove(Rect area, byte[] sixel)
    {
        var cup = $"\u001b[{area.Y + 1};{area.X + 1}H";
        var cupBytes = Encoding.ASCII.GetBytes(cup);
        var result = new byte[cupBytes.Length + sixel.Length];
        cupBytes.CopyTo(result, 0);
        sixel.CopyTo(result, cupBytes.Length);
        return result;
    }

    private static ulong Fnv1A(ReadOnlySpan<byte> data)
    {
        const ulong offset = 14695981039346656037UL, prime = 1099511628211UL;
        var hash = offset;
        foreach (var b in data) { hash ^= b; hash *= prime; }
        return hash;
    }
}
