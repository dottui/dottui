// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Unicode;
using DotTui.Editing;

namespace DotTui;

/// <summary>How bidirectional (mixed left-to-right and right-to-left) text reaches the terminal.</summary>
public enum BidiMode
{
    /// <summary>Default. Text is written in logical order and the terminal does any reordering itself.</summary>
    Logical,
    /// <summary>For terminals that do not reorder: DotTui applies UAX #9 reordering and mirroring itself and
    /// maps carets between logical positions and visual caret stops.</summary>
    Visual,
}

/// <summary>The paragraph direction used to resolve a <see cref="BidiLine"/>.</summary>
public enum BidiDirection
{
    /// <summary>Taken from the first strong character (UAX #9 rules P2-P3), left-to-right when there is none.</summary>
    Auto,
    /// <summary>A left-to-right paragraph.</summary>
    LeftToRight,
    /// <summary>A right-to-left paragraph.</summary>
    RightToLeft,
}

/// <summary>One grapheme cluster of a <see cref="BidiLine"/>, as displayed.</summary>
/// <param name="Range">The cluster's logical UTF-16 range in <see cref="BidiLine.Text"/>.</param>
/// <param name="Level">The resolved embedding level; odd levels are right-to-left.</param>
/// <param name="Display">The text to draw: mirrored at right-to-left levels in <see cref="BidiMode.Visual"/>, and
/// empty for directional formatting characters that visual reordering has already applied.</param>
/// <param name="Width">The display width of <paramref name="Display"/>, in columns.</param>
public readonly record struct BidiCluster(TextRange Range, int Level, string Display, int Width)
{
    /// <summary>Whether the cluster runs right-to-left (its level is odd).</summary>
    public bool IsRightToLeft => (Level & 1) == 1;
}

/// <summary>A single line of text laid out for display under a <see cref="BidiMode"/>, with caret mapping between
/// logical positions and visual caret stops. Stop <c>s</c> is the gap before visual cluster <c>s</c>, so a line
/// of <c>n</c> clusters has stops <c>0..n</c>. Selection and edits always use logical positions.</summary>
public sealed class BidiLine
{
    private readonly BidiCluster[] _logical;
    private readonly BidiCluster[] _visual;
    private readonly int[] _visualIndexOfLogical;
    private readonly int[] _logicalStarts;
    private readonly int[] _columns;

    private BidiLine(string text, BidiMode mode, int paragraphLevel, BidiCluster[] logical, int[] visualOrder)
    {
        Text = text;
        Mode = mode;
        ParagraphLevel = paragraphLevel;
        _logical = logical;
        _visual = new BidiCluster[logical.Length];
        _visualIndexOfLogical = new int[logical.Length];
        for (var v = 0; v < visualOrder.Length; v++)
        {
            _visual[v] = logical[visualOrder[v]];
            _visualIndexOfLogical[visualOrder[v]] = v;
        }
        _logicalStarts = [.. logical.Select(c => c.Range.Start.Offset)];
        _columns = new int[_visual.Length + 1];
        var display = new StringBuilder(text.Length);
        for (var v = 0; v < _visual.Length; v++)
        {
            _columns[v + 1] = _columns[v] + _visual[v].Width;
            display.Append(_visual[v].Display);
        }
        VisualText = display.ToString();
    }

    /// <summary>The line's logical text.</summary>
    public string Text { get; }
    /// <summary>The mode the line was laid out under.</summary>
    public BidiMode Mode { get; }
    /// <summary>The resolved paragraph level: 0 for left-to-right, 1 for right-to-left. Always 0 in <see cref="BidiMode.Logical"/>.</summary>
    public int ParagraphLevel { get; }
    /// <summary>The line's grapheme clusters in visual (left-to-right on screen) order.</summary>
    public IReadOnlyList<BidiCluster> VisualClusters => _visual;
    /// <summary>The text to write to the terminal, left to right: the concatenated <see cref="BidiCluster.Display"/> values.</summary>
    public string VisualText { get; }
    /// <summary>The line's display width in columns.</summary>
    public int Width => _columns[^1];
    /// <summary>The number of visual caret stops, one more than the cluster count.</summary>
    public int StopCount => _columns.Length;

