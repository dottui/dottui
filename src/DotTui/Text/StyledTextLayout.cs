// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui;

/// <summary>Width-aware layout of styled text: measuring, wrapping, truncating, slicing and padding while keeping every run's
/// <see cref="Style"/> (including its hyperlink) attached to the characters it came from.</summary>
/// <remarks>
/// <para>All members measure with the built-in <see cref="DefaultTextWidthProvider"/> configured by the
/// <see cref="TextWidthOptions"/> argument (the defaults when null). Two choices differ from <see cref="TextLayout"/> and
/// <see cref="CellBuffer.PutText(Point, ReadOnlySpan{char}, Style, ITextWidthProvider?)"/> on purpose:</para>
/// <list type="bullet">
/// <item>A tab counts as exactly <see cref="TextWidthOptions.TabWidth"/> columns wherever it appears, not as a move to the next tab
/// stop, so a width never depends on the column the text starts at. Tabs are kept in the text, not expanded.</item>
/// <item>C0 and C1 control characters, including line breaks, occupy no columns.</item>
/// </list>
/// <para>Only <see cref="Wrap"/> interprets line breaks (<c>\n</c>, <c>\r\n</c> and <c>\r</c>); <see cref="Truncate"/>,
/// <see cref="SliceColumns"/> and <see cref="PadRight"/> treat the text as one line.</para>
/// </remarks>
public sealed partial class StyledText
{
    private static readonly StyledText EmptyText = new(Array.Empty<TextRun>());

    /// <summary>The display width, in terminal columns, of the widest line of this text. A text without line breaks is one line,
    /// so its width is the sum of its grapheme clusters' widths.</summary>
    /// <param name="options">Width options, or null for <see cref="TextWidthOptions.Default"/>.</param>
    public int DisplayWidth(TextWidthOptions? options = null)
    {
        var metrics = new ClusterMetrics(options);
        var widest = 0;
        var current = 0;
        foreach (var cluster in Clusters(metrics))
        {
            if (cluster.IsLineBreak) { widest = Math.Max(widest, current); current = 0; }
            else current += cluster.Width;
        }
        return Math.Max(widest, current);
    }

