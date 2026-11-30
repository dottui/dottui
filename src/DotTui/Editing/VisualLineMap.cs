// SPDX-License-Identifier: MIT

namespace DotTui.Editing;

/// <summary>How a <see cref="TextArea"/> (and the editor commands that move over its rows) lays a logical line out in a limited width.</summary>
public enum TextWrapMode
{
    /// <summary>Lines are never wrapped: a long line scrolls horizontally and every logical line is one row.</summary>
    None,
    /// <summary>A line breaks after the last space or tab that lets the next word fit (and between any two CJK characters), as pi's editor does; the whitespace stays at the end of the row it
    /// follows. A word wider than the row is cut at a grapheme boundary.</summary>
    Word,
    /// <summary>A line breaks at the grapheme boundary where it runs out of width, whatever the text is.</summary>
    Grapheme,
}

/// <summary>One visual row of a logical line: the UTF-16 span <see cref="Start"/> .. <see cref="End"/> of the line's text, counted from the line's start.</summary>
/// <param name="Line">The zero-based logical line.</param>
/// <param name="Start">Where the row starts within the line.</param>
/// <param name="Length">How many UTF-16 characters the row holds; zero only for an empty line.</param>
internal readonly record struct VisualRow(int Line, int Start, int Length)
{
    internal int End => Start + Length;
}

/// <summary>A logical line with its text and the visual rows it breaks into.</summary>
internal sealed class VisualLine(string text, int start, VisualRow[] rows)
{
    /// <summary>The line's text without its line break.</summary>
    internal string Text { get; } = text;

    /// <summary>The document offset of the line's first character.</summary>
    internal int Start { get; } = start;

    /// <summary>The rows, in order; never empty.</summary>
    internal VisualRow[] Rows { get; } = rows;
}

/// <summary>The mapping between a snapshot's logical lines and the visual rows they wrap into at one width, ported from pi's <c>wordWrapLine</c> and <c>buildVisualLineMap</c>. Lines are wrapped
/// lazily and remembered, so a vertical move or a render only pays for the lines near the caret and the viewport. The map is only valid for the snapshot it was made over (never keep it past the snapshot).
/// With <see cref="TextWrapMode.None"/>, or a width of zero, every line is one row.</summary>
internal sealed class VisualLineMap
{
    private const int TabWidth = 4;
    private readonly TextSnapshot _snapshot;
    private readonly AtomicRangeSet? _atomics;
    private readonly Dictionary<int, VisualLine> _lines = [];
    private int _rowCount = -1;

    internal VisualLineMap(TextSnapshot snapshot, int width, TextWrapMode mode, AtomicRangeSet? atomicRanges = null)
    {
        _snapshot = snapshot;
        Width = width;
        Mode = mode;
        _atomics = atomicRanges;
        IsWrapping = mode != TextWrapMode.None && width > 0;
    }

    internal int Width { get; }

    internal TextWrapMode Mode { get; }

    /// <summary>Whether lines can break into more than one row.</summary>
    internal bool IsWrapping { get; }

    internal int LineCount => _snapshot.Tree.LineCount;

    /// <summary>The total number of rows in the document.</summary>
    internal int RowCount
    {
        get
        {
            if (_rowCount >= 0) return _rowCount;
            if (!IsWrapping) return _rowCount = LineCount;
            var total = 0L;
            for (var line = 0; line < LineCount; line++) total += Line(line).Rows.Length;
            return _rowCount = (int)Math.Min(total, int.MaxValue);
        }
    }

    /// <summary>The line's text, document offset and rows.</summary>
    internal VisualLine Line(int line)
    {
        if (_lines.TryGetValue(line, out var known)) return known;
        var info = _snapshot.GetLine(line);
        var text = info.Text.ToString();
        var start = (int)info.Start;
        var starts = IsWrapping ? RowStarts(text, start) : [0];
        var rows = new VisualRow[starts.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var end = i + 1 < rows.Length ? starts[i + 1] : text.Length;
            rows[i] = new VisualRow(line, starts[i], end - starts[i]);
        }
        return _lines[line] = new VisualLine(text, start, rows);
    }

    /// <summary>The index within the line's rows of the row that holds <paramref name="local"/>: a row owns its start up to, not including, its end, so a caret at a wrap point belongs to the row
    /// after it, and the last row also owns the end of the line (pi's <c>findVisualLineAt</c>).</summary>
    internal int RowIndexAt(int line, int local)
    {
        var rows = Line(line).Rows;
        for (var i = 0; i < rows.Length; i++)
            if (local >= rows[i].Start && (local < rows[i].End || i == rows.Length - 1)) return i;
        return rows.Length - 1;
    }

