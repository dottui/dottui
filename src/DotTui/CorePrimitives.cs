// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Unicode;
using DotTui.Editing;

namespace DotTui;

/// <summary>Hard ceilings the terminal and input pipeline enforce before allocating for, or accepting, untrusted data.</summary>
public static class TerminalLimits
{
    /// <summary>Maximum buffer area (width × height) a <see cref="CellBuffer"/> may allocate; larger requests fail before allocation.</summary>
    public const int MaxCells = 4_000_000;
    /// <summary>Maximum bytes in one control sequence (escape/CSI/OSC/DCS) before the input parser discards it as <see cref="InputRejectionReason.ControlSequenceTooLong"/>.</summary>
    public const int MaxControlSequenceBytes = 4 * 1024;
    /// <summary>Maximum bytes in one terminal report (e.g. a capability query reply) before it is discarded as <see cref="InputRejectionReason.ReportTooLong"/>.</summary>
    public const int MaxReportBytes = 64 * 1024;
    /// <summary>Maximum bytes in one bracketed paste before it is discarded as <see cref="InputRejectionReason.PasteTooLong"/>.</summary>
    public const int MaxPasteBytes = 8 * 1024 * 1024;
}

/// <summary>A nonnegative width/height pair; construction throws for a negative dimension.</summary>
public readonly record struct Size
{
    /// <summary>The width in cells.</summary>
    public int Width { get; }
    /// <summary>The height in cells.</summary>
    public int Height { get; }
    /// <summary>Creates a size, validating that both dimensions are nonnegative.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is negative.</exception>
    public Size(int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width; Height = height;
    }
    /// <summary>The total cell count (<see cref="Width"/> × <see cref="Height"/>), checked against overflow.</summary>
    public int Area => checked(Width * Height);
    /// <summary>True when either dimension is zero.</summary>
    public bool IsEmpty => Width == 0 || Height == 0;
}

/// <summary>An integer cell coordinate.</summary>
/// <param name="X">The column.</param>
/// <param name="Y">The row.</param>
public readonly record struct Point(int X, int Y);

/// <summary>Per-edge padding/margin amounts applied by <see cref="Rect.Deflate"/>.</summary>
/// <param name="Top">The top edge amount.</param>
/// <param name="Right">The right edge amount.</param>
/// <param name="Bottom">The bottom edge amount.</param>
/// <param name="Left">The left edge amount.</param>
public readonly record struct Insets(int Top, int Right, int Bottom, int Left)
{
    /// <summary>Creates equal insets on all four edges.</summary>
    public Insets(int uniform) : this(uniform, uniform, uniform, uniform) { }
    /// <summary>The combined <see cref="Left"/> and <see cref="Right"/> amount, checked against overflow.</summary>
    public int Horizontal => checked(Left + Right);
    /// <summary>The combined <see cref="Top"/> and <see cref="Bottom"/> amount, checked against overflow.</summary>
    public int Vertical => checked(Top + Bottom);
}

/// <summary>A half-open rectangle of cells: <see cref="Contains"/> excludes <see cref="Right"/> and <see cref="Bottom"/>.</summary>
public readonly record struct Rect
{
    /// <summary>The <see cref="Width"/>/<see cref="Height"/> pair as a <see cref="Size"/>.</summary>
    public Size Size => new(Width, Height);
    /// <summary>The left edge coordinate.</summary>
    public int X { get; }
    /// <summary>The top edge coordinate.</summary>
    public int Y { get; }
    /// <summary>The width in cells.</summary>
    public int Width { get; }
    /// <summary>The height in cells.</summary>
    public int Height { get; }
    /// <summary>Creates a rectangle, validating that both dimensions are nonnegative.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is negative.</exception>
    public Rect(int x, int y, int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        X = x; Y = y; Width = width; Height = height;
    }
    /// <summary>The exclusive right edge (<see cref="X"/> + <see cref="Width"/>), checked against overflow.</summary>
    public int Right => checked(X + Width);
    /// <summary>The exclusive bottom edge (<see cref="Y"/> + <see cref="Height"/>), checked against overflow.</summary>
    public int Bottom => checked(Y + Height);
    /// <summary>True when either dimension is zero.</summary>
    public bool IsEmpty => Width == 0 || Height == 0;
    /// <summary>True when <paramref name="p"/> lies within this rectangle, excluding <see cref="Right"/> and <see cref="Bottom"/>.</summary>
    public bool Contains(Point p) => p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom;
    /// <summary>The overlapping region with <paramref name="other"/>, or a zero-size rectangle at the overlap origin when they do not intersect.</summary>
    public Rect Intersect(Rect other)
    {
        var left = Math.Max(X, other.X); var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right); var bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top ? new Rect(left, top, 0, 0) : new Rect(left, top, right - left, bottom - top);
    }
    /// <summary>Shrinks this rectangle by <paramref name="insets"/> on each edge, clamping width/height at zero rather than going negative.</summary>
    public Rect Deflate(Insets insets)
    {
        var w = Math.Max(0, Width - insets.Horizontal); var h = Math.Max(0, Height - insets.Vertical);
        return new Rect(X + insets.Left, Y + insets.Top, w, h);
    }
}

/// <summary>The representation a <see cref="Color"/> uses.</summary>
public enum ColorKind
{
    /// <summary>The terminal's default foreground/background color.</summary>
    Default,
    /// <summary>An ANSI 0–255 palette index.</summary>
    Indexed,
    /// <summary>A 24-bit true-color RGB triple.</summary>
    Rgb,
}
/// <summary>A terminal foreground/background color: the terminal default, an ANSI palette index, or a true-color RGB triple.</summary>
public readonly partial record struct Color
{
    /// <summary>Which of <see cref="R"/>/<see cref="G"/>/<see cref="B"/> or <see cref="Index"/> is meaningful.</summary>
    public ColorKind Kind { get; }
    /// <summary>The red channel when <see cref="Kind"/> is <see cref="ColorKind.Rgb"/>.</summary>
    public byte R { get; }
    /// <summary>The green channel when <see cref="Kind"/> is <see cref="ColorKind.Rgb"/>.</summary>
    public byte G { get; }
    /// <summary>The blue channel when <see cref="Kind"/> is <see cref="ColorKind.Rgb"/>.</summary>
    public byte B { get; }
    /// <summary>The palette index when <see cref="Kind"/> is <see cref="ColorKind.Indexed"/>.</summary>
    public byte Index { get; }
    private Color(ColorKind kind, byte r, byte g, byte b, byte index) { Kind = kind; R = r; G = g; B = b; Index = index; }
    /// <summary>The terminal's default color.</summary>
    public static Color Default => new(ColorKind.Default, 0, 0, 0, 0);
    /// <summary>Creates a color from an ANSI 0–255 palette index.</summary>
    public static Color Indexed(byte index) => new(ColorKind.Indexed, 0, 0, 0, index);
    /// <summary>Creates a 24-bit true-color RGB color.</summary>
    public static Color Rgb(byte r, byte g, byte b) => new(ColorKind.Rgb, r, g, b, 0);
    /// <summary>Renders as <c>"default"</c>, <c>"index:N"</c> or <c>"rgb:RRGGBB"</c> depending on <see cref="Kind"/>.</summary>
    public override string ToString() => Kind switch { ColorKind.Default => "default", ColorKind.Indexed => $"index:{Index}", _ => $"rgb:{R:X2}{G:X2}{B:X2}" };
}

