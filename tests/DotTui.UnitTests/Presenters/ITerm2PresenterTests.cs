// SPDX-License-Identifier: MIT

using System.Buffers;
using System.IO.Compression;
using System.Text;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Presenters;

[TestClass]
public sealed class ITerm2PresenterTests
{
    private static byte[] MakeRgba(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4 + 0] = (byte)(i * 7 % 256);
            pixels[i * 4 + 1] = (byte)(i * 13 % 256);
            pixels[i * 4 + 2] = (byte)(i * 29 % 256);
            pixels[i * 4 + 3] = (byte)(i % 2 == 0 ? 255 : 128);
        }
        return pixels;
    }

    /// <summary>Parses a hand-written PNG (as produced by MinimalPngEncoder) back into width/height + raw
    /// RGBA bytes, using only the BCL's ZLibStream for inflate - an independent decode path from the encoder.</summary>
    private static (int Width, int Height, byte[] Rgba) DecodePng(byte[] png)
    {
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.IsTrue(png.AsSpan(0, 8).SequenceEqual(signature), "PNG signature mismatch.");

        var offset = 8;
        var width = 0; var height = 0;
        using var idat = new MemoryStream();
        var sawIend = false;
        while (offset < png.Length)
        {
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            var dataStart = offset + 8;
            switch (type)
            {
                case "IHDR":
                    width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart, 4));
                    height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart + 4, 4));
                    Assert.AreEqual(8, png[dataStart + 8], "bit depth");
                    Assert.AreEqual(6, png[dataStart + 9], "color type (RGBA)");
                    break;
                case "IDAT":
                    idat.Write(png, dataStart, length);
                    break;
                case "IEND":
                    sawIend = true;
                    break;
            }
            offset = dataStart + length + 4; // skip CRC
        }
        Assert.IsTrue(sawIend, "PNG must end with an IEND chunk.");
        Assert.IsTrue(width > 0 && height > 0, "PNG must declare positive dimensions.");

        idat.Position = 0;
        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress))
            zlib.CopyTo(inflated);
        var filtered = inflated.ToArray();

        var stride = width * 4;
        Assert.AreEqual((long)(stride + 1) * height, filtered.Length, "Filtered stream length must be (stride+1)*height for filter-type-0-only rows.");
        var rgba = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            Assert.AreEqual(0, filtered[rowStart], "This encoder only ever emits filter type 0 (None).");
            Array.Copy(filtered, rowStart + 1, rgba, y * stride, stride);
        }
        return (width, height, rgba);
    }

    [TestMethod]
    public void InlineSequenceContainsInlineOneAndNoFilenameParam()
    {
        var presenter = new ITerm2Presenter();
        var rgba = MakeRgba(4, 3);
        var sequences = presenter.BuildSequences("k", rgba, 4, 3, 2, 1);
        Assert.AreEqual(1, sequences.Count);
        var text = Encoding.ASCII.GetString(sequences[0]);

        Assert.IsTrue(text.StartsWith("\u001b]1337;File=", StringComparison.Ordinal));
        Assert.IsTrue(text.EndsWith("\u001b\\", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("inline=1"), "must set inline=1");
        Assert.IsFalse(text.Contains("name="), "must never emit a filename param");
        Assert.IsTrue(text.Contains("width=2;height=1"), "cell width/height must be emitted");
        Assert.IsTrue(text.Contains("preserveAspectRatio=0"));
    }

    [TestMethod]
    public void EmbeddedBase64DecodesToValidPngMatchingSourcePixels()
    {
        var presenter = new ITerm2Presenter();
        const int width = 5, height = 3;
        var rgba = MakeRgba(width, height);
        var sequences = presenter.BuildSequences("k", rgba, width, height, width, height);
        var text = Encoding.ASCII.GetString(sequences[0]);

        var colonIndex = text.IndexOf(':');
        var base64 = text[(colonIndex + 1)..^2]; // strip trailing ESC \
        var png = Convert.FromBase64String(base64);

        var (decodedWidth, decodedHeight, decodedRgba) = DecodePng(png);
        Assert.AreEqual(width, decodedWidth);
        Assert.AreEqual(height, decodedHeight);
        CollectionAssert.AreEqual(rgba, decodedRgba);
    }

    [TestMethod]
    public void OversizedPayloadThrowsWhenMultipartNotSupported()
    {
        var presenter = new ITerm2Presenter(supportsMultipart35: false);
        // Highly compressible (but still large enough post-base64) all-different-noise raster forces
        // the base64 payload above the 1 MiB single-sequence threshold.
        const int width = 900, height = 900;
        var rgba = new byte[width * height * 4];
        new Random(1).NextBytes(rgba);

        Assert.ThrowsExactly<ITerm2PayloadTooLargeException>(() => presenter.BuildSequences("k", rgba, width, height, 80, 40));
    }

    [TestMethod]
    public void OversizedPayloadUsesMultipartProtocolWhenSupported()
    {
        var presenter = new ITerm2Presenter(supportsMultipart35: true);
        const int width = 900, height = 900;
        var rgba = new byte[width * height * 4];
        new Random(2).NextBytes(rgba);

        var sequences = presenter.BuildSequences("k", rgba, width, height, 80, 40);
        Assert.IsTrue(sequences.Count > 2, "expected a MultipartFile header, several FilePart chunks, and a FileEnd trailer");

        var first = Encoding.ASCII.GetString(sequences[0]);
        Assert.IsTrue(first.Contains("MultipartFile=inline=1"));
        Assert.IsTrue(first.Contains("width=80;height=40"));

        for (var i = 1; i < sequences.Count - 1; i++)
        {
            var part = Encoding.ASCII.GetString(sequences[i]);
            Assert.IsTrue(part.StartsWith("\u001b]1337;FilePart=", StringComparison.Ordinal));
            var payload = part["\u001b]1337;FilePart=".Length..^2];
            Assert.IsTrue(payload.Length <= ITerm2Presenter.MultipartChunkBytes);
        }

        var last = Encoding.ASCII.GetString(sequences[^1]);
        Assert.AreEqual("\u001b]1337;FileEnd\u001b\\", last);

        // Reassembling every FilePart payload must reproduce a decodable PNG matching the source pixels.
        var reassembled = new StringBuilder();
        for (var i = 1; i < sequences.Count - 1; i++)
        {
            var part = Encoding.ASCII.GetString(sequences[i]);
            reassembled.Append(part["\u001b]1337;FilePart=".Length..^2]);
        }
        var png = Convert.FromBase64String(reassembled.ToString());
        var (decodedWidth, decodedHeight, decodedRgba) = DecodePng(png);
        Assert.AreEqual(width, decodedWidth);
        Assert.AreEqual(height, decodedHeight);
        CollectionAssert.AreEqual(rgba, decodedRgba);
    }

    [TestMethod]
    public void PrepareWritesTheLeasesRasterScaledToItsCellAreaDirectlyToTheEpilogueBuffer()
    {
        var presenter = new ITerm2Presenter();
        var area = new Rect(0, 0, 3, 2); // 3x2 cells showing a 6x4 raster
        var rgba = MakeRgba(6, 4);
        using var lease = new PixelLease("img", area, rgba, pixelWidth: 6, pixelHeight: 4);
        var buffer = new CellBuffer(new Size(10, 10));
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();

        presenter.Prepare(new FrameLayerContext(buffer, prelude, epilogue), [lease]);

        var text = Encoding.ASCII.GetString(epilogue.WrittenSpan);
        Assert.IsTrue(text.Contains("width=3;height=2"), "the lease's cell area must reach the emitted sequence.");
        Assert.AreEqual(0, prelude.WrittenCount, "iTerm2 has no retained placement state to clean up; it must never write to the prelude.");
    }
}
