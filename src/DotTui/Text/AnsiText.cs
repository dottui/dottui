// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui;

/// <summary>Turns text that contains ANSI escape sequences (tool output, logs, pi-style styled strings) into <see cref="StyledText"/>, or removes the sequences.</summary>
/// <remarks>
/// <para>Recognised sequences: CSI (<c>ESC [ ... final</c>), OSC, DCS, APC, PM and SOS strings ended by BEL or <c>ESC \</c>, and two-character
/// escapes such as <c>ESC 7</c>. Only SGR (<c>CSI ... m</c>) and OSC 8 hyperlinks change the resulting styles; every other recognised sequence is removed.</para>
/// <para>An <c>ESC</c> that does not start a complete sequence (unterminated CSI or string, a lone <c>ESC</c>, an <c>ESC</c> inside a string) is
/// malformed. <see cref="Parse"/> keeps it as text, showing the escape character as U+241B (␛) so parsed text can never carry a live escape
/// to the terminal it is drawn on; <see cref="Strip"/> leaves malformed input exactly as it was.</para>
/// </remarks>
public static class AnsiText
{
    private const char Esc = '\u001b';
    private const char Bel = '\u0007';
    private const char VisibleEscape = '\u241B';

    /// <summary>Parses <paramref name="text"/> into styled text. Line breaks stay in the text; use <see cref="ParseLines"/> to split at them.</summary>
    /// <param name="text">The text to parse.</param>
    /// <param name="baseStyle">The style text starts in, and the one SGR 0 (reset) returns to. The default value is <see cref="Style.Default"/>.</param>
    /// <returns>The text with its runs styled by the SGR and OSC 8 sequences. The result has no runs when <paramref name="text"/> has no visible characters.</returns>
    /// <remarks>
    /// Supported SGR: 0 reset (to <paramref name="baseStyle"/>), 1 to 4, 7 to 9 and 53 set bold, dim, italic, underline, reverse, hidden, strike and overline;
    /// 21 double underline; <c>4:n</c> underline style (0 off, 1 single, 2 double, 3 curly, 4 dotted, 5 dashed); 22 to 24, 27 to 29 and 55 clear them;
    /// 30 to 37 and 90 to 97 foreground, 40 to 47 and 100 to 107 background (palette 0 to 15); <c>38</c>/<c>48</c> with <c>5;n</c> (palette) or
    /// <c>2;r;g;b</c> (RGB), also in the colon form; 39 and 49 return the foreground or background to <paramref name="baseStyle"/>'s. Blink (5, 6, 25) is ignored
    /// because <see cref="Style"/> has no blink, 58 (underline colour) is read and ignored because it has no underline colour, and unknown codes are ignored.
    /// OSC 8 (<c>ESC ] 8 ; params ; url</c> with BEL or <c>ESC \</c>) sets <see cref="Style.Link"/> until an empty url closes it; its parameters are dropped.
    /// A hyperlink is independent of SGR, so a reset does not close it.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static StyledText Parse(string text, Style baseStyle = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var runs = new List<TextRun>();
        ParseCore(text, baseStyle, runs, null);
        return new StyledText(runs);
    }

    /// <summary>Parses <paramref name="text"/> and splits it at <c>\n</c>, <c>\r\n</c> and <c>\r</c>, carrying the style and hyperlink in force at the end of each line into the next.</summary>
    /// <param name="text">The text to parse.</param>
    /// <param name="baseStyle">The style text starts in, and the one SGR 0 (reset) returns to.</param>
    /// <returns>At least one line; text ending in a line break ends with an empty line, as <see cref="string.Split(char[])"/> would.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static IReadOnlyList<StyledText> ParseLines(string text, Style baseStyle = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<List<TextRun>> { new() };
        ParseCore(text, baseStyle, lines[0], lines);
        var result = new List<StyledText>(lines.Count);
        foreach (var line in lines) result.Add(new StyledText(line));
        return result;
    }

    /// <summary>Removes every recognised escape sequence (CSI, OSC, DCS, APC, PM, SOS and two-character escapes) and returns the visible text.</summary>
    /// <param name="text">The text to strip.</param>
    /// <returns><paramref name="text"/> itself when it holds no escape character. Malformed sequences are left in place.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static string Strip(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var first = text.IndexOf(Esc);
        if (first < 0) return text;
        var result = new StringBuilder(text.Length);
        var position = 0;
        var at = first;
        while (at >= 0)
        {
            result.Append(text, position, at - position);
            var length = Scan(text, at, out _);
            if (length == 0)
            {
                result.Append(Esc);
                position = at + 1;
            }
            else position = at + length;
            at = text.IndexOf(Esc, position);
        }
        result.Append(text, position, text.Length - position);
        return result.ToString();
    }

    private enum SequenceKind { Csi, Osc, Other }

    // Returns the length of the complete sequence starting at the ESC at `start`, or 0 when it is malformed.
    private static int Scan(string text, int start, out SequenceKind kind)
    {
        kind = SequenceKind.Other;
        if (start + 1 >= text.Length) return 0;
        var introducer = text[start + 1];
        int j;
        switch (introducer)
        {
            case '[':
                j = start + 2;
                while (j < text.Length && text[j] is >= '0' and <= '?') j++;
                while (j < text.Length && text[j] is >= ' ' and <= '/') j++;
                if (j >= text.Length || text[j] is < '@' or > '~') return 0;
                kind = SequenceKind.Csi;
                return j + 1 - start;
            case ']' or 'P' or '_' or '^' or 'X':
                for (j = start + 2; j < text.Length; j++)
                {
                    if (text[j] == Bel) { kind = introducer == ']' ? SequenceKind.Osc : SequenceKind.Other; return j + 1 - start; }
                    if (text[j] != Esc) continue;
                    if (j + 1 < text.Length && text[j + 1] == '\\') { kind = introducer == ']' ? SequenceKind.Osc : SequenceKind.Other; return j + 2 - start; }
                    return 0;
                }
                return 0;
            default:
                j = start + 1;
                while (j < text.Length && text[j] is >= ' ' and <= '/') j++;
                return j < text.Length && text[j] is >= '0' and <= '~' ? j + 1 - start : 0;
        }
    }

    private static void ParseCore(string text, Style baseStyle, List<TextRun> runs, List<List<TextRun>>? lines)
    {
        var style = baseStyle;
        var current = runs;
        var afterCarriageReturn = false;
        var position = 0;

        void Emit(string value)
        {
            if (lines is null) { StyledText.AppendMerged(current, value, style); return; }
            var start = 0;
            // A "\r" that ended the previous literal followed by a "\n" at the start of this one (an escape sequence in between) is one break.
            if (afterCarriageReturn && value[0] == '\n') start = 1;
            afterCarriageReturn = false;
            for (var i = start; i < value.Length; i++)
            {
                var c = value[i];
                if (c is not ('\r' or '\n')) continue;
                StyledText.AppendMerged(current, value[start..i], style);
                current = [];
                lines.Add(current);
                if (c == '\r')
                {
                    if (i + 1 == value.Length) afterCarriageReturn = true;
                    else if (value[i + 1] == '\n') i++;
                }
                start = i + 1;
            }
            StyledText.AppendMerged(current, value[start..], style);
        }

        while (position < text.Length)
        {
            var at = text.IndexOf(Esc, position);
            if (at < 0) { Emit(text[position..]); break; }
            if (at > position) Emit(text[position..at]);
            var length = Scan(text, at, out var kind);
            if (length == 0)
            {
                Emit(VisibleEscape.ToString());
                position = at + 1;
                continue;
            }
            if (kind == SequenceKind.Csi) ApplyCsi(text, at, length, baseStyle, ref style);
            else if (kind == SequenceKind.Osc) ApplyOsc(text, at, length, baseStyle, ref style);
            position = at + length;
        }
    }

    private static void ApplyOsc(string text, int start, int length, Style baseStyle, ref Style style)
    {
        var end = start + length;
        end -= text[end - 1] == Bel ? 1 : 2;
        var payload = text.AsSpan(start + 2, end - (start + 2));
        if (!payload.StartsWith("8;".AsSpan())) return;
        var rest = payload[2..];
        var separator = rest.IndexOf(';');
        if (separator < 0) return;
        var url = rest[(separator + 1)..];
        style = style with { Link = url.IsEmpty ? baseStyle.Link : url.ToString() };
    }

    private static void ApplyCsi(string text, int start, int length, Style baseStyle, ref Style style)
    {
        if (text[start + length - 1] != 'm') return;
        var parameters = text.AsSpan(start + 2, length - 3);
        foreach (var c in parameters)
            if (c is not ((>= '0' and <= '9') or ';' or ':')) return;
        ApplySgr(parameters, baseStyle, ref style);
    }

    // The parameters split into numbers, each flagged when a colon (not a semicolon) introduced it, i.e. it is a sub-parameter of the number before it.
    private static void ApplySgr(ReadOnlySpan<char> parameters, Style baseStyle, ref Style style)
    {
        var values = new List<int>(8);
        var isSub = new List<bool>(8);
        var value = 0;
        var any = false;
        var sub = false;
        foreach (var c in parameters)
        {
            if (c is >= '0' and <= '9')
            {
                value = Math.Min(value * 10 + (c - '0'), 100_000);
                any = true;
                continue;
            }
            values.Add(any ? value : 0);
            isSub.Add(sub);
            value = 0;
            any = false;
            sub = c == ':';
        }
        values.Add(any ? value : 0);
        isSub.Add(sub);

        for (var i = 0; i < values.Count; i++)
        {
            var code = values[i];
            var subCount = 0;
            while (i + 1 + subCount < values.Count && isSub[i + 1 + subCount]) subCount++;
            switch (code)
            {
                case 38 or 48 or 58:
                    var color = subCount > 0
                        ? ColonColor(values, i + 1, subCount)
                        : SemicolonColor(values, i + 1, out subCount);
                    if (color is { } picked)
                    {
                        if (code == 38) style = style with { Foreground = picked };
                        else if (code == 48) style = style with { Background = picked };
                    }
                    break;
                case 4 when subCount > 0:
                    var underline = values[i + 1] switch
                    {
                        0 => (UnderlineStyle?)null,
                        2 => UnderlineStyle.Double,
                        3 => UnderlineStyle.Curly,
                        4 => UnderlineStyle.Dotted,
                        5 => UnderlineStyle.Dashed,
                        _ => UnderlineStyle.Single,
                    };
                    style = underline is { } u
                        ? style with { Decorations = style.Decorations | TextDecorations.Underline, Underline = u }
                        : style with { Decorations = style.Decorations & ~TextDecorations.Underline, Underline = UnderlineStyle.Single };
                    break;
                default:
                    ApplySimple(code, baseStyle, ref style);
                    break;
            }
            i += subCount;
        }
    }

    private static void ApplySimple(int code, Style baseStyle, ref Style style)
    {
        switch (code)
        {
            case 0: style = baseStyle with { Link = style.Link }; break;
            case 1: style = style with { Decorations = style.Decorations | TextDecorations.Bold }; break;
            case 2: style = style with { Decorations = style.Decorations | TextDecorations.Dim }; break;
            case 3: style = style with { Decorations = style.Decorations | TextDecorations.Italic }; break;
            case 4: style = style with { Decorations = style.Decorations | TextDecorations.Underline, Underline = UnderlineStyle.Single }; break;
            case 7: style = style with { Decorations = style.Decorations | TextDecorations.Reverse }; break;
            case 8: style = style with { Decorations = style.Decorations | TextDecorations.Hidden }; break;
            case 9: style = style with { Decorations = style.Decorations | TextDecorations.Strike }; break;
            case 21: style = style with { Decorations = style.Decorations | TextDecorations.Underline, Underline = UnderlineStyle.Double }; break;
            case 22: style = style with { Decorations = style.Decorations & ~(TextDecorations.Bold | TextDecorations.Dim) }; break;
            case 23: style = style with { Decorations = style.Decorations & ~TextDecorations.Italic }; break;
            case 24: style = style with { Decorations = style.Decorations & ~TextDecorations.Underline, Underline = UnderlineStyle.Single }; break;
            case 27: style = style with { Decorations = style.Decorations & ~TextDecorations.Reverse }; break;
            case 28: style = style with { Decorations = style.Decorations & ~TextDecorations.Hidden }; break;
            case 29: style = style with { Decorations = style.Decorations & ~TextDecorations.Strike }; break;
            case 53: style = style with { Decorations = style.Decorations | TextDecorations.Overline }; break;
            case 55: style = style with { Decorations = style.Decorations & ~TextDecorations.Overline }; break;
            case >= 30 and <= 37: style = style with { Foreground = Color.Indexed((byte)(code - 30)) }; break;
            case 39: style = style with { Foreground = baseStyle.Foreground }; break;
            case >= 40 and <= 47: style = style with { Background = Color.Indexed((byte)(code - 40)) }; break;
            case 49: style = style with { Background = baseStyle.Background }; break;
            case >= 90 and <= 97: style = style with { Foreground = Color.Indexed((byte)(code - 90 + 8)) }; break;
            case >= 100 and <= 107: style = style with { Background = Color.Indexed((byte)(code - 100 + 8)) }; break;
        }
    }

    // 38:5:n, 38:2:r:g:b and 38:2:colourspace:r:g:b. The sub-parameters are at values[first .. first + count).
    private static Color? ColonColor(List<int> values, int first, int count)
    {
        if (values[first] == 5) return count >= 2 ? Palette(values[first + 1]) : null;
        if (values[first] == 2 && count >= 4) return Rgb(values[first + count - 3], values[first + count - 2], values[first + count - 1]);
        return null;
    }

    // 38;5;n and 38;2;r;g;b. Reports how many following parameters the colour used; an incomplete one uses what is left.
    private static Color? SemicolonColor(List<int> values, int first, out int consumed)
    {
        consumed = 0;
        if (first >= values.Count) return null;
        var remaining = values.Count - first;
        switch (values[first])
        {
            case 5:
                consumed = Math.Min(2, remaining);
                return remaining >= 2 ? Palette(values[first + 1]) : null;
            case 2:
                consumed = Math.Min(4, remaining);
                return remaining >= 4 ? Rgb(values[first + 1], values[first + 2], values[first + 3]) : null;
            default:
                consumed = 1;
                return null;
        }
    }

    private static Color? Palette(int index) => index is >= 0 and <= 255 ? Color.Indexed((byte)index) : null;

    private static Color? Rgb(int r, int g, int b) =>
        r is >= 0 and <= 255 && g is >= 0 and <= 255 && b is >= 0 and <= 255 ? Color.Rgb((byte)r, (byte)g, (byte)b) : null;
}