/// <summary>Bit flags for the style attributes a terminal cell may combine.</summary>
[Flags]
public enum TextDecorations
{
    /// <summary>No decorations.</summary>
    None = 0,
    /// <summary>Bold/increased intensity.</summary>
    Bold = 1,
    /// <summary>Dim/decreased intensity.</summary>
    Dim = 2,
    /// <summary>Italic.</summary>
    Italic = 4,
    /// <summary>Underline; the line style is <see cref="Style.Underline"/>.</summary>
    Underline = 8,
    /// <summary>Swapped foreground/background.</summary>
    Reverse = 16,
    /// <summary>Concealed/invisible text.</summary>
    Hidden = 32,
    /// <summary>Strikethrough.</summary>
    Strike = 64,
    /// <summary>Overline.</summary>
    Overline = 128,
}
/// <summary>The line style used to render <see cref="TextDecorations.Underline"/>.</summary>
public enum UnderlineStyle
{
    /// <summary>A single straight line.</summary>
    Single,
    /// <summary>Two parallel lines.</summary>
    Double,
    /// <summary>A wavy/curly line.</summary>
    Curly,
    /// <summary>A dotted line.</summary>
    Dotted,
    /// <summary>A dashed line.</summary>
    Dashed,
}
/// <summary>A cell's complete visual styling: colors, decorations, underline style and an optional hyperlink.</summary>
/// <param name="Foreground">The foreground color.</param>
/// <param name="Background">The background color.</param>
/// <param name="Decorations">The combined style attributes.</param>
/// <param name="Underline">The underline line style, meaningful only when <see cref="TextDecorations.Underline"/> is set.</param>
/// <param name="Link">The OSC 8 hyperlink target, or null for none.</param>
public readonly record struct Style(Color Foreground, Color Background, TextDecorations Decorations = TextDecorations.None, UnderlineStyle Underline = UnderlineStyle.Single, string? Link = null)
{
    /// <summary>The default style: default foreground/background, no decorations.</summary>
    public static Style Default => new(Color.Default, Color.Default);
    /// <summary>True when <see cref="Decorations"/> includes <see cref="TextDecorations.Bold"/>.</summary>
    public bool Bold => Decorations.HasFlag(TextDecorations.Bold);
    /// <summary>Returns a copy with <see cref="Foreground"/> replaced.</summary>
    public Style WithForeground(Color value) => this with { Foreground = value };
    /// <summary>Returns a copy with <see cref="Background"/> replaced.</summary>
    public Style WithBackground(Color value) => this with { Background = value };
}
/// <summary>A tri-state overlay for <see cref="Style"/>: each property either inherits (null/false) or explicitly sets/clears, so a theme layer can remove a decoration or reset a color rather than only ever adding one.</summary>
/// <param name="Foreground">The foreground color to set, or null to inherit.</param>
/// <param name="Background">The background color to set, or null to inherit.</param>
/// <param name="Decorations">The decorations to set, or null to inherit.</param>
/// <param name="Underline">The underline style to set, or null to inherit.</param>
/// <param name="Link">The hyperlink to set; ignored when <see cref="ClearLink"/> is true.</param>
/// <param name="ClearLink">When true, removes any inherited hyperlink regardless of <see cref="Link"/>.</param>
public readonly record struct StylePatch(Color? Foreground = null, Color? Background = null, TextDecorations? Decorations = null, UnderlineStyle? Underline = null, string? Link = null, bool ClearLink = false)
{
    /// <summary>Returns <paramref name="source"/> with every explicitly set property overlaid.</summary>
    public Style Apply(Style source)
    {
        var result = source;
        if (Foreground.HasValue) result = result with { Foreground = Foreground.Value };
        if (Background.HasValue) result = result with { Background = Background.Value };
        if (Decorations.HasValue) result = result with { Decorations = Decorations.Value };
        if (Underline.HasValue) result = result with { Underline = Underline.Value };
        if (ClearLink) result = result with { Link = null };
        else if (Link is not null) result = result with { Link = Link };
        return result;
    }
}

/// <summary>One contiguous run of text sharing a single <see cref="Style"/>.</summary>
/// <param name="Text">The run's text.</param>
/// <param name="Style">The style applied to the entire run.</param>
public readonly record struct TextRun(string Text, Style Style)
{
    /// <summary>Creates a run using the default style.</summary>
    public TextRun(string text) : this(text, Style.Default) { }
}
/// <summary>An ordered, immutable sequence of <see cref="TextRun"/>s forming one logical piece of styled text.</summary>
public sealed partial class StyledText : IReadOnlyList<TextRun>
{
    private readonly TextRun[] _runs;
    /// <summary>Creates styled text from an existing sequence of runs.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="runs"/> is null.</exception>
    public StyledText(IEnumerable<TextRun> runs) => _runs = runs?.ToArray() ?? throw new ArgumentNullException(nameof(runs));
    /// <summary>Creates styled text as a single run.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public StyledText(string text, Style style = default) : this([new TextRun(text ?? throw new ArgumentNullException(nameof(text)), style == default ? Style.Default : style)]) { }
    /// <summary>The number of runs.</summary>
    public int Count => _runs.Length;
    /// <summary>The run at <paramref name="index"/>.</summary>
    public TextRun this[int index] => _runs[index];
    /// <summary>Enumerates the runs in order.</summary>
    public IEnumerator<TextRun> GetEnumerator() => ((IEnumerable<TextRun>)_runs).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _runs.GetEnumerator();
    /// <summary>Concatenates every run's text, discarding style.</summary>
    public override string ToString() => string.Concat(_runs.Select(r => r.Text));
}

/// <summary>Configuration for <see cref="ITextWidthProvider"/> implementations, governing ambiguous-width, emoji-width and tab-stop behavior.</summary>
public readonly record struct TextWidthOptions
{
    /// <summary>Treats Unicode East Asian "ambiguous" width characters as two columns rather than one.</summary>
    public bool AmbiguousAsWide { get; init; } = false;
    /// <summary>Treats clusters containing an extended-pictographic codepoint as two columns.</summary>
    public bool EmojiAsWide { get; init; } = true;
    /// <summary>The tab stop width in columns.</summary>
    public int TabWidth { get; init; } = 4;
    /// <summary>Creates the options with their defaults. <c>default(TextWidthOptions)</c> does not run this and has every member zero.</summary>
    public TextWidthOptions() { }

    /// <summary>The intended defaults (AmbiguousAsWide=false, EmojiAsWide=true, TabWidth=4). A struct's
    /// property initialisers do NOT apply to default(TextWidthOptions) - every
    /// call site that wants the real defaults must use this property, never `default`.</summary>
    public static TextWidthOptions Default { get; } = new();
}
/// <summary>Measures the display width, in terminal columns, of a single grapheme cluster.</summary>
public interface ITextWidthProvider
{
    /// <summary>Returns the display width of <paramref name="grapheme"/>, in columns.</summary>
    int GetWidth(ReadOnlySpan<char> grapheme);
}
/// <summary>The built-in <see cref="ITextWidthProvider"/>, implementing the pinned Unicode 17.0.0 East Asian width and grapheme-break tables.</summary>
public sealed class DefaultTextWidthProvider : ITextWidthProvider
{
    /// <summary>The width options this provider was constructed with.</summary>
    public TextWidthOptions Options { get; }
    /// <summary>Creates a provider using <paramref name="options"/>, or <see cref="TextWidthOptions.Default"/> when omitted.</summary>
    public DefaultTextWidthProvider(TextWidthOptions? options = null) => Options = options ?? TextWidthOptions.Default;
    /// <summary>Returns the display width of <paramref name="grapheme"/> per <see cref="Options"/>, widening for recognized emoji-presentation clusters and, when configured, ambiguous-width codepoints.</summary>
    public int GetWidth(ReadOnlySpan<char> grapheme)
    {
        if (grapheme.IsEmpty) return 0;
        var width = 0; var hasEmoji = false;
        foreach (var rune in grapheme.EnumerateRunes())
        {
            var v = rune.Value;
            var breakCategory = Unicode.UnicodeTables.ClassifyGraphemeBreak(v);
            if (breakCategory is Unicode.GraphemeBreakCategory.Extend or Unicode.GraphemeBreakCategory.ZWJ) continue;
            if (Unicode.UnicodeTables.IsExtendedPictographic(v)) hasEmoji = true;
            var w = Unicode.UnicodeTables.ClassifyWidth(v) switch
            {
                Unicode.EastAsianWidthCategory.Wide => 2,
                Unicode.EastAsianWidthCategory.Ambiguous => Options.AmbiguousAsWide ? 2 : 1,
                _ => 1,
            };
            width = Math.Max(width, w);
        }
        return Options.EmojiAsWide && hasEmoji ? 2 : width;
    }
}

/// <summary>Keeps control characters out of what is sent to the terminal. Text drawn by an application may come from anywhere (a file name, a chat message, a Markdown
/// character reference), and a C0 or C1 control character in it would be obeyed by the terminal: ESC starts a sequence that can retitle the window, move the cursor or worse.</summary>
internal static class TerminalText
{
    /// <summary>True for the C0 controls (U+0000 to U+001F), DEL (U+007F) and the C1 controls (U+0080 to U+009F).</summary>
    public static bool IsControl(char c) => c < 0x20 || (c >= 0x7f && c <= 0x9f);

    /// <summary>True when <paramref name="text"/> holds any control character.</summary>
    public static bool HasControl(ReadOnlySpan<char> text)
    {
        foreach (var c in text) if (IsControl(c)) return true;
        return false;
    }

    /// <summary>Returns <paramref name="text"/> without its control characters; the same instance when it has none.</summary>
    public static string StripControls(string text)
    {
        if (!HasControl(text)) return text;
        var kept = new System.Text.StringBuilder(text.Length);
        foreach (var c in text) if (!IsControl(c)) kept.Append(c);
        return kept.ToString();
    }
}

