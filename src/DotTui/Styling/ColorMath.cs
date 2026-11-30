// SPDX-License-Identifier: MIT

namespace DotTui;

/// <summary>The space <see cref="Color.Mix"/> interpolates in.</summary>
public enum ColorSpace
{
    /// <summary>Straight interpolation of the sRGB channel values.</summary>
    Srgb,
    /// <summary>Interpolation of OKLCH lightness, chroma and hue (along the shorter hue arc), gamut-mapped back to sRGB.</summary>
    Oklch,
}

public readonly partial record struct Color
{
    /// <summary>Blends two colours, as pi's <c>mixColors</c> does.</summary>
    /// <remarks>
    /// In <see cref="ColorSpace.Oklch"/> lightness, chroma and hue are interpolated (hue along the shorter arc; a grey takes the other colour's hue so mixing with
    /// a grey does not swing through the hue wheel), then the result is gamut-mapped to sRGB. In <see cref="ColorSpace.Srgb"/> the channels are interpolated
    /// directly. Results are rounded to 8 bits per channel.
    /// </remarks>
    /// <param name="a">The colour at <paramref name="t"/> = 0. Must be <see cref="ColorKind.Rgb"/>.</param>
    /// <param name="b">The colour at <paramref name="t"/> = 1. Must be <see cref="ColorKind.Rgb"/>.</param>
    /// <param name="t">The blend amount, 0 to 1.</param>
    /// <param name="space">The space to interpolate in.</param>
    /// <returns>The blended <see cref="ColorKind.Rgb"/> colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="t"/> is outside 0-1 or not finite.</exception>
    /// <exception cref="InvalidOperationException">A colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>: it has no RGB value to blend.</exception>
    public static Color Mix(Color a, Color b, double t, ColorSpace space = ColorSpace.Oklch)
    {
        if (!(t >= 0 && t <= 1)) throw new ArgumentOutOfRangeException(nameof(t), t, "t must be between 0 and 1");
        if (!Enum.IsDefined(space)) throw new ArgumentOutOfRangeException(nameof(space), space, "Unknown colour space");

        if (space == ColorSpace.Srgb)
        {
            var (ar, ag, ab) = a.RequireRgb();
            var (br, bg, bb) = b.RequireRgb();
            return Rgb(Lerp8(ar, br, t), Lerp8(ag, bg, t), Lerp8(ab, bb, t));
        }

        var first = a.ToOklch();
        var second = b.ToOklch();
        var firstHue = first.C < 1e-7 ? second.H : first.H;
        var secondHue = second.C < 1e-7 ? firstHue : second.H;
        var hueDelta = (secondHue - firstHue + 540) % 360 - 180;
        var lightness = Math.Clamp(first.L + (second.L - first.L) * t, 0, 1);
        var chroma = first.C + (second.C - first.C) * t;
        return FromRgb(OklabMath.OklchToRgb(lightness, chroma, OklabMath.Normalise(firstHue + hueDelta * t)));
    }

    // JavaScript's Math.round: halves round up.
    private static byte Lerp8(double from, double to, double t) => (byte)Math.Floor(from + (to - from) * t + 0.5);

    /// <summary>The WCAG 2 relative luminance of this colour: 0 for black, 1 for white.</summary>
    /// <returns>The luminance, <c>0.2126 R + 0.7152 G + 0.0722 B</c> over linearised sRGB channels.</returns>
    /// <exception cref="InvalidOperationException">This colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>: the terminal decides what it looks like.</exception>
    public double RelativeLuminance()
    {
        var (r, g, b) = RequireRgb();
        static double Linear(double channel)
        {
            var value = channel / 255;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>The WCAG 2 contrast ratio between two colours, from 1 (identical luminance) to 21 (black on white). Order does not matter.</summary>
    /// <param name="a">One colour. Must be <see cref="ColorKind.Rgb"/>.</param>
    /// <param name="b">The other colour. Must be <see cref="ColorKind.Rgb"/>.</param>
    /// <returns>The ratio; body text should reach 4.5.</returns>
    /// <exception cref="InvalidOperationException">A colour is <see cref="ColorKind.Default"/> or <see cref="ColorKind.Indexed"/>.</exception>
    public static double ContrastRatio(Color a, Color b)
    {
        var x = a.RelativeLuminance();
        var y = b.RelativeLuminance();
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
