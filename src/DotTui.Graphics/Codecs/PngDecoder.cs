// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DotTui;

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Managed PNG/APNG decoder. Supports color types 0/2/3/4/6, bit depths 1/2/4/8/16, all five
/// scanline filter types, Adam7 interlacing, tRNS transparency, and APNG animation (acTL/fcTL/fdAT)
/// with dispose-op (none/background/previous) and blend-op (source/over) compositing.
///
/// Zlib inflation of IDAT/fdAT payloads uses <see cref="ZLibStream"/> (BCL, not a third-party codec).
/// CRC32 validation is a hand-written implementation (PNG/zlib polynomial 0xEDB88320).
///
/// Note on frame materialization: <see cref="ImageSource"/> is a sealed type whose constructor takes
/// an already-realized <c>ImageFrame[]</c> with no hook to populate a frame after construction, and
/// <see cref="ImageFrame"/> is likewise sealed with no post-construction pixel assignment. True
/// "decode pixels only on first GetFrameAsync(index) call" is therefore not achievable without
/// modifying those frozen types. This decoder instead decodes every frame's composited pixels once,
/// inside DecodeAsync (unavoidable anyway for APNG: each frame's canvas depends on the disposal state
/// left by every prior frame), while still enforcing <see cref="ImageDecodeOptions.MaxLiveBytes"/> as a
/// running total across frames — decoding fails fast the moment the cumulative retained-frame memory
/// would exceed the budget, rather than decoding every frame first and checking after the fact.
/// </summary>
public sealed class PngDecoder : IImageDecoder
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>Decoder registration id: <c>"png"</c>.</summary>
    public string Id => "png";

    /// <summary>Returns <see langword="true"/> when <paramref name="header"/> begins with the 8-byte PNG signature.</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) => header.Length >= 8 && header[..8].SequenceEqual(Signature);

    /// <summary>Reads <paramref name="input"/> fully and decodes it into one <see cref="ImageFrame"/> per
    /// APNG animation frame (or a single frame for a plain PNG), composited per each frame's dispose/blend op.</summary>
    /// <param name="input">The stream to read the encoded PNG/APNG data from.</param>
    /// <param name="options">Limits applied while decoding, including <see cref="ImageDecodeOptions.MaxLiveBytes"/>,
    /// which is enforced as a running total across every decoded frame.</param>
    /// <param name="cancellationToken">Cancels the read/decode.</param>
    /// <returns>The decoded, possibly multi-frame <see cref="ImageSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageDecodeException">The data is truncated, has an invalid CRC, or exceeds <paramref name="options"/>'s pixel/byte budget.</exception>
    /// <exception cref="UnsupportedImageFormatException">The PNG uses an unsupported color type or bit depth.</exception>
    public async ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.CanSeek) input.Position = 0;
        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var frames = Decode(buffer.ToArray(), options, cancellationToken);
        return new ImageSource(frames);
    }

    private static ImageFrame[] Decode(byte[] data, ImageDecodeOptions options, CancellationToken cancellationToken)
    {
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(Signature))
            throw new UnsupportedImageFormatException("Not a PNG stream (missing PNG signature).");

        var pos = 8;
        IhdrInfo? ihdr = null;
        byte[]? palette = null;
        byte[]? trns = null;
        AcTlInfo? acTl = null;
        var defaultIdat = new List<byte>();
        var defaultIdatOffset = -1L;
        var frames = new List<FrameBuilder>();
        FrameBuilder? openFrame = null;
        var haveSeenIdat = false;
        var isFirstChunk = true;
        var ended = false;

        while (!ended)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pos + 8 > data.Length)
                throw new ImageDecodeException("truncated", pos, "Unexpected end of PNG stream while reading a chunk header.");
            var chunkStart = pos;
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            var type = Encoding.ASCII.GetString(data.AsSpan(pos + 4, 4));
            pos += 8;
            if (length > int.MaxValue - 4 || pos + (long)length + 4 > data.Length)
                throw new ImageDecodeException("truncated", chunkStart, $"Chunk '{type}' declares length {length} beyond the end of the stream.");
            var dataLength = (int)length;
            var chunkData = data.AsSpan(pos, dataLength);
            pos += dataLength;
            var storedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            var computedCrc = Crc32.Compute(data.AsSpan(chunkStart + 4, dataLength + 4));
            if (storedCrc != computedCrc)
                throw new ImageDecodeException("bad-crc", chunkStart, $"CRC mismatch for chunk '{type}' at offset {chunkStart}: expected 0x{storedCrc:X8}, computed 0x{computedCrc:X8}.");
            pos += 4;

            if (isFirstChunk && type != "IHDR")
                throw new ImageDecodeException("invalid-ihdr", chunkStart, "The first chunk of a PNG stream must be IHDR.");
            isFirstChunk = false;

            switch (type)
            {
                case "IHDR":
                    if (ihdr is not null) throw new ImageDecodeException("invalid-ihdr", chunkStart, "Duplicate IHDR chunk.");
                    ihdr = ParseIhdr(chunkData, chunkStart, options);
                    break;
                case "PLTE":
                    palette = chunkData.ToArray();
                    break;
                case "tRNS":
                    trns = chunkData.ToArray();
                    break;
                case "acTL":
                    acTl = ParseAcTl(chunkData, chunkStart);
                    break;
                case "IDAT":
                    haveSeenIdat = true;
                    if (openFrame is { ExpectsIdat: true })
                    {
                        openFrame.FirstChunkOffset ??= chunkStart;
                        openFrame.DataChunks.Add(chunkData.ToArray());
                    }
                    else
                    {
                        if (defaultIdatOffset < 0) defaultIdatOffset = chunkStart;
                        defaultIdat.AddRange(chunkData.ToArray());
                    }
                    break;
                case "fcTL":
                    {
                        if (ihdr is null) throw new ImageDecodeException("invalid-fctl", chunkStart, "fcTL chunk encountered before IHDR.");
                        var fc = ParseFcTl(chunkData, chunkStart, ihdr.Value);
                        var fb = new FrameBuilder(fc) { ExpectsIdat = !haveSeenIdat && frames.Count == 0 };
                        frames.Add(fb);
                        openFrame = fb;
                        break;
                    }
                case "fdAT":
                    {
                        if (openFrame is null) throw new ImageDecodeException("invalid-fdat", chunkStart, "fdAT chunk without a preceding fcTL.");
                        if (chunkData.Length < 4) throw new ImageDecodeException("invalid-fdat", chunkStart, "fdAT chunk shorter than its 4-byte sequence number.");
                        openFrame.FirstChunkOffset ??= chunkStart;
                        openFrame.DataChunks.Add(chunkData[4..].ToArray());
                        break;
                    }
                case "IEND":
                    ended = true;
                    break;
                default:
                    break; // Ancillary/unknown chunks are parsed for length/CRC only and otherwise ignored.
            }
        }

        if (ihdr is null)
            throw new ImageDecodeException("invalid-ihdr", 8, "PNG stream has no IHDR chunk.");
        var header = ihdr.Value;

        var descriptors = new List<(int X, int Y, int W, int H, byte Dispose, byte Blend, byte[] Compressed, long Offset)>();
        if (acTl is not null && frames.Count > 0)
        {
            foreach (var fb in frames)
                descriptors.Add((fb.Info.XOffset, fb.Info.YOffset, fb.Info.Width, fb.Info.Height, fb.Info.DisposeOp, fb.Info.BlendOp, Concat(fb.DataChunks), fb.FirstChunkOffset ?? 0));
        }
        else
        {
            descriptors.Add((0, 0, header.Width, header.Height, 0, 0, defaultIdat.ToArray(), defaultIdatOffset < 0 ? 0 : defaultIdatOffset));
        }

        if (descriptors.Count == 0)
            throw new ImageDecodeException("no-image-data", pos, "PNG stream contains no image data.");

        var canvas = new byte[checked(header.Width * header.Height * 4)];
        var frameByteSize = checked((long)header.Width * header.Height * 4);
        var completed = new List<ImageFrame>(descriptors.Count);
        var liveBytes = 0L;
        try
        {
            foreach (var d in descriptors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backup = d.Dispose == 2 ? CopyRegion(canvas, header.Width, d.X, d.Y, d.W, d.H) : null;
                var framePixels = DecodeFramePixels(d.Compressed, header, palette, trns, d.W, d.H, d.Offset);

                if (d.Blend == 1) BlendOverRegion(canvas, header.Width, d.X, d.Y, d.W, d.H, framePixels);
                else WriteRegion(canvas, header.Width, d.X, d.Y, d.W, d.H, framePixels);

                liveBytes += frameByteSize;
                if (liveBytes > options.MaxLiveBytes)
                    throw new ImageDecodeException("live-bytes-exceeded", d.Offset, $"Decoded APNG frame memory ({liveBytes} bytes so far) exceeds the {options.MaxLiveBytes}-byte live budget.");

                var surface = new PixelSurface(header.Width, header.Height);
                for (var row = 0; row < header.Height; row++)
                    canvas.AsSpan(row * header.Width * 4, header.Width * 4).CopyTo(surface.GetRow(row));
                completed.Add(new ImageFrame(surface));

                switch (d.Dispose)
                {
                    case 1: ClearRegion(canvas, header.Width, d.X, d.Y, d.W, d.H); break;
                    case 2: WriteRegion(canvas, header.Width, d.X, d.Y, d.W, d.H, backup!); break;
                }
            }
        }
        catch
        {
            foreach (var f in completed) f.Dispose();
            throw;
        }

        return [.. completed];
    }

    // ---- chunk parsing ----------------------------------------------------------------

    private readonly record struct IhdrInfo(int Width, int Height, int BitDepth, int ColorType, int InterlaceMethod);
    private readonly record struct AcTlInfo(int NumFrames, int NumPlays);
    private readonly record struct FcTlInfo(uint SequenceNumber, int Width, int Height, int XOffset, int YOffset, ushort DelayNum, ushort DelayDen, byte DisposeOp, byte BlendOp);

    private sealed class FrameBuilder(FcTlInfo info)
    {
        public FcTlInfo Info { get; } = info;
        public bool ExpectsIdat;
        public long? FirstChunkOffset;
        public List<byte[]> DataChunks { get; } = [];
    }

    private static IhdrInfo ParseIhdr(ReadOnlySpan<byte> data, long offset, ImageDecodeOptions options)
    {
        if (data.Length != 13) throw new ImageDecodeException("invalid-ihdr", offset, $"IHDR chunk must be 13 bytes, was {data.Length}.");
        var width = (int)BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
        var height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
        var bitDepth = data[8];
        var colorType = data[9];
        var compressionMethod = data[10];
        var filterMethod = data[11];
        var interlaceMethod = data[12];
        if (width <= 0 || height <= 0)
            throw new ImageDecodeException("invalid-ihdr", offset, $"PNG width/height must be positive (was {width}x{height}).");
        if (compressionMethod != 0)
            throw new ImageDecodeException("invalid-ihdr", offset, $"Unsupported PNG compression method {compressionMethod}.");
        if (filterMethod != 0)
            throw new ImageDecodeException("invalid-ihdr", offset, $"Unsupported PNG filter method {filterMethod}.");
        if (interlaceMethod is not (0 or 1))
            throw new ImageDecodeException("invalid-ihdr", offset, $"Unsupported PNG interlace method {interlaceMethod}.");
        if (colorType is not (0 or 2 or 3 or 4 or 6))
            throw new ImageDecodeException("invalid-ihdr", offset, $"PNG color type {colorType} is not a recognized value.");
        var validDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            4 => bitDepth is 8 or 16,
            6 => bitDepth is 8 or 16,
            _ => false,
        };
        if (!validDepth)
            throw new ImageDecodeException("invalid-ihdr", offset, $"Bit depth {bitDepth} is not valid for PNG color type {colorType}.");
        if ((long)width * height > options.MaxDecodedPixels)
            throw new ImageDecodeException("pixel-budget-exceeded", offset, $"PNG dimensions {width}x{height} ({(long)width * height} pixels) exceed the {options.MaxDecodedPixels}-pixel decode budget.");
        return new IhdrInfo(width, height, bitDepth, colorType, interlaceMethod);
    }

    private static AcTlInfo ParseAcTl(ReadOnlySpan<byte> data, long offset)
    {
        if (data.Length != 8) throw new ImageDecodeException("invalid-actl", offset, $"acTL chunk must be 8 bytes, was {data.Length}.");
        var numFrames = (int)BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
        var numPlays = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
        if (numFrames <= 0) throw new ImageDecodeException("invalid-actl", offset, "acTL numFrames must be positive.");
        return new AcTlInfo(numFrames, numPlays);
    }

    private static FcTlInfo ParseFcTl(ReadOnlySpan<byte> data, long offset, IhdrInfo header)
    {
        if (data.Length != 26) throw new ImageDecodeException("invalid-fctl", offset, $"fcTL chunk must be 26 bytes, was {data.Length}.");
        var seq = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
        var w = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
        var h = (int)BinaryPrimitives.ReadUInt32BigEndian(data[8..12]);
        var x = (int)BinaryPrimitives.ReadUInt32BigEndian(data[12..16]);
        var y = (int)BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
        var delayNum = BinaryPrimitives.ReadUInt16BigEndian(data[20..22]);
        var delayDen = BinaryPrimitives.ReadUInt16BigEndian(data[22..24]);
        var disposeOp = data[24];
        var blendOp = data[25];
        if (w <= 0 || h <= 0 || x < 0 || y < 0 || (long)x + w > header.Width || (long)y + h > header.Height)
            throw new ImageDecodeException("invalid-fctl", offset, $"fcTL frame rectangle ({x},{y},{w},{h}) falls outside the {header.Width}x{header.Height} canvas.");
        if (disposeOp > 2) throw new ImageDecodeException("invalid-fctl", offset, $"Unknown APNG dispose_op {disposeOp}.");
        if (blendOp > 1) throw new ImageDecodeException("invalid-fctl", offset, $"Unknown APNG blend_op {blendOp}.");
        return new FcTlInfo(seq, w, h, x, y, delayNum, delayDen, disposeOp, blendOp);
    }

    private static byte[] Concat(List<byte[]> chunks)
    {
        var total = 0;
        foreach (var c in chunks) total += c.Length;
        var result = new byte[total];
        var offset = 0;
        foreach (var c in chunks) { c.CopyTo(result, offset); offset += c.Length; }
        return result;
    }

    private static int ChannelsFor(int colorType) => colorType switch
    {
        0 => 1,
        2 => 3,
        3 => 1,
        4 => 2,
        6 => 4,
        _ => throw new ImageDecodeException("invalid-ihdr", 0, $"PNG color type {colorType} is not a recognized value."),
    };

    // ---- pixel decode -------------------------------------------------------------------

    private static readonly (int StartX, int StartY, int StepX, int StepY)[] Adam7Passes =
    [
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    ];

    private static int ComputePassDim(int dim, int start, int step) => dim <= start ? 0 : (dim - start + step - 1) / step;

    private static byte[] DecodeFramePixels(byte[] compressed, IhdrInfo header, byte[]? palette, byte[]? trns, int frameWidth, int frameHeight, long offsetHint)
    {
        var channels = ChannelsFor(header.ColorType);
        var bitDepth = header.BitDepth;
        var expectedSize = ExpectedInflatedByteCount(frameWidth, frameHeight, channels, bitDepth, header.InterlaceMethod);
        var inflated = InflateBounded(compressed, expectedSize, offsetHint);

        var output = new byte[checked(frameWidth * frameHeight * 4)];
        var cursor = 0;
        if (header.InterlaceMethod == 1)
        {
            foreach (var (startX, startY, stepX, stepY) in Adam7Passes)
            {
                var passWidth = ComputePassDim(frameWidth, startX, stepX);
                var passHeight = ComputePassDim(frameHeight, startY, stepY);
                if (passWidth == 0 || passHeight == 0) continue;
                var rowBytes = (passWidth * channels * bitDepth + 7) / 8;
                var bpp = (channels * bitDepth + 7) / 8;
                var passPixels = DecodePlainPass(inflated, ref cursor, passWidth, passHeight, rowBytes, bpp, channels, bitDepth, header.ColorType, palette, trns, offsetHint);
                ScatterPass(output, frameWidth, passPixels, passWidth, passHeight, startX, startY, stepX, stepY);
            }
        }
        else
        {
            var rowBytes = (frameWidth * channels * bitDepth + 7) / 8;
            var bpp = (channels * bitDepth + 7) / 8;
            var passPixels = DecodePlainPass(inflated, ref cursor, frameWidth, frameHeight, rowBytes, bpp, channels, bitDepth, header.ColorType, palette, trns, offsetHint);
            passPixels.CopyTo(output.AsSpan());
        }
        return output;
    }
    /// <summary>
    /// Computes the exact number of bytes a fully-inflated PNG image data stream must contain for a
    /// frame of the given dimensions: one filter-type byte plus the per-row byte count for each
    /// scanline, summed across all seven Adam7 passes when interlaced (matching this class's own pass
    /// loop above, and <see cref="DecodePlainPass"/>'s per-row consumption, exactly), or a single pass
    /// otherwise. Computed with checked arithmetic so a pathological declared size overflows loudly
    /// rather than wrapping.
    /// </summary>
    private static long ExpectedInflatedByteCount(int frameWidth, int frameHeight, int channels, int bitDepth, int interlaceMethod)
    {
        if (interlaceMethod != 1)
        {
            var rowBytes = (frameWidth * channels * bitDepth + 7) / 8;
            return checked((1L + rowBytes) * frameHeight);
        }
        var total = 0L;
        foreach (var (startX, startY, stepX, stepY) in Adam7Passes)
        {
            var passWidth = ComputePassDim(frameWidth, startX, stepX);
            var passHeight = ComputePassDim(frameHeight, startY, stepY);
            if (passWidth == 0 || passHeight == 0) continue;
            var rowBytes = (passWidth * channels * bitDepth + 7) / 8;
            total = checked(total + (1L + rowBytes) * passHeight);
        }
        return total;
    }

    /// <summary>
    /// Inflates <paramref name="compressed"/> into a buffer sized exactly to
    /// <paramref name="expectedSize"/> bytes: the exact raw scanline byte count the declared (and
    /// already pixel-budget-checked) frame dimensions require. Bounding the destination buffer to that
    /// size before decompression runs, rather than materializing whatever the zlib stream produces,
    /// means a crafted IDAT/fdAT chunk with an extreme compression ratio can never grow the allocation
    /// beyond what the declared dimensions justify. Throws <see cref="ImageDecodeException"/> if the
    /// stream yields fewer bytes than expected (truncated image data, code "truncated-scanlines") or if
    /// any byte remains once the buffer is full (the declared dimensions understate the actual
    /// compressed payload, code "inflate-overflow").
    /// </summary>
    private static byte[] InflateBounded(byte[] compressed, long expectedSize, long offsetHint)
    {
        var buffer = new byte[checked((int)expectedSize)];
        try
        {
            using var source = new MemoryStream(compressed);
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = zlib.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0) break;
                totalRead += read;
            }
            if (totalRead < buffer.Length)
                throw new ImageDecodeException("truncated-scanlines", offsetHint, $"PNG inflated data produced {totalRead} bytes but the declared dimensions require {buffer.Length}.");
            if (zlib.ReadByte() != -1)
                throw new ImageDecodeException("inflate-overflow", offsetHint, $"PNG inflated data exceeds the {buffer.Length} bytes the declared dimensions require.");
        }
        catch (InvalidDataException ex)
        {
            throw new ImageDecodeException("bad-zlib-stream", offsetHint, $"Failed to inflate PNG image data: {ex.Message}");
        }
        return buffer;
    }

    private static byte[] DecodePlainPass(byte[] inflated, ref int cursor, int w, int h, int rowBytes, int bpp, int channels, int bitDepth, int colorType, byte[]? palette, byte[]? trns, long offsetHint)
    {
        var result = new byte[checked(w * h * 4)];
        var prev = new byte[rowBytes];
        var curr = new byte[rowBytes];
        var samples = new int[w * channels];
        for (var y = 0; y < h; y++)
        {
            if (cursor + 1 + rowBytes > inflated.Length)
                throw new ImageDecodeException("truncated-scanlines", offsetHint, "PNG inflated data ended before all scanlines were read.");
            var filterType = inflated[cursor];
            cursor++;
            inflated.AsSpan(cursor, rowBytes).CopyTo(curr);
            cursor += rowBytes;
            Unfilter(filterType, curr, prev, bpp, offsetHint);
            UnpackSamplesInto(curr, samples, w, channels, bitDepth);
            WriteRow(result, y, w, samples, channels, colorType, bitDepth, palette, trns);
            (prev, curr) = (curr, prev);
        }
        return result;
    }

    private static void Unfilter(byte filterType, byte[] curr, byte[] prev, int bpp, long offsetHint)
    {
        switch (filterType)
        {
            case 0:
                break;
            case 1:
                for (var x = 0; x < curr.Length; x++)
                {
                    var a = x >= bpp ? curr[x - bpp] : 0;
                    curr[x] = (byte)(curr[x] + a);
                }
                break;
            case 2:
                for (var x = 0; x < curr.Length; x++)
                    curr[x] = (byte)(curr[x] + prev[x]);
                break;
            case 3:
                for (var x = 0; x < curr.Length; x++)
                {
                    var a = x >= bpp ? curr[x - bpp] : 0;
                    int b = prev[x];
                    curr[x] = (byte)(curr[x] + (byte)((a + b) / 2));
                }
                break;
            case 4:
                for (var x = 0; x < curr.Length; x++)
                {
                    var a = x >= bpp ? curr[x - bpp] : 0;
                    int b = prev[x];
                    var c = x >= bpp ? prev[x - bpp] : 0;
                    curr[x] = (byte)(curr[x] + Paeth(a, b, c));
                }
                break;
            default:
                throw new ImageDecodeException("invalid-filter-type", offsetHint, $"Unknown PNG scanline filter type {filterType}.");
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

    private static void UnpackSamplesInto(byte[] row, int[] samples, int w, int channels, int bitDepth)
    {
        var count = w * channels;
        if (bitDepth == 16)
        {
            for (var i = 0; i < count; i++) samples[i] = (row[i * 2] << 8) | row[i * 2 + 1];
        }
        else if (bitDepth == 8)
        {
            for (var i = 0; i < count; i++) samples[i] = row[i];
        }
        else
        {
            var mask = (1 << bitDepth) - 1;
            for (var i = 0; i < count; i++)
            {
                var bitPos = i * bitDepth;
                var byteIndex = bitPos >> 3;
                var bitOffset = 8 - bitDepth - (bitPos & 7);
                samples[i] = (row[byteIndex] >> bitOffset) & mask;
            }
        }
    }

    private static byte GrayScaleFactor(int bitDepth) => bitDepth switch { 1 => 255, 2 => 85, 4 => 17, 8 => 1, _ => 1 };
    private static byte Scale16To8(int sample16) => (byte)((sample16 * 255 + 32767) / 65535);

    private static void WriteRow(byte[] result, int y, int w, int[] samples, int channels, int colorType, int bitDepth, byte[]? palette, byte[]? trns)
    {
        var rowOffset = y * w * 4;
        switch (colorType)
        {
            case 0:
                {
                    var scale = GrayScaleFactor(bitDepth);
                    int? trnsGray = trns is { Length: >= 2 } ? (trns[0] << 8) | trns[1] : null;
                    for (var x = 0; x < w; x++)
                    {
                        var raw = samples[x];
                        var g = bitDepth == 16 ? Scale16To8(raw) : (byte)(raw * scale);
                        var a = trnsGray.HasValue && raw == trnsGray.Value ? (byte)0 : (byte)255;
                        var o = rowOffset + x * 4;
                        result[o] = g; result[o + 1] = g; result[o + 2] = g; result[o + 3] = a;
                    }
                    break;
                }
            case 2:
                {
                    int? trR = null, trG = null, trB = null;
                    if (trns is { Length: >= 6 })
                    {
                        trR = (trns[0] << 8) | trns[1];
                        trG = (trns[2] << 8) | trns[3];
                        trB = (trns[4] << 8) | trns[5];
                    }
                    for (var x = 0; x < w; x++)
                    {
                        var ri = samples[x * 3]; var gi = samples[x * 3 + 1]; var bi = samples[x * 3 + 2];
                        var r = bitDepth == 16 ? Scale16To8(ri) : (byte)ri;
                        var g = bitDepth == 16 ? Scale16To8(gi) : (byte)gi;
                        var b = bitDepth == 16 ? Scale16To8(bi) : (byte)bi;
                        var a = trR.HasValue && ri == trR && gi == trG && bi == trB ? (byte)0 : (byte)255;
                        var o = rowOffset + x * 4;
                        result[o] = r; result[o + 1] = g; result[o + 2] = b; result[o + 3] = a;
                    }
                    break;
                }
            case 3:
                {
                    if (palette is null) throw new ImageDecodeException("missing-palette", 0, "Palette color type (3) requires a PLTE chunk.");
                    for (var x = 0; x < w; x++)
                    {
                        var idx = samples[x];
                        if (idx * 3 + 2 >= palette.Length)
                            throw new ImageDecodeException("palette-index-out-of-range", 0, $"Palette index {idx} exceeds the palette of {palette.Length / 3} entries.");
                        var r = palette[idx * 3]; var g = palette[idx * 3 + 1]; var b = palette[idx * 3 + 2];
                        var a = trns is not null && idx < trns.Length ? trns[idx] : (byte)255;
                        var o = rowOffset + x * 4;
                        result[o] = r; result[o + 1] = g; result[o + 2] = b; result[o + 3] = a;
                    }
                    break;
                }
            case 4:
                {
                    for (var x = 0; x < w; x++)
                    {
                        var gi = samples[x * 2]; var ai = samples[x * 2 + 1];
                        var g = bitDepth == 16 ? Scale16To8(gi) : (byte)gi;
                        var a = bitDepth == 16 ? Scale16To8(ai) : (byte)ai;
                        var o = rowOffset + x * 4;
                        result[o] = g; result[o + 1] = g; result[o + 2] = g; result[o + 3] = a;
                    }
                    break;
                }
            case 6:
                {
                    for (var x = 0; x < w; x++)
                    {
                        var ri = samples[x * 4]; var gi = samples[x * 4 + 1]; var bi = samples[x * 4 + 2]; var ai = samples[x * 4 + 3];
                        var r = bitDepth == 16 ? Scale16To8(ri) : (byte)ri;
                        var g = bitDepth == 16 ? Scale16To8(gi) : (byte)gi;
                        var b = bitDepth == 16 ? Scale16To8(bi) : (byte)bi;
                        var a = bitDepth == 16 ? Scale16To8(ai) : (byte)ai;
                        var o = rowOffset + x * 4;
                        result[o] = r; result[o + 1] = g; result[o + 2] = b; result[o + 3] = a;
                    }
                    break;
                }
        }
    }

    private static void ScatterPass(byte[] output, int frameWidth, byte[] passPixels, int passWidth, int passHeight, int startX, int startY, int stepX, int stepY)
    {
        for (var py = 0; py < passHeight; py++)
        {
            var destY = startY + py * stepY;
            var srcRow = py * passWidth * 4;
            for (var px = 0; px < passWidth; px++)
            {
                var destX = startX + px * stepX;
                var srcOff = srcRow + px * 4;
                var dstOff = (destY * frameWidth + destX) * 4;
                output[dstOff] = passPixels[srcOff];
                output[dstOff + 1] = passPixels[srcOff + 1];
                output[dstOff + 2] = passPixels[srcOff + 2];
                output[dstOff + 3] = passPixels[srcOff + 3];
            }
        }
    }

    // ---- APNG canvas compositing ----------------------------------------------------------

    private static void WriteRegion(byte[] canvas, int canvasWidth, int x, int y, int w, int h, byte[] region)
    {
        for (var row = 0; row < h; row++)
        {
            var src = region.AsSpan(row * w * 4, w * 4);
            var dst = canvas.AsSpan(((y + row) * canvasWidth + x) * 4, w * 4);
            src.CopyTo(dst);
        }
    }

    private static void ClearRegion(byte[] canvas, int canvasWidth, int x, int y, int w, int h)
    {
        for (var row = 0; row < h; row++)
            canvas.AsSpan(((y + row) * canvasWidth + x) * 4, w * 4).Clear();
    }

    private static byte[] CopyRegion(byte[] canvas, int canvasWidth, int x, int y, int w, int h)
    {
        var result = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
            canvas.AsSpan(((y + row) * canvasWidth + x) * 4, w * 4).CopyTo(result.AsSpan(row * w * 4, w * 4));
        return result;
    }

    private static void BlendOverRegion(byte[] canvas, int canvasWidth, int x, int y, int w, int h, byte[] region)
    {
        for (var row = 0; row < h; row++)
        {
            var dstRowStart = ((y + row) * canvasWidth + x) * 4;
            var srcRowStart = row * w * 4;
            for (var col = 0; col < w; col++)
            {
                var dst = dstRowStart + col * 4;
                var src = srcRowStart + col * 4;
                var srcA = region[src + 3];
                if (srcA == 255)
                {
                    canvas[dst] = region[src]; canvas[dst + 1] = region[src + 1]; canvas[dst + 2] = region[src + 2]; canvas[dst + 3] = 255;
                }
                else if (srcA == 0)
                {
                    // Fully transparent source: destination is unchanged.
                }
                else
                {
                    int dstA = canvas[dst + 3];
                    var outA = srcA + dstA * (255 - srcA) / 255;
                    if (outA == 0)
                    {
                        canvas[dst] = 0; canvas[dst + 1] = 0; canvas[dst + 2] = 0; canvas[dst + 3] = 0;
                    }
                    else
                    {
                        canvas[dst] = (byte)((region[src] * srcA + canvas[dst] * dstA * (255 - srcA) / 255) / outA);
                        canvas[dst + 1] = (byte)((region[src + 1] * srcA + canvas[dst + 1] * dstA * (255 - srcA) / 255) / outA);
                        canvas[dst + 2] = (byte)((region[src + 2] * srcA + canvas[dst + 2] * dstA * (255 - srcA) / 255) / outA);
                        canvas[dst + 3] = (byte)outA;
                    }
                }
            }
        }
    }
}

/// <summary>Hand-written CRC-32 (zlib/PNG variant, polynomial 0xEDB88320) used to validate PNG chunk checksums.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
            c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