/// <summary>One terminal cell: a grapheme, its display width, its style, and whether it is the trailing half of a wide glyph.</summary>
/// <param name="Glyph">The grapheme cluster rendered in this cell, or empty for a continuation cell.</param>
/// <param name="Width">The display width in columns: 1 for a normal cell, 2 for the lead half of a wide glyph, 0 for a continuation cell.</param>
/// <param name="Style">The cell's style.</param>
/// <param name="IsContinuation">True when this cell is the trailing half of a width-2 glyph occupying the previous cell.</param>
public readonly record struct Cell(string Glyph, int Width, Style Style, bool IsContinuation = false)
{
    /// <summary>A blank single-width cell using <paramref name="style"/>, or <see cref="Style.Default"/> when omitted.</summary>
    public static Cell Empty(Style style = default) => new(" ", 1, style == default ? Style.Default : style, false);
    /// <summary>True for a non-continuation cell whose glyph is a single space.</summary>
    public bool IsBlank => Glyph == " " && !IsContinuation;
}

/// <summary>A mutable view over one frame's back-buffer storage. As a <c>ref struct</c> it is a borrowed window
/// onto session-owned cell storage: per the borrowed frame/buffer lifetime rules, it cannot be stored in a
/// field, captured by a lambda, returned from a method, used by an async method, or used after the callback
/// that supplied it (e.g. a <c>FrameRenderer</c>) returns.</summary>
public ref struct CellBuffer
{
    private Cell[] _cells;
    private readonly int _width;
    private readonly int _height;
    private Style _baseStyle;
    private Rect _clip;
    private bool _clipped;
    /// <summary>Allocates a new buffer of <paramref name="size"/>, cleared to <paramref name="baseStyle"/> (or <see cref="Style.Default"/> when omitted).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/>'s area exceeds <see cref="TerminalLimits.MaxCells"/>.</exception>
    public CellBuffer(Size size, Style baseStyle = default)
    {
        if (size.Area > TerminalLimits.MaxCells) throw new ArgumentOutOfRangeException(nameof(size), "Terminal cell limit exceeded.");
        _cells = new Cell[size.Area]; _width = size.Width; _height = size.Height; _baseStyle = baseStyle == default ? Style.Default : baseStyle;
        Clear();
    }
    internal CellBuffer(Cell[] cells, int width, int height, Style baseStyle) { _cells = cells; _width = width; _height = height; _baseStyle = baseStyle; }
    /// <summary>The buffer width in cells.</summary>
    public readonly int Width => _width;
    /// <summary>The buffer height in cells.</summary>
    public readonly int Height => _height;
    /// <summary>The <see cref="Width"/>/<see cref="Height"/> pair as a <see cref="DotTui.Size"/>.</summary>
    public readonly Size Size => new(_width, _height);
    /// <summary>The cell at <paramref name="x"/>/<paramref name="y"/>, unchecked.</summary>
    public readonly Cell this[int x, int y] { get => _cells[checked(y * _width + x)]; }
    /// <summary>The cell at <paramref name="x"/>/<paramref name="y"/>, bounds-checked.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The coordinate lies outside the buffer.</exception>
    public readonly Cell GetCell(int x, int y) => Contains(x, y) ? _cells[y * _width + x] : throw new ArgumentOutOfRangeException();
    /// <summary>Resets every cell to a blank cell using <paramref name="style"/>, or the buffer's base style when omitted. On a buffer returned by <see cref="WithClip"/> only the cells inside the clip are reset.</summary>
    public void Clear(Style? style = null)
    {
        var cell = Cell.Empty(style ?? _baseStyle);
        if (!_clipped) { Array.Fill(_cells, cell); return; }
        if (_clip.IsEmpty) return;
        for (var y = _clip.Y; y < _clip.Bottom; y++)
            Array.Fill(_cells, cell, y * _width + _clip.X, _clip.Width);
    }
    /// <summary>A view over the same cells that only accepts writes inside <paramref name="clip"/> (intersected with this buffer's bounds and with any clip it already has, so a nested clip can only narrow). Every write path honours it: <see cref="SetCell"/>, <see cref="PutText"/>, <see cref="PutTextLine"/>, <see cref="Fill"/> and <see cref="Clear"/>. A wide glyph that would cross the clip edge is not written at all. The one exception is repair: writing a cell on top of half of an existing wide glyph blanks the other half even when that half lies outside the clip, so no orphaned continuation cell is ever left behind. Reads are not clipped.</summary>
    internal readonly CellBuffer WithClip(Rect clip)
    {
        var copy = this;
        copy._clip = (_clipped ? _clip : new Rect(0, 0, _width, _height)).Intersect(clip).Intersect(new Rect(0, 0, _width, _height));
        copy._clipped = true;
        return copy;
    }
    /// <summary>Writes <paramref name="cell"/> at <paramref name="x"/>/<paramref name="y"/>, first clearing whatever wide glyph previously occupied that position (and, for an incoming width-2 cell, the following column) so no orphan continuation cell is ever left behind. Out-of-bounds coordinates, and coordinates outside a clip set by <see cref="WithClip"/>, are ignored; so is a width-2 cell whose second column falls outside the clip.</summary>
    public void SetCell(int x, int y, Cell cell)
    {
        if (!InClip(x, y)) return;
        if (TerminalText.HasControl(cell.Glyph)) cell = cell with { Glyph = TerminalText.StripControls(cell.Glyph) };
        if (cell.Width == 2 && !cell.IsContinuation && !InClip(x + 1, y))
        {
            // The buffer edge blanks the cell the glyph would have started on; a clip edge leaves the cells as they are.
            if (!Contains(x + 1, y)) ClearWideAt(x, y);
            return;
        }
        ClearWideAt(x, y);
        if (cell.IsContinuation || cell.Width == 0) return;
        if (cell.Width == 2)
        {
            ClearWideAt(x + 1, y);
            _cells[y * _width + x] = cell with { IsContinuation = false, Width = 2 };
            _cells[y * _width + x + 1] = new Cell("", 0, cell.Style, true);
        }
        else _cells[y * _width + x] = cell with { Width = 1, IsContinuation = false };
    }
    /// <summary>Paints <paramref name="text"/> starting at <paramref name="origin"/>, segmenting it into grapheme clusters and honoring <c>\n</c>/<c>\r</c>/<c>\t</c>. Widths are measured with <paramref name="widths"/>, or a <see cref="DefaultTextWidthProvider"/> when omitted; columns outside the buffer are skipped without throwing.</summary>
    public void PutText(Point origin, scoped ReadOnlySpan<char> text, Style style = default, ITextWidthProvider? widths = null)
    {
        widths ??= new DefaultTextWidthProvider(); var x = origin.X; var y = origin.Y;
        foreach (var cluster in GraphemeSegmenter.Segment(text))
        {
            if (cluster == "\n") { y++; x = origin.X; continue; }
            if (cluster == "\r") continue;
            if (cluster == "\t") { x += 4 - Math.Abs(x % 4); continue; }
            var w = widths.GetWidth(cluster.AsSpan());
            if (w == 0)
            {
                // A zero-width cluster joins the cell before it. Control characters are zero-width too, and must not: joined, ESC would be sent to the terminal as written.
                var mark = TerminalText.StripControls(cluster);
                if (mark.Length != 0 && x > origin.X && InClip(x - 1, y)) { var prior = _cells[y * _width + x - 1]; _cells[y * _width + x - 1] = prior with { Glyph = prior.Glyph.TrimEnd() + mark }; }
                continue;
            }
            if (x < 0) { x += w; continue; }
            if (x >= _width) { x += w; continue; }
            SetCell(x, y, new Cell(cluster, w, style == default ? _baseStyle : style)); x += w;
        }
    }
    /// <summary>Paints the first logical line of <paramref name="text"/> into <paramref name="area"/>,
    /// clipping whole graphemes to both the area and this buffer. Tabs advance to four-column stops
    /// from the logical line origin, independent of the area's screen position.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="horizontalOffset"/> is negative.</exception>
    public void PutTextLine(
        Rect area,
        scoped ReadOnlySpan<char> text,
        Style style = default,
        ITextWidthProvider? widths = null,
        int horizontalOffset = 0)
    {
        if (horizontalOffset < 0) throw new ArgumentOutOfRangeException(nameof(horizontalOffset));
        if (area.IsEmpty || text.IsEmpty) return;
        var clipped = area.Intersect(_clipped ? _clip : new Rect(0, 0, _width, _height));
        if (clipped.IsEmpty || area.Y < 0 || area.Y >= _height) return;

        widths ??= TextCellMetrics.DefaultWidths;
        var logicalColumn = 0;
        var visibleStart = (long)horizontalOffset + clipped.X - area.X;
        var visibleEnd = (long)horizontalOffset + clipped.Right - area.X;
        var effectiveStyle = style == default ? _baseStyle : style;
        foreach (var cluster in GraphemeSegmenter.Segment(text))
        {
            if (cluster == "\n") break;
            if (cluster == "\r") continue;
            if (cluster == "\t")
            {
                logicalColumn += 4 - logicalColumn % 4;
                continue;
            }

            var width = widths.GetWidth(cluster.AsSpan());
            var nextColumn = (long)logicalColumn + width;
            if (width > 0)
            {
                if (logicalColumn >= visibleEnd) break;
                if (nextColumn > visibleEnd) break;
                if (logicalColumn >= visibleStart && nextColumn <= visibleEnd)
                {
                    var x = (long)area.X + logicalColumn - horizontalOffset;
                    SetCell((int)x, area.Y, new Cell(cluster, width, effectiveStyle));
                }
            }
            logicalColumn = checked(logicalColumn + width);
        }
    }
    /// <summary>Fills every cell within <paramref name="area"/>, clipped to the buffer bounds (and to any clip set by <see cref="WithClip"/>), with <paramref name="cell"/>.</summary>
    public void Fill(Rect area, Cell cell)
    {
        var clipped = area.Intersect(_clipped ? _clip : new Rect(0, 0, _width, _height));
        for (var y = clipped.Y; y < clipped.Bottom; y++)
            for (var x = clipped.X; x < clipped.Right; x++)
                SetCell(x, y, cell);
    }
    /// <summary>An owned copy of every cell.</summary>
    public readonly Cell[] CopyCells() => (Cell[])_cells.Clone();
    /// <summary>The wrapped array itself (never a copy) - for storage layers (TerminalSession,
    /// TerminalScreen) that hold the backing <c>Cell[]</c> directly, since a ref struct cannot be a
    /// class field, and reconstruct a <see cref="CellBuffer"/> view over it on demand.</summary>
    internal readonly Cell[] RawCells => _cells;
    /// <summary>A read-only view over every cell, in row-major order.</summary>
    public readonly ReadOnlySpan<Cell> AsSpan() => _cells;
    private readonly bool Contains(int x, int y) => (uint)x < (uint)_width && (uint)y < (uint)_height;
    private readonly bool InClip(int x, int y) => Contains(x, y) && (!_clipped || ((uint)(x - _clip.X) < (uint)_clip.Width && (uint)(y - _clip.Y) < (uint)_clip.Height));
    private void ClearWideAt(int x, int y)
    {
        if (!Contains(x, y)) return;
        var i = y * _width + x;
        if (_cells[i].IsContinuation && x > 0) i--;
        if (_cells[i].Width == 2 && i + 1 < _cells.Length) _cells[i + 1] = Cell.Empty(_baseStyle);
        _cells[i] = Cell.Empty(_baseStyle);
    }
}

