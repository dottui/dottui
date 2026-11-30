// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace DotTui.Graphics.Codecs;

/// <summary>
/// Reads the EXIF orientation tag from a JPEG and applies it to decoded pixels. <see cref="JpegDecoder"/> emits
/// pixels in native raster order; cameras record how the picture must be rotated or mirrored to appear upright,
/// and this class turns that tag into the corrected raster.
/// </summary>
public static class ExifOrientation
{
    private const int OrientationTag = 0x0112;

    /// <summary>Reads IFD0's orientation tag (0x0112) from the Exif APP1 segment of <paramref name="jpeg"/>.</summary>
    /// <param name="jpeg">The JPEG file bytes (or at least their leading segments).</param>
    /// <returns>The orientation, 1 to 8 as defined by the TIFF/EXIF specification, or 1 when the tag is absent,
    /// malformed or outside 1-8. This method never throws on bad input.</returns>
    public static int Read(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return 1;
        var position = 2;
        while (position + 4 <= jpeg.Length)
        {
            if (jpeg[position] != 0xFF) return 1;
            var marker = jpeg[position + 1];
            if (marker == 0xFF) { position++; continue; } // fill byte before a marker
            if (marker is 0x01 or (>= 0xD0 and <= 0xD8)) { position += 2; continue; } // standalone markers carry no length
            if (marker is 0xDA or 0xD9) return 1; // start of scan / end of image: no more metadata segments
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(position + 2, 2));
            if (length < 2 || position + 2 + length > jpeg.Length) return 1;
            if (marker == 0xE1)
            {
                var found = ReadFromApp1(jpeg.Slice(position + 4, length - 2));
                if (found != 0) return found;
            }
            position += 2 + length;
        }
        return 1;
    }

    /// <summary>Returns a new surface holding <paramref name="source"/> transformed so it appears upright for
    /// <paramref name="orientation"/>. The caller keeps ownership of <paramref name="source"/> and owns the result.</summary>
    /// <param name="source">The pixels in native raster order.</param>
    /// <param name="orientation">An EXIF orientation from 1 to 8: 1 unchanged, 2 mirror horizontally, 3 rotate 180&#176;,
    /// 4 mirror vertically, 5 transpose, 6 rotate 90&#176; clockwise, 7 transverse, 8 rotate 90&#176; counter-clockwise.
    /// Orientations 5 to 8 swap the width and height. For 1 the result is a copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orientation"/> is outside 1-8.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="source"/> has been disposed.</exception>
    public static PixelSurface Apply(PixelSurface source, int orientation)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (orientation is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "EXIF orientation must be between 1 and 8.");

        var width = source.Width;
        var height = source.Height;
        var swap = orientation >= 5;
        var result = swap ? new PixelSurface(height, width) : new PixelSurface(width, height);

        // Destination of source pixel (x, y) is (dx0 + x * xx + y * yx, dy0 + x * xy + y * yy).
        var (dx0, dy0, xx, yx, xy, yy) = orientation switch
        {
            1 => (0, 0, 1, 0, 0, 1),
            2 => (width - 1, 0, -1, 0, 0, 1),
            3 => (width - 1, height - 1, -1, 0, 0, -1),
            4 => (0, height - 1, 1, 0, 0, -1),
            5 => (0, 0, 0, 1, 1, 0),
            6 => (height - 1, 0, 0, -1, 1, 0),
            7 => (height - 1, width - 1, 0, -1, -1, 0),
            _ => (0, width - 1, 0, 1, -1, 0),
        };

        for (var y = 0; y < height; y++)
        {
            var row = source.GetRow(y);
            for (var x = 0; x < width; x++)
            {
                var dx = dx0 + x * xx + y * yx;
                var dy = dy0 + x * xy + y * yy;
                row.Slice(x * 4, 4).CopyTo(result.GetRow(dy).Slice(dx * 4, 4));
            }
        }
        return result;
    }

    /// <summary>Returns the orientation from an APP1 payload, 1 for a present but invalid tag, or 0 when this segment has none.</summary>
    private static int ReadFromApp1(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 6 + 8 || !payload[..6].SequenceEqual("Exif\0\0"u8)) return 0;
        var tiff = payload[6..];
        bool bigEndian;
        if (tiff[0] == 'M' && tiff[1] == 'M') bigEndian = true;
        else if (tiff[0] == 'I' && tiff[1] == 'I') bigEndian = false;
        else return 0;
        var reader = new TiffReader(tiff, bigEndian);

        if (reader.U16(2) != 42) return 0;
        var ifd = reader.U32(4);
        if (ifd > tiff.Length - 2) return 0;
        var entries = reader.U16((int)ifd);
        var first = (int)ifd + 2;
        if ((long)first + entries * 12L > tiff.Length) return 0;

        for (var i = 0; i < entries; i++)
        {
            var entry = first + i * 12;
            if (reader.U16(entry) != OrientationTag) continue;
            if (reader.U16(entry + 2) != 3 || reader.U32(entry + 4) != 1) return 1; // must be one SHORT
            var value = reader.U16(entry + 8);
            return value is >= 1 and <= 8 ? value : 1;
        }
        return 0;
    }

    private readonly ref struct TiffReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly bool _bigEndian;

        public TiffReader(ReadOnlySpan<byte> data, bool bigEndian)
        {
            _data = data;
            _bigEndian = bigEndian;
        }

        public int U16(int offset) => _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(_data.Slice(offset, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(offset, 2));

        public uint U32(int offset) => _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(_data.Slice(offset, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(_data.Slice(offset, 4));
    }
}
