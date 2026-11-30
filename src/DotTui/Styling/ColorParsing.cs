// SPDX-License-Identifier: MIT

using System.Globalization;

namespace DotTui;

public readonly partial record struct Color
{
    /// <summary>Parses a colour written in code, with the grammar of pi's <c>parseColor</c>: <c>#rgb</c>, <c>#rrggbb</c>, <c>oklch(L C H)</c>,
    /// <c>okhsl(H S L)</c>, an integer 0-255 (a palette index) or <c>default</c>.</summary>
    /// <remarks>
    /// <para><c>oklch(L C H)</c> takes lightness as a fraction or a percentage (<c>62%</c> and <c>0.62</c> are the same), chroma as a number and hue in degrees
    /// with an optional <c>deg</c> suffix. <c>okhsl(H S L)</c> takes hue in degrees (optional <c>deg</c>) and saturation and lightness as fractions or percentages.
    /// Keywords and function names are case-insensitive; the function forms are converted to RGB, gamut-mapped as <see cref="FromOklch"/> and
    /// <see cref="FromOkhsl"/> do. Named colours such as <c>red</c> are not accepted. This is for code; the colour values <see cref="Styling.Theme.LoadJson"/> reads are a separate grammar.</para>
    /// </remarks>
    /// <param name="text">The colour text. Surrounding whitespace is not allowed.</param>
    /// <returns>The parsed colour: <see cref="ColorKind.Rgb"/> for hex and the function forms, <see cref="ColorKind.Indexed"/> for an integer, <see cref="Default"/> for <c>default</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="FormatException"><paramref name="text"/> is not in the grammar, or a component is out of range (for example <c>okhsl(250 160% 55%)</c>: <c>s must be between 0 and 1</c>).</exception>
    public static Color Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParseCore(text, out var color, out var error) ? color : throw new FormatException(error);
    }

    /// <summary>Parses a colour like <see cref="Parse"/>, without throwing.</summary>
    /// <param name="text">The colour text.</param>
    /// <param name="color">The parsed colour, or the default colour when the method returns false.</param>
    /// <returns>True when <paramref name="text"/> is a valid colour.</returns>
    public static bool TryParse(string? text, out Color color) => TryParseCore(text, out color, out _);

    private static bool TryParseCore(string? text, out Color color, out string error)
    {
        color = Default;
        error = $"Invalid color value: {text}";
        if (string.IsNullOrEmpty(text)) return false;

        if (text.Equals("default", StringComparison.OrdinalIgnoreCase)) return true;

        if (IsAsciiDigits(text))
        {
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= 255) { color = Indexed((byte)index); return true; }
            error = $"ANSI color index must be an integer from 0 to 255: {text}";
            return false;
        }

        if (text[0] == '#') return TryParseHex(text.AsSpan(1), out color);

        if (HasFunctionPrefix(text, "oklch(")) return TryParseOklch(text.AsSpan("oklch(".Length), out color, ref error);
        if (HasFunctionPrefix(text, "okhsl(")) return TryParseOkhsl(text.AsSpan("okhsl(".Length), out color, ref error);
        return false;
    }

    private static bool IsAsciiDigits(string text)
    {
        foreach (var c in text) if (c is < '0' or > '9') return false;
        return true;
    }

    private static bool HasFunctionPrefix(string text, string prefix) => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static int HexValue(char c) => c switch { >= '0' and <= '9' => c - '0', >= 'a' and <= 'f' => c - 'a' + 10, >= 'A' and <= 'F' => c - 'A' + 10, _ => -1 };

    private static bool TryParseHex(ReadOnlySpan<char> digits, out Color color)
    {
        color = Default;
        if (digits.Length is not (3 or 6)) return false;
        Span<int> values = stackalloc int[6];
        for (var i = 0; i < digits.Length; i++)
        {
            var v = HexValue(digits[i]);
            if (v < 0) return false;
            values[i] = v;
        }
        color = digits.Length == 3
            ? Rgb((byte)(values[0] * 17), (byte)(values[1] * 17), (byte)(values[2] * 17))
            : Rgb((byte)(values[0] * 16 + values[1]), (byte)(values[2] * 16 + values[3]), (byte)(values[4] * 16 + values[5]));
        return true;
    }

    // oklch( ws* NUM %? ws+ NUM ws+ NUM deg? ws* )
    private static bool TryParseOklch(ReadOnlySpan<char> s, out Color color, ref string error)
    {
        color = Default;
        var i = 0;
        SkipWhitespace(s, ref i);
        if (!ReadNumber(s, ref i, out var lightness)) return false;
        if (i < s.Length && s[i] == '%') { i++; lightness /= 100; }
        if (!SkipRequiredWhitespace(s, ref i) || !ReadNumber(s, ref i, out var chroma) || !SkipRequiredWhitespace(s, ref i) || !ReadNumber(s, ref i, out var hue)) return false;
        SkipSuffix(s, ref i, "deg");
        SkipWhitespace(s, ref i);
        if (i != s.Length - 1 || s[i] != ')') return false;

        if (CheckOklch(lightness, chroma, hue) is { } problem) { error = problem; return false; }
        color = FromRgb(OklabMath.OklchToRgb(lightness, chroma, OklabMath.Normalise(hue)));
        return true;
    }

    // okhsl( ws* NUM deg? ws+ NUM %? ws+ NUM %? ws* )
    private static bool TryParseOkhsl(ReadOnlySpan<char> s, out Color color, ref string error)
    {
        color = Default;
        var i = 0;
        SkipWhitespace(s, ref i);
        if (!ReadNumber(s, ref i, out var hue)) return false;
        SkipSuffix(s, ref i, "deg");
        if (!SkipRequiredWhitespace(s, ref i) || !ReadNumber(s, ref i, out var saturation)) return false;
        if (i < s.Length && s[i] == '%') { i++; saturation /= 100; }
        if (!SkipRequiredWhitespace(s, ref i) || !ReadNumber(s, ref i, out var lightness)) return false;
        if (i < s.Length && s[i] == '%') { i++; lightness /= 100; }
        SkipWhitespace(s, ref i);
        if (i != s.Length - 1 || s[i] != ')') return false;

        if (CheckOkhsl(hue, saturation, lightness) is { } problem) { error = problem; return false; }
        color = FromRgb(OklabMath.OkhslToRgb(hue, saturation, lightness));
        return true;
    }

    private static void SkipWhitespace(ReadOnlySpan<char> s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static bool SkipRequiredWhitespace(ReadOnlySpan<char> s, ref int i)
    {
        var start = i;
        SkipWhitespace(s, ref i);
        return i > start;
    }

    private static void SkipSuffix(ReadOnlySpan<char> s, ref int i, string suffix)
    {
        if (s[i..].StartsWith(suffix, StringComparison.OrdinalIgnoreCase)) i += suffix.Length;
    }

    // [+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?
    private static bool ReadNumber(ReadOnlySpan<char> s, ref int i, out double value)
    {
        value = 0;
        var start = i;
        var p = i;
        if (p < s.Length && s[p] is '+' or '-') p++;
        var digits = 0;
        while (p < s.Length && s[p] is >= '0' and <= '9') { p++; digits++; }
        if (digits > 0)
        {
            if (p < s.Length && s[p] == '.') { p++; while (p < s.Length && s[p] is >= '0' and <= '9') p++; }
        }
        else
        {
            if (p >= s.Length || s[p] != '.') return false;
            p++;
            var fraction = 0;
            while (p < s.Length && s[p] is >= '0' and <= '9') { p++; fraction++; }
            if (fraction == 0) return false;
        }
        if (p < s.Length && s[p] is 'e' or 'E')
        {
            var q = p + 1;
            if (q < s.Length && s[q] is '+' or '-') q++;
            var exponent = 0;
            while (q < s.Length && s[q] is >= '0' and <= '9') { q++; exponent++; }
            if (exponent > 0) p = q;
        }
        if (!double.TryParse(s[start..p], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        i = p;
        return true;
    }
}
