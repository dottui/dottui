// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:terminal-colour-mode")]
public sealed class TerminalColourModeTests
{
    private static string EncodeStyled(Style style, ColorMode mode)
    {
        Cell[] before = [Cell.Empty()];
        Cell[] after = [new Cell("x", 1, style)];
        return Encoding.ASCII.GetString(AnsiEncoder.Encode(before, after, 1, new EncodeOptions(ColorMode: mode)));
    }

    private static readonly Style Red = new(Foreground: Color.Rgb(255, 0, 0), Background: Color.Rgb(0, 0, 255));

    [TestMethod]
    public void TrueColourEmitsRgbSgr() => Assert.Contains("\x1b[38;2;255;0;0;48;2;0;0;255m", EncodeStyled(Red, ColorMode.TrueColor));

    [TestMethod]
    public void Ansi256EmitsCubeIndices() => Assert.Contains("\x1b[38;5;196;48;5;21m", EncodeStyled(Red, ColorMode.Ansi256));

    [TestMethod]
    public void Ansi16EmitsLegacyCodes()
    {
        Assert.Contains("\x1b[31;44m", EncodeStyled(Red, ColorMode.Ansi16));
        Assert.Contains("\x1b[97m", EncodeStyled(Style.Default with { Foreground = Color.Rgb(255, 255, 255) }, ColorMode.Ansi16));
        Assert.Contains("\x1b[91;102m", EncodeStyled(new Style(Foreground: Color.Indexed(9), Background: Color.Indexed(10)), ColorMode.Ansi16));
        Assert.DoesNotContain("38;", EncodeStyled(Red, ColorMode.Ansi16));
    }

    [TestMethod]
    public void NoneKeepsDecorationsButNoColour()
    {
        var text = EncodeStyled(Red with { Decorations = TextDecorations.Bold }, ColorMode.None);
        Assert.Contains("\x1b[1m", text);
        Assert.DoesNotContain("38;", text);
        Assert.DoesNotContain("48;", text);
    }

    private static async Task<(string Output, ColorMode Mode)> RunAsync(Func<string, string?> env, ColorMode requested, TerminalCapabilities? caps = null, string? reply = null)
    {
        var previous = TerminalEnvironment.Reader;
        TerminalEnvironment.Reader = env;
        try
        {
            var terminal = new TestTerminal(new Size(10, 2), caps ?? new TerminalCapabilities());
            await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions { ColorMode = requested });
            if (reply is not null)
            {
                terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await session.ReadEventAsync(cts.Token);
            }
            terminal.TakeOutput();
            session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x", Red));
            return (Encoding.ASCII.GetString(terminal.TakeOutput().Span), session.EffectiveColorMode);
        }
        finally { TerminalEnvironment.Reader = previous; }
    }

    [TestMethod]
    public async Task NoColourSuppressesAutoButNotAnExplicitMode()
    {
        static string? Env(string name) => name == "NO_COLOR" ? "1" : null;
        var auto = await RunAsync(Env, ColorMode.Auto);
        Assert.AreEqual(ColorMode.None, auto.Mode);
        Assert.DoesNotContain("38;", auto.Output);
        Assert.DoesNotContain("48;", auto.Output);

        var explicitTrue = await RunAsync(Env, ColorMode.TrueColor);
        Assert.AreEqual(ColorMode.TrueColor, explicitTrue.Mode);
        Assert.Contains("38;2;255;0;0", explicitTrue.Output);
    }

    [TestMethod]
    public async Task AutoResolutionFollowsThePrecedenceOrder()
    {
        Assert.AreEqual(ColorMode.TrueColor, (await RunAsync(name => name == "COLORTERM" ? "truecolor" : "TERM" == name ? "xterm" : null, ColorMode.Auto)).Mode);
        Assert.AreEqual(ColorMode.TrueColor, (await RunAsync(name => name == "KITTY_WINDOW_ID" ? "1" : null, ColorMode.Auto)).Mode, "a known truecolor terminal beats TERM");
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(ColorMode.Ansi256, (await RunAsync(name => name == "TERM" ? "xterm-256color" : null, ColorMode.Auto)).Mode);
            var low = await RunAsync(name => name == "TERM" ? "xterm" : null, ColorMode.Auto);
            Assert.AreEqual(ColorMode.Ansi16, low.Mode);
            Assert.Contains("\x1b[31;44m", low.Output);
        }
    }

    [TestMethod]
    public async Task ACapabilityChangeRecomputesTheModeAndRepaints()
    {
        if (OperatingSystem.IsWindows()) return;
        var previous = TerminalEnvironment.Reader;
        TerminalEnvironment.Reader = name => name == "TERM" ? "xterm" : null;
        try
        {
            var terminal = new TestTerminal(new Size(10, 2), new TerminalCapabilities());
            await using var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
            Assert.AreEqual(ColorMode.Ansi16, session.EffectiveColorMode);
            session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x", Red));
            terminal.TakeOutput();

            terminal.FeedUtf8("\x1bP>|WezTerm 2024\x1b\\"u8);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await session.ReadEventAsync(cts.Token);
            Assert.AreEqual(ColorMode.TrueColor, session.EffectiveColorMode);
            session.Draw(f => f.Buffer.PutText(new Point(0, 0), "x", Red));
            Assert.Contains("38;2;255;0;0", Encoding.ASCII.GetString(terminal.TakeOutput().Span), "an unchanged frame must still repaint after the colour depth changes");
        }
        finally { TerminalEnvironment.Reader = previous; }
    }
}
