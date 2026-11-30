// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;

namespace DotTui.Terminal;

/// <summary>Appearance of an exported SVG frame: the colours used for default and ANSI palette colours, and the font and cell metrics that place the text.</summary>
public sealed record SvgExportOptions
{
    private static readonly string[] s_xtermPalette16 =
    [
        "#000000", "#cd0000", "#00cd00", "#cdcd00", "#0000ee", "#cd00cd", "#00cdcd", "#e5e5e5",
        "#7f7f7f", "#ff0000", "#00ff00", "#ffff00", "#5c5cff", "#ff00ff", "#00ffff", "#ffffff",
    ];

    /// <summary>The CSS colour behind cells whose background is <see cref="Color.Default"/>.</summary>
    public string Background { get; init; } = "#1e1e1e";
    /// <summary>The CSS colour of text whose foreground is <see cref="Color.Default"/>.</summary>
    public string Foreground { get; init; } = "#d4d4d4";
    /// <summary>The CSS colours of ANSI palette indices 0-15; must hold exactly 16 entries. Defaults to the xterm colours.</summary>
    public IReadOnlyList<string> Palette16 { get; init; } = s_xtermPalette16;
    /// <summary>The CSS font-family list; should be monospace.</summary>
    public string FontFamily { get; init; } = "ui-monospace, Menlo, Consolas, monospace";
    /// <summary>The font size in SVG user units.</summary>
    public double FontSize { get; init; } = 14;
    /// <summary>The width of one terminal column in SVG user units.</summary>
    public double CellWidth { get; init; } = 8.4;
    /// <summary>The height of one terminal row in SVG user units.</summary>
    public double LineHeight { get; init; } = 17;
    /// <summary>An optional document title, emitted as an SVG <c>&lt;title&gt;</c>.</summary>
    public string? Title { get; init; }
}

/// <summary>Renders a frame of terminal cells as a standalone SVG document.</summary>
public static class SvgExport
{
    private static readonly int[] s_cubeLevels = [0, 95, 135, 175, 215, 255];

    /// <summary>Renders <paramref name="capture"/> as SVG; see <see cref="ToSvg(ReadOnlySpan{Cell}, Size, SvgExportOptions?)"/>.</summary>
    /// <param name="capture">The captured frame.</param>
    /// <param name="options">Appearance options, or null for the defaults.</param>
    /// <returns>The SVG document.</returns>
    public static string ToSvg(FrameCapture capture, SvgExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        return ToSvg(capture.Cells, capture.Size, options);
    }

    /// <summary>Renders a frame as an SVG document: one <c>&lt;rect&gt;</c> per run of cells with a non-default background and one <c>&lt;text&gt;</c> per run of cells sharing a style. Runs of wide glyphs are stretched over their two columns with <c>textLength</c>. Reverse swaps the resolved colours, hidden cells draw no text, dim becomes <c>opacity="0.5"</c>, and hyperlinks become <c>&lt;a href&gt;</c>. Colours use <see cref="SvgExportOptions"/> for defaults and ANSI 0-15 and the xterm cube and grey ramp for indices 16-255.</summary>
    /// <param name="cells">The cells in row-major order.</param>
    /// <param name="size">The frame dimensions.</param>
    /// <param name="options">Appearance options, or null for the defaults.</param>
    /// <returns>The SVG document.</returns>
    /// <exception cref="ArgumentException"><paramref name="cells"/> does not hold exactly <c>Width * Height</c> cells, or <see cref="SvgExportOptions.Palette16"/> does not hold 16 entries.</exception>
    public static string ToSvg(ReadOnlySpan<Cell> cells, Size size, SvgExportOptions? options = null)
    {
        options ??= new SvgExportOptions();
        var width = size.Width; var height = size.Height;
        if (cells.Length != width * height) throw new ArgumentException("The cell count must equal Size.Width * Size.Height.", nameof(cells));
        if (options.Palette16 is not { Count: 16 }) throw new ArgumentException("Palette16 must hold exactly 16 colours.", nameof(options));

        var cw = options.CellWidth; var lh = options.LineHeight;
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(Num(width * cw)).Append("\" height=\"").Append(Num(height * lh))
          .Append("\" viewBox=\"0 0 ").Append(Num(width * cw)).Append(' ').Append(Num(height * lh)).Append("\">\n");
        if (options.Title is { } title) { sb.Append("<title>"); AppendEscaped(sb, title); sb.Append("</title>\n"); }
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\""); AppendEscaped(sb, options.Background); sb.Append("\"/>\n");

