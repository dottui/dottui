// SPDX-License-Identifier: MIT

// Managed baseline + progressive Huffman JPEG (ITU-T T.81) decoder. No arithmetic coding, no
// lossless/differential modes, no ICC/color-management engine - EXIF/JFIF orientation metadata is
// intentionally not applied (out of scope for this decoder; pixels are emitted in native raster order).
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DotTui.Graphics.Codecs;

using DotTui;

/// <summary>Managed baseline and progressive Huffman JPEG (ITU-T T.81) decoder. Supports 8-bit
/// baseline sequential and progressive (spectral-selection/successive-approximation) scans; does not
/// support arithmetic coding or lossless/differential modes. EXIF/JFIF orientation metadata is not
/// applied - pixels are emitted in native raster order.</summary>
public sealed class JpegDecoder : IImageDecoder
{
    /// <summary>Decoder registration id: <c>"jpeg"</c>.</summary>
    public string Id => "jpeg";

    /// <summary>Returns <see langword="true"/> when <paramref name="header"/> begins with the JPEG SOI marker (0xFFD8FF).</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) =>
        header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;

    /// <summary>Reads <paramref name="input"/> fully and decodes it into a single-frame <see cref="ImageSource"/>.</summary>
    /// <param name="input">The stream to read the encoded JPEG data from.</param>
    /// <param name="options">Limits applied while decoding, such as the maximum decoded pixel count.</param>
    /// <param name="cancellationToken">Cancels the read/decode.</param>
    /// <returns>The decoded single-frame <see cref="ImageSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ImageDecodeException">The data is truncated, malformed, or exceeds <paramref name="options"/>'s pixel budget.</exception>
    /// <exception cref="UnsupportedImageFormatException">The JPEG uses arithmetic coding or a lossless/differential mode.</exception>
    public async ValueTask<ImageSource> DecodeAsync(Stream input, ImageDecodeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var data = buffer.GetBuffer();
        var length = checked((int)buffer.Length);
        var engine = new JpegBitstreamDecoder(data, length, options);
        var (width, height, rgba) = engine.Decode(cancellationToken);
        var surface = new PixelSurface(width, height);
        for (var y = 0; y < height; y++)
            rgba.AsSpan(y * width * 4, width * 4).CopyTo(surface.GetRow(y));
        return new ImageSource([new ImageFrame(surface)]);
    }
}

internal sealed class JpegComponent
{
    public required int Id;
    public required int H;
    public required int V;
    public required int QuantTableId;
    public int DcTableId;
    public int AcTableId;
    public int DcPred;
    public int BlocksPerLine;
    public int BlocksPerColumn;
    public int BlocksPerLineForMcu;
    public int BlocksPerColumnForMcu;
    public int[] Coefficients = [];
    public float[]? Samples;
    public int SamplesStride;
    public int SamplesHeight;

    public Span<int> GetBlock(int row, int col) => Coefficients.AsSpan((row * BlocksPerLineForMcu + col) * 64, 64);
}

internal readonly record struct JpegScanHeader(JpegComponent[] Components, int Ss, int Se, int Ah, int Al);

/// <summary>Canonical Huffman decode table built per ITU-T T.81 Annex C/F (MINCODE/MAXCODE/VALPTR).</summary>
internal sealed class JpegHuffmanTable
{
    private readonly int[] _mincode = new int[17];
    private readonly int[] _maxcode = new int[17];
    private readonly int[] _valptr = new int[17];
    private readonly byte[] _values;