// Grapheme clustering is defined by the pinned Unicode 17.0.0 UAX #29 table (data/unicode/17.0.0/),
// never OS ICU/StringInfo, so cluster boundaries do not shift with the host's Unicode version. Every
// consumer (CellBuffer.PutText/PutTextLine, TextCellMetrics and TextLayout.Measure/Wrap) goes through this one place.
internal static class GraphemeSegmenter
{
    public static IReadOnlyList<string> Segment(ReadOnlySpan<char> text) => Unicode.GraphemeBreaker.Segment(text);
}
/// <summary>Shared grapheme-aware mapping between UTF-16 offsets and terminal-cell columns.</summary>
internal static class TextCellMetrics
{
    internal static DefaultTextWidthProvider DefaultWidths { get; } = new();

    internal static int ColumnAtOffset(ReadOnlySpan<char> text, int utf16Offset)
    {
        if (utf16Offset < 0) throw new ArgumentOutOfRangeException(nameof(utf16Offset));
        var target = Math.Min(utf16Offset, text.Length);
        var segments = GraphemeSegmenter.Segment(text);
        var offset = 0;
        var column = 0;
        foreach (var cluster in segments)
        {
            if (cluster == "\n" || offset >= target) break;
            var nextOffset = offset + cluster.Length;
            if (target < nextOffset) break;
            if (cluster == "\t") column += 4 - column % 4;
            else if (cluster != "\r") column = checked(column + DefaultWidths.GetWidth(cluster.AsSpan()));
            offset = nextOffset;
        }
        return column;
    }

    internal static int OffsetAtColumn(ReadOnlySpan<char> text, int column)
    {
        if (column <= 0) return 0;
        var segments = GraphemeSegmenter.Segment(text);
        var offset = 0;
        var currentColumn = 0;
        foreach (var cluster in segments)
        {
            if (cluster == "\n") break;
            var nextColumn = cluster == "\t"
                ? currentColumn + 4 - currentColumn % 4
                : cluster == "\r"
                    ? currentColumn
                    : checked(currentColumn + DefaultWidths.GetWidth(cluster.AsSpan()));
            if (nextColumn > column) break;
            currentColumn = nextColumn;
            offset += cluster.Length;
        }
        return offset;
    }
}


/// <summary>How <see cref="TextLayout.Wrap"/> breaks a line that exceeds the target width.</summary>
public enum TextWrap
{
    /// <summary>Never wraps; lines may exceed the target width.</summary>
    None,
    /// <summary>Breaks at word (UAX #29) boundaries, falling back to a grapheme break for an overlong word.</summary>
    Word,
    /// <summary>Breaks at any grapheme cluster boundary.</summary>
    Grapheme,
}
/// <summary>Horizontal placement of text within its available width.</summary>
public enum TextAlignment
{
    /// <summary>Aligned to the start (left in left-to-right text).</summary>
    Start,
    /// <summary>Centered.</summary>
    Center,
    /// <summary>Aligned to the end (right in left-to-right text).</summary>
    End,
}
/// <summary>Measures and wraps a fixed piece of text using a pluggable <see cref="ITextWidthProvider"/>.</summary>
public sealed class TextLayout
{
    private readonly string _text;
    private readonly ITextWidthProvider _widths;
    /// <summary>Creates a layout over <paramref name="text"/>, measuring with <paramref name="widths"/>, or a <see cref="DefaultTextWidthProvider"/> built from <paramref name="options"/> when omitted.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public TextLayout(string text, TextWidthOptions? options = null, ITextWidthProvider? widths = null) { _text = text ?? throw new ArgumentNullException(nameof(text)); _widths = widths ?? new DefaultTextWidthProvider(options ?? TextWidthOptions.Default); }
    /// <summary>The wrapped text.</summary>
    public string Text => _text;
    /// <summary>The display width of <see cref="Text"/>, in columns.</summary>
    public int DisplayWidth => Measure(_text);
    /// <summary>Returns the display width of <paramref name="text"/>, in columns, summing each grapheme cluster's width.</summary>
    public int Measure(ReadOnlySpan<char> text)
    {
        var n = 0;
        foreach (var cluster in GraphemeSegmenter.Segment(text)) n += _widths.GetWidth(cluster.AsSpan());
        return n;
    }
    /// <summary>Splits <see cref="Text"/> into lines no wider than <paramref name="width"/>, breaking per <paramref name="mode"/>. An existing newline in the source always starts a new line.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public IReadOnlyList<string> Wrap(int width, TextWrap mode = TextWrap.Grapheme)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width)); if (width == 0) return [];
        var result = new List<string>();
        foreach (var line in _text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (mode == TextWrap.None || Measure(line) <= width) { result.Add(line); continue; }
            if (mode == TextWrap.Word) WrapWords(line, width, result); else WrapGraphemes(line, width, result);
        }
        return result;
    }

    private void WrapGraphemes(string line, int width, List<string> result)
    {
        var current = new StringBuilder(); var used = 0;
        foreach (var cluster in GraphemeSegmenter.Segment(line))
        {
            var w = Measure(cluster);
            if (used > 0 && used + w > width) { result.Add(current.ToString()); current.Clear(); used = 0; }
            current.Append(cluster); used += w;
        }
        result.Add(current.ToString());
    }

    /// <summary>Greedy word wrap for a line wider than <paramref name="width"/>: words are joined with single
    /// spaces, the space at a break is dropped, and a word wider than the line is split at grapheme boundaries.</summary>
    private void WrapWords(string line, int width, List<string> result)
    {
        var current = string.Empty;
        foreach (var word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && Measure(current) + 1 + Measure(word) <= width) { current += " " + word; continue; }
            if (current.Length > 0) { result.Add(current); current = string.Empty; }
            if (Measure(word) <= width) { current = word; continue; }
            var pieces = new List<string>();
            WrapGraphemes(word, width, pieces);
            for (var i = 0; i < pieces.Count - 1; i++) result.Add(pieces[i]);
            current = pieces[^1];
        }
        if (current.Length > 0) result.Add(current);
    }
}