    /// <summary>The row <paramref name="delta"/> rows after (or, negative, before) a row, stopping at the first and last rows of the document.</summary>
    internal (int Line, int Row) Advance(int line, int row, long delta)
    {
        var last = LineCount - 1;
        if (!IsWrapping) return ((int)Math.Clamp(line + delta, 0, last), 0);
        if (delta >= 0)
        {
            while (true)
            {
                var count = Line(line).Rows.Length;
                if (row + delta < count) return (line, (int)(row + delta));
                delta -= count - row;
                if (line == last) return (line, count - 1);
                line++;
                row = 0;
            }
        }
        delta = -delta;
        while (true)
        {
            if (row >= delta) return (line, (int)(row - delta));
            delta -= row + 1;
            if (line == 0) return (0, 0);
            line--;
            row = Line(line).Rows.Length - 1;
        }
    }

    /// <summary>The row's text.</summary>
    internal static ReadOnlySpan<char> TextOf(VisualLine line, VisualRow row) => line.Text.AsSpan(row.Start, row.Length);

    /// <summary>The furthest display column the caret may take on a row: the end of the text on the last row of a line, and the start of the last grapheme on any other row, because the end of such a
    /// row is the start of the next one.</summary>
    internal static int MaxColumn(VisualLine line, int rowIndex)
    {
        var row = line.Rows[rowIndex];
        var text = TextOf(line, row);
        return TextCellMetrics.ColumnAtOffset(text, rowIndex == line.Rows.Length - 1 ? text.Length : LastGraphemeStart(text));
    }

    /// <summary>The offset within a row, at most <see cref="MaxColumn"/> columns in, nearest column <paramref name="column"/> without passing it.</summary>
    internal static int OffsetAtColumn(VisualLine line, int rowIndex, int column)
    {
        var text = TextOf(line, line.Rows[rowIndex]);
        return TextCellMetrics.OffsetAtColumn(text, Math.Min(column, MaxColumn(line, rowIndex)));
    }

    /// <summary>The largest caret offset within a row: its length on the last row of a line, otherwise the start of its last grapheme.</summary>
    internal static int MaxOffset(VisualLine line, int rowIndex)
    {
        var text = TextOf(line, line.Rows[rowIndex]);
        return rowIndex == line.Rows.Length - 1 ? text.Length : LastGraphemeStart(text);
    }

    private static int LastGraphemeStart(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return 0;
        var start = 0;
        foreach (var grapheme in GraphemeSegmenter.Segment(text))
        {
            if (start + grapheme.Length >= text.Length) return start;
            start += grapheme.Length;
        }
        return start;
    }

    // One unit of a line for wrapping: a grapheme, or an atomic range that wraps as a single unit (a paste marker).
    private readonly struct Segment(int start, int length, int width, bool isSpace, bool isCjk, bool isAtomic, int firstGrapheme, int endGrapheme)
    {
        internal int Start { get; } = start;
        internal int Length { get; } = length;
        // The display width, or -1 for a tab, whose width depends on the column it starts in.
        internal int Width { get; } = width;
        internal bool IsSpace { get; } = isSpace;
        internal bool IsCjk { get; } = isCjk;
        internal bool IsAtomic { get; } = isAtomic;
        internal int FirstGrapheme { get; } = firstGrapheme;
        internal int EndGrapheme { get; } = endGrapheme;

        internal int WidthAt(int column) => Width < 0 ? TabWidth - column % TabWidth : Width;
    }