        for (var y = 0; y < height; y++)
        {
            var row = cells.Slice(y * width, width);
            var x = 0;
            while (x < width)
            {
                var colours = Resolve(row[x].Style, options);
                var end = x + 1;
                while (end < width && SameBackground(row[end].Style, row[x].Style)) end++;
                if (!string.Equals(colours.Background, options.Background, StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("<rect x=\"").Append(Num(x * cw)).Append("\" y=\"").Append(Num(y * lh)).Append("\" width=\"").Append(Num((end - x) * cw))
                      .Append("\" height=\"").Append(Num(lh)).Append("\" fill=\""); AppendEscaped(sb, colours.Background); sb.Append("\"/>\n");
                }
                x = end;
            }
        }

        sb.Append("<g font-family=\""); AppendEscaped(sb, options.FontFamily); sb.Append("\" font-size=\"").Append(Num(options.FontSize)).Append("\">\n");
        var text = new StringBuilder();
        for (var y = 0; y < height; y++)
        {
            var row = cells.Slice(y * width, width);
            var baseline = y * lh + lh / 2 + options.FontSize * 0.35;
            var x = 0;
            while (x < width)
            {
                if (row[x].IsContinuation) { x++; continue; }
                var style = row[x].Style; var wide = row[x].Width == 2;
                var end = x; var columns = 0; text.Clear();
                while (end < width)
                {
                    var cell = row[end];
                    if (cell.IsContinuation) { end++; continue; }
                    if (cell.Style != style || (cell.Width == 2) != wide) break;
                    if (cell.Glyph.Length == 0) text.Append(' '); else text.Append(cell.Glyph);
                    columns += wide ? 2 : 1; end++;
                }
                if (end == x) end = x + 1;
                AppendTextRun(sb, text.ToString(), style, wide, columns, x * cw, baseline, cw, options);
                x = end;
            }
        }
        sb.Append("</g>\n</svg>\n");
        return sb.ToString();
    }

    private static void AppendTextRun(StringBuilder sb, string text, Style style, bool wide, int columns, double x, double baseline, double cw, SvgExportOptions options)
    {
        var decorations = style.Decorations;
        if ((decorations & TextDecorations.Hidden) != 0) return;
        var lines = decorations & (TextDecorations.Underline | TextDecorations.Strike | TextDecorations.Overline);
        if (lines == 0)
        {
            // Spaces carry no ink (backgrounds are separate rects), so trim them and shift the run instead of drawing them.
            var trimmed = text.Trim(' ');
            if (trimmed.Length == 0) return;
            x += (text.Length - text.TrimStart(' ').Length) * cw;
            columns -= text.Length - trimmed.Length;
            text = trimmed;
        }

        if (style.Link is { } link) { sb.Append("<a href=\""); AppendEscaped(sb, link); sb.Append("\">"); }
        sb.Append("<text x=\"").Append(Num(x)).Append("\" y=\"").Append(Num(baseline)).Append("\" fill=\""); AppendEscaped(sb, Resolve(style, options).Foreground); sb.Append('"');
        if ((decorations & TextDecorations.Bold) != 0) sb.Append(" font-weight=\"bold\"");
        if ((decorations & TextDecorations.Italic) != 0) sb.Append(" font-style=\"italic\"");
        if ((decorations & TextDecorations.Dim) != 0) sb.Append(" opacity=\"0.5\"");
        if (lines != 0)
        {
            sb.Append(" text-decoration=\"");
            var first = true;
            Append(TextDecorations.Underline, "underline"); Append(TextDecorations.Overline, "overline"); Append(TextDecorations.Strike, "line-through");
            sb.Append('"');
            void Append(TextDecorations flag, string name) { if ((lines & flag) == 0) return; if (!first) sb.Append(' '); sb.Append(name); first = false; }
            if ((lines & TextDecorations.Underline) != 0 && style.Underline != UnderlineStyle.Single)
                sb.Append(" style=\"text-decoration-style:").Append(style.Underline switch { UnderlineStyle.Double => "double", UnderlineStyle.Curly => "wavy", UnderlineStyle.Dotted => "dotted", _ => "dashed" }).Append('"');
        }
        if (wide) sb.Append(" textLength=\"").Append(Num(columns * cw)).Append("\" lengthAdjust=\"spacingAndGlyphs\"");
        else if (columns > 1) sb.Append(" textLength=\"").Append(Num(columns * cw)).Append("\" lengthAdjust=\"spacing\"");
        sb.Append(" xml:space=\"preserve\">"); AppendEscaped(sb, text); sb.Append("</text>");
        if (style.Link is not null) sb.Append("</a>");
        sb.Append('\n');
    }

