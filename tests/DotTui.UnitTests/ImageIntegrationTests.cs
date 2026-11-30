// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Reflection;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class ImageIntegrationTests
{
    private static ImageSource MakeSolidSource(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var surface = new PixelSurface(width, height);
        var row = new byte[width * 4];
        for (var x = 0; x < width; x++) { row[x * 4] = r; row[x * 4 + 1] = g; row[x * 4 + 2] = b; row[x * 4 + 3] = a; }
        for (var y = 0; y < height; y++) row.CopyTo(surface.GetRow(y));
        var frame = (ImageFrame)typeof(ImageFrame)
            .GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(PixelSurface)])!
            .Invoke([surface]);
        return (ImageSource)typeof(ImageSource)
            .GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(ImageFrame[])])!
            .Invoke([new[] { frame }]);
    }

    [TestMethod]
    [TestCategory("acceptance:image-protocols")]
    public void NegotiatorAutoPrefersKittyThenIterm2ThenGeometricSixelThenBlocks()
    {
        var kitty = new TerminalCapabilities(KittyGraphics: CapabilityState.Supported, Iterm2Images: CapabilityState.Supported, Sixel: CapabilityState.Supported, CellPixelWidth: 8, CellPixelHeight: 16);
        Assert.AreEqual(KittyPresenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, kitty));

        var iterm = new TerminalCapabilities(Iterm2Images: CapabilityState.Supported, Sixel: CapabilityState.Supported, CellPixelWidth: 8, CellPixelHeight: 16);
        Assert.AreEqual(ITerm2Presenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, iterm));

        var sixel = new TerminalCapabilities(Sixel: CapabilityState.Supported, CellPixelWidth: 8, CellPixelHeight: 16);
        Assert.AreEqual(SixelPresenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, sixel));

        var sixelNoGeometry = new TerminalCapabilities(Sixel: CapabilityState.Supported);
        Assert.AreEqual(BlocksPresenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, sixelNoGeometry));

        Assert.AreEqual(BlocksPresenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, new TerminalCapabilities()));
        Assert.AreEqual(BlocksPresenter.PresenterId, ImageProtocolNegotiator.Negotiate(ImageProtocol.Auto, capabilities: null));
    }

    [TestMethod]
    [TestCategory("acceptance:image-protocols")]
    public void NegotiatorExplicitUnsupportedProtocolThrows()
    {
        Assert.ThrowsExactly<NotSupportedException>(() => ImageProtocolNegotiator.Negotiate(ImageProtocol.Kitty, new TerminalCapabilities()));
        Assert.ThrowsExactly<NotSupportedException>(() => ImageProtocolNegotiator.Negotiate(ImageProtocol.ITerm2, new TerminalCapabilities()));
        Assert.ThrowsExactly<NotSupportedException>(() => ImageProtocolNegotiator.Negotiate(ImageProtocol.Sixel, new TerminalCapabilities(Sixel: CapabilityState.Supported)));
    }

    [TestMethod]
    public void ComputeFitContainLetterboxesPreservingAspectRatio()
    {
        var (source, dest) = RasterCanvas.ComputeFit(100, 50, 40, 40, ImageFit.Contain);
        Assert.AreEqual(new Rect(0, 0, 100, 50), source);
        Assert.AreEqual(40, dest.Width);
        Assert.AreEqual(20, dest.Height);
    }

    [TestMethod]
    public void ComputeFitCoverCropsSourceAndFillsDestination()
    {
        var (source, dest) = RasterCanvas.ComputeFit(100, 50, 40, 40, ImageFit.Cover);
        Assert.AreEqual(new Rect(0, 0, 40, 40), dest);
        Assert.IsTrue(source.Width < 100 && source.Height == 50);
    }

    [TestMethod]
    public void ComputeFitFillStretchesWithoutCropping()
    {
        var (source, dest) = RasterCanvas.ComputeFit(100, 50, 40, 40, ImageFit.Fill);
        Assert.AreEqual(new Rect(0, 0, 100, 50), source);
        Assert.AreEqual(new Rect(0, 0, 40, 40), dest);
    }

    [TestMethod]
    public void DrawImageSubmitsExactlyOneLayerTargetingNegotiatedPresenter()
    {
        using var source = MakeSolidSource(8, 8, 255, 0, 0);
        var committed = new List<IFrameLayer>();
        var buffer = new CellBuffer(new Size(10, 10));
        var frame = new Frame(buffer, new Rect(0, 0, 10, 10), null, committed.Add);

        frame.DrawImage(source, new Rect(1, 1, 4, 4), new ImageOptions { Fit = ImageFit.Fill, Protocol = ImageProtocol.Blocks });

        Assert.HasCount(1, committed);
        Assert.AreEqual(BlocksPresenter.PresenterId, committed[0].PresenterId);
        Assert.AreEqual(new Rect(1, 1, 4, 4), committed[0].Area);
    }

    [TestMethod]
    public void DrawImageSkipsSubmissionForZeroSizedArea()
    {
        using var source = MakeSolidSource(4, 4, 0, 255, 0);
        var committed = new List<IFrameLayer>();
        var buffer = new CellBuffer(new Size(10, 10));
        var frame = new Frame(buffer, new Rect(0, 0, 10, 10), null, committed.Add);

        frame.DrawImage(source, new Rect(0, 0, 0, 0), new ImageOptions());

        Assert.IsEmpty(committed);
    }
}