/// <summary>A terminal's dimensions in cells.</summary>
/// <param name="Width">The width in cells.</param>
/// <param name="Height">The height in cells.</param>
public readonly record struct TerminalSize(int Width, int Height)
{
    /// <summary>Converts to a <see cref="DotTui.Size"/>.</summary>
    public Size ToSize() => new(Width, Height);
}
/// <summary>A terminal feature toggled by <see cref="TerminalSession"/> during a session's lifecycle.</summary>
public enum TerminalMode
{
    /// <summary>Raw input mode: no line buffering, no echo, signals disabled.</summary>
    Raw,
    /// <summary>The alternate screen buffer.</summary>
    AlternateScreen,
    /// <summary>Mouse event reporting.</summary>
    Mouse,
    /// <summary>Bracketed paste mode.</summary>
    BracketedPaste,
    /// <summary>Focus in/out event reporting.</summary>
    Focus,
    /// <summary>Synchronized output (mode 2026), used to avoid tearing during a repaint.</summary>
    SynchronizedOutput,
}
/// <summary>How a <see cref="TerminalSession"/> chooses between interactive escape-sequence output and plain text.</summary>
public enum OutputMode
{
    /// <summary>Chooses <see cref="Interactive"/> or <see cref="Plain"/> automatically from the output handle and environment.</summary>
    Auto,
    /// <summary>Full interactive rendering; fails with a typed reason if the output is not a real terminal.</summary>
    Interactive,
    /// <summary>Plain UTF-8 text with no escape sequences, cursor control or probing.</summary>
    Plain,
}
/// <summary>The region of the terminal a <see cref="TerminalSession"/> owns and draws into.</summary>
public enum ViewportMode
{
    /// <summary>Owns the entire alternate screen.</summary>
    Fullscreen,
    /// <summary>Owns an anchored footer region above the normal scrollback.</summary>
    Inline,
    /// <summary>Owns only the declared <see cref="TerminalOptions.FixedArea"/> rectangle.</summary>
    Fixed,
}
/// <summary>The color depth a <see cref="TerminalSession"/> emits.</summary>
public enum ColorMode
{
    /// <summary>Negotiates the deepest supported color mode automatically.</summary>
    Auto,
    /// <summary>No color; styling other than decorations is suppressed.</summary>
    None,
    /// <summary>The 16 legacy ANSI colors.</summary>
    Ansi16,
    /// <summary>The 256-color ANSI palette.</summary>
    Ansi256,
    /// <summary>24-bit RGB true color.</summary>
    TrueColor,
}
/// <summary>Whether an optional terminal feature has been probed and found supported.</summary>
public enum CapabilityState
{
    /// <summary>Not yet probed, or the probe produced no answer.</summary>
    Unknown,
    /// <summary>Confirmed supported.</summary>
    Supported,
    /// <summary>Confirmed unsupported.</summary>
    Unsupported,
}
/// <summary>The optional terminal features negotiated for the current session, plus known cell pixel geometry.</summary>
/// <param name="TrueColor">Whether 24-bit RGB color is supported.</param>
/// <param name="KittyKeyboard">Whether the Kitty keyboard protocol is supported.</param>
/// <param name="KittyGraphics">Whether the Kitty graphics protocol is supported.</param>
/// <param name="Sixel">Whether Sixel graphics are supported.</param>
/// <param name="Iterm2Images">Whether the iTerm2 inline image protocol is supported.</param>
/// <param name="Mouse">Whether mouse event reporting is supported.</param>
/// <param name="BracketedPaste">Whether bracketed paste is supported.</param>
/// <param name="Focus">Whether focus in/out event reporting is supported.</param>
/// <param name="CellPixelWidth">The known cell width in pixels, or 0 if unknown.</param>
/// <param name="CellPixelHeight">The known cell height in pixels, or 0 if unknown.</param>
/// <param name="SynchronizedOutput">Whether synchronized output (DEC mode 2026) is supported.</param>
/// <param name="GraphemeClustering">Whether grapheme-cluster width mode (DEC mode 2027) is supported.</param>
/// <param name="ThemeReports">Whether colour-scheme change reports (DEC mode 2031) are supported.</param>
/// <param name="PixelMouse">Whether SGR-pixel mouse reporting (DEC mode 1016) is supported.</param>
/// <param name="Terminal">The identified terminal emulator.</param>
/// <param name="TerminalVersion">The full XTVERSION text, or null if the terminal did not answer.</param>
/// <param name="DefaultForeground">The terminal's default foreground colour, if reported.</param>
/// <param name="DefaultBackground">The terminal's default background colour, if reported.</param>
/// <param name="Scheme">Whether the terminal looks light or dark.</param>
/// <param name="ModifyOtherKeys">Whether the terminal can be asked for xterm's modifyOtherKeys reports (<c>CSI &gt; 4 ; 2 m</c>). Inferred, not queried: <see cref="CapabilityState.Supported"/> when the final DA1 query was answered without a Kitty keyboard reply, <see cref="CapabilityState.Unsupported"/> when the terminal speaks the Kitty protocol.</param>
/// <param name="Palette">The terminal's ANSI colours 0-15, as reported to <see cref="TerminalSession.QueryPalette"/> (<c>OSC 4</c>). Null until the first reply; after that always 16 entries, with null for each index that has not answered. Replies that arrive late raise <see cref="CapabilitiesChangedEvent"/> like the default colours do.</param>
public sealed record TerminalCapabilities(
    CapabilityState TrueColor = CapabilityState.Unknown,
    CapabilityState KittyKeyboard = CapabilityState.Unknown,
    CapabilityState KittyGraphics = CapabilityState.Unknown,
    CapabilityState Sixel = CapabilityState.Unknown,
    CapabilityState Iterm2Images = CapabilityState.Unknown,
    CapabilityState Mouse = CapabilityState.Unknown,
    CapabilityState BracketedPaste = CapabilityState.Unknown,
    CapabilityState Focus = CapabilityState.Unknown,
    int CellPixelWidth = 0,
    int CellPixelHeight = 0,
    CapabilityState SynchronizedOutput = CapabilityState.Unknown,
    CapabilityState GraphemeClustering = CapabilityState.Unknown,
    CapabilityState ThemeReports = CapabilityState.Unknown,
    CapabilityState PixelMouse = CapabilityState.Unknown,
    TerminalKind Terminal = TerminalKind.Unknown,
    string? TerminalVersion = null,
    Color? DefaultForeground = null,
    Color? DefaultBackground = null,
    ColorScheme Scheme = ColorScheme.Unknown,
    CapabilityState ModifyOtherKeys = CapabilityState.Unknown,
    IReadOnlyList<Color?>? Palette = null);