    // Two cells share a background run when they resolve to the same background; comparing the style fields that feed it avoids allocating a colour string per cell.
    private static bool SameBackground(Style a, Style b)
    {
        if (a == b) return true;
        var aReverse = (a.Decorations & TextDecorations.Reverse) != 0; var bReverse = (b.Decorations & TextDecorations.Reverse) != 0;
        return (aReverse ? a.Foreground : a.Background) == (bReverse ? b.Foreground : b.Background) && aReverse == bReverse;
    }

    private static (string Foreground, string Background) Resolve(Style style, SvgExportOptions options)
    {
        var foreground = Hex(style.Foreground, options.Foreground, options);
        var background = Hex(style.Background, options.Background, options);
        return (style.Decorations & TextDecorations.Reverse) != 0 ? (background, foreground) : (foreground, background);
    }

    private static string Hex(Color color, string defaultColour, SvgExportOptions options) => color.Kind switch
    {
        ColorKind.Default => defaultColour,
        ColorKind.Rgb => Rgb(color.R, color.G, color.B),
        _ when color.Index < 16 => options.Palette16[color.Index],
        _ when color.Index >= 232 => Rgb((byte)(8 + (color.Index - 232) * 10), (byte)(8 + (color.Index - 232) * 10), (byte)(8 + (color.Index - 232) * 10)),
        _ => Rgb((byte)s_cubeLevels[(color.Index - 16) / 36], (byte)s_cubeLevels[(color.Index - 16) / 6 % 6], (byte)s_cubeLevels[(color.Index - 16) % 6]),
    };

    private static string Rgb(byte r, byte g, byte b) => string.Create(7, (r, g, b), static (span, c) =>
    {
        span[0] = '#';
        c.r.TryFormat(span[1..], out _, "x2", CultureInfo.InvariantCulture);
        c.g.TryFormat(span[3..], out _, "x2", CultureInfo.InvariantCulture);
        c.b.TryFormat(span[5..], out _, "x2", CultureInfo.InvariantCulture);
    });

    private static string Num(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static void AppendEscaped(StringBuilder sb, string value) => AppendEscaped(sb, value.AsSpan());

    // Escapes markup and replaces characters XML 1.0 cannot carry (C0 controls, lone surrogates, U+FFFE/U+FFFF).
    private static void AppendEscaped(StringBuilder sb, ReadOnlySpan<char> value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case < ' ': sb.Append(c is '\t' or '\n' or '\r' ? ' ' : '\uFFFD'); break;
                case '\uFFFE' or '\uFFFF': sb.Append('\uFFFD'); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { sb.Append(c).Append(value[i + 1]); i++; }
                    else if (char.IsSurrogate(c)) sb.Append('\uFFFD');
                    else sb.Append(c);
                    break;
            }
        }
    }
}
