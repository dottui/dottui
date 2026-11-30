// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.IO.Compression;

namespace DotTui.Graphics.Codecs;

/// <summary>Options for <see cref="PngEncoder"/>.</summary>
public sealed record PngEncodeOptions
{
    /// <summary>When <see langword="true"/>, each scanline uses whichever of the five PNG filters (None, Sub, Up, Average, Paeth) gives the smallest sum of absolute filtered byte values (read as signed bytes); when <see langword="false"/> every scanline uses filter type 0 (None).</summary>
    public bool AdaptiveFilter { get; init; } = true;
    /// <summary>The zlib compression level for the single IDAT chunk.</summary>
    public CompressionLevel Compression { get; init; } = CompressionLevel.SmallestSize;
}

/// <summary>
/// Dependency-free PNG encoder: 8-bit RGBA (truecolour with alpha), non-interlaced, a single IDAT chunk
/// compressed through the BCL's <see cref="ZLibStream"/> (which emits the zlib wrapper PNG requires) and
/// hand-computed CRC32 chunk checksums.
/// </summary>
public static class PngEncoder
{
    private const int BytesPerPixel = 4;
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Encodes <paramref name="surface"/> as a PNG.</summary>
    /// <param name="surface">The straight-alpha RGBA8 raster to encode.</param>
    /// <param name="options">Encoding options; <see langword="null"/> means <c>new PngEncodeOptions()</c>.</param>
    /// <returns>The complete PNG file bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="surface"/> has a zero width or height.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="surface"/> has been disposed.</exception>
    public static byte[] Encode(PixelSurface surface, PngEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return Encode(surface.Pixels.Span, surface.Width, surface.Height, options);
    }

    /// <summary>Encodes a straight-alpha RGBA8 raster as a PNG.</summary>
    /// <param name="rgba">Exactly <paramref name="width"/> &#215; <paramref name="height"/> &#215; 4 bytes, row-major.</param>
    /// <param name="width">The width in pixels (at least 1).</param>
    /// <param name="height">The height in pixels (at least 1).</param>
    /// <param name="options">Encoding options; <see langword="null"/> means <c>new PngEncodeOptions()</c>.</param>
    /// <returns>The complete PNG file bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ArgumentException"><paramref name="rgba"/> is not exactly <c>width * height * 4</c> bytes long.</exception>
    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height, PngEncodeOptions? options = null)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if ((long)width * height * BytesPerPixel != rgba.Length) throw new ArgumentException("RGBA buffer length must equal width*height*4.", nameof(rgba));
        options ??= new PngEncodeOptions();

        using var output = new MemoryStream();
        output.Write(Signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // color type: truecolor + alpha (RGBA)
        ihdr[10] = 0; // compression method
        ihdr[11] = 0; // filter method
        ihdr[12] = 0; // interlace method: none
        WriteChunk(output, "IHDR"u8, ihdr);

        var stride = width * BytesPerPixel;
        var filtered = new byte[(long)(stride + 1) * height];
        if (options.AdaptiveFilter) FilterAdaptive(rgba, stride, height, filtered);
        else
        {
            for (var y = 0; y < height; y++)
            {
                var rowStart = y * (stride + 1);
                filtered[rowStart] = 0; // filter type: None
                rgba.Slice(y * stride, stride).CopyTo(filtered.AsSpan(rowStart + 1, stride));
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, options.Compression, leaveOpen: true))
            zlib.Write(filtered);
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));

        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void FilterAdaptive(ReadOnlySpan<byte> rgba, int stride, int height, byte[] filtered)
    {
        // candidates[f] holds row y filtered with filter type f; the cheapest is copied into the output.
        var candidates = new byte[5][];
        for (var f = 0; f < 5; f++) candidates[f] = new byte[stride];
        var zeroRow = new byte[stride];

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, stride);
            ReadOnlySpan<byte> prior = y == 0 ? zeroRow : rgba.Slice((y - 1) * stride, stride);
            for (var i = 0; i < stride; i++)
            {
                var a = i >= BytesPerPixel ? row[i - BytesPerPixel] : 0;
                var b = prior[i];
                var c = i >= BytesPerPixel ? prior[i - BytesPerPixel] : 0;
                var x = row[i];
                candidates[0][i] = x;
                candidates[1][i] = (byte)(x - a);
                candidates[2][i] = (byte)(x - b);
                candidates[3][i] = (byte)(x - ((a + b) >> 1));
                candidates[4][i] = (byte)(x - Paeth(a, b, c));
            }

            var best = 0;
            var bestCost = long.MaxValue;
            for (var f = 0; f < 5; f++)
            {
                long cost = 0;
                foreach (var v in candidates[f]) cost += Math.Abs((int)(sbyte)v);
                if (cost < bestCost) { bestCost = cost; best = f; }
            }

            var rowStart = y * (stride + 1);
            filtered[rowStart] = (byte)best;
            candidates[best].CopyTo(filtered.AsSpan(rowStart + 1, stride));
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBuf, data.Length);
        output.Write(lengthBuf);
        output.Write(type);
        output.Write(data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, Crc32(type, data));
        output.Write(crcBuf);
    }

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> buffer)
    {
        foreach (var b in buffer) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
