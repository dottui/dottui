// SPDX-License-Identifier: MIT
//
// The Oklab and OKHSL conversions below are a port, through pi's packages/tui/src/oklab.ts, of Bjorn Ottosson's reference
// implementation (https://bottosson.github.io/posts/colorpicker/), used under the MIT licence:
//
// Copyright (c) 2021 Bjorn Ottosson
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
// files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
// modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions: The above copyright notice and this permission notice
// shall be included in all copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY
// OF ANY KIND, EXPRESS OR IMPLIED.

using System.Globalization;
using DotTui.Styling;

namespace DotTui;

public readonly partial record struct Color
{
    /// <summary>Converts this colour to Oklab.</summary>
    /// <returns>The Oklab coordinates of the sRGB triple.</returns>
    /// <exception cref="InvalidOperationException">This colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>: the terminal chooses what it looks like, so it has no RGB value.</exception>
    public Oklab ToOklab()
    {
        var (l, a, b) = OklabMath.RgbToOklab(RequireRgb());
        return new Oklab(l, a, b);
    }

    /// <summary>Converts this colour to OKLCH.</summary>
    /// <returns>The OKLCH coordinates of the sRGB triple. Hue is 0 to 360, and is arbitrary for greys.</returns>
    /// <exception cref="InvalidOperationException">This colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>.</exception>
    public Oklch ToOklch()
    {
        var (l, a, b) = OklabMath.RgbToOklab(RequireRgb());
        return new Oklch(l, Math.Sqrt(a * a + b * b), OklabMath.Normalise(Math.Atan2(b, a) * 180 / Math.PI + 360));
    }

    /// <summary>Converts this colour to OKHSL.</summary>
    /// <returns>The OKHSL coordinates of the sRGB triple. Hue is 0 for greys.</returns>
    /// <exception cref="InvalidOperationException">This colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>.</exception>
    public Okhsl ToOkhsl()
    {
        var (h, s, l) = OklabMath.RgbToOkhsl(RequireRgb());
        return new Okhsl(h, s, l);
    }

    /// <summary>Creates an RGB colour from Oklab coordinates. A colour outside the sRGB gamut keeps its lightness and hue and loses chroma until it fits.</summary>
    /// <param name="lab">The Oklab colour; each component must be finite.</param>
    /// <returns>The nearest in-gamut RGB colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A component is not finite.</exception>
    public static Color FromOklab(Oklab lab)
    {
        if (!double.IsFinite(lab.L) || !double.IsFinite(lab.A) || !double.IsFinite(lab.B)) throw new ArgumentOutOfRangeException(nameof(lab), "Oklab components must be finite");
        var chroma = Math.Sqrt(lab.A * lab.A + lab.B * lab.B);
        return FromRgb(OklabMath.OklchToRgb(lab.L, chroma, OklabMath.Normalise(Math.Atan2(lab.B, lab.A) * 180 / Math.PI)));
    }

    /// <summary>Creates an RGB colour from OKLCH coordinates. A colour outside the sRGB gamut keeps its lightness and hue and loses chroma until it fits
    /// (so <c>oklch(100% 0.3 150)</c> is white and <c>oklch(0% 0.3 150)</c> is black).</summary>
    /// <param name="color">The OKLCH colour. Lightness must be 0 to 1, chroma must not be negative and every component must be finite; hue is wrapped into 0-360.</param>
    /// <returns>The nearest in-gamut RGB colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A component is out of range or not finite.</exception>
    public static Color FromOklch(Oklch color)
    {
        if (CheckOklch(color.L, color.C, color.H) is { } error) throw new ArgumentOutOfRangeException(nameof(color), error);
        return FromRgb(OklabMath.OklchToRgb(color.L, color.C, OklabMath.Normalise(color.H)));
    }

    /// <summary>Creates an RGB colour from OKHSL coordinates.</summary>
    /// <param name="color">The OKHSL colour. Saturation and lightness must be 0 to 1, and every component must be finite; hue is in degrees and may be any value.</param>
    /// <returns>The RGB colour, rounded to 8 bits per channel.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A component is out of range or not finite.</exception>
    public static Color FromOkhsl(Okhsl color)
    {
        if (CheckOkhsl(color.H, color.S, color.L) is { } error) throw new ArgumentOutOfRangeException(nameof(color), error);
        return FromRgb(OklabMath.OkhslToRgb(color.H, color.S, color.L));
    }

    // The messages are pi's, which Color.Parse reuses.
    private static string? CheckOklch(double l, double c, double h) =>
        !double.IsFinite(l) ? "l must be finite" : !double.IsFinite(c) ? "c must be finite" : !double.IsFinite(h) ? "h must be finite"
        : l is < 0 or > 1 ? string.Create(CultureInfo.InvariantCulture, $"l must be between 0 and 1: {l}") : c < 0 ? string.Create(CultureInfo.InvariantCulture, $"c must not be negative: {c}") : null;

    private static string? CheckOkhsl(double h, double s, double l) =>
        !double.IsFinite(h) ? "h must be finite" : !double.IsFinite(s) ? "s must be finite" : !double.IsFinite(l) ? "l must be finite"
        : s is < 0 or > 1 ? string.Create(CultureInfo.InvariantCulture, $"s must be between 0 and 1: {s}") : l is < 0 or > 1 ? string.Create(CultureInfo.InvariantCulture, $"l must be between 0 and 1: {l}") : null;

    private static Color FromRgb((byte R, byte G, byte B) rgb) => Rgb(rgb.R, rgb.G, rgb.B);

    private (double R, double G, double B) RequireRgb() =>
        Kind == ColorKind.Rgb ? (R, G, B) : throw new InvalidOperationException($"A {Kind} colour has no RGB value: the terminal decides what it looks like.");
}