/// <summary>The terminal emulator family a session is attached to.</summary>
public enum TerminalKind
{
    /// <summary>Not identified.</summary>
    Unknown,
    /// <summary>kitty.</summary>
    Kitty,
    /// <summary>WezTerm.</summary>
    WezTerm,
    /// <summary>Ghostty.</summary>
    Ghostty,
    /// <summary>iTerm2.</summary>
    ITerm2,
    /// <summary>Windows Terminal.</summary>
    WindowsTerminal,
    /// <summary>ConEmu or Cmder.</summary>
    ConEmu,
    /// <summary>foot.</summary>
    Foot,
    /// <summary>Alacritty.</summary>
    Alacritty,
    /// <summary>The VS Code integrated terminal.</summary>
    VsCode,
    /// <summary>macOS Terminal.app.</summary>
    AppleTerminal,
    /// <summary>xterm.</summary>
    Xterm,
    /// <summary>tmux.</summary>
    Tmux,
    /// <summary>The Linux virtual console.</summary>
    LinuxConsole,
    /// <summary>xterm.js.</summary>
    XtermJs,
}
/// <summary>The state shown by <see cref="TerminalSession.SetProgress"/>; the numeric values are the <c>OSC 9;4</c> state codes.</summary>
public enum TerminalProgressState
{
    /// <summary>Clears the progress indicator.</summary>
    None = 0,
    /// <summary>Normal progress.</summary>
    Normal = 1,
    /// <summary>Progress that has failed.</summary>
    Error = 2,
    /// <summary>Work of unknown length.</summary>
    Indeterminate = 3,
    /// <summary>Progress that is paused.</summary>
    Paused = 4,
}
/// <summary>Whether the terminal's default colours look dark or light.</summary>
public enum ColorScheme
{
    /// <summary>Not known.</summary>
    Unknown,
    /// <summary>A dark background.</summary>
    Dark,
    /// <summary>A light background.</summary>
    Light,
}
/// <summary>Configuration for opening a <see cref="TerminalSession"/>.</summary>
public sealed record TerminalOptions
{
    /// <summary>How the session chooses between interactive and plain output.</summary>
    public OutputMode OutputMode { get; init; } = OutputMode.Auto;
    /// <summary>The screen region the session owns.</summary>
    public ViewportMode ViewportMode { get; init; } = ViewportMode.Fullscreen;
    /// <summary>The footer height, in rows, used when <see cref="ViewportMode"/> is <see cref="DotTui.ViewportMode.Inline"/>.</summary>
    public int InlineHeight { get; init; } = 10;
    /// <summary>The rectangle the session owns when <see cref="ViewportMode"/> is <see cref="DotTui.ViewportMode.Fixed"/>.</summary>
    public Rect FixedArea { get; init; } = new(0, 0, 80, 24);
    /// <summary>The color depth to emit.</summary>
    public ColorMode ColorMode { get; init; } = ColorMode.Auto;
    /// <summary>Whether to enable mouse event reporting.</summary>
    public bool EnableMouse { get; init; } = true;
    /// <summary>Whether to enable bracketed paste mode.</summary>
    public bool EnableBracketedPaste { get; init; } = true;
    /// <summary>Whether to enable focus in/out event reporting.</summary>
    public bool EnableFocusEvents { get; init; } = true;
    /// <summary>Whether to ask for SGR-pixel mouse coordinates (DEC mode 1016). Off by default. It is enabled only when the terminal reports support and the cell pixel size is known; otherwise the session stays in cell mode. When enabled, <see cref="MouseEvent.PixelPosition"/> carries the pixel position.</summary>
    public bool EnablePixelMouse { get; init; }
    /// <summary>The Kitty keyboard protocol flags to push once the terminal reports support (<c>CSI &gt; flags u</c>); <see cref="KittyKeyboardFlags.None"/> never pushes. With <see cref="KittyKeyboardFlags.ReportEventTypes"/>, releases reach only the controls whose <see cref="Control.WantsKeyRelease"/> is set. Defaults to <see cref="KittyKeyboardFlags.DisambiguateEscapeCodes"/>.</summary>
    public KittyKeyboardFlags KittyKeyboardFlags { get; init; } = KittyKeyboardFlags.DisambiguateEscapeCodes;
    /// <summary>Whether to ask for xterm's modifyOtherKeys reports (<c>CSI &gt; 4 ; 2 m</c>) when the terminal answered the device-attributes query without answering the Kitty keyboard query, so Shift+Enter, Alt+Enter and Ctrl+- are distinguishable in tmux, xterm and similar terminals. Off by default; it is never used on a terminal that supports the Kitty protocol.</summary>
    public bool ModifyOtherKeysFallback { get; init; }
    /// <summary>How long a lone <c>ESC</c> byte waits for the rest of a sequence before it is delivered as the Escape key. Over a slow link a longer wait keeps Alt+key and split sequences together; a shorter one makes Escape feel immediate. Defaults to 35 ms.</summary>
    public TimeSpan EscapeTimeout { get; init; } = TimeSpan.FromMilliseconds(35);
    /// <summary>The clock used for input timeouts, capability negotiation and animation.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    /// <summary>The assumed terminal size when <see cref="OutputMode"/> resolves to <see cref="DotTui.OutputMode.Plain"/> and the real size cannot be queried.</summary>
    public Size PlainSize { get; init; } = new(80, 24);
    /// <summary>How the session discards in-flight input when it closes; see <see cref="ExitInputDrain"/>. Defaults to <see cref="ExitInputDrain.WhenReleaseEventsEnabled"/>, so a session that never asked for release events closes immediately.</summary>
    public ExitInputDrain ExitInputDrain { get; init; } = ExitInputDrain.WhenReleaseEventsEnabled;
}

/// <summary>How a closing <see cref="TerminalSession"/> discards input that is still in flight. After the session pops the Kitty keyboard flags, the terminal may
/// still deliver key-release reports it generated while they were on; read by the shell, they would appear as stray text such as <c>[97;1:3u</c>. The session reads
/// and discards input until the terminal has been quiet for <see cref="Idle"/>, or <see cref="Max"/> has passed in total.</summary>
/// <param name="Max">The longest the drain may take; <see cref="TimeSpan.Zero"/> never drains.</param>
/// <param name="Idle">How long without any input ends the drain early.</param>
/// <param name="OnlyWhenReleaseEventsEnabled">Drain only when the session pushed Kitty flags that include <see cref="KittyKeyboardFlags.ReportEventTypes"/>, the only way a terminal reports releases.</param>
public sealed record ExitInputDrain(TimeSpan Max, TimeSpan Idle, bool OnlyWhenReleaseEventsEnabled)
{
    /// <summary>Never drains.</summary>
    public static ExitInputDrain None { get; } = new(TimeSpan.Zero, TimeSpan.Zero, false);
    /// <summary>Drains for at most one second, ending after 50 ms of silence, and only when release events were enabled.</summary>
    public static ExitInputDrain WhenReleaseEventsEnabled { get; } = new(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50), true);
}

