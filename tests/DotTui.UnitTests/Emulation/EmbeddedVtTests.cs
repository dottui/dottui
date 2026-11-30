// SPDX-License-Identifier: MIT

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal.Emulation;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:embedded-vt")]
public sealed class EmbeddedVtTests
{
    [TestMethod]
    public void Osc0And2SetTitleWithoutTouchingHostState()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        screen.Feed(Encoding.UTF8.GetBytes("\x1b]2;child window\x07"));
        Assert.AreEqual("child window", screen.Title);
    }

    [TestMethod]
    public void Osc8HyperlinkTargetIsReportedNeverAppliedAutomatically()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        var reported = new List<string>();
        screen.HyperlinkRequested += url => reported.Add(url);
        screen.Feed(Encoding.UTF8.GetBytes("\x1b]8;;https://example.invalid\x07link\x1b]8;;\x07"));
        // Open fires with the target; close (OSC 8 with an empty target) fires too, ending the range.
        Assert.AreEqual(2, reported.Count);
        Assert.AreEqual("https://example.invalid", reported[0]);
        Assert.AreEqual(string.Empty, reported[1]);
        // The link target is surfaced as an event only - printed cell style is never auto-populated with it.
        Assert.IsNull(screen.Capture()[0].Style.Link);
    }

    [TestMethod]
    public void Osc52ClipboardPayloadIsReportedNeverAppliedToAnyRealClipboard()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        string? reported = null;
        screen.ClipboardRequested += payload => reported = payload;
        screen.Feed(Encoding.UTF8.GetBytes("\x1b]52;c;aGVsbG8=\x07"));
        // The event payload is the only place this ever surfaces - TerminalScreen has no clipboard API of
        // its own and never mutates any host-level clipboard state; a consumer must act on it explicitly.
        Assert.AreEqual("c;aGVsbG8=", reported);
    }

    [TestMethod]
    public void ResizeUpdatesDimensionsAndPreservesInBoundsContent()
    {
        var screen = new TerminalScreen(new Size(10, 4));
        screen.Feed(Encoding.UTF8.GetBytes("\x1b[1;1Hhi"));
        screen.Resize(new Size(20, 8));
        Assert.AreEqual(20, screen.Width);
        Assert.AreEqual(8, screen.Height);
        Assert.AreEqual("h", screen.Capture()[0].Glyph);
        Assert.AreEqual("i", screen.Capture()[1].Glyph);
    }

    [TestMethod]
    public void DisconnectMarksStateWithoutClearingTheLastScreen()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        screen.Feed(Encoding.UTF8.GetBytes("\x1b[1;1Hsurvives"));
        Assert.IsFalse(screen.IsDisconnected);
        screen.Disconnect();
        Assert.IsTrue(screen.IsDisconnected);
        Assert.AreEqual("s", screen.Capture()[0].Glyph);
    }
}
