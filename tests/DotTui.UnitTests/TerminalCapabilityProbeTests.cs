// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:terminal-capability-probe")]
public sealed class TerminalCapabilityProbeTests
{
    private static async Task<TerminalCapabilities> ProbeAsync(string reply)
    {
        var terminal = new TestTerminal(new Size(80, 24), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var evt = await session.ReadEventAsync(cts.Token);
        var changed = Assert.IsInstanceOfType<CapabilitiesChangedEvent>(evt, "a probe reply must surface only as a capability change, never as key or text input");
        return changed.Capabilities;
    }

    [TestMethod]
    public async Task QueriesAreSentAtOpen()
    {
        var terminal = new TestTerminal(new Size(80, 24), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        var output = Encoding.ASCII.GetString(terminal.TakeOutput().Span);
        foreach (var query in new[] { "\x1b[?2027$p", "\x1b[?2031$p", "\x1b[?1016$p", "\x1b[?2004$p", "\x1b[>0q", "\x1b]10;?\x1b\\", "\x1b]11;?\x1b\\" })
            Assert.Contains(query, output);
    }

    [TestMethod]
    public async Task DecReportModeSetsMatchingCapability()
    {
        Assert.AreEqual(CapabilityState.Supported, (await ProbeAsync("\x1b[?2026;2$y")).SynchronizedOutput);
        Assert.AreEqual(CapabilityState.Unsupported, (await ProbeAsync("\x1b[?2027;0$y")).GraphemeClustering);
        Assert.AreEqual(CapabilityState.Supported, (await ProbeAsync("\x1b[?2031;1$y")).ThemeReports);
        Assert.AreEqual(CapabilityState.Unsupported, (await ProbeAsync("\x1b[?1016;4$y")).PixelMouse);
        Assert.AreEqual(CapabilityState.Supported, (await ProbeAsync("\x1b[?2004;2$y")).BracketedPaste);
    }

    [TestMethod]
    public async Task XtVersionIdentifiesTheTerminal()
    {
        var caps = await ProbeAsync("\x1bP>|WezTerm 20240203-110809\x1b\\");
        Assert.AreEqual(TerminalKind.WezTerm, caps.Terminal);
        Assert.AreEqual("WezTerm 20240203-110809", caps.TerminalVersion);
        Assert.AreEqual(TerminalKind.XtermJs, (await ProbeAsync("\x1bP>|xterm.js(5.5.0)\x1b\\")).Terminal);
        Assert.AreEqual(TerminalKind.Kitty, (await ProbeAsync("\x1bP>|kitty(0.35.2)\x1b\\")).Terminal);
    }

    [TestMethod]
    public async Task DefaultColoursScaleToEightBitsAndSetScheme()
    {
        var dark = await ProbeAsync("\x1b]11;rgb:1e1e/1e1e/1e1e\x1b\\");
        Assert.AreEqual(Color.Rgb(0x1e, 0x1e, 0x1e), dark.DefaultBackground);
        Assert.AreEqual(ColorScheme.Dark, dark.Scheme);
        var light = await ProbeAsync("\x1b]11;rgb:ff/ff/ff\a");
        Assert.AreEqual(Color.Rgb(255, 255, 255), light.DefaultBackground);
        Assert.AreEqual(ColorScheme.Light, light.Scheme);
        var fg = await ProbeAsync("\x1b]10;rgb:f/0/8\x1b\\");
        Assert.AreEqual(Color.Rgb(255, 0, 136), fg.DefaultForeground);
    }

    [TestMethod]
    public async Task SchemeReportSetsSchemeDirectly()
    {
        Assert.AreEqual(ColorScheme.Light, (await ProbeAsync("\x1b[?997;2n")).Scheme);
        Assert.AreEqual(ColorScheme.Dark, (await ProbeAsync("\x1b[?997;1n")).Scheme);
    }

    [TestMethod]
    public async Task EnvironmentHintIsOverriddenByXtVersion()
    {
        var previous = TerminalEnvironment.Reader;
        try
        {
            TerminalEnvironment.Reader = name => name == "KITTY_WINDOW_ID" ? "1" : null;
            Assert.AreEqual(TerminalKind.Kitty, TerminalEnvironment.DetectKind());
            var caps = await ProbeAsync("\x1b[?2026;2$y");
            Assert.AreEqual(TerminalKind.Kitty, caps.Terminal, "the env hint applies until XTVERSION answers");
            Assert.AreEqual(TerminalKind.Ghostty, (await ProbeAsync("\x1bP>|ghostty 1.0.0\x1b\\")).Terminal);
        }
        finally { TerminalEnvironment.Reader = previous; }
    }

    [TestMethod]
    public void EnvironmentDetectionTable()
    {
        var previous = TerminalEnvironment.Reader;
        try
        {
            static Func<string, string?> Env(string key, string value) => name => name == key ? value : null;
            TerminalEnvironment.Reader = Env("WT_SESSION", "x"); Assert.AreEqual(TerminalKind.WindowsTerminal, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("ConEmuANSI", "ON"); Assert.AreEqual(TerminalKind.ConEmu, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("TERM_PROGRAM", "iTerm.app"); Assert.AreEqual(TerminalKind.ITerm2, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("TERM_PROGRAM", "vscode"); Assert.AreEqual(TerminalKind.VsCode, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("TERM", "foot-extra"); Assert.AreEqual(TerminalKind.Foot, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("TERM", "linux"); Assert.AreEqual(TerminalKind.LinuxConsole, TerminalEnvironment.DetectKind());
            TerminalEnvironment.Reader = Env("TERM", "xterm-256color"); Assert.AreEqual(TerminalKind.Unknown, TerminalEnvironment.DetectKind());
        }
        finally { TerminalEnvironment.Reader = previous; }
    }
}
