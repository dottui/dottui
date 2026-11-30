// SPDX-License-Identifier: MIT

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Dependency-free baseline JPEG encoder (ITU-T T.81): sequential DCT, JFIF APP0, YCbCr with 4:2:0 chroma
/// subsampling, the Annex K standard Huffman tables, and the Annex K quantisation tables scaled with the
/// IJG quality formula. Transparency is composited onto white because JPEG has no alpha channel.
/// </summary>
public static class JpegEncoder
{
    private const int McuSize = 16;

    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10,
        17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63,
    ];

    // ITU-T T.81 Annex K.1 (Table K.1 and K.2), natural (row-major) order.
    private static readonly byte[] LuminanceQuantisation =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] ChrominanceQuantisation =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
    ];

    // ITU-T T.81 Annex K.3 (Tables K.3 to K.6): code-length counts (lengths 1..16) and symbol values.
    private static readonly byte[] DcLuminanceBits = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] DcChrominanceBits = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] DcValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static readonly byte[] AcLuminanceBits = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] AcLuminanceValues =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08, 0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
        0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];

    private static readonly byte[] AcChrominanceBits = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    private static readonly byte[] AcChrominanceValues =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
        0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
        0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];

    private static readonly HuffmanCodes DcLuminance = new(DcLuminanceBits, DcValues);
    private static readonly HuffmanCodes DcChrominance = new(DcChrominanceBits, DcValues);
    private static readonly HuffmanCodes AcLuminance = new(AcLuminanceBits, AcLuminanceValues);
    private static readonly HuffmanCodes AcChrominance = new(AcChrominanceBits, AcChrominanceValues);

    // Forward DCT basis: Basis[u * 8 + x] = C(u) / 2 * cos((2x + 1) u pi / 16), C(0) = 1 / sqrt(2), else 1.
    private static readonly float[] Basis = BuildBasis();

    /// <summary>Encodes <paramref name="surface"/> as a baseline JFIF JPEG.</summary>
    /// <param name="surface">The straight-alpha RGBA8 raster; transparency is composited onto white.</param>
    /// <param name="quality">The IJG-style quality from 1 (smallest) to 100 (best).</param>
    /// <returns>The complete JPEG file bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quality"/> is outside 1-100, or the surface is empty or wider/taller than 65535 pixels.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="surface"/> has been disposed.</exception>
    public static byte[] Encode(PixelSurface surface, int quality = 80)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (quality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(quality), quality, "JPEG quality must be between 1 and 100.");
        if (surface.Width is < 1 or > ushort.MaxValue || surface.Height is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(surface), "JPEG dimensions must be between 1 and 65535 pixels.");

        var width = surface.Width;
        var height = surface.Height;
        var mcusAcross = (width + McuSize - 1) / McuSize;
        var mcusDown = (height + McuSize - 1) / McuSize;
        var planes = ToPlanes(surface.Pixels.Span, width, height, mcusAcross * McuSize, mcusDown * McuSize);

        var lumaQuant = ScaleQuantisation(LuminanceQuantisation, quality);
        var chromaQuant = ScaleQuantisation(ChrominanceQuantisation, quality);

        using var output = new MemoryStream();
        WriteHeaders(output, width, height, lumaQuant, chromaQuant);

        var writer = new BitWriter(output);
        Span<int> coefficients = stackalloc int[64];
        Span<float> block = stackalloc float[64];
        var lumaPredictor = 0;
        var cbPredictor = 0;
        var crPredictor = 0;
        for (var my = 0; my < mcusDown; my++)
        {
            for (var mx = 0; mx < mcusAcross; mx++)
            {
                for (var by = 0; by < 2; by++)
                    for (var bx = 0; bx < 2; bx++)
                    {
                        ForwardDct(planes.Y, planes.LumaStride, (mx * 2 + bx) * 8, (my * 2 + by) * 8, block);
                        Quantise(block, lumaQuant, coefficients);
                        EncodeBlock(writer, coefficients, ref lumaPredictor, DcLuminance, AcLuminance);
                    }
                ForwardDct(planes.Cb, planes.ChromaStride, mx * 8, my * 8, block);
                Quantise(block, chromaQuant, coefficients);
                EncodeBlock(writer, coefficients, ref cbPredictor, DcChrominance, AcChrominance);
                ForwardDct(planes.Cr, planes.ChromaStride, mx * 8, my * 8, block);
                Quantise(block, chromaQuant, coefficients);
                EncodeBlock(writer, coefficients, ref crPredictor, DcChrominance, AcChrominance);
            }
        }
        writer.Flush();

        output.WriteByte(0xFF);
        output.WriteByte(0xD9); // EOI
        return output.ToArray();
    }

    private readonly record struct Planes(float[] Y, float[] Cb, float[] Cr, int LumaStride, int ChromaStride);

    /// <summary>Converts to full-range YCbCr (JFIF), compositing alpha onto white, replicating edge pixels into the MCU
    /// padding, and averaging chroma over 2x2 luma samples.</summary>
    private static Planes ToPlanes(ReadOnlySpan<byte> rgba, int width, int height, int paddedWidth, int paddedHeight)
    {
        var y = new float[paddedWidth * paddedHeight];
        var chromaWidth = paddedWidth / 2;
        var cb = new float[chromaWidth * (paddedHeight / 2)];
        var cr = new float[cb.Length];

        for (var py = 0; py < paddedHeight; py++)
        {
            var sy = Math.Min(py, height - 1);
            for (var px = 0; px < paddedWidth; px++)
            {
                var sx = Math.Min(px, width - 1);
                var i = (sy * width + sx) * 4;
                var alpha = rgba[i + 3] / 255f;
                var r = rgba[i] * alpha + 255f * (1f - alpha);
                var g = rgba[i + 1] * alpha + 255f * (1f - alpha);
                var b = rgba[i + 2] * alpha + 255f * (1f - alpha);
                y[py * paddedWidth + px] = 0.299f * r + 0.587f * g + 0.114f * b;
                var ci = (py / 2) * chromaWidth + px / 2;
                cb[ci] += (-0.168736f * r - 0.331264f * g + 0.5f * b + 128f) * 0.25f;
                cr[ci] += (0.5f * r - 0.418688f * g - 0.081312f * b + 128f) * 0.25f;
            }
        }
        return new Planes(y, cb, cr, paddedWidth, chromaWidth);
    }

    private static byte[] ScaleQuantisation(byte[] baseTable, int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        var scaled = new byte[64];
        for (var i = 0; i < 64; i++) scaled[i] = (byte)Math.Clamp((baseTable[i] * scale + 50) / 100, 1, 255);
        return scaled;
    }

    private static float[] BuildBasis()
    {
        var basis = new float[64];
        for (var u = 0; u < 8; u++)
            for (var x = 0; x < 8; x++)
            {
                var c = u == 0 ? 1.0 / Math.Sqrt(2.0) : 1.0;
                basis[u * 8 + x] = (float)(c / 2.0 * Math.Cos((2 * x + 1) * u * Math.PI / 16.0));
            }
        return basis;
    }

    /// <summary>Takes an 8x8 block of <paramref name="plane"/>, level-shifts it by -128 and writes its forward DCT into
    /// <paramref name="block"/> (row-major: index = vertical frequency * 8 + horizontal frequency).</summary>
    private static void ForwardDct(float[] plane, int stride, int left, int top, Span<float> block)
    {
        Span<float> shifted = stackalloc float[64];
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                shifted[y * 8 + x] = plane[(top + y) * stride + left + x] - 128f;

        Span<float> rows = stackalloc float[64]; // rows[y * 8 + u]: horizontal transform of row y
        for (var y = 0; y < 8; y++)
            for (var u = 0; u < 8; u++)
            {
                var sum = 0f;
                for (var x = 0; x < 8; x++) sum += Basis[u * 8 + x] * shifted[y * 8 + x];
                rows[y * 8 + u] = sum;
            }
        for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++)
            {
                var sum = 0f;
                for (var y = 0; y < 8; y++) sum += Basis[v * 8 + y] * rows[y * 8 + u];
                block[v * 8 + u] = sum;
            }
    }

    /// <summary>Quantises the DCT block into zigzag order.</summary>
    private static void Quantise(ReadOnlySpan<float> block, byte[] table, Span<int> zigzagged)
    {
        for (var k = 0; k < 64; k++)
        {
            var natural = ZigZag[k];
            zigzagged[k] = (int)MathF.Round(block[natural] / table[natural], MidpointRounding.AwayFromZero);
        }
    }

    private static void EncodeBlock(BitWriter writer, ReadOnlySpan<int> zigzagged, ref int predictor, HuffmanCodes dc, HuffmanCodes ac)
    {
        var diff = zigzagged[0] - predictor;
        predictor = zigzagged[0];
        var size = BitLength(diff);
        writer.Write(dc.Code[size], dc.Length[size]);
        if (size > 0) writer.Write(diff < 0 ? diff - 1 : diff, size);

        var run = 0;
        for (var k = 1; k < 64; k++)
        {
            var value = zigzagged[k];
            if (value == 0) { run++; continue; }
            while (run > 15)
            {
                writer.Write(ac.Code[0xF0], ac.Length[0xF0]); // ZRL
                run -= 16;
            }
            var category = BitLength(value);
            var symbol = (run << 4) | category;
            writer.Write(ac.Code[symbol], ac.Length[symbol]);
            writer.Write(value < 0 ? value - 1 : value, category);
            run = 0;
        }
        if (run > 0) writer.Write(ac.Code[0x00], ac.Length[0x00]); // EOB
    }

    private static int BitLength(int value) => value == 0 ? 0 : 32 - int.LeadingZeroCount(Math.Abs(value));

    private static void WriteHeaders(Stream output, int width, int height, byte[] lumaQuant, byte[] chromaQuant)
    {
        output.WriteByte(0xFF); output.WriteByte(0xD8); // SOI

        // APP0 / JFIF 1.01, no density, no thumbnail.
        WriteMarker(output, 0xE0, [(byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0]);

        WriteQuantisation(output, 0, lumaQuant);
        WriteQuantisation(output, 1, chromaQuant);

        // SOF0: 8-bit, three components; luma is 2x2 sampled, chroma 1x1 (4:2:0).
        WriteMarker(output, 0xC0,
        [
            8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3,
            1, 0x22, 0,
            2, 0x11, 1,
            3, 0x11, 1,
        ]);

        WriteHuffman(output, 0x00, DcLuminanceBits, DcValues);
        WriteHuffman(output, 0x10, AcLuminanceBits, AcLuminanceValues);
        WriteHuffman(output, 0x01, DcChrominanceBits, DcValues);
        WriteHuffman(output, 0x11, AcChrominanceBits, AcChrominanceValues);

        // SOS: all three components in one interleaved scan, luma on table set 0, chroma on table set 1.
        WriteMarker(output, 0xDA, [3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    private static void WriteQuantisation(Stream output, int id, byte[] naturalOrder)
    {
        var payload = new byte[65];
        payload[0] = (byte)id; // 8-bit precision
        for (var k = 0; k < 64; k++) payload[1 + k] = naturalOrder[ZigZag[k]];
        WriteMarker(output, 0xDB, payload);
    }

    private static void WriteHuffman(Stream output, int classAndId, byte[] bits, byte[] values)
    {
        var payload = new byte[1 + 16 + values.Length];
        payload[0] = (byte)classAndId;
        bits.CopyTo(payload, 1);
        values.CopyTo(payload, 17);
        WriteMarker(output, 0xC4, payload);
    }

    private static void WriteMarker(Stream output, byte marker, ReadOnlySpan<byte> payload)
    {
        var length = payload.Length + 2;
        output.WriteByte(0xFF);
        output.WriteByte(marker);
        output.WriteByte((byte)(length >> 8));
        output.WriteByte((byte)length);
        output.Write(payload);
    }

    /// <summary>Encoder-side Huffman table (T.81 Annex C): code and code length per symbol.</summary>
    private sealed class HuffmanCodes
    {
        public readonly int[] Code = new int[256];
        public readonly int[] Length = new int[256];

        public HuffmanCodes(byte[] bits, byte[] values)
        {
            var code = 0;
            var next = 0;
            for (var length = 1; length <= 16; length++)
            {
                for (var i = 0; i < bits[length - 1]; i++)
                {
                    var symbol = values[next++];
                    Code[symbol] = code++;
                    Length[symbol] = length;
                }
                code <<= 1;
            }
        }
    }

    /// <summary>MSB-first bit packer that stuffs a zero byte after every 0xFF and pads the final byte with 1 bits.</summary>
    private sealed class BitWriter(Stream output)
    {
        private int _buffer;
        private int _count;

        public void Write(int value, int bits)
        {
            if (bits == 0) return;
            _buffer = (_buffer << bits) | (value & ((1 << bits) - 1));
            _count += bits;
            while (_count >= 8)
            {
                var b = (_buffer >> (_count - 8)) & 0xFF;
                output.WriteByte((byte)b);
                if (b == 0xFF) output.WriteByte(0);
                _count -= 8;
            }
            _buffer &= (1 << _count) - 1;
        }

        public void Flush()
        {
            if (_count > 0) Write((1 << (8 - _count)) - 1, 8 - _count);
        }
    }
}