    /// <summary>Splits this text into lines no wider than <paramref name="width"/>, preserving each character's style and hyperlink.</summary>
    /// <param name="width">The maximum line width in columns. Zero returns no lines.</param>
    /// <param name="mode"><see cref="TextWrap.Word"/> breaks at the last space that fits, keeps the indentation at the start of a source line,
    /// drops the whitespace at a break and splits a word wider than <paramref name="width"/> at grapheme boundaries.
    /// <see cref="TextWrap.Grapheme"/> breaks at any grapheme boundary and keeps every character.
    /// <see cref="TextWrap.None"/> returns this text unchanged as the only line.</param>
    /// <param name="options">Width options, or null for <see cref="TextWidthOptions.Default"/>.</param>
    /// <returns>One or more lines per source line (<c>\n</c>, <c>\r\n</c> and <c>\r</c> all end a source line); an empty source line yields an
    /// empty <see cref="StyledText"/>. A source line that already fits is returned as it is, trailing spaces included. A grapheme cluster is
    /// never split: one wider than <paramref name="width"/> stands alone on its line and overflows it.</returns>
    /// <remarks>Word mode follows pi's <c>wrapTextWithAnsi</c>: Han, Hiragana, Katakana, Hangul and Bopomofo characters are each a break
    /// opportunity, so CJK text wraps after any character. All whitespace at a break is dropped, not only one space.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public IReadOnlyList<StyledText> Wrap(int width, TextWrap mode = TextWrap.Word, TextWidthOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        if (mode == TextWrap.None) return [this];
        if (width == 0) return [];
        var metrics = new ClusterMetrics(options);
        var lines = new List<StyledText>();
        var line = new List<Cluster>();
        var lineWidth = 0;
        foreach (var cluster in Clusters(metrics))
        {
            if (cluster.IsLineBreak)
            {
                WrapLine(line, lineWidth, width, mode, lines);
                line.Clear();
                lineWidth = 0;
                continue;
            }
            line.Add(cluster);
            lineWidth += cluster.Width;
        }
        WrapLine(line, lineWidth, width, mode, lines);
        return lines;
    }

    /// <summary>Shortens this text to at most <paramref name="width"/> columns, ending it with <paramref name="ellipsis"/> when anything was cut.</summary>
    /// <param name="width">The maximum width in columns. Zero or less returns empty text.</param>
    /// <param name="ellipsis">The marker appended after the kept prefix. May be empty.</param>
    /// <param name="ellipsisStyle">The style of the marker. Null uses <see cref="Style.Default"/>, so the marker carries neither the colour nor the
    /// hyperlink of the text it replaces (as pi, which resets before the ellipsis).</param>
    /// <param name="options">Width options, or null for <see cref="TextWidthOptions.Default"/>.</param>
    /// <returns>This text when it already fits. Otherwise the longest contiguous prefix that leaves room for the marker, then the marker. A marker
    /// as wide as <paramref name="width"/> or wider replaces the whole text, clipped to <paramref name="width"/> at a grapheme boundary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ellipsis"/> is null.</exception>
    public StyledText Truncate(int width, string ellipsis = "...", Style? ellipsisStyle = null, TextWidthOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(ellipsis);
        if (width <= 0) return EmptyText;
        var metrics = new ClusterMetrics(options);
        var marker = ClusterMetrics.Segment(ellipsis);
        var markerWidth = 0;
        foreach (var piece in marker) markerWidth += metrics.Measure(piece);
        var markerStyle = ellipsisStyle ?? Style.Default;

        var target = width - markerWidth;
        var prefix = new List<Cluster>();
        var kept = 0;
        var total = 0;
        var contiguous = true;
        var overflow = false;
        foreach (var cluster in Clusters(metrics))
        {
            if (contiguous && kept + cluster.Width <= target) { prefix.Add(cluster); kept += cluster.Width; }
            else contiguous = false;
            total += cluster.Width;
            if (total > width) { overflow = true; break; }
        }
        if (!overflow) return this;

        var runs = new List<TextRun>();
        if (markerWidth >= width)
        {
            var used = 0;
            foreach (var piece in marker)
            {
                var w = metrics.Measure(piece);
                if (used + w > width) break;
                AppendMerged(runs, piece, markerStyle);
                used += w;
            }
            return runs.Count == 0 ? EmptyText : new StyledText(runs);
        }
        foreach (var cluster in prefix) AppendMerged(runs, cluster.Text, cluster.Style);
        AppendMerged(runs, ellipsis, markerStyle);
        return new StyledText(runs);
    }

    /// <summary>Returns the part of this text that occupies columns <paramref name="start"/> up to <paramref name="start"/> + <paramref name="width"/>.</summary>
    /// <param name="start">The first column of the slice, counted from the start of the text.</param>
    /// <param name="width">The slice width in columns. Zero or less returns empty text.</param>
    /// <param name="strict">When true, a wide character that straddles either edge is dropped, so the result may be narrower than
    /// <paramref name="width"/>. When false, the half of it inside the slice is replaced by a space in the character's style, so the result is
    /// exactly <paramref name="width"/> columns wide whenever the text reaches that far.</param>
    /// <param name="options">Width options, or null for <see cref="TextWidthOptions.Default"/>.</param>
    /// <remarks>Each kept character keeps the style it had in this text; the slice never starts with the style of text before <paramref name="start"/>.</remarks>
    public StyledText SliceColumns(int start, int width, bool strict = true, TextWidthOptions? options = null)
    {
        if (width <= 0) return EmptyText;
        long end = (long)start + width;
        var metrics = new ClusterMetrics(options);
        var runs = new List<TextRun>();
        long column = 0;
        foreach (var cluster in Clusters(metrics))
        {
            if (column >= end) break;
            if (cluster.Width == 0)
            {
                if (column >= start) AppendMerged(runs, cluster.Text, cluster.Style);
                continue;
            }
            var next = column + cluster.Width;
            if (next <= start) { column = next; continue; }
            if (column >= start && next <= end) AppendMerged(runs, cluster.Text, cluster.Style);
            else if (!strict)
            {
                var visible = (int)(Math.Min(next, end) - Math.Max(column, start));
                AppendMerged(runs, new string(' ', visible), cluster.Style);
            }
            column = next;
        }
        return runs.Count == 0 ? EmptyText : new StyledText(runs);
    }

    /// <summary>Appends spaces in <paramref name="fill"/> so the text is at least <paramref name="width"/> columns wide.</summary>
    /// <param name="width">The target width in columns.</param>
    /// <param name="fill">The style of the added spaces, typically carrying the row's background.</param>
    /// <param name="options">Width options, or null for <see cref="TextWidthOptions.Default"/>.</param>
    /// <returns>This text when it is already <paramref name="width"/> columns or wider.</returns>
    public StyledText PadRight(int width, Style fill, TextWidthOptions? options = null)
    {
        var missing = width - DisplayWidth(options);
        if (missing <= 0) return this;
        var runs = new List<TextRun>(_runs);
        AppendMerged(runs, new string(' ', missing), fill);
        return new StyledText(runs);
    }

    /// <summary>Layers <paramref name="patch"/> underneath every run: the patch supplies whatever a run leaves at its default.</summary>
    /// <remarks>A run's own non-default foreground or background, its decorations (added to the patch's), its underline style when it is
    /// underlined, and its hyperlink all win. A run cannot override the patch with <see cref="Color.Default"/>, because a <see cref="Style"/>
    /// has no "unset" state apart from the default colour.</remarks>
    public StyledText WithBaseStyle(StylePatch patch)
    {
        var baseStyle = patch.Apply(Style.Default);
        var runs = new List<TextRun>(_runs.Length);
        foreach (var run in _runs)
        {
            var s = run.Style;
            var underline = (s.Decorations & TextDecorations.Underline) != 0 || (baseStyle.Decorations & TextDecorations.Underline) == 0
                ? s.Underline
                : baseStyle.Underline;
            var merged = new Style(
                s.Foreground.Kind == ColorKind.Default ? baseStyle.Foreground : s.Foreground,
                s.Background.Kind == ColorKind.Default ? baseStyle.Background : s.Background,
                s.Decorations | baseStyle.Decorations,
                underline,
                s.Link ?? baseStyle.Link);
            AppendMerged(runs, run.Text, merged);
        }
        return new StyledText(runs);
    }

    /// <summary>Joins <paramref name="parts"/> end to end, merging neighbouring runs that share a style.</summary>
    public static StyledText Concat(params ReadOnlySpan<StyledText> parts)
    {
        var runs = new List<TextRun>();
        foreach (var part in parts)
        {
            ArgumentNullException.ThrowIfNull(part);
            foreach (var run in part._runs) AppendMerged(runs, run.Text, run.Style);
        }
        return runs.Count == 0 ? EmptyText : new StyledText(runs);
    }

    /// <summary>Appends text to a run list, extending the last run when it has the same style. Empty text is ignored.</summary>
    internal static void AppendMerged(List<TextRun> runs, string text, Style style)
    {
        if (text.Length == 0) return;
        if (runs.Count > 0 && runs[^1].Style == style) runs[^1] = new TextRun(runs[^1].Text + text, style);
        else runs.Add(new TextRun(text, style));
    }

    private IEnumerable<Cluster> Clusters(ClusterMetrics metrics)
    {
        foreach (var run in _runs)
            foreach (var text in ClusterMetrics.SegmentLazily(run.Text))
                yield return new Cluster(text, run.Style, metrics.Measure(text));
    }

    private static StyledText Join(List<Cluster> line, int start, int end, bool trimEnd = false)
    {
        if (trimEnd) while (end > start && IsWhitespace(line[end - 1])) end--;
        if (end <= start) return EmptyText;
        var runs = new List<TextRun>();
        var pending = new StringBuilder();
        var style = line[start].Style;
        for (var i = start; i < end; i++)
        {
            if (line[i].Style != style)
            {
                runs.Add(new TextRun(pending.ToString(), style));
                pending.Clear();
                style = line[i].Style;
            }
            pending.Append(line[i].Text);
        }
        runs.Add(new TextRun(pending.ToString(), style));
        return new StyledText(runs);
    }

    private static bool IsWhitespace(Cluster cluster) => string.IsNullOrWhiteSpace(cluster.Text);

    private static void WrapLine(List<Cluster> line, int lineWidth, int width, TextWrap mode, List<StyledText> output)
    {
        if (lineWidth <= width) { output.Add(Join(line, 0, line.Count)); return; }
        if (mode == TextWrap.Grapheme) WrapGraphemes(line, width, output);
        else WrapWords(line, width, output);
    }

    private static void WrapGraphemes(List<Cluster> line, int width, List<StyledText> output)
    {
        var start = 0;
        var used = 0;
        for (var i = 0; i < line.Count; i++)
        {
            var w = line[i].Width;
            if (used > 0 && used + w > width)
            {
                output.Add(Join(line, start, i));
                start = i;
                used = 0;
            }
            used += w;
        }
        output.Add(Join(line, start, line.Count));
    }

    private readonly record struct Token(int Start, int End, int Width, bool IsWhitespace);

    // pi: splitIntoTokensWithAnsi. A token is a run of spaces, a run of other characters, or one CJK character.
    private static List<Token> Tokenize(List<Cluster> line)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < line.Count)
        {
            var first = line[i];
            var isSpace = first.Text == " ";
            if (!isSpace && IsCjkBreakable(first.Text))
            {
                tokens.Add(new Token(i, i + 1, first.Width, false));
                i++;
                continue;
            }
            var j = i;
            var width = 0;
            var whitespace = true;
            while (j < line.Count)
            {
                var c = line[j];
                var cSpace = c.Text == " ";
                if (cSpace != isSpace || (!cSpace && IsCjkBreakable(c.Text))) break;
                width += c.Width;
                whitespace &= IsWhitespace(c);
                j++;
            }
            tokens.Add(new Token(i, j, width, whitespace));
            i = j;
        }
        return tokens;
    }

    // pi: wrapSingleLine and breakLongWord.
    private static void WrapWords(List<Cluster> line, int width, List<StyledText> output)
    {
        var start = 0;
        var end = 0;
        var used = 0;
        foreach (var token in Tokenize(line))
        {
            if (token.Width > width && !token.IsWhitespace)
            {
                if (end > start) output.Add(Join(line, start, end, trimEnd: true));
                var pieceStart = token.Start;
                var pieceWidth = 0;
                for (var i = token.Start; i < token.End; i++)
                {
                    var w = line[i].Width;
                    if (pieceWidth > 0 && pieceWidth + w > width)
                    {
                        output.Add(Join(line, pieceStart, i, trimEnd: true));
                        pieceStart = i;
                        pieceWidth = 0;
                    }
                    pieceWidth += w;
                }
                start = pieceStart;
                end = token.End;
                used = pieceWidth;
                continue;
            }
            if (used + token.Width > width && used > 0)
            {
                output.Add(Join(line, start, end, trimEnd: true));
                if (token.IsWhitespace) { start = token.End; end = token.End; used = 0; }
                else { start = token.Start; end = token.End; used = token.Width; }
            }
            else
            {
                end = token.End;
                used += token.Width;
            }
        }
        if (end > start || output.Count == 0) output.Add(Join(line, start, end, trimEnd: true));
    }

    // Han, Hiragana, Katakana, Hangul and Bopomofo by Unicode block (the .NET base library has no script property). Whitespace such as U+3000 is excluded.
    private static bool IsCjkBreakable(string cluster)
    {
        if (!Rune.TryGetRuneAt(cluster, 0, out var rune) || Rune.IsWhiteSpace(rune)) return false;
        var v = rune.Value;
        return v switch
        {
            < 0x1100 => false,
            <= 0x11FF => true,                    // Hangul Jamo
            >= 0x2E80 and <= 0x2FDF => true,      // CJK and Kangxi radicals
            >= 0x3000 and <= 0x33FF => true,      // CJK symbols, kana, bopomofo, hangul compatibility jamo, strokes, enclosed and compatibility
            >= 0x3400 and <= 0x4DBF => true,      // CJK extension A
            >= 0x4E00 and <= 0x9FFF => true,      // CJK unified ideographs
            >= 0xA960 and <= 0xA97F => true,      // Hangul Jamo extended A
            >= 0xAC00 and <= 0xD7FF => true,      // Hangul syllables and Jamo extended B
            >= 0xF900 and <= 0xFAFF => true,      // CJK compatibility ideographs
            >= 0xFE30 and <= 0xFE4F => true,      // CJK compatibility forms
            >= 0xFF66 and <= 0xFFDC => true,      // Halfwidth katakana and hangul
            >= 0x1B000 and <= 0x1B16F => true,    // Kana supplement and extended
            >= 0x20000 and <= 0x323AF => true,    // CJK extensions B to H and compatibility supplement
            _ => false,
        };
    }

    private readonly record struct Cluster(string Text, Style Style, int Width)
    {
        internal bool IsLineBreak => Text is "\n" or "\r" or "\r\n";
    }

    /// <summary>Measures one grapheme cluster as <see cref="StyledText"/> layout counts it, and segments text lazily.</summary>
    private sealed class ClusterMetrics
    {
        private const int WindowSize = 512;
        private readonly DefaultTextWidthProvider _widths;
        private readonly int _tabWidth;

        internal ClusterMetrics(TextWidthOptions? options)
        {
            if (options is { } o)
            {
                _widths = new DefaultTextWidthProvider(o);
                _tabWidth = Math.Max(0, o.TabWidth);
            }
            else
            {
                _widths = TextCellMetrics.DefaultWidths;
                _tabWidth = TextWidthOptions.Default.TabWidth;
            }
        }

        internal int Measure(string cluster)
        {
            var c = cluster[0];
            if (c == '\t') return _tabWidth;
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return 0;
            return _widths.GetWidth(cluster.AsSpan());
        }

        internal static IReadOnlyList<string> Segment(string text) => GraphemeSegmenter.Segment(text);

        // Segments in windows so truncating a huge string does not segment all of it. A window never ends inside a surrogate pair, and its
        // last cluster is held back until the next window, because it may continue past the window edge.
        internal static IEnumerable<string> SegmentLazily(string text)
        {
            if (text.Length <= WindowSize)
            {
                foreach (var cluster in GraphemeSegmenter.Segment(text)) yield return cluster;
                yield break;
            }
            var position = 0;
            var size = WindowSize;
            while (position < text.Length)
            {
                var length = Math.Min(size, text.Length - position);
                var isLast = position + length >= text.Length;
                if (!isLast && char.IsHighSurrogate(text[position + length - 1])) length++;
                var clusters = GraphemeSegmenter.Segment(text.AsSpan(position, length));
                if (!isLast && clusters.Count <= 1) { size *= 2; continue; }
                var count = isLast ? clusters.Count : clusters.Count - 1;
                for (var i = 0; i < count; i++)
                {
                    yield return clusters[i];
                    position += clusters[i].Length;
                }
                size = WindowSize;
            }
        }
    }
}
