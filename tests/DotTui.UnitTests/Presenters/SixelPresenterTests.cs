// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Presenters;

[TestClass]
public sealed class SixelPresenterTests
{
    private static byte[] MakeRgba(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var buffer = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var o = (y * width + x) * 4;
                buffer[o] = r; buffer[o + 1] = g; buffer[o + 2] = b; buffer[o + 3] = a;
            }
        return buffer;
    }

    [TestMethod]
    public void QuantizerNeverExceeds256Registers()
    {
        // 300x1 image where every pixel is a distinct color - far more than 256 distinct colors.
        const int width = 300;
        var rgba = MakeRgba(width, 1, (x, _) => ((byte)(x % 256), (byte)((x * 7) % 256), (byte)((x * 13) % 256), 255));

        var result = SixelColorQuantizer.Quantize(rgba, width, 1, maxColors: 256);

        Assert.IsTrue(result.Palette.Length <= 256, $"Quantizer emitted {result.Palette.Length} registers, exceeding the 256-register Sixel limit.");
        // Every pixel must resolve to a valid palette index.
        foreach (var idx in result.PixelPaletteIndex) Assert.IsTrue(idx >= 0 && idx < result.Palette.Length);
    }

    [TestMethod]
    public void SolidColorImageRoundTripsToSingleDominantPaletteEntry()
    {
        const int width = 6, height = 6;
        var rgba = MakeRgba(width, height, (_, _) => ((byte)200, (byte)50, (byte)10, 255));

        var result = SixelColorQuantizer.Quantize(rgba, width, height, maxColors: 256);

        Assert.AreEqual(1, result.Palette.Length, "A solid-color image must quantize to exactly one palette entry.");
        Assert.AreEqual(new SixelColorQuantizer.Rgb(200, 50, 10), result.Palette[0]);
        Assert.IsTrue(Array.TrueForAll(result.PixelPaletteIndex, idx => idx == 0), "Every pixel of a solid-color image must map to the single dominant palette entry.");
    }

    [TestMethod]
    public void EmittedSequenceIsBracketedByDecsixelIntroducerAndTerminator()
    {
        const int width = 8, height = 8;
        var rgba = MakeRgba(width, height, (x, y) => (x + y) % 2 == 0
            ? ((byte)255, (byte)0, (byte)0, (byte)255)
            : ((byte)0, (byte)0, (byte)255, (byte)255));

        var quantized = SixelColorQuantizer.Quantize(rgba, width, height, maxColors: 256);
        var payload = SixelEncoder.Encode(quantized, width, height);

        // DCS introducer: ESC P ... q
        Assert.AreEqual(0x1B, payload[0], "Sequence must start with ESC.");
        Assert.AreEqual((byte)'P', payload[1], "Sequence must open with a DCS 'P' introducer.");
        var text = System.Text.Encoding.ASCII.GetString(payload);
        Assert.IsTrue(text.IndexOf('q') > 0 && text.IndexOf('q') < 10, "DECSIXEL introducer must contain the 'q' sixel-mode selector near the start.");

        // ST terminator: ESC \
        Assert.AreEqual(0x1B, payload[^2], "Sequence must end with ESC before the terminator byte.");
        Assert.AreEqual((byte)'\\', payload[^1], "Sequence must terminate with ST ('\\').");

        // Palette registers for both colors must be defined before any pixel data.
        Assert.IsTrue(text.Contains("#0;2;"), "Expected a palette definition for register 0.");
        Assert.IsTrue(text.Contains("#1;2;"), "Expected a palette definition for register 1.");
    }

    [TestMethod]
    public void TransparentPixelsAreExcludedFromThePalette()
    {
        const int width = 4, height = 4;
        var rgba = MakeRgba(width, height, (_, _) => (255, 0, 0, 0)); // fully transparent

        var result = SixelColorQuantizer.Quantize(rgba, width, height, maxColors: 256);

        Assert.AreEqual(0, result.Palette.Length, "A fully transparent image must produce an empty palette.");
        Assert.IsTrue(Array.TrueForAll(result.PixelPaletteIndex, idx => idx == -1));
    }

    [TestMethod]
    public void EncoderRejectsNonPositiveDimensions()
    {
        var result = SixelColorQuantizer.Quantize(new byte[4], 1, 1, maxColors: 4);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SixelEncoder.Encode(result, 0, 1));
    }

    [TestMethod]
    public void PresenterIdMatchesContract()
    {
        using var presenter = new SixelPresenter();
        Assert.AreEqual("dot-tui.images.sixel", presenter.Id);
    }
    [TestMethod]
    public void PrepareWritesSixelBytesDirectlyToTheEpilogueWriterBeforeCommit()
    {
        using var presenter = new SixelPresenter();
        var buffer = new CellBuffer(new Size(10, 10));
        var rgba = MakeRgba(8, 16, (_, _) => ((byte)200, (byte)50, (byte)10, (byte)255));
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), rgba, 8, 16, SixelPresenter.PresenterId);
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();

        presenter.Prepare(new FrameLayerContext(buffer, prelude, epilogue), [lease]);

        Assert.IsTrue(epilogue.WrittenCount > 0, "Prepare must write the encoded DECSIXEL sequence directly into the epilogue buffer, not defer it to Commit.");
        Assert.AreEqual(0x1B, epilogue.WrittenSpan[0], "the staged bytes must start with the cursor-move ESC, framing the DECSIXEL sequence that follows it.");
    }

    [TestMethod]
    public void UnchangedLayerSincePriorCommitIsSkippedOnTheNextPrepare()
    {
        using var presenter = new SixelPresenter();
        var buffer = new CellBuffer(new Size(10, 10));
        var rgba = MakeRgba(8, 16, (_, _) => ((byte)10, (byte)20, (byte)30, (byte)255));

        using (var lease1 = new PixelLease("img", new Rect(0, 0, 1, 1), rgba, 8, 16, SixelPresenter.PresenterId))
        {
            var prelude1 = new ArrayBufferWriter<byte>();
            var epilogue1 = new ArrayBufferWriter<byte>();
            presenter.Prepare(new FrameLayerContext(buffer, prelude1, epilogue1), [lease1]);
            presenter.Commit();
            Assert.IsTrue(epilogue1.WrittenCount > 0, "the first frame must encode and stage the new layer.");
        }

        using var lease2 = new PixelLease("img", new Rect(0, 0, 1, 1), rgba, 8, 16, SixelPresenter.PresenterId);
        var prelude2 = new ArrayBufferWriter<byte>();
        var epilogue2 = new ArrayBufferWriter<byte>();
        presenter.Prepare(new FrameLayerContext(buffer, prelude2, epilogue2), [lease2]);

        Assert.AreEqual(0, epilogue2.WrittenCount, "an unchanged layer's content hash must skip re-encoding on the next Prepare.");
    }

    [TestMethod]
    public void KeyDroppedAfterAnAbsentFrameRepaintsFromScratchOnReAddition()
    {
        using var presenter = new SixelPresenter();
        var buffer = new CellBuffer(new Size(10, 10));
        var rgba = MakeRgba(8, 16, (_, _) => ((byte)99, (byte)88, (byte)77, (byte)255));

        using (var lease1 = new PixelLease("img", new Rect(0, 0, 1, 1), rgba, 8, 16, SixelPresenter.PresenterId))
        {
            var prelude1 = new ArrayBufferWriter<byte>();
            var epilogue1 = new ArrayBufferWriter<byte>();
            presenter.Prepare(new FrameLayerContext(buffer, prelude1, epilogue1), [lease1]);
            presenter.Commit();
        }

        var preludeGap = new ArrayBufferWriter<byte>();
        var epilogueGap = new ArrayBufferWriter<byte>();
        presenter.Prepare(new FrameLayerContext(buffer, preludeGap, epilogueGap), []);
        presenter.Commit();

        using var lease3 = new PixelLease("img", new Rect(0, 0, 1, 1), rgba, 8, 16, SixelPresenter.PresenterId);
        var prelude3 = new ArrayBufferWriter<byte>();
        var epilogue3 = new ArrayBufferWriter<byte>();
        presenter.Prepare(new FrameLayerContext(buffer, prelude3, epilogue3), [lease3]);

        Assert.IsTrue(epilogue3.WrittenCount > 0, "a key dropped after an absent frame must repaint from scratch when it reappears, not be treated as unchanged.");
    }
}