    // The start offset of every row of a line (the first is always 0): pi's wordWrapLine over grapheme segments, with atomic ranges as single segments.
    private List<int> RowStarts(string text, int lineStart)
    {
        var starts = new List<int> { 0 };
        if (text.Length == 0) return starts;
        var graphemes = GraphemeSegmenter.Segment(text);
        var atomics = AtomicsWithin(lineStart, text.Length);
        var segments = new List<Segment>(graphemes.Count);
        var graphemeWidths = new int[graphemes.Count];
        var offset = 0;
        var nextAtomic = 0;
        for (var g = 0; g < graphemes.Count; g++)
        {
            var grapheme = graphemes[g];
            graphemeWidths[g] = GraphemeWidth(grapheme);
            if (atomics is not null && nextAtomic < atomics.Count && atomics[nextAtomic].Start == offset)
            {
                var end = atomics[nextAtomic++].End;
                var width = 0;
                var first = g;
                var at = offset;
                while (true)
                {
                    width += graphemeWidths[g] < 0 ? TabWidth : graphemeWidths[g];
                    at += graphemes[g].Length;
                    if (at >= end || g + 1 >= graphemes.Count) break;
                    g++;
                    graphemeWidths[g] = GraphemeWidth(graphemes[g]);
                }
                segments.Add(new Segment(offset, at - offset, width, false, false, true, first, g + 1));
                offset = at;
                continue;
            }
            var space = IsWhitespace(grapheme);
            segments.Add(new Segment(offset, grapheme.Length, graphemeWidths[g], space, !space && IsCjkBreak(grapheme), false, g, g + 1));
            offset += grapheme.Length;
        }
        if (Measure(segments, 0, segments.Count) <= Width) return starts;

        var rowStart = 0;
        var column = 0;
        var wrapPoint = -1; // the segment a row could break before
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var width = segment.WidthAt(column);
            if (column + width > Width)
            {
                var fitted = false;
                if (Mode == TextWrapMode.Word && wrapPoint >= 0)
                {
                    // Break at the last wrap point when what follows it, plus this segment, fits in the next row.
                    var carried = Measure(segments, wrapPoint, i);
                    if (carried + segment.WidthAt(carried) <= Width)
                    {
                        rowStart = segments[wrapPoint].Start;
                        starts.Add(rowStart);
                        column = carried;
                        fitted = true;
                    }
                }
                if (!fitted && rowStart < segment.Start)
                {
                    rowStart = segment.Start;
                    starts.Add(rowStart);
                    column = 0;
                }
                wrapPoint = -1;
                width = segment.WidthAt(column);
            }
            if (width > Width)
            {
                // One segment wider than the whole row: an atomic range is cut into rows grapheme by grapheme, anything else sits alone on a row.
                if (segment.IsAtomic && segment.EndGrapheme - segment.FirstGrapheme > 1)
                {
                    var at = segment.Start;
                    var piece = 0;
                    for (var g = segment.FirstGrapheme; g < segment.EndGrapheme; g++)
                    {
                        var graphemeWidth = graphemeWidths[g] < 0 ? TabWidth : graphemeWidths[g];
                        if (piece + graphemeWidth > Width && at > rowStart)
                        {
                            rowStart = at;
                            starts.Add(rowStart);
                            piece = 0;
                        }
                        piece += graphemeWidth;
                        at += graphemes[g].Length;
                    }
                    column = piece;
                }
                else column = width;
                continue;
            }
            column += width;
            if (Mode != TextWrapMode.Word || i + 1 >= segments.Count) continue;
            var next = segments[i + 1];
            if (segment.IsSpace) { if (!next.IsSpace) wrapPoint = i + 1; }
            else if (!next.IsSpace && (segment.IsCjk || next.IsCjk)) wrapPoint = i + 1;
        }
        return starts;
    }

    // The display width the segments from..to-1 take laid out from the start of a row.
    private static int Measure(List<Segment> segments, int from, int to)
    {
        var column = 0;
        for (var i = from; i < to; i++) column += segments[i].WidthAt(column);
        return column;
    }

    // The atomic ranges that lie wholly inside the line, as offsets within it.
    private List<(int Start, int End)>? AtomicsWithin(int lineStart, int length)
    {
        if (_atomics is null || _atomics.Count == 0) return null;
        var ranges = _atomics.Ranges;
        int low = 0, high = ranges.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (ranges[mid].Range.End.Offset <= lineStart) low = mid + 1; else high = mid;
        }
        List<(int, int)>? within = null;
        for (var i = low; i < ranges.Count && ranges[i].Range.Start.Offset < lineStart + length; i++)
        {
            var range = ranges[i].Range;
            if (range.Start.Offset >= lineStart && range.End.Offset <= lineStart + length && range.Length > 0)
                (within ??= []).Add((range.Start.Offset - lineStart, range.End.Offset - lineStart));
        }
        return within;
    }

    // -1 for a tab, 0 for a carriage return, otherwise the grapheme's display width.
    private static int GraphemeWidth(string grapheme)
    {
        if (grapheme == "\t") return -1;
        if (grapheme == "\r") return 0;
        return TextCellMetrics.DefaultWidths.GetWidth(grapheme.AsSpan());
    }

    // JavaScript's \s: pi's isWhitespaceChar.
    private static bool IsWhitespace(string grapheme)
    {
        foreach (var c in grapheme) if (char.IsWhiteSpace(c) || c == '\uFEFF') return true;
        return false;
    }

    // pi's cjkBreakRegex: Han, Hiragana, Katakana, Hangul and Bopomofo (with the punctuation and marks those scripts share), which may break between any two characters.
    private static bool IsCjkBreak(string grapheme)
    {
        var value = char.ConvertToUtf32(grapheme, 0);
        return value is >= 0x1100 and <= 0x11FF or >= 0x2E80 and <= 0x2FDF or >= 0x3001 and <= 0x3003 or 0x3005 or 0x3006 or 0x3007 or >= 0x3008 and <= 0x3011
            or >= 0x3013 and <= 0x301F or >= 0x3021 and <= 0x302D or 0x3030 or >= 0x3031 and <= 0x3037 or >= 0x3038 and <= 0x303F or >= 0x3041 and <= 0x3096
            or >= 0x3099 and <= 0x30FF or >= 0x3100 and <= 0x318F or >= 0x31A0 and <= 0x31BF or >= 0x31F0 and <= 0x31FF or >= 0x32D0 and <= 0x32FE
            or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or >= 0xF900 and <= 0xFAFF
            or >= 0xFF61 and <= 0xFFDC or >= 0x1B000 and <= 0x1B16F or >= 0x20000 and <= 0x323AF;
    }
}
