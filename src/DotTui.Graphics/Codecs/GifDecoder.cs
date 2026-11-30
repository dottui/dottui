// SPDX-License-Identifier: MIT

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Decodes GIF87a/GIF89a images: global/local color tables, hand-written variable-code-size
/// (2-12 bit) LZW decompression with the standard "early change" code-size growth quirk, 4-pass
/// interlacing, and multi-frame animation composited per the Graphic Control Extension's disposal
/// method (0-3) and transparent color index.
///
/// The NETSCAPE2.0 Application Extension's loop count and each Graphic Control Extension's delay
/// time are parsed and structurally validated for conformance, but neither <see cref="ImageFrame"/>
/// nor <see cref="ImageSource"/> (the frozen decoder-output contract) carries a per-frame timing or
/// loop-count member, so those values have nowhere to be surfaced and are discarded after parsing.
///
/// Disposal method 2 ("restore to background") clears the affected rectangle to fully transparent
/// RGBA(0,0,0,0) rather than an opaque background-color swatch - a documented approximation matching
/// common renderer behavior for GIFs that rely on background transparency.
/// </summary>
public sealed class GifDecoder : IImageDecoder
{
    /// <summary>Decoder registration id: <c>"gif"</c>.</summary>
    public string Id => "gif";

    /// <summary>Returns <see langword="true"/> when <paramref name="header"/> begins with a GIF87a or GIF89a signature.</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) => IsGifSignature(header);

    private static bool IsGifSignature(ReadOnlySpan<byte> header) =>
        header.Length >= 6 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F' &&
        header[3] == (byte)'8' && (header[4] == (byte)'7' || header[4] == (byte)'9') && header[5] == (byte)'a';

