// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Codecs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
[TestCategory("acceptance:image-encoders")]
public sealed class ImageTranscoderTests
{
    /// <summary>A stream that cannot seek, to prove the transcoder buffers its input itself.</summary>
    private sealed class ForwardOnlyStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => _inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>16 wide, 32 high: left half red, right half blue.</summary>
    private static PixelSurface RedBlue()
    {
        var surface = new PixelSurface(16, 32);
        for (var y = 0; y < 32; y++)
        {
            var row = surface.GetRow(y);
            for (var x = 0; x < 16; x++)
            {
                var i = x * 4;
                if (x < 8) { row[i] = 255; row[i + 1] = 0; row[i + 2] = 0; }
                else { row[i] = 0; row[i + 1] = 0; row[i + 2] = 255; }
                row[i + 3] = 255;
            }
        }
        return surface;
    }

    private static byte[] RedBlueJpeg(int? orientation)
    {
        using var surface = RedBlue();
        var jpeg = JpegEncoder.Encode(surface, 95);
        return orientation is { } o ? ExifOrientationTests.WithSegment(jpeg, ExifOrientationTests.ExifSegment(o)) : jpeg;
    }

    private static bool IsRed(ReadOnlySpan<byte> p) => p[0] > 200 && p[1] < 60 && p[2] < 60;
    private static bool IsBlue(ReadOnlySpan<byte> p) => p[2] > 200 && p[0] < 60 && p[1] < 60;

