// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:color-spaces")]
public sealed class ColorParseTests
{
    // Recorded from pi packages/tui/src (commit 147b502) with a throwaway script: colorToHex(parseColor(spec)).
    private static readonly (string Spec, string Hex)[] PiParsedHex =
    [
        ("oklch(62% 0.1 200)", "#1c989e"),
        ("oklch(70% 0.1 200)", "#40b1b7"),
        ("oklch(0.8 0.4 120)", "#afce00"),
        ("oklch(0.3 0.15 300deg)", "#3c086b"),
        ("oklch(1 0.3 150)", "#ffffff"),
        ("oklch(0 0.3 150)", "#000000"),
        ("oklch(0.5 0 0)", "#636363"),
        ("oklch(95% 0.02 90)", "#f4eee0"),
        ("oklch(0.627955 0.257683 29.2339)", "#ff0000"),
        ("okhsl(29.23 100% 56.8%)", "#ff0000"),
        ("okhsl(250deg 60% 55%)", "#4e88c2"),
        ("okhsl(120 50% 50%)", "#717e47"),
        ("okhsl(0 0% 50%)", "#777777"),
        ("okhsl(300 100% 20%)", "#3d0070"),
        ("okhsl(60 80% 90%)", "#fcdcc2"),
        ("okhsl(200 30% 100%)", "#ffffff"),
        ("okhsl(200 30% 0%)", "#000000"),
    ];

