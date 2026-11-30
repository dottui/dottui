// SPDX-License-Identifier: MIT

namespace DotTui.Styling;

/// <summary>Deterministic reduction of a <see cref="Color"/> to the palette of a <see cref="ColorMode"/>.</summary>
public static class ColorQuantizer
{
    // Standard xterm 256-color cube levels (indices 16-231) and 24-step grayscale ramp (indices 232-255).
    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];

    // Canonical CGA/ANSI 16-color RGB values (the widely used terminal convention: 0-7 normal, 8-15 bright).
    private static readonly (int R, int G, int B)[] Ansi16Palette =
    [
        (0, 0, 0), (170, 0, 0), (0, 170, 0), (170, 85, 0), (0, 0, 170), (170, 0, 170), (0, 170, 170), (170, 170, 170),
        (85, 85, 85), (255, 85, 85), (85, 255, 85), (255, 255, 85), (85, 85, 255), (255, 85, 255), (85, 255, 255), (255, 255, 255),
    ];

    /// <summary>Reduces <paramref name="color"/> to what <paramref name="mode"/> can express.
    /// <see cref="ColorMode.None"/> yields <see cref="Color.Default"/>; <see cref="ColorMode.Ansi16"/> maps RGB and
    /// indexed 16-255 colors to the nearest of the 16 palette entries; <see cref="ColorMode.Ansi256"/> maps RGB to the
    /// nearest xterm cube or grey-ramp entry; <see cref="ColorMode.TrueColor"/> and <see cref="ColorMode.Auto"/> return the
    /// color unchanged. <see cref="Color.Default"/> always stays default.</summary>
    /// <param name="color">The color to reduce.</param>
    /// <param name="mode">The target color depth.</param>
    /// <returns>The reduced color.</returns>
    public static Color Quantize(Color color, ColorMode mode)
    {
        if (color.Kind == ColorKind.Default || mode == ColorMode.None) return Color.Default;
        switch (mode)
        {
            case ColorMode.Ansi16:
                if (color.Kind == ColorKind.Rgb) return Color.Indexed(NearestAnsi16(color.R, color.G, color.B));
                if (color.Index < 16) return color;
                var (r, g, b) = IndexedToRgb(color.Index);
                return Color.Indexed(NearestAnsi16((byte)r, (byte)g, (byte)b));
            case ColorMode.Ansi256:
                return color.Kind == ColorKind.Rgb ? Color.Indexed(NearestAnsi256(color.R, color.G, color.B)) : color;
            default:
                return color;
        }
    }

    /// <summary>Reduces an RGB triple to <paramref name="mode"/>; the same mapping <see cref="Quantize(Color, ColorMode)"/> applies to an RGB color.</summary>
    /// <param name="mode">The target color depth.</param>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <returns>The reduced color.</returns>
    public static Color QuantizeRgb(ColorMode mode, byte r, byte g, byte b) => Quantize(Color.Rgb(r, g, b), mode);

    private static (int R, int G, int B) IndexedToRgb(byte index)
    {
        if (index < 16) return Ansi16Palette[index];
        if (index >= 232) { var v = 8 + (index - 232) * 10; return (v, v, v); }
        var i = index - 16;
        return (CubeLevels[i / 36], CubeLevels[i / 6 % 6], CubeLevels[i % 6]);
    }

    private static byte NearestAnsi256(byte r, byte g, byte b)
    {
        var qr = NearestCubeIndex(r); var qg = NearestCubeIndex(g); var qb = NearestCubeIndex(b);
        var cubeIndex = (byte)(16 + 36 * qr + 6 * qg + qb);
        var cubeDist = Dist2(r, g, b, CubeLevels[qr], CubeLevels[qg], CubeLevels[qb]);

        var grayLevel = Math.Clamp((int)Math.Round(((0.2126 * r + 0.7152 * g + 0.0722 * b) - 8) / 10.0), 0, 23);
        var grayValue = 8 + grayLevel * 10;
        var grayIndex = (byte)(232 + grayLevel);
        var grayDist = Dist2(r, g, b, grayValue, grayValue, grayValue);

        return grayDist < cubeDist ? grayIndex : cubeIndex;
    }

    private static int NearestCubeIndex(byte channel)
    {
        var best = 0; var bestDist = int.MaxValue;
        for (var i = 0; i < CubeLevels.Length; i++)
        {
            var d = Math.Abs(channel - CubeLevels[i]);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private static byte NearestAnsi16(byte r, byte g, byte b)
    {
        var best = 0; var bestDist = int.MaxValue;
        for (var i = 0; i < Ansi16Palette.Length; i++)
        {
            var (pr, pg, pb) = Ansi16Palette[i];
            var d = Dist2(r, g, b, pr, pg, pb);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return (byte)best;
    }

    private static int Dist2(int r1, int g1, int b1, int r2, int g2, int b2) => (r1 - r2) * (r1 - r2) + (g1 - g2) * (g1 - g2) + (b1 - b2) * (b1 - b2);
}
