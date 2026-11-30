// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:overlays")]
public sealed class OverlayTests
{
    private sealed class Probe(string name, List<string> log) : Control
    {
        protected internal override bool OnMouse(MouseEvent e) { if (e.Action == MouseAction.Press) log.Add(name); return true; }
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(6, 2);
        protected override void RenderCore(Frame frame) => frame.Render(new Text(name, Style.Default), Bounds);
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task<OverlayHandle> ShowAsync(TestApplication app, Control content, OverlayPlacement placement, OverlayOptions? options = null)
    {
        OverlayHandle? handle = null;
        await app.Application.Dispatcher.InvokeAsync(() => { handle = app.Application.ShowOverlay(content, placement, options); return ValueTask.CompletedTask; });
        await SettleAsync(app);
        return handle!;
    }

    private static async Task ClickAsync(TestApplication app, int x, int y)
    {
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(x, y)));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task OverlaysRenderAboveTheRootAtTheirPlacement()
    {
        await using var app = new TestApplication(new Label("root text"), new Size(20, 6));
        await ShowAsync(app, new Probe("AB", []), OverlayPlacement.Centered(new Size(6, 2)));

        var frame = app.CaptureFrame();
        Assert.AreEqual("A", frame[7, 2].Glyph, "centred 6x2 on 20x6 starts at (7, 2)");
        Assert.AreEqual("r", frame[0, 0].Glyph, "the root is still drawn outside the overlay");
    }

    [TestMethod]
    public async Task TheTopmostOverlayWinsHitTestingAndRendering()
    {
        var log = new List<string>();
        await using var app = new TestApplication(new Probe("root", log), new Size(20, 6));
        await ShowAsync(app, new Probe("lower", log), OverlayPlacement.Corner(ScreenCorner.TopLeft, 0), new OverlayOptions { CloseOnOutsideClick = false });
        await ShowAsync(app, new Probe("upper", log), OverlayPlacement.Corner(ScreenCorner.TopLeft, 0), new OverlayOptions { CloseOnOutsideClick = false });

        Assert.AreEqual("u", app.CaptureFrame()[0, 0].Glyph);
        await ClickAsync(app, 1, 0);
        await ClickAsync(app, 10, 4);
        CollectionAssert.AreEqual(new[] { "upper", "root" }, log);
    }

    [TestMethod]
    public async Task EscapeClosesTheTopmostOverlayThatAllowsItAndFocusReturns()
    {
        var input = new TextInput();
        var host = new Column([input]);
        await using var app = new TestApplication(host, new Size(20, 6));
        app.Application.SetFocus(input);
        await SettleAsync(app);

        var button = new Button("OK");
        var handle = await ShowAsync(app, button, OverlayPlacement.Centered());
        Assert.AreSame(button, app.Application.FocusedControl, "focus moves into the overlay");

        app.SendKey(new KeyEvent(Key.Escape));
        await SettleAsync(app);
        Assert.IsTrue(handle.Closed.IsCompleted);
        Assert.AreSame(input, app.Application.FocusedControl, "focus returns to the control that had it");
    }

    [TestMethod]
    public async Task AnOverlayThatIgnoresEscapeStaysOpen()
    {
        await using var app = new TestApplication(new Label("x"), new Size(20, 6));
        var handle = await ShowAsync(app, new Button("OK"), OverlayPlacement.Centered(), new OverlayOptions { CloseOnEscape = false });
        app.SendKey(new KeyEvent(Key.Escape));
        await SettleAsync(app);
        Assert.IsFalse(handle.Closed.IsCompleted);
        await app.Application.Dispatcher.InvokeAsync(() => { handle.Close(); handle.Close(); return ValueTask.CompletedTask; });
        Assert.IsTrue(handle.Closed.IsCompleted, "closing twice is harmless");
    }

    [TestMethod]
    public async Task AnOutsideClickClosesANonModalOverlayAndReachesTheRoot()
    {
        var log = new List<string>();
        await using var app = new TestApplication(new Probe("root", log), new Size(20, 6));
        var handle = await ShowAsync(app, new Probe("pop", log), OverlayPlacement.Corner(ScreenCorner.TopLeft, 0));

        await ClickAsync(app, 15, 5);
        Assert.IsTrue(handle.Closed.IsCompleted);
        CollectionAssert.AreEqual(new[] { "root" }, log);
    }

    [TestMethod]
    public async Task AModalOverlayBlocksTheRootAndConsumesOutsideClicks()
    {
        var log = new List<string>();
        await using var app = new TestApplication(new Probe("root", log), new Size(20, 6));
        var handle = await ShowAsync(app, new Probe("dlg", log), OverlayPlacement.Corner(ScreenCorner.TopLeft, 0), new OverlayOptions { Modal = true, CloseOnOutsideClick = false });

        await ClickAsync(app, 15, 5);
        Assert.AreEqual(0, log.Count, "the click did not reach the root");
        Assert.IsFalse(handle.Closed.IsCompleted);

        await ClickAsync(app, 1, 0);
        CollectionAssert.AreEqual(new[] { "dlg" }, log);
    }

    [TestMethod]
    public void AnchoredPlacementFlipsToFitThenClamps()
    {
        var screen = new Size(20, 10);
        var below = OverlayPlacement.Anchored(new Rect(2, 2, 5, 1));
        Assert.AreEqual(new Rect(2, 3, 6, 4), below.Resolve(new Size(6, 4), screen), "fits below");

        var flipsAbove = OverlayPlacement.Anchored(new Rect(2, 8, 5, 1));
        Assert.AreEqual(new Rect(2, 4, 6, 4), flipsAbove.Resolve(new Size(6, 4), screen), "no room below, so it opens above");

        var flipsLeft = OverlayPlacement.Anchored(new Rect(15, 4, 4, 2), AnchorSide.Right);
        Assert.AreEqual(new Rect(9, 4, 6, 3), flipsLeft.Resolve(new Size(6, 3), screen), "no room to the right, so it opens to the left");

        var tooBig = OverlayPlacement.Anchored(new Rect(15, 4, 4, 2));
        Assert.AreEqual(new Rect(14, 0, 6, 10), tooBig.Resolve(new Size(6, 10), screen), "when nothing fits it is clamped into the screen");
    }

    [TestMethod]
    public void CornerPlacementKeepsItsMargin()
    {
        var screen = new Size(20, 10);
        Assert.AreEqual(new Rect(13, 6, 6, 3), OverlayPlacement.Corner(ScreenCorner.BottomRight).Resolve(new Size(6, 3), screen));
        Assert.AreEqual(new Rect(1, 1, 6, 3), OverlayPlacement.Corner(ScreenCorner.TopLeft).Resolve(new Size(6, 3), screen));
    }

    [TestMethod]
    public async Task OverlaysAreClosedWhenTheApplicationEnds()
    {
        var app = new TestApplication(new Label("x"), new Size(20, 6));
        var handle = await ShowAsync(app, new Probe("p", []), OverlayPlacement.Centered());
        await app.DisposeAsync();
        await handle.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