/// <summary>Oklab, OKLCH and OKHSL conversions, ported from pi's <c>oklab.ts</c> and <c>colors.ts</c>.</summary>
internal static class OklabMath
{
    private readonly record struct V3(double X, double Y, double Z)
    {
        public void Deconstruct(out double x, out double y, out double z) { x = X; y = Y; z = Z; }
    }

    // Row-major 3x3 matrices.
    private static readonly double[] LinearSrgbToLms =
    [
        0.4122214694707629, 0.5363325372617349, 0.0514459932675022,
        0.2119034958178251, 0.6806995506452344, 0.1073969535369405,
        0.0883024591900564, 0.2817188391361215, 0.6299787016738222,
    ];
    private static readonly double[] LmsToLab =
    [
        0.210454268309314, 0.793617774702305, -0.0040720430116193,
        1.9779985324311684, -2.42859224204858, 0.450593709617411,
        0.0259040424655478, 0.7827717124575296, -0.8086757549230774,
    ];
    private static readonly double[] LabToLms =
    [
        1, 0.3963377773761749, 0.2158037573099136,
        1, -0.1055613458156586, -0.0638541728258133,
        1, -0.0894841775298119, -1.2914855480194092,
    ];
    private static readonly double[] LmsToLinearSrgb =
    [
        4.0767416360759583, -3.3077115392580629, 0.2309699031821043,
        -1.2684379732850315, 2.6097573492876882, -0.341319376002657,
        -0.0041960761386756, -0.7034186179359362, 1.7076146940746117,
    ];

    // Per sRGB channel (red, green, blue): the (a, b) half-plane where that channel clips first, and the polynomial approximating the maximum saturation there.
    private static readonly (double X, double Y, double[] K)[] SaturationFit =
    [
        (-1.8817031, -0.80936501, [1.19086277, 1.76576728, 0.59662641, 0.75515197, 0.56771245]),
        (1.8144408, -1.19445267, [0.73956515, -0.45954404, 0.08285427, 0.12541073, -0.14503204]),
        (0.13110758, 1.81333971, [1.35733652, -0.00915799, -1.1513021, -0.50559606, 0.00692167]),
    ];
    private const double K1 = 0.206;
    private const double K2 = 0.03;
    private const double K3 = (1 + K1) / (1 + K2);