    public JpegHuffmanTable(byte[] bits, byte[] values)
    {
        _values = values;
        var total = values.Length;
        var huffsize = new int[total];
        var k = 0;
        for (var l = 1; l <= 16; l++)
            for (var j = 0; j < bits[l - 1]; j++)
                huffsize[k++] = l;
        var huffcode = new int[total];
        var code = 0;
        var p = 0;
        for (var l = 1; l <= 16 && p < total; l++)
        {
            while (p < total && huffsize[p] == l) { huffcode[p] = code; code++; p++; }
            code <<= 1;
        }
        p = 0;
        for (var l = 1; l <= 16; l++)
        {
            if (bits[l - 1] > 0)
            {
                _valptr[l] = p;
                _mincode[l] = huffcode[p];
                p += bits[l - 1];
                _maxcode[l] = huffcode[p - 1];
            }
            else _maxcode[l] = -1;
        }
    }

    public int Decode(JpegReader reader)
    {
        var code = reader.ReceiveBit();
        var l = 1;
        while (code > _maxcode[l])
        {
            code = (code << 1) | reader.ReceiveBit();
            l++;
            if (l > 16) throw new ImageDecodeException("invalid-huffman-code", reader.Position, "Huffman code exceeded the maximum 16-bit length.");
        }
        var j = _valptr[l] + (code - _mincode[l]);
        if ((uint)j >= (uint)_values.Length) throw new ImageDecodeException("invalid-huffman-code", reader.Position, "Huffman code resolved outside the symbol table.");
        return _values[j];
    }
}

/// <summary>Byte/bit-level cursor over the whole (in-memory) JPEG stream, handling marker scanning,
/// 0xFF00 byte-destuffing in entropy-coded segments, and restart-marker byte alignment.</summary>
internal sealed class JpegReader(byte[] data, int length)
{
    private int _bitBuffer;
    private int _bitCount;
    public int Position { get; private set; }

    public byte ReadByte()
    {
        if (Position >= length) throw new ImageDecodeException("truncated", Position, "Unexpected end of JPEG stream.");
        return data[Position++];
    }

    public int ReadU16()
    {
        var hi = ReadByte();
        var lo = ReadByte();
        return (hi << 8) | lo;
    }

    /// <summary>Reads a marker code, skipping any 0xFF fill bytes that legally precede it.</summary>
    public int ReadMarker()
    {
        var b = ReadByte();
        if (b != 0xFF) throw new ImageDecodeException("corrupt-marker", Position - 1, $"Expected a marker at offset {Position - 1}, found 0x{b:X2}.");
        while (b == 0xFF) b = ReadByte();
        return b;
    }

    public void SkipTo(int position)
    {
        if (position < Position || position > length) throw new ImageDecodeException("corrupt-segment", Position, "A segment length ran past the end of the stream or before the current position.");
        Position = position;
    }

    public void ByteAlign() { _bitBuffer = 0; _bitCount = 0; }

    private int NextEntropyByte()
    {
        if (Position >= length) throw new ImageDecodeException("truncated-scan", Position, "Entropy-coded scan data ended unexpectedly.");
        var b = data[Position++];
        if (b != 0xFF) return b;
        if (Position >= length) throw new ImageDecodeException("truncated-scan", Position, "Entropy-coded scan data ended unexpectedly after 0xFF.");
        var next = data[Position];
        if (next == 0x00) { Position++; return 0xFF; }
        Position--; // rewind onto the 0xFF so a later ReadMarker() sees the marker cleanly
        return -1;
    }

    public int ReceiveBit()
    {
        if (_bitCount == 0)
        {
            var b = NextEntropyByte();
            if (b < 0) throw new ImageDecodeException("truncated-scan", Position, "Entropy-coded scan ended before the expected coefficient data (a marker was encountered too early).");
            _bitBuffer = b;
            _bitCount = 8;
        }
        _bitCount--;
        return (_bitBuffer >> _bitCount) & 1;
    }

    public int ReceiveBits(int count)
    {
        var v = 0;
        for (var i = 0; i < count; i++) v = (v << 1) | ReceiveBit();
        return v;
    }

    public void ExpectRestartMarker()
    {
        var marker = ReadMarker();
        if (marker is < 0xD0 or > 0xD7) throw new ImageDecodeException("missing-restart-marker", Position, $"Expected a restart marker but found 0x{marker:X2}.");
    }
}

