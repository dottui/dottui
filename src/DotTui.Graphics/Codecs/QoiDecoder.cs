// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Decodes the "Quite OK Image" (QOI) format: a 14-byte header (magic, width, height, channels,
/// colorspace) followed by a chunk stream (RGB/RGBA/INDEX/DIFF/LUMA/RUN) and an 8-byte end marker
/// (seven 0x00 bytes followed by a single 0x01 byte).
/// </summary>
public sealed class QoiDecoder : IImageDecoder
{
    private const int HeaderSize = 14;
    private const byte OpRgb = 0xFE;
    private const byte OpRgba = 0xFF;

    /// <summary>Decoder registration id: <c>"qoi"</c>.</summary>
    public string Id => "qoi";

    /// <summary>Returns <see langword="true"/> when <paramref name="header"/> begins with the QOI magic bytes <c>"qoif"</c>.</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) =>
        header.Length >= 4 && header[0] == (byte)'q' && header[1] == (byte)'o' && header[2] == (byte)'i' && header[3] == (byte)'f';

    /// <summary>Reads <paramref name="input"/> fully and decodes it into a single-frame <see cref="ImageSource"/>.</summary>
    /// <param name="input">The stream to read the encoded QOI data from.</param>
    /// <param name="options">Limits applied while decoding, such as the maximum decoded pixel count.</param>
    /// <param name="cancellationToken">Cancels the read/decode.</param>
    /// <returns>The decoded single-frame <see cref="ImageSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageDecodeException">The data is truncated, has an invalid header, or exceeds <paramref name="options"/>'s pixel budget.</exception>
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
            if (length > int.MaxValue) throw new ImageDecodeException("truncated", 0, "QOI file exceeds the supported size.");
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
        if (data.Length < HeaderSize)
            throw new ImageDecodeException("truncated", data.Length, "QOI header is truncated.");
        if (data[0] != (byte)'q' || data[1] != (byte)'o' || data[2] != (byte)'i' || data[3] != (byte)'f')
            throw new ImageDecodeException("bad-magic", 0, "Input is not a QOI file.");

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4));
        var channels = data[12];
        var colorspace = data[13];
        if (channels is not (3 or 4))
            throw new ImageDecodeException("invalid-channels", 12, $"Unsupported QOI channel count {channels}; expected 3 or 4.");
        if (colorspace is not (0 or 1))
            throw new ImageDecodeException("invalid-colorspace", 13, $"Unsupported QOI colorspace {colorspace}.");
        if (width == 0 || height == 0)
            throw new ImageDecodeException("invalid-dimensions", 4, "QOI declares a zero width or height.");
        if ((long)width * height > options.MaxDecodedPixels)
            throw new ImageDecodeException("too-large", HeaderSize, $"QOI dimensions {width}x{height} exceed the configured pixel budget of {options.MaxDecodedPixels}.");

        var surface = new PixelSurface((int)width, (int)height);
        try
        {
            Span<byte> index = stackalloc byte[64 * 4];
            index.Clear();
            byte r = 0, g = 0, b = 0, a = 255;
            var rowWidth = (int)width;
            var totalPixels = (long)width * height;
            var pixelIndex = 0L;
            var pos = HeaderSize;

            while (pixelIndex < totalPixels)
            {
                if (pos >= data.Length)
                    throw new ImageDecodeException("truncated", pos, "QOI chunk stream ended before all pixels were decoded.");
                var tag = data[pos];

                if (tag == OpRgb)
                {
                    if (pos + 4 > data.Length) throw new ImageDecodeException("truncated", pos, "QOI_OP_RGB chunk is truncated.");
                    r = data[pos + 1]; g = data[pos + 2]; b = data[pos + 3];
                    pos += 4;
                }
                else if (tag == OpRgba)
                {
                    if (pos + 5 > data.Length) throw new ImageDecodeException("truncated", pos, "QOI_OP_RGBA chunk is truncated.");
                    r = data[pos + 1]; g = data[pos + 2]; b = data[pos + 3]; a = data[pos + 4];
                    pos += 5;
                }
                else
                {
                    var op = tag >> 6;
                    if (op == 0)
                    {
                        var idx = tag & 0x3F;
                        r = index[idx * 4]; g = index[idx * 4 + 1]; b = index[idx * 4 + 2]; a = index[idx * 4 + 3];
                        pos += 1;
                    }
                    else if (op == 1)
                    {
                        var dr = ((tag >> 4) & 0x03) - 2;
                        var dg = ((tag >> 2) & 0x03) - 2;
                        var db = (tag & 0x03) - 2;
                        r = (byte)(r + dr); g = (byte)(g + dg); b = (byte)(b + db);
                        pos += 1;
                    }
                    else if (op == 2)
                    {
                        if (pos + 2 > data.Length) throw new ImageDecodeException("truncated", pos, "QOI_OP_LUMA chunk is truncated.");
                        var dg = (tag & 0x3F) - 32;
                        var second = data[pos + 1];
                        var drDg = (second >> 4) - 8;
                        var dbDg = (second & 0x0F) - 8;
                        r = (byte)(r + dg + drDg);
                        g = (byte)(g + dg);
                        b = (byte)(b + dg + dbDg);
                        pos += 2;
                    }
                    else
                    {
                        var run = (tag & 0x3F) + 1;
                        pos += 1;
                        if (pixelIndex + run > totalPixels)
                            throw new ImageDecodeException("overrun", pos, "QOI run chunk exceeds the declared image dimensions.");
                        for (var i = 0; i < run; i++)
                        {
                            WritePixel(surface, rowWidth, pixelIndex, r, g, b, a);
                            pixelIndex++;
                        }
                        var runHash = HashIndex(r, g, b, a);
                        index[runHash * 4] = r; index[runHash * 4 + 1] = g; index[runHash * 4 + 2] = b; index[runHash * 4 + 3] = a;
                        continue;
                    }
                }

                WritePixel(surface, rowWidth, pixelIndex, r, g, b, a);
                pixelIndex++;
                var hash = HashIndex(r, g, b, a);
                index[hash * 4] = r; index[hash * 4 + 1] = g; index[hash * 4 + 2] = b; index[hash * 4 + 3] = a;
            }

            if (pos + 8 > data.Length)
                throw new ImageDecodeException("truncated", pos, "QOI end marker is truncated.");
            for (var i = 0; i < 7; i++)
                if (data[pos + i] != 0)
                    throw new ImageDecodeException("bad-end-marker", pos + i, "QOI end marker is malformed.");
            if (data[pos + 7] != 1)
                throw new ImageDecodeException("bad-end-marker", pos + 7, "QOI end marker is malformed.");
        }
        catch
        {
            surface.Dispose();
            throw;
        }

        return new ImageSource([new ImageFrame(surface)]);
    }

    private static int HashIndex(byte r, byte g, byte b, byte a) => (r * 3 + g * 5 + b * 7 + a * 11) & 0x3F;

    private static void WritePixel(PixelSurface surface, int rowWidth, long pixelIndex, byte r, byte g, byte b, byte a)
    {
        var y = (int)(pixelIndex / rowWidth);
        var x = (int)(pixelIndex % rowWidth);
        var d = surface.GetRow(y).Slice(x * 4, 4);
        d[0] = r; d[1] = g; d[2] = b; d[3] = a;
    }
}
