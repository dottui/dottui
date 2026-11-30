// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:color-spaces")]
public sealed class ColorMixTests
{
    // Recorded from pi packages/tui/src (commit 147b502) with a throwaway script: colorToHex(mixColors(parseColor(a), parseColor(b), t, space)).
    private static readonly (string A, string B, double T, bool Oklch, string Hex)[] PiMixHex =
    [
        ("#ff0000", "#0000ff", 0.0, true, "#ff0000"),
        ("#ff0000", "#0000ff", 0.0, false, "#ff0000"),
        ("#ff0000", "#0000ff", 0.25, true, "#dd007b"),
        ("#ff0000", "#0000ff", 0.25, false, "#bf0040"),
        ("#ff0000", "#0000ff", 0.5, true, "#b200b8"),
        ("#ff0000", "#0000ff", 0.5, false, "#800080"),
        ("#ff0000", "#0000ff", 0.75, true, "#7700e7"),
        ("#ff0000", "#0000ff", 0.75, false, "#4000bf"),
        ("#ff0000", "#0000ff", 1.0, true, "#0000ff"),
        ("#ff0000", "#0000ff", 1.0, false, "#0000ff"),
        ("#000000", "#ffffff", 0.0, true, "#000000"),
        ("#000000", "#ffffff", 0.0, false, "#000000"),
        ("#000000", "#ffffff", 0.25, true, "#222222"),
        ("#000000", "#ffffff", 0.25, false, "#404040"),
        ("#000000", "#ffffff", 0.5, true, "#636363"),
        ("#000000", "#ffffff", 0.5, false, "#808080"),
        ("#000000", "#ffffff", 0.75, true, "#aeaeae"),
        ("#000000", "#ffffff", 0.75, false, "#bfbfbf"),
        ("#000000", "#ffffff", 1.0, true, "#ffffff"),
        ("#000000", "#ffffff", 1.0, false, "#ffffff"),
        ("#4f8eb3", "#f8f9fa", 0.0, true, "#4f8eb3"),
        ("#4f8eb3", "#f8f9fa", 0.0, false, "#4f8eb3"),
        ("#4f8eb3", "#f8f9fa", 0.25, true, "#7ca8c6"),
        ("#4f8eb3", "#f8f9fa", 0.25, false, "#79a9c5"),
        ("#4f8eb3", "#f8f9fa", 0.5, true, "#a6c2d8"),
        ("#4f8eb3", "#f8f9fa", 0.5, false, "#a4c4d7"),
        ("#4f8eb3", "#f8f9fa", 0.75, true, "#cfddea"),
        ("#4f8eb3", "#f8f9fa", 0.75, false, "#cedee8"),
        ("#4f8eb3", "#f8f9fa", 1.0, true, "#f8f9fa"),
        ("#4f8eb3", "#f8f9fa", 1.0, false, "#f8f9fa"),
        ("#808080", "#ff0000", 0.0, true, "#808080"),
        ("#808080", "#ff0000", 0.0, false, "#808080"),
        ("#808080", "#ff0000", 0.25, true, "#a5746c"),
        ("#808080", "#ff0000", 0.25, false, "#a06060"),
        ("#808080", "#ff0000", 0.5, true, "#c66356"),
        ("#808080", "#ff0000", 0.5, false, "#c04040"),
        ("#808080", "#ff0000", 0.75, true, "#e3493a"),
        ("#808080", "#ff0000", 0.75, false, "#df2020"),
        ("#808080", "#ff0000", 1.0, true, "#ff0000"),
        ("#808080", "#ff0000", 1.0, false, "#ff0000"),
        ("#ff8800", "#00ff88", 0.0, true, "#ff8800"),
        ("#ff8800", "#00ff88", 0.0, false, "#ff8800"),
        ("#ff8800", "#00ff88", 0.25, true, "#eba900"),
        ("#ff8800", "#00ff88", 0.25, false, "#bfa622"),
        ("#ff8800", "#00ff88", 0.5, true, "#d3c500"),
        ("#ff8800", "#00ff88", 0.5, false, "#80c444"),
        ("#ff8800", "#00ff88", 0.75, true, "#a0e51c"),
        ("#ff8800", "#00ff88", 0.75, false, "#40e166"),
        ("#ff8800", "#00ff88", 1.0, true, "#00ff88"),
        ("#ff8800", "#00ff88", 1.0, false, "#00ff88"),
        ("#20242a", "#c0ffee", 0.0, true, "#20242a"),
        ("#20242a", "#c0ffee", 0.0, false, "#20242a"),
        ("#20242a", "#c0ffee", 0.25, true, "#43535d"),
        ("#20242a", "#c0ffee", 0.25, false, "#485b5b"),
        ("#20242a", "#c0ffee", 0.5, true, "#678892"),
        ("#20242a", "#c0ffee", 0.5, false, "#70928c"),
        ("#20242a", "#c0ffee", 0.75, true, "#8fc2c3"),
        ("#20242a", "#c0ffee", 0.75, false, "#98c8bd"),
        ("#20242a", "#c0ffee", 1.0, true, "#c0ffee"),
        ("#20242a", "#c0ffee", 1.0, false, "#c0ffee"),
    ];

    private static Color Hex(string hex) => Color.Parse(hex);

    [TestMethod]
    public void MixMatchesPiInBothSpaces()
    {
        foreach (var (a, b, t, oklch, hex) in PiMixHex)
            Assert.AreEqual(Hex(hex), Color.Mix(Hex(a), Hex(b), t, oklch ? ColorSpace.Oklch : ColorSpace.Srgb), $"{a} {b} {t} {(oklch ? "oklch" : "srgb")}");
    }