    private static V3 Multiply(double[] m, V3 v) => new(
        m[0] * v.X + m[1] * v.Y + m[2] * v.Z,
        m[3] * v.X + m[4] * v.Y + m[5] * v.Z,
        m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

    private static double Cube(double v) => v * v * v;
    private static double Square(double v) => v * v;

    /// <summary>Wraps a degree value into 0 up to (not including) 360.</summary>
    internal static double Normalise(double degrees) => (degrees % 360 + 360) % 360;

    // JavaScript's Math.round: halves round up.
    private static byte ToByte(double channel) => (byte)Math.Floor(Math.Min(1, Math.Max(0, channel)) * 255 + 0.5);

    private static double OkhslToOklabLightness(double x) => (x * x + K1 * x) / (K3 * (x + K2));
    private static double OklabToOkhslLightness(double x) => 0.5 * (K3 * x - K1 + Math.Sqrt(Square(K3 * x - K1) + 4 * K2 * K3 * x));

    private static double LinearToSrgb(double value) => value > 0.0031308 ? 1.055 * Math.Pow(value, 1 / 2.4) - 0.055 : 12.92 * value;
    private static double SrgbToLinear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

    private static V3 OklabToLinearSrgb(V3 lab)
    {
        var lms = Multiply(LabToLms, lab);
        return Multiply(LmsToLinearSrgb, new V3(Cube(lms.X), Cube(lms.Y), Cube(lms.Z)));
    }

    /// <summary>sRGB channels 0-255 to Oklab.</summary>
    internal static (double L, double A, double B) RgbToOklab((double R, double G, double B) rgb)
    {
        var linear = new V3(SrgbToLinear(rgb.R / 255), SrgbToLinear(rgb.G / 255), SrgbToLinear(rgb.B / 255));
        var lms = Multiply(LinearSrgbToLms, linear);
        var lab = Multiply(LmsToLab, new V3(Math.Cbrt(lms.X), Math.Cbrt(lms.Y), Math.Cbrt(lms.Z)));
        return (lab.X, lab.Y, lab.Z);
    }

    // Linear sRGB to 8-bit channels, clipping out-of-gamut channels.
    private static (byte R, byte G, byte B) LinearSrgbToRgb(V3 linear) => (ToByte(LinearToSrgb(linear.X)), ToByte(LinearToSrgb(linear.Y)), ToByte(LinearToSrgb(linear.Z)));

    private static bool IsInSrgbGamut(V3 linear)
    {
        const double epsilon = 1e-7;
        static bool Ok(double c) => c >= -epsilon && c <= 1 + epsilon;
        return Ok(linear.X) && Ok(linear.Y) && Ok(linear.Z);
    }

    /// <summary>OKLCH to sRGB. Gamut mapping keeps lightness and hue and reduces chroma by bisection until the colour fits.</summary>
    internal static (byte R, byte G, byte B) OklchToRgb(double l, double c, double h)
    {
        var radians = h * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        V3 AtChroma(double chroma) => OklabToLinearSrgb(new V3(l, chroma * cos, chroma * sin));

        var direct = AtChroma(c);
        if (IsInSrgbGamut(direct)) return LinearSrgbToRgb(direct);

        // The achromatic colour is always in gamut, so it is the fallback when no bisection step fits, e.g. oklch(100% 0.3 150) must map to white.
        var linear = AtChroma(0);
        double low = 0, high = c;
        for (var i = 0; i < 20; i++)
        {
            var chroma = (low + high) / 2;
            var candidate = AtChroma(chroma);
            if (IsInSrgbGamut(candidate)) { low = chroma; linear = candidate; }
            else high = chroma;
        }
        return LinearSrgbToRgb(linear);
    }

    // Rate of change of each cube-root LMS component along a chroma direction (a, b).
    private static V3 LmsSlopes(double a, double b) => new(
        LabToLms[1] * a + LabToLms[2] * b,
        LabToLms[4] * a + LabToLms[5] * b,
        LabToLms[7] * a + LabToLms[8] * b);

    // Largest saturation (C/L) inside sRGB for hue (a, b): polynomial fit plus one Halley step.
    private static double MaxSaturation(double a, double b)
    {
        var channel = 0;
        while (channel < 2 && !(SaturationFit[channel].X * a + SaturationFit[channel].Y * b > 1)) channel++;
        var k = SaturationFit[channel].K;
        var w = new V3(LmsToLinearSrgb[channel * 3], LmsToLinearSrgb[channel * 3 + 1], LmsToLinearSrgb[channel * 3 + 2]);
        var saturation = k[0] + k[1] * a + k[2] * b + k[3] * a * a + k[4] * a * b;

        var s = LmsSlopes(a, b);
        var bx = 1 + saturation * s.X; var by = 1 + saturation * s.Y; var bz = 1 + saturation * s.Z;
        var f = w.X * Cube(bx) + w.Y * Cube(by) + w.Z * Cube(bz);
        var f1 = w.X * 3 * s.X * Square(bx) + w.Y * 3 * s.Y * Square(by) + w.Z * 3 * s.Z * Square(bz);
        var f2 = w.X * 6 * Square(s.X) * bx + w.Y * 6 * Square(s.Y) * by + w.Z * 6 * Square(s.Z) * bz;
        return saturation - f * f1 / (f1 * f1 - 0.5 * f * f2);
    }

    // Oklab lightness and chroma of the most saturated sRGB colour of hue (a, b).
    private static (double L, double C) Cusp(double a, double b)
    {
        var saturation = MaxSaturation(a, b);
        var rgb = OklabToLinearSrgb(new V3(1, saturation * a, saturation * b));
        var lightness = Math.Cbrt(1 / Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)));
        return (lightness, lightness * saturation);
    }

    // Chroma where the constant-lightness line at `lightness` leaves the sRGB gamut.
    private static double MaxChroma(double a, double b, double lightness, (double L, double C) cusp)
    {
        if (lightness <= cusp.L) return cusp.C * lightness / cusp.L;
        // Upper half: triangle edge, then one Halley step against each channel reaching 1.
        var t = cusp.C * (lightness - 1) / (cusp.L - 1);
        var s = LmsSlopes(a, b);
        var lx = lightness + t * s.X; var ly = lightness + t * s.Y; var lz = lightness + t * s.Z;
        var cubes = new V3(Cube(lx), Cube(ly), Cube(lz));
        var first = new V3(3 * s.X * Square(lx), 3 * s.Y * Square(ly), 3 * s.Z * Square(lz));
        var second = new V3(6 * Square(s.X) * lx, 6 * Square(s.Y) * ly, 6 * Square(s.Z) * lz);
        var min = double.MaxValue;
        for (var row = 0; row < 3; row++)
        {
            var m = row * 3;
            var f = LmsToLinearSrgb[m] * cubes.X + LmsToLinearSrgb[m + 1] * cubes.Y + LmsToLinearSrgb[m + 2] * cubes.Z - 1;
            var f1 = LmsToLinearSrgb[m] * first.X + LmsToLinearSrgb[m + 1] * first.Y + LmsToLinearSrgb[m + 2] * first.Z;
            var f2 = LmsToLinearSrgb[m] * second.X + LmsToLinearSrgb[m + 1] * second.Y + LmsToLinearSrgb[m + 2] * second.Z;
            var u = f1 / (f1 * f1 - 0.5 * f * f2);
            var step = u >= 0 ? -f * u : double.MaxValue;
            if (step < min) min = step;
        }
        return t + min;
    }

    // OKHSL's chroma reference points at lightness L and hue (a, b).
    private static (double C0, double CMid, double CMax) ChromaStops(double L, double a, double b)
    {
        var peak = Cusp(a, b);
        var cMax = MaxChroma(a, b, L, peak);
        var k = cMax / Math.Min(L * (peak.C / peak.L), (1 - L) * (peak.C / (1 - peak.L)));
        var midS =
            0.11516993 +
            1 /
                (7.4477897 +
                    4.1590124 * b +
                    a *
                        (-2.19557347 +
                            1.75198401 * b +
                            a * (-2.13704948 - 10.02301043 * b + a * (-4.24894561 + 5.38770819 * b + 4.69891013 * a))));
        var midT =
            0.11239642 +
            1 /
                (1.6132032 -
                    0.68124379 * b +
                    a *
                        (0.40370612 +
                            0.90148123 * b +
                            a * (-0.27087943 + 0.6122399 * b + a * (0.00299215 - 0.45399568 * b - 0.14661872 * a))));
        var cMid = 0.9 * k * Math.Sqrt(Math.Sqrt(1 / (1 / Math.Pow(L * midS, 4) + 1 / Math.Pow((1 - L) * midT, 4))));
        var c0 = Math.Sqrt(1 / (1 / Square(L * 0.4) + 1 / Square((1 - L) * 0.8)));
        return (c0, cMid, cMax);
    }

    /// <summary>OKHSL to sRGB (rounded, out-of-gamut channels clipped).</summary>
    internal static (byte R, byte G, byte B) OkhslToRgb(double hue, double saturation, double lightness)
    {
        var L = OkhslToOklabLightness(lightness);
        var lab = new V3(L, 0, 0);
        if (L > 0 && L < 1 && saturation > 0)
        {
            var angle = 2 * Math.PI * Normalise(hue) / 360;
            var a = Math.Cos(angle);
            var b = Math.Sin(angle);
            var (c0, cMid, cMax) = ChromaStops(L, a, b);
            // Chroma rises from 0 through cMid at s = 0.8 to cMax at s = 1.
            double chroma;
            if (saturation < 0.8)
            {
                var t = 1.25 * saturation;
                var k1 = 0.8 * c0;
                chroma = t * k1 / (1 - (1 - k1 / cMid) * t);
            }
            else
            {
                var t = 5 * (saturation - 0.8);
                var k1 = 0.2 * Square(cMid) * Square(1.25) / c0;
                chroma = cMid + t * k1 / (1 - (1 - k1 / (cMax - cMid)) * t);
            }
            lab = new V3(L, chroma * a, chroma * b);
        }
        return LinearSrgbToRgb(OklabToLinearSrgb(lab));
    }

    /// <summary>sRGB channels 0-255 to OKHSL; hue is 0 for greys.</summary>
    internal static (double H, double S, double L) RgbToOkhsl((double R, double G, double B) rgb)
    {
        var (L, labA, labB) = RgbToOklab(rgb);
        var chroma = Math.Sqrt(labA * labA + labB * labB);
        var lightness = OklabToOkhslLightness(L);
        if (chroma < 1e-9 || lightness <= 0 || lightness >= 1) return (0, 0, lightness);

        var hue = Normalise(Math.Atan2(labB, labA) * 180 / Math.PI + 360);
        var (c0, cMid, cMax) = ChromaStops(L, labA / chroma, labB / chroma);
        double saturation;
        if (chroma < cMid)
        {
            var k1 = 0.8 * c0;
            saturation = 0.8 * (chroma / (k1 + (1 - k1 / cMid) * chroma));
        }
        else
        {
            var k1 = 0.2 * Square(cMid) * Square(1.25) / c0;
            var offset = chroma - cMid;
            saturation = 0.8 + 0.2 * (offset / (k1 + (1 - k1 / (cMax - cMid)) * offset));
        }
        return (hue, Math.Min(1, Math.Max(0, saturation)), lightness);
    }
}
