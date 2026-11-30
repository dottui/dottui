// SPDX-License-Identifier: MIT

using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
[TestCategory("acceptance:image-encoders")]
public sealed class ExifOrientationTests
{
    private static byte[] BaseJpeg()
    {
        using var surface = new PixelSurface(8, 8);
        surface.Clear(10, 200, 90);
        return JpegEncoder.Encode(surface, 80);
    }

    private static void U16(List<byte> b, int v, bool bigEndian)
    {
        if (bigEndian) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
        else { b.Add((byte)v); b.Add((byte)(v >> 8)); }
    }

    private static void U32(List<byte> b, int v, bool bigEndian)
    {
        if (bigEndian) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
        else { b.Add((byte)v); b.Add((byte)(v >> 8)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 24)); }
    }

    /// <summary>An Exif APP1 segment (marker included) whose IFD0 optionally starts with a Make entry before the orientation entry.</summary>
    internal static byte[] ExifSegment(int orientation, bool bigEndian = false, bool withMake = false, int type = 3, int count = 1)
    {
        var tiff = new List<byte>();
        tiff.AddRange(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
        U16(tiff, 42, bigEndian);
        U32(tiff, 8, bigEndian);
        U16(tiff, withMake ? 2 : 1, bigEndian);
        if (withMake)
        {
            U16(tiff, 0x010F, bigEndian); U16(tiff, 2, bigEndian); U32(tiff, 4, bigEndian);
            tiff.AddRange("Hi!\0"u8.ToArray()); // inline ASCII value
        }
        U16(tiff, 0x0112, bigEndian); U16(tiff, type, bigEndian); U32(tiff, count, bigEndian);
        U16(tiff, orientation, bigEndian); U16(tiff, 0, bigEndian);
        U32(tiff, 0, bigEndian); // no next IFD

        var payload = new List<byte>("Exif\0\0"u8.ToArray());
        payload.AddRange(tiff);
        var segment = new List<byte> { 0xFF, 0xE1, (byte)((payload.Count + 2) >> 8), (byte)(payload.Count + 2) };
        segment.AddRange(payload);
        return [.. segment];
    }

    /// <summary>Inserts <paramref name="segment"/> straight after the JFIF APP0 segment.</summary>
    internal static byte[] WithSegment(byte[] jpeg, byte[] segment)
    {
        var app0Length = (jpeg[4] << 8) | jpeg[5];
        var insertAt = 2 + 2 + app0Length; // SOI, APP0 marker, then the APP0 length (which includes its own two bytes)
        return [.. jpeg[..insertAt], .. segment, .. jpeg[insertAt..]];
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    public void ReadReturnsEachOrientationInBothByteOrders(int orientation)
    {
        var jpeg = BaseJpeg();
        Assert.AreEqual(orientation, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(orientation, bigEndian: false))));
        Assert.AreEqual(orientation, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(orientation, bigEndian: true))));
        Assert.AreEqual(orientation, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(orientation, withMake: true))));
        Assert.AreEqual(orientation, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(orientation, bigEndian: true, withMake: true))));
    }

    [TestMethod]
    public void ReadSkipsEarlierSegmentsAndOtherApp1Payloads()
    {
        var xmp = new List<byte> { 0xFF, 0xE1, 0x00, 0x0E };
        xmp.AddRange("http://ns.ad"u8.ToArray()); // an APP1 that is not Exif
        var jpeg = WithSegment(WithSegment(BaseJpeg(), ExifSegment(6)), [.. xmp]);
        Assert.AreEqual(6, ExifOrientation.Read(jpeg));
    }

    [TestMethod]
    public void ReadReturnsOneWhenThereIsNoExif()
    {
        Assert.AreEqual(1, ExifOrientation.Read(BaseJpeg()));
        Assert.AreEqual(1, ExifOrientation.Read(ReadOnlySpan<byte>.Empty));
        Assert.AreEqual(1, ExifOrientation.Read("not a jpeg at all"u8));
        Assert.AreEqual(1, ExifOrientation.Read([0xFF, 0xD8]));
    }

    [TestMethod]
    public void ReadReturnsOneForValuesOutsideOneToEight()
    {
        foreach (var value in new[] { 0, 9, 255, 65535 })
            Assert.AreEqual(1, ExifOrientation.Read(WithSegment(BaseJpeg(), ExifSegment(value))), $"value {value}");
    }

    [TestMethod]
    public void ReadReturnsOneForMalformedApp1()
    {
        var jpeg = BaseJpeg();
        var good = ExifSegment(6);

        // Wrong value type or count for the orientation tag.
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(6, type: 4))));
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, ExifSegment(6, count: 2))));

        // Bad byte-order mark, bad TIFF magic, IFD offset far beyond the segment.
        var badOrder = (byte[])good.Clone(); badOrder[10] = (byte)'X';
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, badOrder)));
        var badMagic = (byte[])good.Clone(); badMagic[12] = 43;
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, badMagic)));
        var badOffset = (byte[])good.Clone(); badOffset[17] = 0x7F;
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, badOffset)));

        // A declared entry count that runs past the end of the segment.
        var tooMany = (byte[])good.Clone(); tooMany[18] = 0xFF; tooMany[19] = 0x7F;
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, tooMany)));

        // A segment length that overruns the file, and a truncated segment.
        var overrun = (byte[])good.Clone(); overrun[2] = 0xFF; overrun[3] = 0xFF;
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, overrun)));
        Assert.AreEqual(1, ExifOrientation.Read(WithSegment(jpeg, good)[..30]));
    }

    [TestMethod]
    public void ReadIgnoresAnOrientationAfterTheScanStarts()
    {
        var jpeg = BaseJpeg();
        Assert.AreEqual(1, ExifOrientation.Read([.. jpeg, .. ExifSegment(8)]));
    }

    [TestMethod]
    public void ReadNeverThrowsOnCorruptedInput()
    {
        var rng = new Random(77);
        var source = WithSegment(BaseJpeg(), ExifSegment(6, withMake: true));
        for (var round = 0; round < 3000; round++)
        {
            var copy = (byte[])source.Clone();
            for (var k = rng.Next(1, 6); k > 0; k--) copy[rng.Next(copy.Length)] = (byte)rng.Next(256);
            var length = rng.Next(copy.Length + 1);
            var orientation = ExifOrientation.Read(copy.AsSpan(0, length));
            Assert.IsTrue(orientation is >= 1 and <= 8, $"round {round}: {orientation}");
        }
    }

    // Source is 2 wide, 3 high:   A B / C D / E F.
    private static PixelSurface Labelled()
    {
        var surface = new PixelSurface(2, 3);
        byte label = 10;
        for (var y = 0; y < 3; y++)
            for (var x = 0; x < 2; x++, label += 10)
            {
                var row = surface.GetRow(y);
                row[x * 4] = label; row[x * 4 + 1] = (byte)(label + 1); row[x * 4 + 2] = (byte)(label + 2); row[x * 4 + 3] = 255;
            }
        return surface;
    }

    private static string Layout(PixelSurface surface)
    {
        // A=10, B=20, C=30, D=40, E=50, F=60.
        var letters = new Dictionary<int, char> { [10] = 'A', [20] = 'B', [30] = 'C', [40] = 'D', [50] = 'E', [60] = 'F' };
        var rows = new List<string>();
        for (var y = 0; y < surface.Height; y++)
        {
            var row = surface.GetRow(y);
            var chars = new char[surface.Width];
            for (var x = 0; x < surface.Width; x++)
            {
                chars[x] = letters[row[x * 4]];
                Assert.AreEqual(row[x * 4] + 1, row[x * 4 + 1]);
                Assert.AreEqual(row[x * 4] + 2, row[x * 4 + 2]);
                Assert.AreEqual(255, row[x * 4 + 3]);
            }
            rows.Add(new string(chars));
        }
        return string.Join('/', rows);
    }

    [TestMethod]
    [DataRow(1, "AB/CD/EF")]
    [DataRow(2, "BA/DC/FE")]
    [DataRow(3, "FE/DC/BA")]
    [DataRow(4, "EF/CD/AB")]
    [DataRow(5, "ACE/BDF")]
    [DataRow(6, "ECA/FDB")]
    [DataRow(7, "FDB/ECA")]
    [DataRow(8, "BDF/ACE")]
    public void ApplyPlacesPixelsWhereEachOrientationPutsThem(int orientation, string expected)
    {
        using var source = Labelled();
        using var result = ExifOrientation.Apply(source, orientation);
        Assert.AreEqual(expected, Layout(result));
        Assert.AreEqual("AB/CD/EF", Layout(source), "the source surface is left untouched");
    }

    [TestMethod]
    public void ApplyReturnsADistinctSurfaceEvenForOrientationOne()
    {
        using var source = Labelled();
        using var copy = ExifOrientation.Apply(source, 1);
        Assert.AreNotSame(source, copy);
        source.Dispose();
        Assert.AreEqual("AB/CD/EF", Layout(copy), "the copy owns its pixels");
    }

    [TestMethod]
    public void ApplyRejectsOrientationsOutsideOneToEight()
    {
        using var source = Labelled();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ExifOrientation.Apply(source, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ExifOrientation.Apply(source, 9));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExifOrientation.Apply(null!, 1));
    }

    [TestMethod]
    public void ApplyOfARotationAndItsInverseRestoresTheImage()
    {
        using var source = Labelled();
        using var cw = ExifOrientation.Apply(source, 6);
        using var back = ExifOrientation.Apply(cw, 8);
        Assert.AreEqual("AB/CD/EF", Layout(back));
    }
}