/// <summary>The decode engine: marker parsing, Huffman entropy decoding (baseline sequential and
/// progressive spectral-selection/successive-approximation), IDCT, upsampling and color conversion.</summary>
internal sealed class JpegBitstreamDecoder
{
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

    // cos((2*n+1)*k*pi/16) for spatial index n and frequency index k - shared by both IDCT passes.
    private static readonly double[,] CosTable = BuildCosTable();
    private static readonly double[] CNorm = [1.0 / Math.Sqrt(2), 1, 1, 1, 1, 1, 1, 1];

    private static double[,] BuildCosTable()
    {
        var t = new double[8, 8];
        for (var n = 0; n < 8; n++)
            for (var k = 0; k < 8; k++)
                t[n, k] = Math.Cos((2 * n + 1) * k * Math.PI / 16.0);
        return t;
    }

    private readonly JpegReader _reader;
    private readonly ImageDecodeOptions _options;
    private readonly JpegHuffmanTable?[] _dcTables = new JpegHuffmanTable?[4];
    private readonly JpegHuffmanTable?[] _acTables = new JpegHuffmanTable?[4];
    private readonly ushort[]?[] _quantTables = new ushort[]?[4];
    private readonly double[,] _idctG = new double[8, 8];
    private JpegComponent[]? _components;
    private int _width;
    private int _height;
    private bool _progressive;
    private int _restartInterval;
    private bool _adobePresent;
    private int _adobeTransform;

    public JpegBitstreamDecoder(byte[] data, int length, ImageDecodeOptions options)
    {
        _reader = new JpegReader(data, length);
        _options = options;
    }

