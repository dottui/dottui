// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:color-spaces")]
public sealed class ColorSpaceTests
{
    private const double Tolerance = 1e-9;

    private static Color FromHex(string hex) => Color.Rgb(Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    // Recorded from pi packages/tui/src (commit 147b502) with a throwaway script: rgbToOklab, colorToOklch and colorToOkhsl of colorToRgb(parseColor(hex)).
    private static readonly (string Hex, double[] Oklab, double[] Oklch, double[] Okhsl)[] PiColourSpaces =
    [
        ("#000000", [0.0, 0.0, 0.0], [0.0, 0.0, 0.0], [0.0, 0.0, 0.0]),
        ("#ffffff", [0.9999999999999997, -4.996003610813204e-16, 0.0], [0.9999999999999997, 4.996003610813204e-16, 180.0], [0.0, 0.0, 0.9999999999999996]),
        ("#ff0000", [0.6279553639214309, 0.2248630684262742, 0.1258462773305849], [0.6279553639214309, 0.2576833038053606, 29.23388027962784], [29.23388027962784, 1.0, 0.5680846563197032]),
        ("#00ff00", [0.8664396175234363, -0.2338875809365577, 0.1794984451609376], [0.8664396175234363, 0.29482722454269544, 142.49534504144378], [142.49534504144378, 0.9999999999999991, 0.844528971493631]),
        ("#0000ff", [0.4520137181744233, -0.03245697517079732, -0.3115281656775778], [0.4520137181744233, 0.3132143886344848, 264.05202261637], [264.05202261637, 1.0, 0.36656533918708134]),
        ("#4f8eb3", [0.6196140681598568, -0.047762195757293846, -0.07133871126891644], [0.6196140681598568, 0.08585126131320311, 236.19717656525768], [236.19717656525768, 0.540661618165528, 0.5584624058913696]),
        ("#20242a", [0.25883621253414507, -0.002563214987432519, -0.012456589184624806], [0.25883621253414507, 0.012717573871863706, 258.37244185419917], [258.37244185419917, 0.12562894901938743, 0.15552440397159636]),
        ("#f8f9fa", [0.981638949905161, -0.0006440260935239306, -0.0015812493659638216], [0.981638949905161, 0.0017073720058911248, 247.83945362134128], [247.83945362134128, 0.12427292617023489, 0.9786102401903075]),
        ("#ff8800", [0.7442024724636969, 0.10010437810129985, 0.15100320669179934], [0.7442024724636969, 0.18117078943983844, 56.45845482278355], [56.45845482278355, 1.0, 0.702574623652091]),
        ("#7f7f7f", [0.5964894608184407, -1.6653345369377348e-16, 5.551115123125783e-17], [0.5964894608184407, 1.7554167342883506e-16, 161.56505117707798], [0.0, 0.0, 0.5318120346242307]),
        ("#123456", [0.3191684223846183, -0.02338737216605727, -0.0685761610973688], [0.3191684223846183, 0.07245453089825334, 251.1684522620912], [251.1684522620912, 0.6914886092217907, 0.21891776401932878]),
        ("#c0ffee", [0.9530158324984396, -0.06697560508261768, 0.0042641868429017515], [0.9530158324984396, 0.06711121341187283, 176.3570230429351], [176.3570230429351, 0.9999998931465707, 0.9452751133049296]),
        ("#ffff00", [0.9679827267927986, -0.07136908291823663, 0.19856971763168096], [0.9679827267927986, 0.2110058737497979, 109.76923612816614], [109.76923612816614, 1.0, 0.9627044043394299]),
        ("#00ffff", [0.9053992360133604, -0.1494439435082286, -0.039398192151822164], [0.9053992360133604, 0.1545500236044062, 194.76895989798183], [194.76895989798183, 1.0, 0.8898483085518507]),
        ("#ff00ff", [0.7016738591017408, 0.274566305727563, -0.16915608446137864], [0.7016738591017408, 0.3224909877053724, 328.36341517499017], [328.36341517499017, 0.9999999999999998, 0.653298748586816]),
    ];

    [TestMethod]
    public void OklabOfSrgbRedMatchesOttossonsPublishedValues()
    {
        var lab = Color.Rgb(255, 0, 0).ToOklab();
        Assert.AreEqual(0.627955, lab.L, 1e-6);
        Assert.AreEqual(0.224863, lab.A, 1e-6);
        Assert.AreEqual(0.125846, lab.B, 1e-6);
        var white = Color.Rgb(255, 255, 255).ToOklab();
        Assert.AreEqual(1.0, white.L, 1e-9);
        Assert.AreEqual(0.0, white.A, 1e-9);
        Assert.AreEqual(0.0, white.B, 1e-9);
    }

    [TestMethod]
    public void OklabMatchesPi()
    {
        foreach (var (hex, oklab, _, _) in PiColourSpaces)
        {
            var lab = FromHex(hex).ToOklab();
            Assert.AreEqual(oklab[0], lab.L, Tolerance, hex);
            Assert.AreEqual(oklab[1], lab.A, Tolerance, hex);
            Assert.AreEqual(oklab[2], lab.B, Tolerance, hex);
        }
    }

    [TestMethod]
    public void OklchMatchesPi()
    {
        foreach (var (hex, _, oklch, _) in PiColourSpaces)
        {
            var lch = FromHex(hex).ToOklch();
            Assert.AreEqual(oklch[0], lch.L, Tolerance, hex);
            Assert.AreEqual(oklch[1], lch.C, Tolerance, hex);
            // Hue is arbitrary (rounding noise) for greys.
            if (oklch[1] > 1e-9) Assert.AreEqual(oklch[2], lch.H, 1e-7, hex);
            Assert.IsGreaterThanOrEqualTo(0d, lch.H, hex);
            Assert.IsLessThan(360d, lch.H, hex);
        }
    }

    [TestMethod]
    public void OkhslMatchesPi()
    {
        foreach (var (hex, _, _, okhsl) in PiColourSpaces)
        {
            var hsl = FromHex(hex).ToOkhsl();
            Assert.AreEqual(okhsl[0], hsl.H, 1e-7, hex);
            Assert.AreEqual(okhsl[1], hsl.S, Tolerance, hex);
            Assert.AreEqual(okhsl[2], hsl.L, Tolerance, hex);
        }
    }

    [TestMethod]
    public void GreysHaveZeroOkhslHueAndSaturation()
    {
        var hsl = Color.Rgb(0x7f, 0x7f, 0x7f).ToOkhsl();
        Assert.AreEqual(0d, hsl.H);
        Assert.AreEqual(0d, hsl.S);
    }

    [TestMethod]
    public void OklabOklchAndOkhslRoundTripEveryRecordedColour()
    {
        foreach (var (hex, _, _, _) in PiColourSpaces)
        {
            var color = FromHex(hex);
            Assert.AreEqual(color, Color.FromOklab(color.ToOklab()), $"Oklab {hex}");
            Assert.AreEqual(color, Color.FromOklch(color.ToOklch()), $"OKLCH {hex}");
            Assert.AreEqual(color, Color.FromOkhsl(color.ToOkhsl()), $"OKHSL {hex}");
        }
    }

    [TestMethod]
    public void ASixBySixBySixCubeOfRgbValuesRoundTripsThroughOklabAndOklch()
    {
        for (var r = 0; r < 256; r += 51)
            for (var g = 0; g < 256; g += 51)
                for (var b = 0; b < 256; b += 51)
                {
                    var color = Color.Rgb((byte)r, (byte)g, (byte)b);
                    Assert.AreEqual(color, Color.FromOklab(color.ToOklab()), color.ToString());
                    Assert.AreEqual(color, Color.FromOklch(color.ToOklch()), color.ToString());
                }
    }

    // pi: packages/tui/test/colors.test.ts > colors > parses OKHSL colors and round-trips them
    // differs from pi: pi only round-trips three colours. Over the 216-colour 0,51,...,255 cube pi's own round trip is exact for all but #0033cc, which
    // comes back as #0134cb (checked against pi at 147b502), so that is what is asserted here, not exactness.
    [TestMethod]
    public void OkhslRoundTripsTheSixBySixBySixCubeExceptOnePiAlsoMisses()
    {
        for (var r = 0; r < 256; r += 51)
            for (var g = 0; g < 256; g += 51)
                for (var b = 0; b < 256; b += 51)
                {
                    var color = Color.Rgb((byte)r, (byte)g, (byte)b);
                    var back = Color.FromOkhsl(color.ToOkhsl());
                    if (color == Color.Rgb(0x00, 0x33, 0xcc)) Assert.AreEqual(Color.Rgb(0x01, 0x34, 0xcb), back);
                    else Assert.AreEqual(color, back, color.ToString());
                }
    }

    // pi: packages/tui/test/colors.test.ts > colors > gamut-maps OKLCH to sRGB, including the lightness limits
    [TestMethod]
    public void GamutMapsOklchToSrgbIncludingTheLightnessLimits()
    {
        Assert.AreEqual(Color.Rgb(255, 0, 0), Color.FromOklch(new Oklch(0.627955, 0.257683, 29.2339)));
        Assert.AreEqual(Color.Rgb(255, 255, 255), Color.FromOklch(new Oklch(1, 0.3, 150)));
        Assert.AreEqual(Color.Rgb(0, 0, 0), Color.FromOklch(new Oklch(0, 0.3, 150)));
    }

    [TestMethod]
    public void GamutMappingKeepsLightnessAndHueAndDropsChroma()
    {
        var mapped = Color.FromOklch(new Oklch(0.7, 0.4, 150));
        var lch = mapped.ToOklch();
        Assert.AreEqual(0.7, lch.L, 0.01);
        Assert.AreEqual(150d, lch.H, 3);
        Assert.IsLessThan(0.4, lch.C);
        Assert.AreEqual(mapped, Color.FromOklab(new Oklab(0.7, 0.4 * Math.Cos(150 * Math.PI / 180), 0.4 * Math.Sin(150 * Math.PI / 180))), "FromOklab maps the same way");
    }

    [TestMethod]
    public void OklchHueWrapsAround()
    {
        var expected = Color.FromOklch(new Oklch(0.6, 0.1, 40));
        Assert.AreEqual(expected, Color.FromOklch(new Oklch(0.6, 0.1, 400)));
        Assert.AreEqual(expected, Color.FromOklch(new Oklch(0.6, 0.1, -320)));
    }

    [TestMethod]
    public void OkhslHueWrapsAround()
    {
        var expected = Color.FromOkhsl(new Okhsl(40, 0.5, 0.5));
        Assert.AreEqual(expected, Color.FromOkhsl(new Okhsl(400, 0.5, 0.5)));
        Assert.AreEqual(expected, Color.FromOkhsl(new Okhsl(-320, 0.5, 0.5)));
    }

    [TestMethod]
    public void OkhslFullSaturationAtTheRedCuspIsPureRed()
    {
        Assert.AreEqual(Color.Rgb(255, 0, 0), Color.FromOkhsl(new Okhsl(29.23, 1, 0.568)));
    }

    [TestMethod]
    public void OkhslExtremesAreBlackAndWhiteWhateverTheHue()
    {
        Assert.AreEqual(Color.Rgb(0, 0, 0), Color.FromOkhsl(new Okhsl(200, 0.3, 0)));
        Assert.AreEqual(Color.Rgb(255, 255, 255), Color.FromOkhsl(new Okhsl(200, 0.3, 1)));
    }

    [TestMethod]
    public void OutOfRangeComponentsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOklch(new Oklch(1.01, 0.1, 0)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOklch(new Oklch(-0.01, 0.1, 0)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOklch(new Oklch(0.5, -0.1, 0)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOklch(new Oklch(0.5, 0.1, double.NaN)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOkhsl(new Okhsl(0, 1.01, 0.5)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOkhsl(new Okhsl(0, 0.5, -0.01)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOkhsl(new Okhsl(double.PositiveInfinity, 0.5, 0.5)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromOklab(new Oklab(0.5, double.NaN, 0)));
    }

    [TestMethod]
    public void DefaultAndIndexedColoursHaveNoColourSpaceCoordinates()
    {
        foreach (var color in new[] { Color.Default, Color.Indexed(9) })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => color.ToOklab());
            Assert.ThrowsExactly<InvalidOperationException>(() => color.ToOklch());
            Assert.ThrowsExactly<InvalidOperationException>(() => color.ToOkhsl());
        }
    }
}