    [TestMethod]
    public async Task DecodeOrientedAppliesOrientationSixToAJpeg()
    {
        // Rotating the 16x32 left-red/right-blue picture 90 degrees clockwise gives 32x16 with red on top, blue below.
        using var result = await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(RedBlueJpeg(6)), new ImageDecodeOptions());
        Assert.AreEqual(32, result.Width);
        Assert.AreEqual(16, result.Height);
        Assert.IsTrue(IsRed(result.GetRow(2).Slice(10 * 4, 4)), "top is red");
        Assert.IsTrue(IsBlue(result.GetRow(13).Slice(10 * 4, 4)), "bottom is blue");
    }

    [TestMethod]
    public async Task DecodeOrientedLeavesAJpegWithoutExifInNativeOrder()
    {
        using var result = await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(RedBlueJpeg(null)), new ImageDecodeOptions());
        Assert.AreEqual(16, result.Width);
        Assert.AreEqual(32, result.Height);
        Assert.IsTrue(IsRed(result.GetRow(5).Slice(2 * 4, 4)));
        Assert.IsTrue(IsBlue(result.GetRow(5).Slice(13 * 4, 4)));
    }

    [TestMethod]
    public async Task DecodeOrientedDecodesAPngExactly()
    {
        using var source = RedBlue();
        var png = PngEncoder.Encode(source);
        using var result = await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(png), new ImageDecodeOptions());
        Assert.AreEqual(16, result.Width);
        Assert.AreEqual(32, result.Height);
        CollectionAssert.AreEqual(source.Pixels.ToArray(), result.Pixels.ToArray());
    }

    [TestMethod]
    public async Task DecodeOrientedIgnoresExifBytesInANonJpegAndReadsAForwardOnlyStream()
    {
        using var source = RedBlue();
        var png = PngEncoder.Encode(source);
        using var result = await ImageTranscoder.DecodeOrientedAsync(new ForwardOnlyStream(png), new ImageDecodeOptions());
        Assert.AreEqual(16, result.Width);
        CollectionAssert.AreEqual(source.Pixels.ToArray(), result.Pixels.ToArray());
    }

    [TestMethod]
    public async Task DecodeOrientedReadsFromTheStreamsCurrentPosition()
    {
        using var source = RedBlue();
        var png = PngEncoder.Encode(source);
        var padded = new byte[] { 1, 2, 3 }.Concat(png).ToArray();
        var stream = new MemoryStream(padded) { Position = 3 };
        using var result = await ImageTranscoder.DecodeOrientedAsync(stream, new ImageDecodeOptions());
        Assert.AreEqual(32, result.Height);
    }

    [TestMethod]
    public async Task DecodeOrientedRejectsUnknownFormatsWithTheRegistrysException()
    {
        await Assert.ThrowsExactlyAsync<UnsupportedImageFormatException>(async () =>
            await ImageTranscoder.DecodeOrientedAsync(new MemoryStream("definitely not an image"u8.ToArray()), new ImageDecodeOptions()));
    }

    [TestMethod]
    public async Task DecodeOrientedHonoursDecodeOptionsAndCancellation()
    {
        await Assert.ThrowsAsync<ImageDecodeException>(async () =>
            await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(RedBlueJpeg(null)), new ImageDecodeOptions { MaxDecodedPixels = 10, MaxLiveBytes = 1_000_000 }));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(RedBlueJpeg(null)), new ImageDecodeOptions(), cts.Token));
    }

    [TestMethod]
    public async Task DecodeOrientedRejectsNullInput()
    {
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () => await ImageTranscoder.DecodeOrientedAsync(null!, new ImageDecodeOptions()));
    }

    [TestMethod]
    public void ResizeDefaultsToLanczosAndLeavesTheSourceAlone()
    {
        using var source = RedBlue();
        var before = source.Pixels.ToArray();
        using var small = ImageTranscoder.Resize(source, 4, 8);
        Assert.AreEqual(4, small.Width);
        Assert.AreEqual(8, small.Height);
        CollectionAssert.AreEqual(before, source.Pixels.ToArray());
        Assert.IsTrue(IsRed(small.GetRow(4).Slice(0, 4)));
        Assert.IsTrue(IsBlue(small.GetRow(4).Slice(3 * 4, 4)));

        using var lanczos = new PixelSurface(4, 8);
        RasterCanvas.Resample(source.Pixels.Span, 16, new Rect(0, 0, 16, 32), lanczos, new Rect(0, 0, 4, 8), ResampleFilter.Lanczos3);
        CollectionAssert.AreEqual(lanczos.Pixels.ToArray(), small.Pixels.ToArray());
    }

    [TestMethod]
    public void ResizeUsesTheRequestedFilter()
    {
        using var checker = new PixelSurface(8, 8);
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                var v = (byte)((x + y) % 2 == 0 ? 255 : 0);
                var row = checker.GetRow(y);
                row[x * 4] = v; row[x * 4 + 1] = v; row[x * 4 + 2] = v; row[x * 4 + 3] = 255;
            }
        using var nearest = ImageTranscoder.Resize(checker, 4, 4, ResampleFilter.Nearest);
        using var lanczos = ImageTranscoder.Resize(checker, 4, 4);
        CollectionAssert.AreNotEqual(nearest.Pixels.ToArray(), lanczos.Pixels.ToArray());
    }

    [TestMethod]
    public void ResizeValidatesItsArguments()
    {
        using var source = RedBlue();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ImageTranscoder.Resize(source, 0, 4));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ImageTranscoder.Resize(source, 4, -1));
        Assert.ThrowsExactly<ArgumentNullException>(() => ImageTranscoder.Resize(null!, 4, 4));
        using var empty = new PixelSurface(0, 0);
        Assert.ThrowsExactly<ArgumentException>(() => ImageTranscoder.Resize(empty, 4, 4));
    }

    [TestMethod]
    public async Task OrientedDecodeResizeAndReencodeProducesAnUprightJpegOfTheRequestedSize()
    {
        using var oriented = await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(RedBlueJpeg(6)), new ImageDecodeOptions());
        using var resized = ImageTranscoder.Resize(oriented, 16, 8);
        var jpeg = JpegEncoder.Encode(resized, 80);

        Assert.AreEqual(1, ExifOrientation.Read(jpeg), "the re-encoded file carries no orientation tag");
        using var decoded = await ImageTranscoder.DecodeOrientedAsync(new MemoryStream(jpeg), new ImageDecodeOptions());
        Assert.AreEqual(16, decoded.Width);
        Assert.AreEqual(8, decoded.Height);
        Assert.IsTrue(IsRed(decoded.GetRow(1).Slice(8 * 4, 4)), "red stays on top");
        Assert.IsTrue(IsBlue(decoded.GetRow(6).Slice(8 * 4, 4)), "blue stays below");
    }
}