/// <summary>The concrete <see cref="TerminalEvent"/> subtype.</summary>
public enum TerminalEventKind
{
    /// <summary>A <see cref="KeyEvent"/>.</summary>
    Key,
    /// <summary>A <see cref="TextInputEvent"/>.</summary>
    Text,
    /// <summary>A <see cref="PasteEvent"/>.</summary>
    Paste,
    /// <summary>A <see cref="MouseEvent"/>.</summary>
    Mouse,
    /// <summary>A <see cref="ResizeEvent"/>.</summary>
    Resize,
    /// <summary>A <see cref="FocusEvent"/>.</summary>
    Focus,
    /// <summary>A <see cref="CapabilitiesChangedEvent"/>.</summary>
    CapabilitiesChanged,
    /// <summary>A <see cref="TerminalClosedEvent"/>.</summary>
    Closed,
    /// <summary>An <see cref="InputRejectedEvent"/>.</summary>
    InputRejected,
}
/// <summary>The phase of a key event under the Kitty keyboard protocol; other input reports only <see cref="Press"/>.</summary>
public enum KeyAction
{
    /// <summary>The key was pressed down.</summary>
    Press,
    /// <summary>The key auto-repeated while held.</summary>
    Repeat,
    /// <summary>The key was released.</summary>
    Release,
}
/// <summary>Bit flags for the modifier keys held during a <see cref="KeyEvent"/> or <see cref="MouseEvent"/>.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>No modifiers.</summary>
    None = 0,
    /// <summary>Shift.</summary>
    Shift = 1,
    /// <summary>Alt/Option.</summary>
    Alt = 2,
    /// <summary>Control.</summary>
    Control = 4,
    /// <summary>The Super/Windows/Command key.</summary>
    Super = 8,
    /// <summary>Hyper.</summary>
    Hyper = 16,
    /// <summary>Meta.</summary>
    Meta = 32,
    /// <summary>Caps Lock is engaged.</summary>
    CapsLock = 64,
    /// <summary>Num Lock is engaged.</summary>
    NumLock = 128,
}
/// <summary>A logical key reported by a <see cref="KeyEvent"/>.</summary>
public enum Key
{
    /// <summary>An unrecognized key.</summary>
    Unknown,
    /// <summary>Escape.</summary>
    Escape,
    /// <summary>Enter/Return.</summary>
    Enter,
    /// <summary>Tab.</summary>
    Tab,
    /// <summary>Backspace.</summary>
    Backspace,
    /// <summary>Delete.</summary>
    Delete,
    /// <summary>Insert.</summary>
    Insert,
    /// <summary>Home.</summary>
    Home,
    /// <summary>End.</summary>
    End,
    /// <summary>Up arrow.</summary>
    Up,
    /// <summary>Down arrow.</summary>
    Down,
    /// <summary>Left arrow.</summary>
    Left,
    /// <summary>Right arrow.</summary>
    Right,
    /// <summary>Page Up.</summary>
    PageUp,
    /// <summary>Page Down.</summary>
    PageDown,
    /// <summary>F1.</summary>
    F1,
    /// <summary>F2.</summary>
    F2,
    /// <summary>F3.</summary>
    F3,
    /// <summary>F4.</summary>
    F4,
    /// <summary>F5.</summary>
    F5,
    /// <summary>F6.</summary>
    F6,
    /// <summary>F7.</summary>
    F7,
    /// <summary>F8.</summary>
    F8,
    /// <summary>F9.</summary>
    F9,
    /// <summary>F10.</summary>
    F10,
    /// <summary>F11.</summary>
    F11,
    /// <summary>F12.</summary>
    F12,
    /// <summary>F13.</summary>
    F13,
    /// <summary>F14.</summary>
    F14,
    /// <summary>F15.</summary>
    F15,
    /// <summary>F16.</summary>
    F16,
    /// <summary>F17.</summary>
    F17,
    /// <summary>F18.</summary>
    F18,
    /// <summary>F19.</summary>
    F19,
    /// <summary>F20.</summary>
    F20,
    /// <summary>F21.</summary>
    F21,
    /// <summary>F22.</summary>
    F22,
    /// <summary>F23.</summary>
    F23,
    /// <summary>F24.</summary>
    F24,
    /// <summary>Space.</summary>
    Space,
    /// <summary>A printable character; the character itself arrives on the corresponding <see cref="TextInputEvent"/>, not this key.</summary>
    Character,
}
/// <summary>The action reported by a <see cref="MouseEvent"/>.</summary>
public enum MouseAction
{
    /// <summary>A button was pressed.</summary>
    Press,
    /// <summary>A button was released.</summary>
    Release,
    /// <summary>The pointer moved with no button held.</summary>
    Move,
    /// <summary>The pointer moved with a button held.</summary>
    Drag,
    /// <summary>The scroll wheel moved.</summary>
    Wheel,
}
/// <summary>The button associated with a <see cref="MouseEvent"/>.</summary>
public enum MouseButton
{
    /// <summary>No button (e.g. a plain <see cref="MouseAction.Move"/> or <see cref="MouseAction.Wheel"/>).</summary>
    None,
    /// <summary>The left/primary button.</summary>
    Left,
    /// <summary>The middle button.</summary>
    Middle,
    /// <summary>The right/secondary button.</summary>
    Right,
    /// <summary>An additional side button.</summary>
    Button4,
    /// <summary>An additional side button.</summary>
    Button5,
}
/// <summary>Why the input parser discarded an incoming sequence, reported as an <see cref="InputRejectedEvent"/>.</summary>
public enum InputRejectionReason
{
    /// <summary>The sequence exceeded <see cref="TerminalLimits.MaxControlSequenceBytes"/>.</summary>
    ControlSequenceTooLong,
    /// <summary>The report exceeded <see cref="TerminalLimits.MaxReportBytes"/>.</summary>
    ReportTooLong,
    /// <summary>The paste exceeded <see cref="TerminalLimits.MaxPasteBytes"/>.</summary>
    PasteTooLong,
    /// <summary>The bytes were not valid UTF-8.</summary>
    InvalidUtf8,
    /// <summary>An incomplete sequence expired before completing.</summary>
    Timeout,
    /// <summary>The sequence used an unrecognized protocol.</summary>
    UnknownProtocol,
}
/// <summary>The base type for every event a <see cref="TerminalSession"/> reports from <c>ReadEventAsync</c>.</summary>
/// <param name="Kind">The concrete subtype.</param>
public abstract record TerminalEvent(TerminalEventKind Kind);
/// <summary>A key press, repeat or release.</summary>
/// <param name="Key">The logical key.</param>
/// <param name="Modifiers">The modifier keys held.</param>
/// <param name="Action">The phase of the event.</param>
/// <param name="Text">The text this key would insert, when known.</param>
/// <param name="KittyAlternateKey">The Kitty keyboard protocol's alternate keycode, when reported.</param>
/// <param name="KittyBaseKey">The Kitty keyboard protocol's base (layout-independent) keycode, when reported.</param>
public sealed record KeyEvent(Key Key, KeyModifiers Modifiers = KeyModifiers.None, KeyAction Action = KeyAction.Press, string? Text = null, int? KittyAlternateKey = null, int? KittyBaseKey = null) : TerminalEvent(TerminalEventKind.Key);
/// <summary>Printable text entered by the user; plain typed characters arrive here rather than as a duplicate <see cref="KeyEvent"/>.</summary>
/// <param name="Text">The entered text.</param>
public sealed record TextInputEvent(string Text) : TerminalEvent(TerminalEventKind.Text);
/// <summary>A complete bracketed paste.</summary>
/// <param name="Text">The pasted text.</param>
public sealed record PasteEvent(string Text) : TerminalEvent(TerminalEventKind.Paste);
/// <summary>A mouse press, release, move, drag or wheel event.</summary>
/// <param name="Action">The action reported.</param>
/// <param name="Button">The associated button.</param>
/// <param name="Position">The 0-based cell position.</param>
/// <param name="Modifiers">The modifier keys held.</param>
/// <param name="WheelDelta">The vertical wheel movement for <see cref="MouseAction.Wheel"/>: positive scrolls up (towards the start), negative down, and the parser reports one notch as 1 or -1. A horizontal wheel or trackpad report (buttons 66 and 67) is a wheel event with a delta of 0, so it never scrolls anything vertically. Otherwise 0.</param>
public sealed record MouseEvent(MouseAction Action, MouseButton Button, Point Position, KeyModifiers Modifiers = KeyModifiers.None, int WheelDelta = 0) : TerminalEvent(TerminalEventKind.Mouse)
{
    /// <summary>For a press, how many consecutive presses of the same button on the same cell (within 500 ms of each other) this one is: 1, 2 or 3, then 1 again. Always 1 for every other action.</summary>
    public int ClickCount { get; init; } = 1;
    /// <summary>The pointer position in pixels, when the terminal reports SGR-pixel mouse coordinates (see <see cref="TerminalOptions.EnablePixelMouse"/>); otherwise null.</summary>
    public Point? PixelPosition { get; init; }
}
/// <summary>The terminal was resized.</summary>
/// <param name="Size">The new size.</param>
public sealed record ResizeEvent(TerminalSize Size) : TerminalEvent(TerminalEventKind.Resize);
/// <summary>The terminal gained or lost focus.</summary>
/// <param name="IsFocused">True when focus was gained.</param>
public sealed record FocusEvent(bool IsFocused) : TerminalEvent(TerminalEventKind.Focus);
/// <summary>Negotiated terminal capabilities changed, e.g. after a late capability query reply.</summary>
/// <param name="Capabilities">The updated capabilities.</param>
public sealed record CapabilitiesChangedEvent(TerminalCapabilities Capabilities) : TerminalEvent(TerminalEventKind.CapabilitiesChanged);
/// <summary>The terminal transport reached EOF; the session should exit.</summary>
public sealed record TerminalClosedEvent() : TerminalEvent(TerminalEventKind.Closed);
/// <summary>An incoming sequence was discarded by the input parser.</summary>
/// <param name="Reason">Why the sequence was rejected.</param>
public sealed record InputRejectedEvent(InputRejectionReason Reason) : TerminalEvent(TerminalEventKind.InputRejected);

/// <summary>What a widget invalidation affects, combinable to invalidate multiple passes at once.</summary>
public enum InvalidationKind
{
    /// <summary>Nothing needs to be redone.</summary>
    None = 0,
    /// <summary>Repaint only.</summary>
    Paint = 1,
    /// <summary>Re-arrange (position) children.</summary>
    Arrange = 2,
    /// <summary>Re-measure.</summary>
    Measure = 4,
    /// <summary>Measure, arrange and paint.</summary>
    All = Paint | Arrange | Measure,
}

/// <summary>Synchronous, stable-for-the-duration-of-each-call item source consumed by virtualized
/// widgets (Table/DataGrid/Tree/Select/MultiSelect); renders only visible rows plus overscan and
/// preserves selection by <see cref="GetKey"/> identity across source mutation.</summary>
public interface IItemSource<out T>
{
    /// <summary>The number of items currently available.</summary>
    int Count { get; }
    /// <summary>Returns the item at <paramref name="index"/>.</summary>
    T GetItem(int index);
    /// <summary>Returns the stable identity key for the item at <paramref name="index"/>, used to preserve selection across mutation.</summary>
    object GetKey(int index);
    /// <summary>Raised when the source's contents change and consumers should re-read it.</summary>
    event EventHandler? Invalidated;
}

/// <summary>Optional adapter a Tree consumes to lazily load children; owns cancellation of each request.
/// The Tree discards results whose generation or item key no longer matches by the time they arrive.</summary>
public interface IAsyncChildSource<T>
{
    /// <summary>Loads the children of <paramref name="item"/>. A cancelled request's result is discarded even if it later completes.</summary>
    ValueTask<IReadOnlyList<T>> LoadChildrenAsync(T item, CancellationToken cancellationToken = default);
}

