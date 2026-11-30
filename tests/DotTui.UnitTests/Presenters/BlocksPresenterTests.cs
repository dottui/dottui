// SPDX-License-Identifier: MIT

using System;
using System.Linq;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Presenters;

[TestClass]
public sealed class BlocksPresenterTests
{
    private static byte[] Rgba(params (byte R, byte G, byte B, byte A)[] pixels)
    {
        var buffer = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            buffer[i * 4] = pixels[i].R;
            buffer[i * 4 + 1] = pixels[i].G;
            buffer[i * 4 + 2] = pixels[i].B;
            buffer[i * 4 + 3] = pixels[i].A;
        }
        return buffer;
    }

    private static Cell RenderSingleCell(BlocksPresenter presenter, PixelLease lease)
    {
        var cellBuffer = new CellBuffer(new Size(1, 1));
        var context = new FrameLayerContext(cellBuffer);
        presenter.Prepare(context, new IFrameLayer[] { lease });
        return cellBuffer[0, 0];
    }

    [TestMethod]
    public void HalfBlockRendersExactTopBottomColors()
    {
        // 1x1 cell target; raster = 1 column x 2 rows: top pixel red, bottom pixel blue. A single half-block
        // glyph must carry the two exact sampled colors as fg/bg.
        var pixels = Rgba((255, 0, 0, 255), (0, 0, 255, 255));
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: 1, pixelHeight: 2);
        var presenter = new BlocksPresenter(BlocksMode.HalfBlock, colorMode: () => ColorMode.TrueColor);

        var cell = RenderSingleCell(presenter, lease);

        Assert.AreEqual("\u2580", cell.Glyph);
        Assert.AreEqual(Color.Rgb(255, 0, 0), cell.Style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 255), cell.Style.Background);
    }

    private static (string Glyph, Style Style) RenderQuadrantCell(byte[] pixels)
    {
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: 2, pixelHeight: 2);
        var presenter = new BlocksPresenter(BlocksMode.Quadrant, colorMode: () => ColorMode.TrueColor);
        var cell = RenderSingleCell(presenter, lease);
        return (cell.Glyph, cell.Style);
    }

    [TestMethod]
    public void QuadrantSelectsUpperHalfGlyphForTopBottomSplit()
    {
        // TL,TR white; BL,BR black -> upper half block glyph (U+2580), matching the exact 2x2 pattern.
        var (glyph, style) = RenderQuadrantCell(Rgba((255, 255, 255, 255), (255, 255, 255, 255), (0, 0, 0, 255), (0, 0, 0, 255)));
        Assert.AreEqual("\u2580", glyph);
        Assert.AreEqual(Color.Rgb(255, 255, 255), style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 0), style.Background);
    }

    [TestMethod]
    public void QuadrantSelectsLeftHalfGlyphForLeftRightSplit()
    {
        // TL,BL white; TR,BR black -> left half block glyph (U+258C).
        var (glyph, style) = RenderQuadrantCell(Rgba((255, 255, 255, 255), (0, 0, 0, 255), (255, 255, 255, 255), (0, 0, 0, 255)));
        Assert.AreEqual("\u258C", glyph);
        Assert.AreEqual(Color.Rgb(255, 255, 255), style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 0), style.Background);
    }

    [TestMethod]
    public void QuadrantSelectsDiagonalGlyphForCheckerboard()
    {
        // TL,BR white; TR,BL black -> the diagonal quadrant glyph (U+259A), a pattern neither half-block
        // orientation nor the full/empty block could represent, proving mask selection is per-quadrant.
        var (glyph, style) = RenderQuadrantCell(Rgba((255, 255, 255, 255), (0, 0, 0, 255), (0, 0, 0, 255), (255, 255, 255, 255)));
        Assert.AreEqual("\u259A", glyph);
        Assert.AreEqual(Color.Rgb(255, 255, 255), style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 0), style.Background);
    }

    [TestMethod]
    public void MonochromeNeverEmitsColorStyle()
    {
        var pixels = Rgba((255, 255, 255, 255), (128, 128, 128, 255), (64, 64, 64, 255), (0, 0, 0, 255));
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: 2, pixelHeight: 2);
        // ColorMode.None is this presenter's "no-color-support capability input": regardless of the requested
        // mode, it must force the density-character monochrome path and never emit an indexed/RGB color.
        var presenter = new BlocksPresenter(BlocksMode.HalfBlock, colorMode: () => ColorMode.None);

        var cell = RenderSingleCell(presenter, lease);

        Assert.AreEqual(Color.Default, cell.Style.Foreground);
        Assert.AreEqual(Color.Default, cell.Style.Background);
        Assert.IsTrue(new[] { " ", "\u2591", "\u2592", "\u2593", "\u2588" }.Contains(cell.Glyph));
    }

    [TestMethod]
    public void MonochromeMapsBrighterCellToHigherDensityGlyph()
    {
        var white = Rgba((255, 255, 255, 255), (255, 255, 255, 255), (255, 255, 255, 255), (255, 255, 255, 255));
        var black = Rgba((0, 0, 0, 255), (0, 0, 0, 255), (0, 0, 0, 255), (0, 0, 0, 255));
        using var whiteLease = new PixelLease("white", new Rect(0, 0, 1, 1), white, pixelWidth: 2, pixelHeight: 2);
        using var blackLease = new PixelLease("black", new Rect(0, 0, 1, 1), black, pixelWidth: 2, pixelHeight: 2);
        var presenter = new BlocksPresenter(BlocksMode.Monochrome, colorMode: () => ColorMode.None);

        Assert.AreEqual("\u2588", RenderSingleCell(presenter, whiteLease).Glyph);
        Assert.AreEqual(" ", RenderSingleCell(presenter, blackLease).Glyph);
    }

    [TestMethod]
    public void QuadrantSplitsEqualLuminanceHuesByColourNotBrightness()
    {
        var (glyph, style) = RenderQuadrantCell(Rgba((255, 0, 0, 255), (142, 24, 95, 255), (255, 0, 0, 255), (142, 24, 95, 255)));
        Assert.AreEqual("\u258C", glyph);
        Assert.AreEqual(Color.Rgb(255, 0, 0), style.Foreground);
        Assert.AreEqual(Color.Rgb(142, 24, 95), style.Background);
    }

    [TestMethod]
    public void AutoResolvesToQuadrantWhenColourIsAvailable()
    {
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), Rgba((255, 255, 255, 255), (0, 0, 0, 255), (0, 0, 0, 255), (255, 255, 255, 255)), pixelWidth: 2, pixelHeight: 2);
        var cell = RenderSingleCell(new BlocksPresenter(BlocksMode.Auto, colorMode: () => ColorMode.TrueColor), lease);
        Assert.AreEqual("\u259A", cell.Glyph);
    }

    private static Cell RenderHalf(byte[] pixels, int w, int h)
    {
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: w, pixelHeight: h);
        return RenderSingleCell(new BlocksPresenter(BlocksMode.HalfBlock, colorMode: () => ColorMode.TrueColor), lease);
    }

    [TestMethod]
    public void AveragesInLinearLightNotGammaSpace()
    {
        var cell = RenderHalf(Rgba((0, 0, 0, 255), (255, 255, 255, 255), (0, 0, 0, 255), (255, 255, 255, 255)), 2, 2);
        Assert.AreEqual("\u2588", cell.Glyph);
        Assert.AreEqual(Color.Rgb(188, 188, 188), cell.Style.Foreground);
        Assert.AreEqual(Color.Rgb(188, 188, 188), cell.Style.Background);
    }

    [TestMethod]
    public void TransparentBottomHalfLeavesTerminalBackground()
    {
        var cell = RenderHalf(Rgba((255, 0, 0, 255), (0, 0, 255, 0)), 1, 2);
        Assert.AreEqual("\u2580", cell.Glyph);
        Assert.AreEqual(Color.Rgb(255, 0, 0), cell.Style.Foreground);
        Assert.AreEqual(Color.Default, cell.Style.Background);
    }

    [TestMethod]
    public void TransparentTopHalfUsesLowerHalfGlyph()
    {
        var cell = RenderHalf(Rgba((255, 0, 0, 0), (0, 0, 255, 255)), 1, 2);
        Assert.AreEqual("\u2584", cell.Glyph);
        Assert.AreEqual(Color.Rgb(0, 0, 255), cell.Style.Foreground);
        Assert.AreEqual(Color.Default, cell.Style.Background);
    }

    [TestMethod]
    public void FullyTransparentCellLeavesUnderlyingCellUntouched()
    {
        var buffer = new CellBuffer(new Size(1, 1));
        buffer.PutText(new Point(0, 0), "x", Style.Default);
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), Rgba((0, 0, 0, 0), (0, 0, 0, 0), (0, 0, 0, 0), (0, 0, 0, 0)), pixelWidth: 2, pixelHeight: 2);
        new BlocksPresenter(BlocksMode.Quadrant, colorMode: () => ColorMode.TrueColor).Prepare(new FrameLayerContext(buffer), new IFrameLayer[] { lease });
        Assert.AreEqual("x", buffer[0, 0].Glyph);
    }

    [TestMethod]
    public void HalfAlphaPixelKeepsItsColourInsteadOfDarkening()
    {
        var cell = RenderHalf(Rgba((255, 0, 0, 128), (255, 0, 0, 128)), 1, 2);
        Assert.AreEqual("\u2588", cell.Glyph);
        Assert.AreEqual(Color.Rgb(255, 0, 0), cell.Style.Foreground);
    }

    private static Cell RenderMode(BlocksMode mode, byte[] pixels, int w, int h)
    {
        using var lease = new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: w, pixelHeight: h);
        return RenderSingleCell(new BlocksPresenter(mode, colorMode: () => ColorMode.TrueColor), lease);
    }

    private static byte[] Pattern(int w, int h, params int[] whiteIndexes)
    {
        var px = new (byte R, byte G, byte B, byte A)[w * h];
        for (var i = 0; i < px.Length; i++) px[i] = whiteIndexes.Contains(i) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255);
        return Rgba(px);
    }

    [TestMethod]
    public void SextantRendersTopLeftSixth()
    {
        var cell = RenderMode(BlocksMode.Sextant, Pattern(2, 3, 0), 2, 3);
        Assert.AreEqual("\U0001FB00", cell.Glyph);
        Assert.AreEqual(Color.Rgb(255, 255, 255), cell.Style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 0), cell.Style.Background);
    }

    [TestMethod]
    public void SextantUsesLeftHalfBlockForLeftColumn() =>
        Assert.AreEqual("\u258C", RenderMode(BlocksMode.Sextant, Pattern(2, 3, 0, 2, 4), 2, 3).Glyph);

    [TestMethod]
    public void OctantRendersEncodedPattern()
    {
        var cell = RenderMode(BlocksMode.Octant, Pattern(2, 4, 1, 2), 2, 4);
        Assert.AreEqual("\U0001CD01", cell.Glyph);
        Assert.AreEqual(Color.Rgb(255, 255, 255), cell.Style.Foreground);
    }

    [TestMethod]
    public void OctantFallsBackToExistingBlockGlyphForUnencodedPattern() =>
        Assert.AreEqual("\U0001FB82", RenderMode(BlocksMode.Octant, Pattern(2, 4, 0, 1), 2, 4).Glyph);

    [TestMethod]
    public void BrailleMapsSubPixelsToDots() =>
        Assert.AreEqual("\u280A", RenderMode(BlocksMode.Braille, Pattern(2, 4, 1, 2), 2, 4).Glyph);

    [TestMethod]
    public void Ansi16DithersUniformMidGreyAcrossCells()
    {
        var raster = new byte[8 * 8 * 4];
        for (var i = 0; i < raster.Length; i += 4) (raster[i], raster[i + 1], raster[i + 2], raster[i + 3]) = (128, 128, 128, 255);

        Color[] Render(ColorMode colorMode)
        {
            using var lease = new PixelLease("img", new Rect(0, 0, 4, 4), raster, 8, 8);
            var buffer = new CellBuffer(new Size(4, 4));
            new BlocksPresenter(BlocksMode.Quadrant, colorMode: () => colorMode).Prepare(new FrameLayerContext(buffer), new IFrameLayer[] { lease });
            var result = new Color[16];
            for (var i = 0; i < 16; i++) result[i] = buffer[i % 4, i / 4].Style.Foreground;
            return result;
        }

        CollectionAssert.AreEquivalent(new[] { Color.Indexed(7), Color.Indexed(8) }, Render(ColorMode.Ansi16).Distinct().ToArray());
        Assert.IsTrue(Render(ColorMode.TrueColor).All(c => c == Color.Rgb(128, 128, 128)));
    }

    [TestMethod]
    public void RendersARasterBuiltAtTheTerminalsRealCellSizeNotAnAssumedOne()
    {
        // Regression: a producer that sized its raster from the negotiated cell size (9x20 px here, as a
        // real terminal reported) crashed this presenter, which assumed 8 px/cell. Two cells: left red,
        // right blue; each cell must sample only its own 9-pixel-wide slice.
        const int cellWidth = 9, cellHeight = 20;
        var pixels = new byte[2 * cellWidth * cellHeight * 4];
        for (var y = 0; y < cellHeight; y++)
            for (var x = 0; x < 2 * cellWidth; x++)
            {
                var i = (y * 2 * cellWidth + x) * 4;
                (pixels[i], pixels[i + 2], pixels[i + 3]) = x < cellWidth ? ((byte)255, (byte)0, (byte)255) : ((byte)0, (byte)255, (byte)255);
            }
        using var lease = new PixelLease("img", new Rect(0, 0, 2, 1), pixels, 2 * cellWidth, cellHeight);
        var cellBuffer = new CellBuffer(new Size(2, 1));
        new BlocksPresenter(BlocksMode.HalfBlock, colorMode: () => ColorMode.TrueColor).Prepare(new FrameLayerContext(cellBuffer), new IFrameLayer[] { lease });

        Assert.AreEqual(Color.Rgb(255, 0, 0), cellBuffer[0, 0].Style.Foreground);
        Assert.AreEqual(Color.Rgb(0, 0, 255), cellBuffer[1, 0].Style.Foreground);
    }

    [TestMethod]
    public void LeaseRejectsAPixelBufferThatIsNotTheRasterItClaims()
    {
        // Fail closed at the producer: one RGBA pixel cannot be an 8x16 raster, so the lease must refuse it
        // rather than leave a presenter to guess its geometry mid-frame.
        var pixels = Rgba((255, 0, 0, 255));
        Assert.ThrowsExactly<ArgumentException>(() => new PixelLease("img", new Rect(0, 0, 1, 1), pixels, pixelWidth: 8, pixelHeight: 16));
    }

    [TestMethod]
    public void IdMatchesContractName() => Assert.AreEqual("dot-tui.images.blocks", new BlocksPresenter().Id);
    [TestMethod]
    public void ImplementsICellFallbackPresenterMarker()
    {
        Assert.IsInstanceOfType<ICellFallbackPresenter>(new BlocksPresenter());
    }
}