    private static Color Hex(string hex) => Color.Rgb(Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    // pi: packages/tui/test/colors.test.ts > colors > parses hex and OKLCH colors and rejects everything else
    // differs from pi: pi keeps an oklch() colour as an OKLCH value; dotTUI's Color has no such kind, so it is gamut-mapped to RGB on parse.
    [TestMethod]
    public void ParsesHexAndOklchColorsAndRejectsEverythingElse()
    {
        Assert.AreEqual(Color.Rgb(170, 187, 204), Color.Parse("#abc"));
        Assert.AreEqual(Hex("#1c989e"), Color.Parse("oklch(62% 0.1 200)"));
        Assert.AreEqual(Color.FromOklch(new Oklch(0.62, 0.1, 200)), Color.Parse("oklch(62% 0.1 200)"));
        var empty = Assert.ThrowsExactly<FormatException>(() => Color.Parse(""));
        StringAssert.Contains(empty.Message, "Invalid color value");
        var named = Assert.ThrowsExactly<FormatException>(() => Color.Parse("red"));
        StringAssert.Contains(named.Message, "Invalid color value");
    }

    // pi: packages/tui/test/colors.test.ts > colors > parses OKHSL colors and round-trips them
    [TestMethod]
    public void ParsesOkhslColorsAndRoundTripsThem()
    {
        // Full saturation at the red cusp is pure sRGB red.
        Assert.AreEqual(Color.Rgb(255, 0, 0), Color.Parse("okhsl(29.23 100% 56.8%)"));
        Assert.AreEqual(Color.FromOkhsl(new Okhsl(250, 0.6, 0.55)), Color.Parse("OKHSL(250deg 60% 55%)"));
        var tooSaturated = Assert.ThrowsExactly<FormatException>(() => Color.Parse("okhsl(250 160% 55%)"));
        StringAssert.Contains(tooSaturated.Message, "s must be between 0 and 1");
        foreach (var hex in new[] { "#4f8eb3", "#20242a", "#f8f9fa" })
        {
            var okhsl = Color.Parse(hex).ToOkhsl();
            Assert.AreEqual(Hex(hex), Color.FromOkhsl(okhsl), hex);
            Assert.AreEqual(Hex(hex), Color.Parse(FormattableString.Invariant($"okhsl({okhsl.H:R} {okhsl.S:R} {okhsl.L:R})")), hex);
        }
    }

    [TestMethod]
    public void ParsedFunctionalColorsMatchPi()
    {
        foreach (var (spec, hex) in PiParsedHex)
            Assert.AreEqual(Hex(hex), Color.Parse(spec), spec);
    }

    [TestMethod]
    public void HexIsCaseInsensitiveAndShortFormsDoubleEachDigit()
    {
        Assert.AreEqual(Color.Rgb(0x12, 0xab, 0xCD), Color.Parse("#12AbCd"));
        Assert.AreEqual(Color.Rgb(0x11, 0xaa, 0xff), Color.Parse("#1aF"));
        Assert.AreEqual(Color.Rgb(0, 0, 0), Color.Parse("#000"));
    }

    [TestMethod]
    public void IntegersAreIndexedColoursAndDefaultIsTheTerminalDefault()
    {
        Assert.AreEqual(Color.Indexed(0), Color.Parse("0"));
        Assert.AreEqual(Color.Indexed(9), Color.Parse("9"));
        Assert.AreEqual(Color.Indexed(255), Color.Parse("255"));
        Assert.AreEqual(Color.Default, Color.Parse("default"));
        Assert.AreEqual(Color.Default, Color.Parse("DEFAULT"));
    }

    [TestMethod]
    public void IndexesPastTwoFiftyFiveAreRejectedWithTheIndexMessage()
    {
        var error = Assert.ThrowsExactly<FormatException>(() => Color.Parse("256"));
        StringAssert.Contains(error.Message, "0 to 255");
        Assert.ThrowsExactly<FormatException>(() => Color.Parse("99999999999999999999"));
    }

    [TestMethod]
    public void FunctionNamesAndKeywordsAreCaseInsensitive()
    {
        Assert.AreEqual(Color.Parse("oklch(62% 0.1 200)"), Color.Parse("OKLCH(62% 0.1 200DEG)"));
        Assert.AreEqual(Color.Parse("okhsl(120 50% 50%)"), Color.Parse("OkHsl(120DEG 50% 50%)"));
    }

    [TestMethod]
    public void NumbersAcceptSignsExponentsAndBareDecimalPoints()
    {
        var expected = Color.Parse("oklch(0.5 0.1 200)");
        Assert.AreEqual(expected, Color.Parse("oklch(5e-1 1E-1 2e2)"));
        Assert.AreEqual(expected, Color.Parse("oklch(.5 .1 200.)"));
        Assert.AreEqual(expected, Color.Parse("oklch(+0.5 +0.1 +200)"));
        Assert.AreEqual(Color.Parse("oklch(0.5 0.1 40)"), Color.Parse("oklch(0.5 0.1 -320)"), "hue wraps");
        Assert.AreEqual(Color.Parse("oklch(0.5 0.1 40)"), Color.Parse("oklch(0.5 0.1 400)"), "hue wraps");
    }

    [TestMethod]
    public void WhitespaceInsideTheFunctionIsFlexibleButSeparatorsAreRequired()
    {
        var expected = Color.Parse("okhsl(120 50% 50%)");
        Assert.AreEqual(expected, Color.Parse("okhsl(  120 \t 50%   50%  )"));
        Assert.IsFalse(Color.TryParse("okhsl(120,50%,50%)", out _));
        Assert.IsFalse(Color.TryParse("oklch(0.5 0.1200)", out _));
        Assert.IsFalse(Color.TryParse("okhsl(120 50%50%)", out _));
    }

    [TestMethod]
    public void PercentSignsAreOnlyAllowedWhereTheGrammarSaysSo()
    {
        Assert.IsFalse(Color.TryParse("oklch(50 % 0.1 200)", out _), "the percent sign must touch the number");
        Assert.IsFalse(Color.TryParse("oklch(0.5 10% 200)", out _), "chroma takes no percent sign");
        Assert.IsFalse(Color.TryParse("oklch(0.5 0.1 200%)", out _), "hue takes no percent sign");
        Assert.IsFalse(Color.TryParse("okhsl(120% 50% 50%)", out _), "hue takes no percent sign");
        Assert.AreEqual(Color.Parse("okhsl(120 0.5 0.5)"), Color.Parse("okhsl(120 50% 50%)"), "fractions and percentages are the same");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("red")]
    [DataRow("#")]
    [DataRow("#ab")]
    [DataRow("#abcd")]
    [DataRow("#abcde")]
    [DataRow("#abcdef0")]
    [DataRow("#ggg")]
    [DataRow("abc")]
    [DataRow(" #fff")]
    [DataRow("#fff ")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("oklch()")]
    [DataRow("oklch(0.5 0.1)")]
    [DataRow("oklch(0.5 0.1 200")]
    [DataRow("oklch(0.5 0.1 200) ")]
    [DataRow("oklch(0.5 0.1 200 0.3)")]
    [DataRow("oklch(0.5 0.1 200 / 50%)")]
    [DataRow("oklch(e 0.1 200)")]
    [DataRow("oklch(1e 0.1 200)")]
    [DataRow("oklch(. 0.1 200)")]
    [DataRow("okhsl(120 50% 50% 50%)")]
    [DataRow("rgb(1 2 3)")]
    [DataRow("hsl(120 50% 50%)")]
    public void RejectsEverythingOutsideTheGrammar(string text)
    {
        Assert.IsFalse(Color.TryParse(text, out var color), text);
        Assert.AreEqual(Color.Default, color, "a failed TryParse leaves the default colour");
        var error = Assert.ThrowsExactly<FormatException>(() => Color.Parse(text), text);
        StringAssert.Contains(error.Message, "Invalid color value");
    }

    [TestMethod]
    public void OutOfRangeComponentsFailWithTheComponentNamed()
    {
        StringAssert.Contains(Assert.ThrowsExactly<FormatException>(() => Color.Parse("oklch(150% 0.1 200)")).Message, "l must be between 0 and 1");
        StringAssert.Contains(Assert.ThrowsExactly<FormatException>(() => Color.Parse("oklch(0.5 -0.1 200)")).Message, "c must not be negative");
        StringAssert.Contains(Assert.ThrowsExactly<FormatException>(() => Color.Parse("oklch(0.5 1e999 200)")).Message, "c must be finite");
        StringAssert.Contains(Assert.ThrowsExactly<FormatException>(() => Color.Parse("okhsl(0 50% 101%)")).Message, "l must be between 0 and 1");
        StringAssert.Contains(Assert.ThrowsExactly<FormatException>(() => Color.Parse("okhsl(0 -1% 50%)")).Message, "s must be between 0 and 1");
        Assert.IsFalse(Color.TryParse("oklch(150% 0.1 200)", out _));
        Assert.IsFalse(Color.TryParse("okhsl(0 160% 50%)", out _));
    }

    [TestMethod]
    public void NullIsAnArgumentErrorForParseAndFalseForTryParse()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => Color.Parse(null!));
        Assert.IsFalse(Color.TryParse(null, out var color));
        Assert.AreEqual(Color.Default, color);
    }

    [TestMethod]
    public void ParseIsCultureInvariant()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.AreEqual(Hex("#1c989e"), Color.Parse("oklch(62% 0.1 200)"));
            var error = Assert.ThrowsExactly<FormatException>(() => Color.Parse("oklch(1.5 0.1 200)"));
            StringAssert.Contains(error.Message, "l must be between 0 and 1: 1.5");
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