/// <summary>The severity of a <see cref="ValidationMessage"/>.</summary>
public enum ValidationSeverity
{
    /// <summary>Informational; does not block submission.</summary>
    Info,
    /// <summary>A warning; does not block submission.</summary>
    Warning,
    /// <summary>An error; typically blocks submission.</summary>
    Error,
}
/// <summary>A single validation result attached to a field or value.</summary>
/// <param name="Code">A stable, machine-readable identifier for the failed rule.</param>
/// <param name="Text">The human-readable message.</param>
/// <param name="Severity">The severity.</param>
public readonly record struct ValidationMessage(string Code, string Text, ValidationSeverity Severity);
/// <summary>Validates <paramref name="value"/>, returning a <see cref="ValidationMessage"/> on failure or null when valid.</summary>
public delegate ValueTask<ValidationMessage?> AsyncValidator<T>(T value, CancellationToken cancellationToken);

/// <summary>Adapts a plain in-memory list to <see cref="IItemSource{T}"/>, using each item's index as its
/// stable key. Widgets that need real identity-stable keys (e.g. across insert/remove) should implement
/// IItemSource&lt;T&gt; directly rather than relying on this default.</summary>
public sealed class ArrayItemSource<T>(IReadOnlyList<T> items) : IItemSource<T>
{
    /// <summary>The number of items in the backing list.</summary>
    public int Count => items.Count;
    /// <summary>Returns the item at <paramref name="index"/>.</summary>
    public T GetItem(int index) => items[index];
    /// <summary>Returns <paramref name="index"/> itself as the key.</summary>
    public object GetKey(int index) => index;
    /// <summary>Raised by <see cref="RaiseInvalidated"/>.</summary>
    public event EventHandler? Invalidated;
    /// <summary>Raises <see cref="Invalidated"/>, signalling consumers that the backing list changed.</summary>
    public void RaiseInvalidated() => Invalidated?.Invoke(this, EventArgs.Empty);
}

/// <summary>Offset/content/viewport extent for ScrollView, clamped so the offset can never scroll past
/// content bounds on either axis, including after a resize or content-size change.</summary>
public sealed class ScrollState
{
    /// <summary>The current scroll offset, always clamped within content/viewport bounds.</summary>
    public Point Offset { get; private set; }
    /// <summary>The total scrollable content size.</summary>
    public Size ContentExtent { get; private set; }
    /// <summary>The visible viewport size.</summary>
    public Size ViewportExtent { get; private set; }
    /// <summary>Sets <see cref="ContentExtent"/> and re-clamps <see cref="Offset"/>.</summary>
    public void SetContentExtent(Size extent) { ContentExtent = extent; Clamp(); }
    /// <summary>Sets <see cref="ViewportExtent"/> and re-clamps <see cref="Offset"/>.</summary>
    public void SetViewportExtent(Size extent) { ViewportExtent = extent; Clamp(); }
    /// <summary>Scrolls by a relative amount, clamped to content bounds.</summary>
    public void ScrollBy(int dx, int dy) => ScrollTo(new Point(Offset.X + dx, Offset.Y + dy));
    /// <summary>Scrolls to an absolute offset, clamped to content bounds.</summary>
    public void ScrollTo(Point offset) { Offset = offset; Clamp(); }
    private void Clamp()
    {
        var maxX = Math.Max(0, ContentExtent.Width - ViewportExtent.Width);
        var maxY = Math.Max(0, ContentExtent.Height - ViewportExtent.Height);
        Offset = new Point(Math.Clamp(Offset.X, 0, maxX), Math.Clamp(Offset.Y, 0, maxY));
    }
}
/// <summary>How a control tree is presented to accessibility/assistive consumers.</summary>
public enum AccessibilityMode
{
    /// <summary>The normal visual tree.</summary>
    Standard,
    /// <summary>A flattened, reading-order linearization of the tree.</summary>
    Linear,
}

/// <summary>Thrown when a terminal session cannot be entered: no interactive terminal, no VT support,
/// ownership already held elsewhere, or a native call failed.</summary>
public sealed class TerminalUnavailableException : IOException
{
    /// <summary>A stable classification of why the terminal was unavailable (e.g. <c>NotInteractive</c>, <c>VtUnavailable</c>, <c>Ownership</c>, <c>NativeError</c>).</summary>
    public string Reason { get; }
    /// <summary>Creates the exception with its classification and message.</summary>
    public TerminalUnavailableException(string reason, string message) : base(message) => Reason = reason;
}
/// <summary>Thrown when a session attempts to take terminal ownership while another live session already owns it.</summary>
public sealed class TerminalOwnershipException : InvalidOperationException
{
    /// <summary>Creates the exception with its fixed message.</summary>
    public TerminalOwnershipException() : base("The terminal is already owned by another session.") { }
}
/// <summary>Thrown when layout arrangement exceeds the maximum control-tree depth of 256.</summary>
public sealed class LayoutDepthExceededException : InvalidOperationException
{
    /// <summary>Creates the exception with its fixed message.</summary>
    public LayoutDepthExceededException() : base("Layout arrangement exceeded the maximum control-tree depth of 256.") { }
}
/// <summary>Thrown when an explicit <see cref="TerminalOptions"/> capability choice contradicts the negotiated
/// value; capability negotiation never silently overrides an explicit option.</summary>
public sealed class CapabilityConflictException : InvalidOperationException
{
    /// <summary>The name of the conflicting capability.</summary>
    public string Feature { get; }
    /// <summary>The explicitly requested state.</summary>
    public CapabilityState Explicit { get; }
    /// <summary>The state negotiation actually determined.</summary>
    public CapabilityState Negotiated { get; }
    /// <summary>Creates the exception for the named feature and its conflicting states.</summary>
    public CapabilityConflictException(string feature, CapabilityState explicitValue, CapabilityState negotiated) : base($"Capability conflict for {feature}.") { Feature = feature; Explicit = explicitValue; Negotiated = negotiated; }
}
/// <summary>Thrown when a text edit targets a stale document version, rather than writing at incorrect positions.</summary>
public sealed class DocumentVersionMismatchException : InvalidOperationException
{
    /// <summary>The version the caller expected to edit.</summary>
    public long Expected { get; }
    /// <summary>The document's actual current version.</summary>
    public long Actual { get; }
    /// <summary>Creates the exception for the expected and actual versions.</summary>
    public DocumentVersionMismatchException(long expected, long actual) : base($"Expected document version {expected}, actual version is {actual}.") { Expected = expected; Actual = actual; }
}
/// <summary>Thrown when an edit in a batch fails range, version or grapheme-boundary validation before mutation.</summary>
public sealed class EditValidationException : ArgumentException
{
    /// <summary>The index of the failing edit within the submitted batch.</summary>
    public int EditIndex { get; }
    /// <summary>The failing edit's range.</summary>
    public TextRange Range { get; }
    /// <summary>Creates the exception for the failing edit's index and range.</summary>
    public EditValidationException(int index, TextRange range, string message) : base(message) { EditIndex = index; Range = range; }
}
/// <summary>Thrown when a document operation would exceed a configured live-storage limit (e.g. <c>MaxUndoBytes</c>).</summary>
public sealed class DocumentLimitException : InvalidOperationException
{
    /// <summary>Creates the exception with a message describing the exceeded limit.</summary>
    public DocumentLimitException(string message) : base(message) { }
}
/// <summary>Thrown when image decoding fails: invalid checksums/chunks, truncated data, or an allocation
/// bomb rejected before decompression growth.</summary>
public class ImageDecodeException : IOException
{
    /// <summary>A stable, machine-readable code identifying the failure.</summary>
    public string Code { get; }
    /// <summary>The byte offset in the input at which decoding failed.</summary>
    public long Offset { get; }
    /// <summary>Creates the exception with its code, offset and message.</summary>
    public ImageDecodeException(string code, long offset, string message) : base(message) { Code = code; Offset = offset; }
}
/// <summary>Thrown when the input is not a recognized image format, or uses an unsupported variant
/// (e.g. arithmetic/lossless JPEG, an unsupported BMP compression).</summary>
public sealed class UnsupportedImageFormatException : ImageDecodeException
{
    /// <summary>Creates the exception with a message describing the unsupported format; <see cref="ImageDecodeException.Code"/> is fixed to <c>"unsupported"</c> and <see cref="ImageDecodeException.Offset"/> to 0.</summary>
    public UnsupportedImageFormatException(string message) : base("unsupported", 0, message) { }
}
/// <summary>Thrown when an image or OBJ asset path resolves outside its sandboxed asset root
/// (e.g. a symlink escape or an external MTL reference).</summary>
public sealed class AssetPathRejectedException : IOException
{
    /// <summary>The rejected path.</summary>
    public string Path { get; }
    /// <summary>Why the path was rejected.</summary>
    public string Reason { get; }
    /// <summary>Creates the exception for the rejected path and reason.</summary>
    public AssetPathRejectedException(string path, string reason) : base(reason) { Path = path; Reason = reason; }
}