    [TestMethod]
    public void OklchIsTheDefaultSpace()
    {
        Assert.AreEqual(Color.Mix(Hex("#ff0000"), Hex("#0000ff"), 0.5, ColorSpace.Oklch), Color.Mix(Hex("#ff0000"), Hex("#0000ff"), 0.5));
    }

    [TestMethod]
    public void SrgbHalvesRoundUpLikeMathRound()
    {
        Assert.AreEqual(Color.Rgb(128, 128, 128), Color.Mix(Color.Rgb(0, 0, 0), Color.Rgb(255, 255, 255), 0.5, ColorSpace.Srgb));
        Assert.AreEqual(Color.Rgb(2, 2, 2), Color.Mix(Color.Rgb(0, 0, 0), Color.Rgb(3, 3, 3), 0.5, ColorSpace.Srgb), "1.5 rounds up");
    }

    [TestMethod]
    public void MixingAColourWithItselfLeavesItAlone()
    {
        foreach (var hex in new[] { "#4f8eb3", "#20242a", "#ff8800", "#808080" })
            foreach (var space in new[] { ColorSpace.Oklch, ColorSpace.Srgb })
                Assert.AreEqual(Hex(hex), Color.Mix(Hex(hex), Hex(hex), 0.37, space), $"{hex} {space}");
    }

    [TestMethod]
    public void OklchMixesHueAlongTheShorterArc()
    {
        var a = Color.FromOklch(new Oklch(0.7, 0.1, 350));
        var b = Color.FromOklch(new Oklch(0.7, 0.1, 10));
        var hue = Color.Mix(a, b, 0.5).ToOklch().H;
        var distanceFromZero = Math.Min(hue, 360 - hue);
        Assert.IsLessThan(3d, distanceFromZero, $"hue {hue}: halfway between 350 and 10 is 0, not 180");
    }

    [TestMethod]
    public void MixingWithAGreyTakesTheOtherColoursHue()
    {
        var red = Hex("#ff0000");
        var hue = Color.Mix(Hex("#808080"), red, 0.5).ToOklch().H;
        Assert.AreEqual(red.ToOklch().H, hue, 1.5, "the grey contributes lightness and chroma, not a hue to swing through");
        var hueReversed = Color.Mix(red, Hex("#808080"), 0.5).ToOklch().H;
        Assert.AreEqual(red.ToOklch().H, hueReversed, 1.5);
    }

    [TestMethod]
    public void BlendAmountMustBeBetweenZeroAndOne()
    {
        foreach (var t in new[] { -0.01, 1.01, double.NaN, double.PositiveInfinity })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.Mix(Hex("#000000"), Hex("#ffffff"), t), t.ToString(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void UnknownColourSpaceIsRejected()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.Mix(Hex("#000000"), Hex("#ffffff"), 0.5, (ColorSpace)7));
    }

    [TestMethod]
    public void DefaultAndIndexedColoursCannotBeMixed()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Color.Mix(Color.Default, Hex("#ffffff"), 0.5));
        Assert.ThrowsExactly<InvalidOperationException>(() => Color.Mix(Hex("#ffffff"), Color.Indexed(4), 0.5, ColorSpace.Srgb));
    }

    [TestMethod]
    public void RelativeLuminanceIsTheWcagFormula()
    {
        Assert.AreEqual(0d, Color.Rgb(0, 0, 0).RelativeLuminance(), 1e-12);
        Assert.AreEqual(1d, Color.Rgb(255, 255, 255).RelativeLuminance(), 1e-12);
        Assert.AreEqual(0.2126, Color.Rgb(255, 0, 0).RelativeLuminance(), 1e-12);
        Assert.AreEqual(0.7152, Color.Rgb(0, 255, 0).RelativeLuminance(), 1e-12);
        Assert.AreEqual(0.0722, Color.Rgb(0, 0, 255).RelativeLuminance(), 1e-12);
        // 0x80 = 0.50196 encoded, 0.21586 linear.
        Assert.AreEqual(0.21586, Color.Rgb(128, 128, 128).RelativeLuminance(), 1e-5);
    }

    [TestMethod]
    public void ContrastRatioRunsFromOneToTwentyOneInEitherOrder()
    {
        var black = Color.Rgb(0, 0, 0);
        var white = Color.Rgb(255, 255, 255);
        Assert.AreEqual(21d, Color.ContrastRatio(black, white), 1e-9);
        Assert.AreEqual(21d, Color.ContrastRatio(white, black), 1e-9);
        Assert.AreEqual(1d, Color.ContrastRatio(white, white), 1e-12);
        // #777777 on white is the textbook just-failing grey: 4.48:1, short of the 4.5 AA threshold.
        Assert.AreEqual(4.48, Color.ContrastRatio(Color.Rgb(0x77, 0x77, 0x77), white), 0.005);
        Assert.IsGreaterThanOrEqualTo(4.5, Color.ContrastRatio(Color.Rgb(0x76, 0x76, 0x76), white), "#767676 is the lightest grey that passes");
    }

    [TestMethod]
    public void DefaultAndIndexedColoursHaveNoLuminance()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Color.Default.RelativeLuminance());
        Assert.ThrowsExactly<InvalidOperationException>(() => Color.Indexed(15).RelativeLuminance());
        Assert.ThrowsExactly<InvalidOperationException>(() => Color.ContrastRatio(Color.Indexed(0), Color.Rgb(1, 2, 3)));
    }
}