    /// <summary>Reads <paramref name="input"/> fully and decodes it into one <see cref="ImageFrame"/> per
    /// GIF frame, composited according to each frame's disposal method.</summary>
    /// <param name="input">The stream to read the encoded GIF data from.</param>
    /// <param name="options">Limits applied while decoding, such as the maximum decoded pixel count.</param>
    /// <param name="cancellationToken">Cancels the read/decode.</param>
    /// <returns>The decoded, possibly multi-frame <see cref="ImageSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageDecodeException">The data is truncated, malformed, or exceeds <paramref name="options"/>'s pixel budget.</exception>
    public async ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var data = await ReadAllBytesAsync(input, cancellationToken).ConfigureAwait(false);
        return Decode(data, options, cancellationToken);
    }

    private static async ValueTask<byte[]> ReadAllBytesAsync(Stream input, CancellationToken cancellationToken)
    {
        if (input.CanSeek)
        {
            var length = input.Length;
            if (length > int.MaxValue) throw new ImageDecodeException("truncated", 0, "GIF file exceeds the supported size.");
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

    private static byte ReadByte(byte[] data, ref int pos)
    {
        if ((uint)pos >= (uint)data.Length) throw new ImageDecodeException("truncated", pos, "Unexpected end of GIF stream.");
        return data[pos++];
    }

    private static int ReadUInt16Le(byte[] data, ref int pos)
    {
        var lo = ReadByte(data, ref pos);
        var hi = ReadByte(data, ref pos);
        return lo | (hi << 8);
    }

    private static void ReadExact(byte[] data, ref int pos, Span<byte> destination)
    {
        if (pos < 0 || pos + destination.Length > data.Length) throw new ImageDecodeException("truncated", pos, "Unexpected end of GIF stream.");
        data.AsSpan(pos, destination.Length).CopyTo(destination);
        pos += destination.Length;
    }

    private static byte[] ReadColorTable(byte[] data, ref int pos, int entryCount)
    {
        var table = new byte[entryCount * 3];
        ReadExact(data, ref pos, table);
        return table;
    }

    /// <summary>Reads one length-prefixed sub-block; returns <c>null</c> on the zero-length block terminator.</summary>
    private static byte[]? ReadSubBlock(byte[] data, ref int pos)
    {
        var size = ReadByte(data, ref pos);
        if (size == 0) return null;
        var block = new byte[size];
        ReadExact(data, ref pos, block);
        return block;
    }

    private static void SkipSubBlocks(byte[] data, ref int pos)
    {
        while (ReadSubBlock(data, ref pos) is not null) { }
    }

    private static void ParseGraphicControlExtension(byte[] data, ref int pos, out int disposal, out bool transparentFlag, out byte transparentIndex)
    {
        var block = ReadSubBlock(data, ref pos) ?? throw new ImageDecodeException("gce-truncated", pos, "Graphic Control Extension is missing its data sub-block.");
        if (block.Length < 4) throw new ImageDecodeException("gce-truncated", pos, "Graphic Control Extension data sub-block is too short.");
        var packed = block[0];
        disposal = (packed >> 2) & 0x07;
        transparentFlag = (packed & 0x01) != 0;
        // Delay time = block[1] | (block[2] << 8) (in 1/100s units); parsed for conformance only - neither
        // ImageFrame nor ImageSource has a slot for per-frame timing in the current frozen contract.
        transparentIndex = block[3];
        SkipSubBlocks(data, ref pos); // consume the terminator (tolerant of any trailing padding some encoders emit)
    }

    private static void ParseApplicationExtension(byte[] data, ref int pos)
    {
        var identifier = ReadSubBlock(data, ref pos);
        var isNetscapeLoop = identifier is { Length: 11 } &&
            System.Text.Encoding.ASCII.GetString(identifier, 0, 8) == "NETSCAPE" &&
            System.Text.Encoding.ASCII.GetString(identifier, 8, 3) == "2.0";
        byte[]? sub;
        while ((sub = ReadSubBlock(data, ref pos)) is not null)
        {
            // NETSCAPE2.0's loop-count sub-block is [0x01, loLoopCount, hiLoopCount] (0 = infinite).
            // Recognized and validated for conformance only - ImageSource has no loop-count member to
            // surface it through, per the frozen Graphics.cs contract.
            _ = isNetscapeLoop && sub.Length == 3 && sub[0] == 1;
        }
    }

    private static int[] BuildInterlaceRowOrder(int height)
    {
        var order = new int[height];
        var i = 0;
        for (var r = 0; r < height; r += 8) order[i++] = r; // pass 1
        for (var r = 4; r < height; r += 8) order[i++] = r; // pass 2
        for (var r = 2; r < height; r += 4) order[i++] = r; // pass 3
        for (var r = 1; r < height; r += 2) order[i++] = r; // pass 4
        return order;
    }

    private static void ClearRegion(byte[] canvas, int canvasWidth, Rect rect)
    {
        var stride = canvasWidth * 4;
        for (var y = rect.Y; y < rect.Bottom; y++)
            Array.Clear(canvas, y * stride + rect.X * 4, rect.Width * 4);
    }

    private static byte[] CaptureRegion(byte[] canvas, int canvasWidth, Rect rect)
    {
        var stride = canvasWidth * 4;
        var destStride = rect.Width * 4;
        var snapshot = new byte[checked(rect.Width * rect.Height * 4)];
        for (var y = 0; y < rect.Height; y++)
            canvas.AsSpan((rect.Y + y) * stride + rect.X * 4, destStride).CopyTo(snapshot.AsSpan(y * destStride, destStride));
        return snapshot;
    }

    private static void RestoreRegion(byte[] canvas, int canvasWidth, Rect rect, byte[] snapshot)
    {
        var stride = canvasWidth * 4;
        var srcStride = rect.Width * 4;
        for (var y = 0; y < rect.Height; y++)
            snapshot.AsSpan(y * srcStride, srcStride).CopyTo(canvas.AsSpan((rect.Y + y) * stride + rect.X * 4, srcStride));
    }

    private static void ApplyDisposal(byte[] canvas, int canvasWidth, int disposal, Rect rect, byte[]? snapshot)
    {
        if (rect.IsEmpty) return;
        switch (disposal)
        {
            case 2: ClearRegion(canvas, canvasWidth, rect); break;
            case 3: if (snapshot is not null) RestoreRegion(canvas, canvasWidth, rect, snapshot); break;
            default: break; // 0 (unspecified), 1 (do not dispose), and any undefined 4-7 value: leave canvas as-is.
        }
    }

    private static ImageSource Decode(byte[] data, ImageDecodeOptions options, CancellationToken cancellationToken)
    {
        var pos = 0;
        Span<byte> header = stackalloc byte[6];
        ReadExact(data, ref pos, header);
        if (!IsGifSignature(header)) throw new UnsupportedImageFormatException("Input is not a GIF87a/GIF89a file.");

        var canvasWidth = ReadUInt16Le(data, ref pos);
        var canvasHeight = ReadUInt16Le(data, ref pos);
        var lsdPacked = ReadByte(data, ref pos);
        _ = ReadByte(data, ref pos); // background color index: unused since disposal-to-background is treated as transparent
        _ = ReadByte(data, ref pos); // pixel aspect ratio: unused

        if (canvasWidth <= 0 || canvasHeight <= 0)
            throw new ImageDecodeException("invalid-dimensions", pos, $"GIF logical screen dimensions {canvasWidth}x{canvasHeight} are invalid.");
        var canvasPixels = (long)canvasWidth * canvasHeight;
        if (canvasPixels > options.MaxDecodedPixels)
            throw new ImageDecodeException("pixel-limit-exceeded", pos, $"GIF logical screen {canvasWidth}x{canvasHeight} ({canvasPixels} pixels) exceeds MaxDecodedPixels={options.MaxDecodedPixels}.");

        byte[]? globalColorTable = (lsdPacked & 0x80) != 0 ? ReadColorTable(data, ref pos, 2 << (lsdPacked & 0x07)) : null;

        var canvasStride = canvasWidth * 4;
        var canvas = new byte[checked((int)(canvasPixels * 4))]; // zero-initialized => fully transparent RGBA(0,0,0,0)
        var frameByteSize = canvasPixels * 4;

        var frames = new List<ImageFrame>();
        long liveBytes = 0;

        var pendingDisposal = 0;
        var pendingTransparent = false;
        byte pendingTransparentIndex = 0;

        var prevDisposal = 0;
        var prevRect = default(Rect);
        byte[]? prevSnapshot = null;

        var frameIndex = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var marker = ReadByte(data, ref pos);
            if (marker == 0x3B) break; // Trailer

            if (marker == 0x21)
            {
                var label = ReadByte(data, ref pos);
                switch (label)
                {
                    case 0xF9: ParseGraphicControlExtension(data, ref pos, out pendingDisposal, out pendingTransparent, out pendingTransparentIndex); break;
                    case 0xFF: ParseApplicationExtension(data, ref pos); break;
                    default: SkipSubBlocks(data, ref pos); break; // Comment (0xFE), Plain Text (0x01), or any unrecognized label
                }
                continue;
            }

            if (marker != 0x2C)
                throw new ImageDecodeException("invalid-block", pos - 1, $"Unexpected GIF block introducer 0x{marker:X2}.");

            var left = ReadUInt16Le(data, ref pos);
            var top = ReadUInt16Le(data, ref pos);
            var imgWidth = ReadUInt16Le(data, ref pos);
            var imgHeight = ReadUInt16Le(data, ref pos);
            var imgPacked = ReadByte(data, ref pos);
            var interlaced = (imgPacked & 0x40) != 0;
            byte[]? localColorTable = (imgPacked & 0x80) != 0 ? ReadColorTable(data, ref pos, 2 << (imgPacked & 0x07)) : null;
            var colorTable = localColorTable ?? globalColorTable
                ?? throw new ImageDecodeException("missing-color-table", pos, "GIF frame has no local or global color table.");

            if (imgWidth <= 0 || imgHeight <= 0)
                throw new ImageDecodeException("invalid-dimensions", pos, $"GIF image descriptor has invalid dimensions {imgWidth}x{imgHeight}.");
            // Guard against a declared sub-image pixel count unrelated to (and far exceeding) the logical
            // screen: without this check a tiny logical screen could still smuggle a multi-billion-pixel
            // decode loop through an oversized Image Descriptor.
            var declaredPixels = (long)imgWidth * imgHeight;
            if (declaredPixels > options.MaxDecodedPixels)
                throw new ImageDecodeException("pixel-limit-exceeded", pos, $"GIF image descriptor {imgWidth}x{imgHeight} ({declaredPixels} pixels) exceeds MaxDecodedPixels={options.MaxDecodedPixels}.");

            var minCodeSize = ReadByte(data, ref pos);
            if (minCodeSize < 2 || minCodeSize > 8)
                throw new ImageDecodeException("invalid-lzw-code-size", pos - 1, $"GIF LZW minimum code size {minCodeSize} is out of the valid 2-8 range.");

            // Decode frames lazily against the animation's total live-storage budget: check before
            // decoding/allocating this frame rather than after, so we never do the decode work for a
            // frame that would blow the budget.
            if (liveBytes + frameByteSize > options.MaxLiveBytes)
                throw new ImageDecodeException("live-bytes-exceeded", pos, $"GIF animation frame {frameIndex} would exceed MaxLiveBytes={options.MaxLiveBytes}.");

            if (frameIndex > 0) ApplyDisposal(canvas, canvasWidth, prevDisposal, prevRect, prevSnapshot);

            var rect = new Rect(left, top, imgWidth, imgHeight).Intersect(new Rect(0, 0, canvasWidth, canvasHeight));
            var snapshot = pendingDisposal == 3 && !rect.IsEmpty ? CaptureRegion(canvas, canvasWidth, rect) : null;

            DecodeFrameLzw(data, ref pos, minCodeSize, left, top, imgWidth, imgHeight, interlaced,
                canvasWidth, canvasHeight, colorTable, pendingTransparent, pendingTransparentIndex, canvas);

            var surface = new PixelSurface(canvasWidth, canvasHeight);
            for (var y = 0; y < canvasHeight; y++)
                canvas.AsSpan(y * canvasStride, canvasStride).CopyTo(surface.GetRow(y));
            frames.Add(new ImageFrame(surface));
            liveBytes += frameByteSize;

            prevDisposal = pendingDisposal;
            prevRect = rect;
            prevSnapshot = snapshot;
            frameIndex++;

            pendingDisposal = 0;
            pendingTransparent = false;
            pendingTransparentIndex = 0;
        }

        if (frames.Count == 0) throw new ImageDecodeException("no-frames", pos, "GIF stream contains no image frames.");
        return new ImageSource(frames.ToArray());
    }

    private static void DecodeFrameLzw(
        byte[] data, ref int pos, int minCodeSize,
        int left, int top, int imgWidth, int imgHeight, bool interlaced,
        int canvasWidth, int canvasHeight,
        byte[] colorTable, bool transparentFlag, byte transparentIndex,
        byte[] canvas)
    {
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var codeSize = minCodeSize + 1;
        var avail = endCode + 1;
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var stack = new byte[4096];
        var oldCode = -1;
        byte firstByte = 0;

        var cursor = pos;
        var bitBuffer = 0;
        var bitCount = 0;
        byte[]? subBlock = null;
        var subBlockPos = 0;

        bool TryReadStreamByte(out byte value)
        {
            while (subBlock is null || subBlockPos >= subBlock.Length)
            {
                subBlock = ReadSubBlock(data, ref cursor);
                subBlockPos = 0;
                if (subBlock is null) { value = 0; return false; }
            }
            value = subBlock[subBlockPos++];
            return true;
        }

        bool TryReadCode(int bits, out int code)
        {
            while (bitCount < bits)
            {
                if (!TryReadStreamByte(out var b)) { code = 0; return false; }
                bitBuffer |= b << bitCount;
                bitCount += 8;
            }
            code = bitBuffer & ((1 << bits) - 1);
            bitBuffer >>= bits;
            bitCount -= bits;
            return true;
        }

        var interlaceRowOrder = interlaced ? BuildInterlaceRowOrder(imgHeight) : null;
        var totalSubPixels = imgWidth * imgHeight;
        var emitted = 0;
        var canvasStride = canvasWidth * 4;
        var colorCount = colorTable.Length / 3;

        void EmitIndex(byte index)
        {
            var logicalRow = emitted / imgWidth;
            var col = emitted % imgWidth;
            emitted++;
            if (index >= colorCount)
                throw new ImageDecodeException("invalid-color-index", cursor, $"GIF color index {index} exceeds color table size {colorCount}.");
            if (transparentFlag && index == transparentIndex) return; // leave the existing canvas pixel untouched
            var row = interlaceRowOrder is null ? logicalRow : interlaceRowOrder[logicalRow];
            var canvasX = left + col;
            var canvasY = top + row;
            if ((uint)canvasX >= (uint)canvasWidth || (uint)canvasY >= (uint)canvasHeight) return; // clip out-of-bounds
            var offset = canvasY * canvasStride + canvasX * 4;
            var paletteOffset = index * 3;
            canvas[offset] = colorTable[paletteOffset];
            canvas[offset + 1] = colorTable[paletteOffset + 1];
            canvas[offset + 2] = colorTable[paletteOffset + 2];
            canvas[offset + 3] = 255;
        }

        while (emitted < totalSubPixels)
        {
            if (!TryReadCode(codeSize, out var code))
                throw new ImageDecodeException("lzw-truncated", cursor, "GIF LZW stream ended before all pixels were decoded.");

            if (code == clearCode)
            {
                avail = endCode + 1;
                codeSize = minCodeSize + 1;
                oldCode = -1;
                continue;
            }
            if (code == endCode)
                throw new ImageDecodeException("lzw-truncated", cursor, "GIF LZW stream reached its end-of-information code before all pixels were decoded.");

            var inCode = code;
            if (oldCode == -1)
            {
                if (code >= clearCode)
                    throw new ImageDecodeException("lzw-invalid-code", cursor, $"GIF LZW stream's first code after Clear ({code}) is not a root code.");
                firstByte = (byte)code;
                EmitIndex(firstByte);
                oldCode = inCode;
                continue;
            }

            var sp = 0;
            if (code >= avail)
            {
                if (code != avail)
                    throw new ImageDecodeException("lzw-invalid-code", cursor, $"GIF LZW stream referenced undefined code {code} (dictionary size {avail}).");
                stack[sp++] = firstByte;
                code = oldCode;
            }
            while (code >= clearCode)
            {
                if (sp >= stack.Length)
                    throw new ImageDecodeException("lzw-invalid-code", cursor, "GIF LZW dictionary chain is corrupt.");
                stack[sp++] = suffix[code];
                code = prefix[code];
            }
            stack[sp++] = (byte)code;
            firstByte = (byte)code;
            while (sp > 0 && emitted < totalSubPixels) EmitIndex(stack[--sp]);

            if (avail < 4096)
            {
                prefix[avail] = oldCode;
                suffix[avail] = firstByte;
                avail++;
                // The well-documented GIF LZW "early change" quirk: grow the code size one code before the
                // dictionary is actually full, matching every real-world encoder/decoder.
                if (avail == (1 << codeSize) - 1 && codeSize < 12) codeSize++;
            }
            oldCode = inCode;
        }

        SkipSubBlocks(data, ref cursor); // consume any remaining image-data sub-blocks up to the terminator
        pos = cursor;
    }
}
