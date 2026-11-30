// SPDX-License-Identifier: MIT

namespace DotTui.Editing;

/// <summary>A span of an <see cref="EditorState"/>'s text that the editor treats as one unit, such as a paste marker: the caret never rests inside it, a delete next to
/// it removes all of it, and an edit that touches its interior stops it being atomic. Create one with <see cref="AtomicRangeSet.Add"/>.</summary>
public sealed class AtomicRange
{
    internal AtomicRange(TextRange range, object? tag)
    {
        Range = range;
        Tag = tag;
    }

    /// <summary>The span the range covers now. It moves with edits made before it and is stale once <see cref="IsActive"/> is false.</summary>
    public TextRange Range { get; internal set; }

    /// <summary>The value given to <see cref="AtomicRangeSet.Add"/>; the editor never reads it.</summary>
    public object? Tag { get; }

    /// <summary>Whether the range is in its <see cref="AtomicRangeSet"/>. An edit that touches its interior, or <see cref="AtomicRangeSet.Remove"/>, clears it;
    /// undoing the edit that cleared it sets it again.</summary>
    public bool IsActive { get; internal set; } = true;
}

// A range an edit took out of the set, with the span it covered just before that edit, so undoing the edit can put it back.
internal readonly record struct AtomicRemoval(AtomicRange Range, TextRange Before);

/// <summary>The <see cref="AtomicRange"/>s of one <see cref="EditorState"/>, kept in document order and never overlapping. The editor keeps them in step with
/// every edit made through <see cref="EditorState.Apply"/>:
/// <list type="bullet">
/// <item>An edit before a range, or one that ends where it starts, moves it; an edit that starts where it ends leaves it alone.</item>
/// <item>An edit that touches its interior (inserting inside it, or deleting or replacing part of it) removes it from the set; the surrounding text stays.</item>
/// <item>Left, Right, the word moves, Home and End, and the vertical moves never leave the caret inside a range: a move that would land inside goes to the far edge,
/// in the direction of travel (the start edge for the vertical moves, as in pi).</item>
/// <item>A delete or kill that would cut a range in two takes all of it. Undo puts back the ranges an edit removed, and redo removes them again.</item>
/// </list>
/// Edits made to <see cref="EditorState.Document"/> directly are not tracked.</summary>
public sealed class AtomicRangeSet
{
    private readonly TextDocument _document;
    private readonly List<AtomicRange> _ranges = [];

    internal AtomicRangeSet(TextDocument document) => _document = document;

    /// <summary>The active ranges in document order. The list is live: it changes as edits happen, so copy it before editing while enumerating.</summary>
    public IReadOnlyList<AtomicRange> Ranges => _ranges;

    internal int Count => _ranges.Count;

    /// <summary>Makes <paramref name="range"/> atomic.</summary>
    /// <param name="range">The span, which must be inside the document, aligned to grapheme boundaries, not empty and not overlapping an existing range (touching one is fine).</param>
    /// <param name="tag">Any value the application wants back from <see cref="AtomicRange.Tag"/>, for example the pasted text a marker stands for.</param>
    /// <returns>The new range.</returns>
    /// <exception cref="ArgumentException"><paramref name="range"/> breaks one of the rules above.</exception>
    public AtomicRange Add(TextRange range, object? tag = null)
    {
        if (range.Length == 0) throw new ArgumentException("An atomic range must not be empty.", nameof(range));
        if (range.End.Offset > _document.Length) throw new ArgumentException("The atomic range extends past the end of the document.", nameof(range));
        if (!_document.IsBoundary(range.Start.Offset) || !_document.IsBoundary(range.End.Offset)) throw new ArgumentException("The atomic range must start and end on grapheme boundaries.", nameof(range));
        var index = FirstEndingAfter(range.Start.Offset);
        if (index < _ranges.Count && _ranges[index].Range.Start.Offset < range.End.Offset) throw new ArgumentException("The atomic range overlaps an existing one.", nameof(range));
        var atomic = new AtomicRange(range, tag);
        _ranges.Insert(index, atomic);
        return atomic;
    }

    /// <summary>Stops <paramref name="range"/> being atomic; its text stays.</summary>
    /// <param name="range">A range returned by <see cref="Add"/>.</param>
    /// <returns>True if it was in the set.</returns>
    public bool Remove(AtomicRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!_ranges.Remove(range)) return false;
        range.IsActive = false;
        return true;
    }

    // The index of the first range that ends after offset (the ranges do not overlap, so their ends are in order too).
    private int FirstEndingAfter(int offset)
    {
        int low = 0, high = _ranges.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (_ranges[mid].Range.End.Offset <= offset) low = mid + 1; else high = mid;
        }
        return low;
    }

    // Moves an offset that lies strictly inside a range to the range's edge: its end when moving toward the end of the document, otherwise its start.
    internal int Snap(int offset, bool towardEnd)
    {
        if (_ranges.Count == 0) return offset;
        var index = FirstEndingAfter(offset);
        if (index >= _ranges.Count || _ranges[index].Range.Start.Offset >= offset) return offset;
        var range = _ranges[index].Range;
        return towardEnd ? range.End.Offset : range.Start.Offset;
    }

    // Widens a range to take in every atomic range that either of its ends cuts.
    internal TextRange Expand(TextRange range)
    {
        var start = Snap(range.Start.Offset, towardEnd: false);
        var end = Snap(range.End.Offset, towardEnd: true);
        return start == range.Start.Offset && end == range.End.Offset ? range : TextRange.FromOffsets(start, end);
    }

    // Updates the ranges for an edit that replaced removedLength characters at offset with insertedLength characters; returns the ranges it removed.
    internal AtomicRemoval[]? ApplyEdit(int offset, int removedLength, int insertedLength)
    {
        if (_ranges.Count == 0) return null;
        var end = offset + removedLength;
        var delta = insertedLength - removedLength;
        List<AtomicRemoval>? removed = null;
        for (var i = 0; i < _ranges.Count;)
        {
            var range = _ranges[i];
            var start = range.Range.Start.Offset;
            var stop = range.Range.End.Offset;
            if (offset >= stop) { i++; continue; }
            if (end <= start)
            {
                if (delta != 0) range.Range = TextRange.FromOffsets(start + delta, stop + delta);
                i++;
                continue;
            }
            range.IsActive = false;
            (removed ??= []).Add(new AtomicRemoval(range, TextRange.FromOffsets(start, stop)));
            _ranges.RemoveAt(i);
        }
        return removed?.ToArray();
    }

    // Puts ranges an undone or redone edit had removed back where they were. One that would overlap a range added since is left out.
    internal void Restore(AtomicRemoval[]? removals)
    {
        if (removals is null) return;
        foreach (var removal in removals)
        {
            var before = removal.Before;
            if (before.End.Offset > _document.Length) continue;
            var index = FirstEndingAfter(before.Start.Offset);
            if (index < _ranges.Count && _ranges[index].Range.Start.Offset < before.End.Offset) continue;
            removal.Range.Range = before;
            removal.Range.IsActive = true;
            _ranges.Insert(index, removal.Range);
        }
    }
}