    public (int Width, int Height, byte[] Rgba) Decode(CancellationToken cancellationToken)
    {
        if (_reader.ReadMarker() != 0xD8) throw new ImageDecodeException("bad-soi", 0, "JPEG stream does not start with SOI.");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var marker = _reader.ReadMarker();
            switch (marker)
            {
                case 0xD9: // EOI
                    return Finalize();
                case 0xC0:
                    ParseSof(progressive: false);
                    break;
                case 0xC2:
                    ParseSof(progressive: true);
                    break;
                case 0xC1:
                    throw new UnsupportedImageFormatException("Extended sequential Huffman JPEG (SOF1) is not supported; only baseline (SOF0) and progressive (SOF2) are implemented.");
                case 0xC3:
                    throw new UnsupportedImageFormatException("Lossless JPEG (SOF3) is not supported.");
                case 0xC5 or 0xC6 or 0xC7:
                    throw new UnsupportedImageFormatException($"Differential JPEG (SOF{marker - 0xC0}) is not supported.");
                case 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF:
                    throw new UnsupportedImageFormatException($"Arithmetic-coded JPEG (SOF{marker - 0xC0}) is not supported.");
                case 0xC4:
                    ParseDht();
                    break;
                case 0xCC: // DAC: arithmetic conditioning table - harmless once arithmetic SOFs are rejected
                    SkipGenericSegment();
                    break;
                case 0xDB:
                    ParseDqt();
                    break;
                case 0xDD:
                    ParseDri();
                    break;
                case 0xDA:
                    var scan = ParseSos();
                    DecodeScan(scan, cancellationToken);
                    break;
                case >= 0xE0 and <= 0xEF:
                    ParseApp(marker);
                    break;
                case 0xFE: // COM
                    SkipGenericSegment();
                    break;
                case 0x01: // TEM, standalone, no length
                    break;
                case >= 0xD0 and <= 0xD7: // stray restart marker outside a scan
                    break;
                default:
                    SkipGenericSegment();
                    break;
            }
        }
    }

    private void SkipGenericSegment()
    {
        var len = _reader.ReadU16();
        _reader.SkipTo(_reader.Position + len - 2);
    }

    private void ParseApp(int marker)
    {
        var len = _reader.ReadU16();
        var end = _reader.Position + len - 2;
        if (marker == 0xEE && end - _reader.Position >= 11)
        {
            Span<byte> tag = stackalloc byte[5];
            for (var i = 0; i < 5; i++) tag[i] = _reader.ReadByte();
            if (tag[0] == (byte)'A' && tag[1] == (byte)'d' && tag[2] == (byte)'o' && tag[3] == (byte)'b' && tag[4] == (byte)'e')
            {
                _reader.ReadU16(); // version
                _reader.ReadU16(); // flags0
                _reader.ReadU16(); // flags1
                _adobeTransform = _reader.ReadByte();
                _adobePresent = true;
            }
        }
        _reader.SkipTo(end);
    }

    private void ParseDqt()
    {
        var len = _reader.ReadU16();
        var end = _reader.Position + len - 2;
        while (_reader.Position < end)
        {
            var pqTq = _reader.ReadByte();
            var pq = pqTq >> 4;
            var tq = pqTq & 0xF;
            if (tq > 3) throw new ImageDecodeException("invalid-quant-table", _reader.Position, "DQT referenced quantization table id > 3.");
            var table = new ushort[64];
            for (var k = 0; k < 64; k++)
                table[ZigZag[k]] = pq == 0 ? _reader.ReadByte() : (ushort)_reader.ReadU16();
            _quantTables[tq] = table;
        }
    }

    private void ParseDht()
    {
        var len = _reader.ReadU16();
        var end = _reader.Position + len - 2;
        while (_reader.Position < end)
        {
            var classId = _reader.ReadByte();
            var cls = classId >> 4;
            var id = classId & 0xF;
            if (id > 3 || cls > 1) throw new ImageDecodeException("invalid-huffman-table", _reader.Position, "DHT referenced an invalid table class/id.");
            var bits = new byte[16];
            var total = 0;
            for (var i = 0; i < 16; i++) { bits[i] = _reader.ReadByte(); total += bits[i]; }
            if (total is 0 or > 256) throw new ImageDecodeException("invalid-huffman-table", _reader.Position, "DHT declared an invalid symbol count.");
            var values = new byte[total];
            for (var i = 0; i < total; i++) values[i] = _reader.ReadByte();
            var table = new JpegHuffmanTable(bits, values);
            if (cls == 0) _dcTables[id] = table; else _acTables[id] = table;
        }
    }

    private void ParseDri()
    {
        _reader.ReadU16(); // length, always 4
        _restartInterval = _reader.ReadU16();
    }

    private void ParseSof(bool progressive)
    {
        _reader.ReadU16(); // length
        var precision = _reader.ReadByte();
        if (precision != 8) throw new UnsupportedImageFormatException($"JPEG sample precision of {precision} bits is not supported; only 8-bit is implemented.");
        var height = _reader.ReadU16();
        var width = _reader.ReadU16();
        var numComponents = _reader.ReadByte();
        if (numComponents is not (1 or 3 or 4)) throw new UnsupportedImageFormatException($"JPEG component count {numComponents} is not supported (expected 1, 3 or 4).");
        if (width <= 0 || height <= 0) throw new ImageDecodeException("invalid-dimensions", _reader.Position, "SOF declared non-positive image dimensions.");
        if ((long)width * height > _options.MaxDecodedPixels)
            throw new ImageDecodeException("dimensions-too-large", _reader.Position, $"JPEG dimensions {width}x{height} ({(long)width * height} pixels) exceed MaxDecodedPixels={_options.MaxDecodedPixels}.");
        if ((long)width * height * 4 > _options.MaxLiveBytes)
            throw new ImageDecodeException("dimensions-too-large", _reader.Position, $"Decoded JPEG RGBA size for {width}x{height} exceeds MaxLiveBytes={_options.MaxLiveBytes}.");

        _width = width;
        _height = height;
        _progressive = progressive;
        var components = new JpegComponent[numComponents];
        for (var i = 0; i < numComponents; i++)
        {
            var id = _reader.ReadByte();
            var hv = _reader.ReadByte();
            var qId = _reader.ReadByte();
            var h = hv >> 4;
            var v = hv & 0xF;
            if (h is < 1 or > 4 || v is < 1 or > 4) throw new ImageDecodeException("invalid-sampling-factor", _reader.Position, $"Component {id} has an invalid sampling factor {h}x{v}.");
            if (qId > 3) throw new ImageDecodeException("invalid-quant-table", _reader.Position, $"Component {id} referenced quantization table id > 3.");
            components[i] = new JpegComponent { Id = id, H = h, V = v, QuantTableId = qId };
        }
        var maxH = 1;
        var maxV = 1;
        foreach (var c in components) { if (c.H > maxH) maxH = c.H; if (c.V > maxV) maxV = c.V; }
        var mcusPerLine = (width + 8 * maxH - 1) / (8 * maxH);
        var mcusPerColumn = (height + 8 * maxV - 1) / (8 * maxV);
        foreach (var c in components)
        {
            c.BlocksPerLine = (int)Math.Ceiling(Math.Ceiling(width / 8.0) * c.H / maxH);
            c.BlocksPerColumn = (int)Math.Ceiling(Math.Ceiling(height / 8.0) * c.V / maxV);
            c.BlocksPerLineForMcu = mcusPerLine * c.H;
            c.BlocksPerColumnForMcu = mcusPerColumn * c.V;
            c.Coefficients = new int[checked(c.BlocksPerLineForMcu * c.BlocksPerColumnForMcu * 64)];
        }
        _components = components;
    }

    private JpegScanHeader ParseSos()
    {
        if (_components is null) throw new ImageDecodeException("missing-sof", _reader.Position, "SOS marker encountered before a SOF marker.");
        _reader.ReadU16(); // length
        var ns = _reader.ReadByte();
        if (ns is < 1 or > 4) throw new ImageDecodeException("invalid-scan-header", _reader.Position, "SOS declared an invalid component count.");
        var comps = new JpegComponent[ns];
        for (var i = 0; i < ns; i++)
        {
            var cs = _reader.ReadByte();
            var tables = _reader.ReadByte();
            var comp = Array.Find(_components, c => c.Id == cs) ?? throw new ImageDecodeException("unknown-scan-component", _reader.Position, $"SOS referenced unknown component id {cs}.");
            comp.DcTableId = tables >> 4;
            comp.AcTableId = tables & 0xF;
            comps[i] = comp;
        }
        var ss = _reader.ReadByte();
        var se = _reader.ReadByte();
        var ahAl = _reader.ReadByte();
        if (ss is < 0 or > 63 || se is < 0 or > 63 || ss > se) throw new ImageDecodeException("invalid-spectral-selection", _reader.Position, $"SOS declared invalid spectral selection Ss={ss} Se={se}.");
        return new JpegScanHeader(comps, ss, se, ahAl >> 4, ahAl & 0xF);
    }

    private void DecodeScan(JpegScanHeader scan, CancellationToken cancellationToken)
    {
        var eobrun = 0;
        if (scan.Components.Length > 1)
        {
            foreach (var c in scan.Components) c.DcPred = 0;
            var maxH = 1;
            var maxV = 1;
            foreach (var c in _components!) { if (c.H > maxH) maxH = c.H; if (c.V > maxV) maxV = c.V; }
            var mcusPerLine = (_width + 8 * maxH - 1) / (8 * maxH);
            var mcusPerColumn = (_height + 8 * maxV - 1) / (8 * maxV);
            var total = mcusPerLine * mcusPerColumn;
            var sinceRestart = 0;
            for (var mcu = 0; mcu < total; mcu++)
            {
                var mcuRow = mcu / mcusPerLine;
                var mcuCol = mcu % mcusPerLine;
                foreach (var c in scan.Components)
                    for (var v = 0; v < c.V; v++)
                        for (var h = 0; h < c.H; h++)
                            DispatchDecodeBlock(c, c.GetBlock(mcuRow * c.V + v, mcuCol * c.H + h), scan, ref eobrun);
                sinceRestart++;
                if (_restartInterval > 0 && sinceRestart == _restartInterval && mcu < total - 1)
                {
                    _reader.ByteAlign();
                    _reader.ExpectRestartMarker();
                    foreach (var c in scan.Components) c.DcPred = 0;
                    eobrun = 0;
                    sinceRestart = 0;
                }
                if ((mcu & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            }
        }
        else
        {
            var c = scan.Components[0];
            c.DcPred = 0;
            var total = c.BlocksPerLine * c.BlocksPerColumn;
            var sinceRestart = 0;
            for (var b = 0; b < total; b++)
            {
                var row = b / c.BlocksPerLine;
                var col = b % c.BlocksPerLine;
                DispatchDecodeBlock(c, c.GetBlock(row, col), scan, ref eobrun);
                sinceRestart++;
                if (_restartInterval > 0 && sinceRestart == _restartInterval && b < total - 1)
                {
                    _reader.ByteAlign();
                    _reader.ExpectRestartMarker();
                    c.DcPred = 0;
                    eobrun = 0;
                    sinceRestart = 0;
                }
                if ((b & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private void DispatchDecodeBlock(JpegComponent c, Span<int> block, JpegScanHeader scan, ref int eobrun)
    {
        if (!_progressive) { DecodeBaselineBlock(c, block); return; }
        if (scan.Ss == 0)
        {
            if (scan.Ah == 0) DecodeDcFirst(c, block, scan.Al);
            else DecodeDcRefine(block, scan.Al);
        }
        else
        {
            if (scan.Ah == 0) DecodeAcFirst(c, block, scan.Ss, scan.Se, scan.Al, ref eobrun);
            else DecodeAcRefine(c, block, scan.Ss, scan.Se, scan.Al, ref eobrun);
        }
    }

    private JpegHuffmanTable GetDcTable(JpegComponent c) => _dcTables[c.DcTableId] ?? throw new ImageDecodeException("missing-huffman-table", _reader.Position, $"No DC Huffman table registered for id {c.DcTableId}.");
    private JpegHuffmanTable GetAcTable(JpegComponent c) => _acTables[c.AcTableId] ?? throw new ImageDecodeException("missing-huffman-table", _reader.Position, $"No AC Huffman table registered for id {c.AcTableId}.");

    private static int Extend(int v, int t) => v < 1 << (t - 1) ? v - (1 << t) + 1 : v;

    private void DecodeBaselineBlock(JpegComponent comp, Span<int> block)
    {
        var dcTable = GetDcTable(comp);
        var t = dcTable.Decode(_reader);
        var diff = t == 0 ? 0 : Extend(_reader.ReceiveBits(t), t);
        comp.DcPred += diff;
        block[0] = comp.DcPred;
        var acTable = GetAcTable(comp);
        var k = 1;
        while (k <= 63)
        {
            var rs = acTable.Decode(_reader);
            var r = rs >> 4;
            var s = rs & 0xF;
            if (s == 0)
            {
                if (r == 15) { k += 16; continue; }
                break; // EOB
            }
            k += r;
            if (k > 63) throw new ImageDecodeException("ac-coefficient-overflow", _reader.Position, "Baseline AC decode ran past coefficient 63.");
            block[ZigZag[k]] = Extend(_reader.ReceiveBits(s), s);
            k++;
        }
    }

    private void DecodeDcFirst(JpegComponent comp, Span<int> block, int al)
    {
        var dcTable = GetDcTable(comp);
        var t = dcTable.Decode(_reader);
        var diff = t == 0 ? 0 : Extend(_reader.ReceiveBits(t), t);
        comp.DcPred += diff;
        block[0] = comp.DcPred << al;
    }

    private void DecodeDcRefine(Span<int> block, int al)
    {
        if (_reader.ReceiveBit() != 0) block[0] |= 1 << al;
    }

    private void DecodeAcFirst(JpegComponent comp, Span<int> block, int ss, int se, int al, ref int eobrun)
    {
        if (eobrun > 0) { eobrun--; return; }
        var acTable = GetAcTable(comp);
        var k = ss;
        while (k <= se)
        {
            var rs = acTable.Decode(_reader);
            var r = rs >> 4;
            var s = rs & 0xF;
            if (s == 0)
            {
                if (r < 15)
                {
                    eobrun = (1 << r) - 1;
                    if (r > 0) eobrun += _reader.ReceiveBits(r);
                    break;
                }
                k += 16; // ZRL
                continue;
            }
            k += r;
            if (k > se) throw new ImageDecodeException("ac-coefficient-overflow", _reader.Position, "Progressive AC first-scan decode ran past Se.");
            block[ZigZag[k]] = Extend(_reader.ReceiveBits(s), s) << al;
            k++;
        }
    }

    private void DecodeAcRefine(JpegComponent comp, Span<int> block, int ss, int se, int al, ref int eobrun)
    {
        var acTable = GetAcTable(comp);
        var p1 = 1 << al;
        var m1 = -1 << al;
        var k = ss;
        if (eobrun == 0)
        {
            while (k <= se)
            {
                var rs = acTable.Decode(_reader);
                var r = rs >> 4;
                var s = rs & 0xF;
                var newValue = 0;
                if (s == 0)
                {
                    if (r < 15)
                    {
                        eobrun = 1 << r;
                        if (r > 0) eobrun += _reader.ReceiveBits(r);
                        break;
                    }
                    // r == 15: ZRL - skip 16 zero-history coefficients, refining any nonzero ones passed over
                }
                else
                {
                    newValue = _reader.ReceiveBit() != 0 ? p1 : m1;
                }
                while (k <= se)
                {
                    var z = ZigZag[k];
                    if (block[z] != 0)
                    {
                        if (_reader.ReceiveBit() != 0 && (block[z] & p1) == 0)
                            block[z] += block[z] >= 0 ? p1 : m1;
                    }
                    else
                    {
                        if (r == 0)
                        {
                            if (s != 0) block[z] = newValue;
                            k++;
                            break;
                        }
                        r--;
                    }
                    k++;
                }
            }
        }
        if (eobrun > 0)
        {
            while (k <= se)
            {
                var z = ZigZag[k];
                if (block[z] != 0 && _reader.ReceiveBit() != 0 && (block[z] & p1) == 0)
                    block[z] += block[z] >= 0 ? p1 : m1;
                k++;
            }
            eobrun--;
        }
    }

    private void Idct8x8(float[] block)
    {
        var g = _idctG;
        for (var u = 0; u < 8; u++)
        {
            for (var y = 0; y < 8; y++)
            {
                double sum = 0;
                for (var v = 0; v < 8; v++) sum += CNorm[v] * block[u * 8 + v] * CosTable[y, v];
                g[u, y] = sum;
            }
        }
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                double sum = 0;
                for (var u = 0; u < 8; u++) sum += CNorm[u] * g[u, y] * CosTable[x, u];
                block[x * 8 + y] = (float)(sum * 0.25);
            }
        }
    }

    private static byte ClampByte(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);

    private static void YCbCrToRgb(float y, float cb, float cr, out byte r, out byte g, out byte b)
    {
        r = ClampByte(y + 1.402f * (cr - 128f));
        g = ClampByte(y - 0.344136f * (cb - 128f) - 0.714136f * (cr - 128f));
        b = ClampByte(y + 1.772f * (cb - 128f));
    }

    private (int Width, int Height, byte[] Rgba) Finalize()
    {
        var comps = _components ?? throw new ImageDecodeException("missing-sof", _reader.Position, "JPEG stream reached EOI without a SOF marker.");
        var maxH = 1;
        var maxV = 1;
        foreach (var c in comps) { if (c.H > maxH) maxH = c.H; if (c.V > maxV) maxV = c.V; }
        var block64 = new float[64];
        foreach (var c in comps)
        {
            var quant = _quantTables[c.QuantTableId] ?? throw new ImageDecodeException("missing-quant-table", _reader.Position, $"No quantization table registered for id {c.QuantTableId}.");
            var stride = c.BlocksPerLine * 8;
            var planeHeight = c.BlocksPerColumn * 8;
            var samples = new float[stride * planeHeight];
            for (var by = 0; by < c.BlocksPerColumn; by++)
            {
                for (var bx = 0; bx < c.BlocksPerLine; bx++)
                {
                    var coeff = c.GetBlock(by, bx);
                    for (var i = 0; i < 64; i++) block64[i] = coeff[i] * quant[i];
                    Idct8x8(block64);
                    for (var y = 0; y < 8; y++)
                        for (var x = 0; x < 8; x++)
                            samples[(by * 8 + y) * stride + (bx * 8 + x)] = block64[y * 8 + x] + 128f;
                }
            }
            c.Samples = samples;
            c.SamplesStride = stride;
            c.SamplesHeight = planeHeight;
        }

        var numComponents = comps.Length;
        int? transform = _adobePresent ? _adobeTransform : null;
        var rgba = new byte[checked(_width * _height * 4)];
        Span<float> samp = stackalloc float[4];
        for (var y = 0; y < _height; y++)
        {
            for (var x = 0; x < _width; x++)
            {
                for (var ci = 0; ci < numComponents; ci++)
                {
                    var c = comps[ci];
                    var sx = x * c.H / maxH;
                    var sy = y * c.V / maxV;
                    if (sx >= c.SamplesStride) sx = c.SamplesStride - 1;
                    if (sy >= c.SamplesHeight) sy = c.SamplesHeight - 1;
                    samp[ci] = c.Samples![sy * c.SamplesStride + sx];
                }
                byte r, g, b;
                if (numComponents == 1)
                {
                    r = g = b = ClampByte(samp[0]);
                }
                else if (numComponents == 3)
                {
                    if (transform == 0) { r = ClampByte(samp[0]); g = ClampByte(samp[1]); b = ClampByte(samp[2]); }
                    else YCbCrToRgb(samp[0], samp[1], samp[2], out r, out g, out b);
                }
                else
                {
                    if (transform == 2)
                    {
                        YCbCrToRgb(samp[0], samp[1], samp[2], out var rp, out var gp, out var bp);
                        var k = ClampByte(samp[3]);
                        r = (byte)(rp * k / 255);
                        g = (byte)(gp * k / 255);
                        b = (byte)(bp * k / 255);
                    }
                    else
                    {
                        var c0 = ClampByte(samp[0]);
                        var c1 = ClampByte(samp[1]);
                        var c2 = ClampByte(samp[2]);
                        var k = ClampByte(samp[3]);
                        if (_adobePresent)
                        {
                            // Adobe CMYK/YCCK-without-transform stores components inverted (sample = 255 - true).
                            r = (byte)(c0 * k / 255);
                            g = (byte)(c1 * k / 255);
                            b = (byte)(c2 * k / 255);
                        }
                        else
                        {
                            r = (byte)((255 - c0) * (255 - k) / 255);
                            g = (byte)((255 - c1) * (255 - k) / 255);
                            b = (byte)((255 - c2) * (255 - k) / 255);
                        }
                    }
                }
                var o = (y * _width + x) * 4;
                rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = 255;
            }
        }
        return (_width, _height, rgba);
    }
}
