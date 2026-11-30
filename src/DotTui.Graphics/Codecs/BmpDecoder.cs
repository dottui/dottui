// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Numerics;

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Decodes uncompressed (BI_RGB) and bitfield-compressed (BI_BITFIELDS) Windows BMP files across
/// the BITMAPINFOHEADER (40 bytes), BITMAPV4HEADER (108 bytes) and BITMAPV5HEADER (124 bytes)
/// DIB header variants. RLE4/RLE8/JPEG/PNG-in-BMP compression is structurally recognized but
/// rejected as unsupported rather than decoded.
/// </summary>
public sealed class BmpDecoder : IImageDecoder
{
    private const int FileHeaderSize = 14;
    private const uint BiRgb = 0;
    private const uint BiRle8 = 1;
    private const uint BiRle4 = 2;
    private const uint BiBitfields = 3;
    private const uint BiJpeg = 4;
    private const uint BiPng = 5;
    private const uint BiAlphaBitfields = 6;

    /// <summary>Decoder registration id: <c>"bmp"</c>.</summary>
    public string Id => "bmp";

    /// <summary>Returns <see langword="true"/> when <paramref name="header"/> begins with the BMP magic bytes <c>"BM"</c>.</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) =>
        header.Length >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M';

    /// <summary>Reads <paramref name="input"/> fully and decodes it into a single-frame <see cref="ImageSource"/>.</summary>
    /// <param name="input">The stream to read the encoded BMP data from.</param>
    /// <param name="options">Limits applied while decoding, such as the maximum decoded pixel count.</param>
    /// <param name="cancellationToken">Cancels the read/decode.</param>
    /// <returns>The decoded single-frame <see cref="ImageSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageDecodeException">The data is truncated, malformed, or exceeds <paramref name="options"/>'s pixel budget.</exception>
    /// <exception cref="UnsupportedImageFormatException">The BMP uses an unsupported compression (RLE4/RLE8/JPEG/PNG-in-BMP) or DIB header variant.</exception>
    public async ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var data = await ReadAllBytesAsync(input, cancellationToken).ConfigureAwait(false);
        return Decode(data, options);
    }

    private static async ValueTask<byte[]> ReadAllBytesAsync(Stream input, CancellationToken cancellationToken)
    {
        if (input.CanSeek)
        {
            var length = input.Length;
            if (length > int.MaxValue) throw new ImageDecodeException("truncated", 0, "BMP file exceeds the supported size.");
            var buffer = new byte[length];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await input.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
            if (total != buffer.Length) Array.Resize(ref buffer, total);
            return buffer;
        }
        using var memory = new MemoryStream();
        await input.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    private static ImageSource Decode(byte[] data, ImageDecodeOptions options)
    {
        if (data.Length < FileHeaderSize)
            throw new ImageDecodeException("truncated", data.Length, "BMP file header is truncated.");
        if (data[0] != (byte)'B' || data[1] != (byte)'M')
            throw new ImageDecodeException("bad-magic", 0, "Input is not a BMP file.");

        if (data.Length < FileHeaderSize + 4)
            throw new ImageDecodeException("truncated", FileHeaderSize, "BMP DIB header size is truncated.");
        var offBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10, 4));
        var dibSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(FileHeaderSize, 4));
        if (dibSize is not (40 or 108 or 124))
            throw new UnsupportedImageFormatException($"Unsupported BMP DIB header size {dibSize}; only BITMAPINFOHEADER/V4/V5 are supported.");

        var headerStart = FileHeaderSize;
        if (data.Length < headerStart + (int)dibSize)
            throw new ImageDecodeException("truncated", headerStart, "BMP DIB header is truncated.");

        var width = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerStart + 4, 4));
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerStart + 8, 4));
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 12, 2));
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 14, 2));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 16, 4));
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 32, 4));

        if (planes != 1)
            throw new ImageDecodeException("invalid-planes", headerStart + 12, $"BMP planes must be 1, got {planes}.");
        if (bitCount is not (1 or 4 or 8 or 16 or 24 or 32))
            throw new UnsupportedImageFormatException($"Unsupported BMP bit depth {bitCount}.");

        if (compression is BiRle8 or BiRle4)
            throw new UnsupportedImageFormatException("BMP RLE4/RLE8 compression is not supported.");
        if (compression is BiJpeg or BiPng)
            throw new UnsupportedImageFormatException("BMP JPEG/PNG-embedded compression is not supported.");
        if (compression is not (BiRgb or BiBitfields or BiAlphaBitfields))
            throw new UnsupportedImageFormatException($"Unsupported BMP compression {compression}.");
        var bitfields = compression is BiBitfields or BiAlphaBitfields;
        if (bitfields && bitCount is not (16 or 32))
            throw new UnsupportedImageFormatException("BI_BITFIELDS is only supported for 16-bit and 32-bit BMP.");

        var topDown = rawHeight < 0;
        var height = topDown ? -(long)rawHeight : rawHeight;
        if (width <= 0 || height <= 0)
            throw new ImageDecodeException("invalid-dimensions", headerStart + 4, "BMP has non-positive width or height.");
        if ((long)width * height > options.MaxDecodedPixels)
            throw new ImageDecodeException("too-large", headerStart + 4, $"BMP dimensions {width}x{height} exceed the configured pixel budget of {options.MaxDecodedPixels}.");

        uint redMask = 0, greenMask = 0, blueMask = 0, alphaMask = 0;
        if (dibSize >= 108)
        {
            redMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 40, 4));
            greenMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 44, 4));
            blueMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 48, 4));
            alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 52, 4));
        }

        var paletteStart = headerStart + (int)dibSize;
        if (bitfields && dibSize == 40)
        {
            if (data.Length < paletteStart + 12)
                throw new ImageDecodeException("truncated", paletteStart, "BMP BI_BITFIELDS color masks are truncated.");
            redMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(paletteStart, 4));
            greenMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(paletteStart + 4, 4));
            blueMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(paletteStart + 8, 4));
            paletteStart += 12;
        }
        if (!bitfields)
        {
            if (bitCount == 16) { redMask = 0x7C00; greenMask = 0x03E0; blueMask = 0x001F; alphaMask = 0; }
            else if (bitCount == 32) { redMask = 0x00FF0000; greenMask = 0x0000FF00; blueMask = 0x000000FF; alphaMask = 0; }
        }
        if (bitfields && redMask == 0 && greenMask == 0 && blueMask == 0)
            throw new ImageDecodeException("invalid-mask", paletteStart, "BMP BI_BITFIELDS declared but all color masks are zero.");

        byte[]? palette = null;
        if (bitCount <= 8)
        {
            var paletteEntryCount = colorsUsed != 0 ? (int)colorsUsed : 1 << bitCount;
            if (paletteEntryCount <= 0 || paletteEntryCount > 256)
                throw new ImageDecodeException("invalid-palette", paletteStart, "BMP palette entry count is out of range.");
            var paletteBytes = paletteEntryCount * 4;
            if (data.Length < paletteStart + paletteBytes)
                throw new ImageDecodeException("truncated", paletteStart, "BMP color palette is truncated.");
            palette = new byte[paletteBytes];
            data.AsSpan(paletteStart, paletteBytes).CopyTo(palette);
        }

        if (offBits > (uint)data.Length)
            throw new ImageDecodeException("truncated", 10, "BMP pixel data offset points beyond the end of the file.");
        var pixelStart = (int)offBits;
        var rowStride = (((long)width * bitCount + 31) / 32) * 4;
        var requiredPixelBytes = rowStride * height;
        if (pixelStart + requiredPixelBytes > data.Length)
            throw new ImageDecodeException("truncated", pixelStart, "BMP pixel data is truncated.");

        var redShift = TrailingZeroCount(redMask);
        var greenShift = TrailingZeroCount(greenMask);
        var blueShift = TrailingZeroCount(blueMask);
        var alphaShift = TrailingZeroCount(alphaMask);
        var redBits = BitOperations.PopCount(redMask);
        var greenBits = BitOperations.PopCount(greenMask);
        var blueBits = BitOperations.PopCount(blueMask);
        var alphaBits = BitOperations.PopCount(alphaMask);

        var surface = new PixelSurface(width, (int)height);
        try
        {
            for (long row = 0; row < height; row++)
            {
                var srcRowIndex = topDown ? row : height - 1 - row;
                var rowOffset = pixelStart + (int)(srcRowIndex * rowStride);
                var srcRow = data.AsSpan(rowOffset, (int)rowStride);
                var dstRow = surface.GetRow((int)row);
                DecodeRow(srcRow, dstRow, width, bitCount, palette,
                    redMask, greenMask, blueMask, alphaMask,
                    redShift, greenShift, blueShift, alphaShift,
                    redBits, greenBits, blueBits, alphaBits);
            }
        }
        catch
        {
            surface.Dispose();
            throw;
        }

        return new ImageSource([new ImageFrame(surface)]);
    }

    private static int TrailingZeroCount(uint mask) => mask == 0 ? 0 : BitOperations.TrailingZeroCount(mask);

    private static byte ScaleChannel(uint maskedValue, int shift, int bits)
    {
        if (bits == 0) return 0;
        var value = maskedValue >> shift;
        var maxValue = (1u << bits) - 1;
        return (byte)((value * 255 + maxValue / 2) / maxValue);
    }

    private static void DecodeRow(
        ReadOnlySpan<byte> src, Span<byte> dst, int width, ushort bitCount, byte[]? palette,
        uint redMask, uint greenMask, uint blueMask, uint alphaMask,
        int redShift, int greenShift, int blueShift, int alphaShift,
        int redBits, int greenBits, int blueBits, int alphaBits)
    {
        switch (bitCount)
        {
            case 1:
                for (var x = 0; x < width; x++)
                {
                    var idx = (src[x >> 3] >> (7 - (x & 7))) & 1;
                    WritePaletteEntry(dst, x, palette, idx);
                }
                break;
            case 4:
                for (var x = 0; x < width; x++)
                {
                    var b = src[x >> 1];
                    var idx = (x & 1) == 0 ? b >> 4 : b & 0x0F;
                    WritePaletteEntry(dst, x, palette, idx);
                }
                break;
            case 8:
                for (var x = 0; x < width; x++)
                    WritePaletteEntry(dst, x, palette, src[x]);
                break;
            case 16:
                for (var x = 0; x < width; x++)
                {
                    var raw = (uint)BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(x * 2, 2));
                    var d = dst.Slice(x * 4, 4);
                    d[0] = ScaleChannel(raw & redMask, redShift, redBits);
                    d[1] = ScaleChannel(raw & greenMask, greenShift, greenBits);
                    d[2] = ScaleChannel(raw & blueMask, blueShift, blueBits);
                    d[3] = alphaMask != 0 ? ScaleChannel(raw & alphaMask, alphaShift, alphaBits) : (byte)255;
                }
                break;
            case 24:
                for (var x = 0; x < width; x++)
                {
                    var s = src.Slice(x * 3, 3);
                    var d = dst.Slice(x * 4, 4);
                    d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; d[3] = 255;
                }
                break;
            case 32:
                for (var x = 0; x < width; x++)
                {
                    var raw = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(x * 4, 4));
                    var d = dst.Slice(x * 4, 4);
                    d[0] = ScaleChannel(raw & redMask, redShift, redBits);
                    d[1] = ScaleChannel(raw & greenMask, greenShift, greenBits);
                    d[2] = ScaleChannel(raw & blueMask, blueShift, blueBits);
                    d[3] = alphaMask != 0 ? ScaleChannel(raw & alphaMask, alphaShift, alphaBits) : (byte)255;
                }
                break;
        }
    }

    private static void WritePaletteEntry(Span<byte> dst, int x, byte[]? palette, int index)
    {
        var d = dst.Slice(x * 4, 4);
        if (palette is null || index < 0 || index * 4 + 3 >= palette.Length)
        {
            d[0] = 0; d[1] = 0; d[2] = 0; d[3] = 255;
            return;
        }
        var p = palette.AsSpan(index * 4, 4);
        d[0] = p[2]; d[1] = p[1]; d[2] = p[0]; d[3] = 255;
    }
}