    /// <summary>Lays out one line of <paramref name="text"/>.</summary>
    /// <param name="text">A single line; it must not contain CR or LF.</param>
    /// <param name="mode">Whether DotTui reorders the line (<see cref="BidiMode.Visual"/>) or leaves it to the terminal.</param>
    /// <param name="direction">The paragraph direction; ignored in <see cref="BidiMode.Logical"/>.</param>
    /// <param name="widths">Measures each cluster; a <see cref="DefaultTextWidthProvider"/> by default.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains a line break.</exception>
    public static BidiLine Create(string text, BidiMode mode = BidiMode.Logical, BidiDirection direction = BidiDirection.Auto, ITextWidthProvider? widths = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.AsSpan().IndexOfAny('\r', '\n') >= 0) throw new ArgumentException("A BidiLine holds a single line; split text on line breaks first.", nameof(text));
        widths ??= new DefaultTextWidthProvider(TextWidthOptions.Default);

        var codepoints = new List<int>(text.Length);
        var runeOffsets = new List<int>(text.Length);
        var offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            codepoints.Add(rune.Value);
            runeOffsets.Add(offset);
            offset += rune.Utf16SequenceLength;
        }

        var visual = mode == BidiMode.Visual;
        var paragraphLevel = 0;
        var runeLevels = new byte[codepoints.Count];
        if (visual)
        {
            var requested = direction switch { BidiDirection.LeftToRight => 0, BidiDirection.RightToLeft => 1, _ => -1 };
            var resolution = BidiAlgorithm.Resolve(codepoints.ToArray(), requested);
            paragraphLevel = resolution.ParagraphLevel;
            // Units X9 removed carry no level of their own; they travel with the preceding unit.
            var previous = resolution.ParagraphLevel;
            for (var i = 0; i < runeLevels.Length; i++)
                runeLevels[i] = previous = resolution.Levels[i] == BidiAlgorithm.RemovedLevel ? previous : resolution.Levels[i];
        }

        var clusters = new List<BidiCluster>();
        var nextRune = 0;
        var start = 0;
        foreach (var cluster in GraphemeSegmenter.Segment(text))
        {
            var end = start + cluster.Length;
            var firstRune = nextRune;
            while (nextRune < runeOffsets.Count && runeOffsets[nextRune] < end) nextRune++;
            var level = runeLevels.Length == 0 ? 0 : runeLevels[firstRune];
            var display = cluster;
            if (visual)
            {
                if (IsDirectionalFormatting(codepoints, firstRune, nextRune)) display = "";
                else if ((level & 1) == 1) display = Mirror(cluster);
            }
            var width = display.Length == 0 ? 0 : widths.GetWidth(display.AsSpan());
            clusters.Add(new BidiCluster(TextRange.FromOffsets(start, end), level, display, width));
            start = end;
        }

        var levels = clusters.Select(c => (byte)c.Level).ToArray();
        var order = visual ? BidiAlgorithm.VisualOrder(levels, (byte)paragraphLevel) : [.. Enumerable.Range(0, clusters.Count)];
        return new BidiLine(text, mode, paragraphLevel, [.. clusters], order);
    }

    // Explicit embeddings/overrides/isolates and the LRM/RLM/ALM marks: their effect is in the resolved levels,
    // so a terminal that does not reorder should not also receive them.
    private static bool IsDirectionalFormatting(List<int> codepoints, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            var cp = codepoints[i];
            var formatting = cp is 0x200E or 0x200F or 0x061C
                || UnicodeTables.ClassifyBidi(cp) is BidiClass.LRE or BidiClass.RLE or BidiClass.LRO or BidiClass.RLO or BidiClass.PDF
                    or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI;
            if (!formatting) return false;
        }
        return to > from;
    }

    // L4: a right-to-left character with a Bidi_Mirroring_Glyph is drawn as that glyph.
    private static string Mirror(string cluster)
    {
        StringBuilder? mirrored = null;
        var index = 0;
        foreach (var r in cluster.EnumerateRunes())
        {
            var glyph = UnicodeTables.MirrorGlyph(r.Value);
            if (glyph >= 0)
            {
                mirrored ??= new StringBuilder(cluster, 0, index, cluster.Length);
                mirrored.Append(char.ConvertFromUtf32(glyph));
            }
            else mirrored?.Append(r.ToString());
            index += r.Utf16SequenceLength;
        }
        return mirrored?.ToString() ?? cluster;
    }

    /// <summary>The visual caret stop for <paramref name="caret"/>. A Downstream caret binds to the cluster that starts
    /// at its position, an Upstream caret to the cluster that ends there, so at a direction boundary the affinity
    /// chooses which adjacent visual run the caret is drawn against.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside the text or not a cluster boundary.</exception>
    public int GetVisualStop(TextCaret caret)
    {
        var offset = caret.Position.Offset;
        if (_logical.Length == 0)
            return offset == 0 ? 0 : throw new ArgumentOutOfRangeException(nameof(caret), "The caret is outside the line.");
        var startsAt = offset == Text.Length ? _logical.Length : Array.BinarySearch(_logicalStarts, offset);
        if (offset < 0 || offset > Text.Length || startsAt < 0)
            throw new ArgumentOutOfRangeException(nameof(caret), "The caret must sit on a grapheme cluster boundary within the line.");
        var downstream = offset == 0 || (offset < Text.Length && caret.Affinity == CaretAffinity.Downstream);
        if (downstream)
        {
            var v = _visualIndexOfLogical[startsAt];
            return _logical[startsAt].IsRightToLeft ? v + 1 : v;
        }
        var before = startsAt - 1;
        var u = _visualIndexOfLogical[before];
        return _logical[before].IsRightToLeft ? u : u + 1;
    }

    /// <summary>The logical caret drawn at <paramref name="visualStop"/>. Maps back to the same stop exactly; a
    /// Downstream caret is preferred when either adjacent cluster yields one.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="visualStop"/> is outside <c>0..StopCount-1</c>.</exception>
    public TextCaret GetLogicalCaret(int visualStop)
    {
        if (visualStop < 0 || visualStop >= StopCount) throw new ArgumentOutOfRangeException(nameof(visualStop));
        if (_visual.Length == 0) return new TextCaret(new TextPosition(0), CaretAffinity.Downstream);
        TextCaret? left = null, right = null;
        if (visualStop > 0)
        {
            var c = _visual[visualStop - 1];
            left = c.IsRightToLeft ? new TextCaret(c.Range.Start, CaretAffinity.Downstream) : new TextCaret(c.Range.End, CaretAffinity.Upstream);
        }
        if (visualStop < _visual.Length)
        {
            var c = _visual[visualStop];
            right = c.IsRightToLeft ? new TextCaret(c.Range.End, CaretAffinity.Upstream) : new TextCaret(c.Range.Start, CaretAffinity.Downstream);
        }
        if (right is { Affinity: CaretAffinity.Downstream } r) return r;
        if (left is { Affinity: CaretAffinity.Downstream } l) return l;
        return left ?? right!.Value;
    }

    /// <summary>Moves <paramref name="caret"/> by <paramref name="stops"/> visual caret stops (negative is leftward),
    /// clamped to the line: the behaviour of the Left/Right arrow keys in visual mode.</summary>
    public TextCaret MoveVisually(TextCaret caret, int stops) =>
        GetLogicalCaret(Math.Clamp(GetVisualStop(caret) + stops, 0, StopCount - 1));

    /// <summary>The screen column, from the line's left edge, of <paramref name="visualStop"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="visualStop"/> is outside <c>0..StopCount-1</c>.</exception>
    public int GetColumn(int visualStop) =>
        visualStop >= 0 && visualStop < StopCount ? _columns[visualStop] : throw new ArgumentOutOfRangeException(nameof(visualStop));

    /// <summary>Hit-testing: the rightmost visual stop at or left of <paramref name="column"/>, clamped to the line.</summary>
    public int GetVisualStopAtColumn(int column)
    {
        if (column <= 0) return 0;
        var stop = Array.BinarySearch(_columns, column);
        if (stop < 0) return ~stop - 1;
        while (stop + 1 < _columns.Length && _columns[stop + 1] == column) stop++;
        return stop;
    }
}
