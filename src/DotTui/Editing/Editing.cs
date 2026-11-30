// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DotTui.Widgets;
using DotTui.Styling;
using DotTui.Input;
namespace DotTui.Editing;

/// <summary>A UTF-16 code-unit offset into a document or snapshot's text.</summary>
/// <param name="Offset">The zero-based UTF-16 code-unit offset from the start of the text.</param>
public readonly record struct TextPosition(int Offset) : IComparable<TextPosition>
{
    /// <summary>Compares two positions by their underlying <see cref="Offset"/>.</summary>
    /// <param name="other">The position to compare against.</param>
    /// <returns>A negative, zero, or positive value indicating relative order, per <see cref="IComparable{T}"/>.</returns>
    public int CompareTo(TextPosition other) => Offset.CompareTo(other.Offset);
}
/// <summary>A half-open span of text between a start and end <see cref="TextPosition"/>.</summary>
public readonly record struct TextRange
{
    /// <summary>The inclusive start of the range.</summary>
    public TextPosition Start { get; }
    /// <summary>The exclusive end of the range.</summary>
    public TextPosition End { get; }
    /// <summary>Creates a range from <paramref name="start"/> to <paramref name="end"/>.</summary>
    /// <param name="start">The inclusive start position.</param>
    /// <param name="end">The exclusive end position, which must not precede <paramref name="start"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative, or <paramref name="end"/> precedes <paramref name="start"/>.</exception>
    public TextRange(TextPosition start, TextPosition end) { if (start.Offset < 0 || end.Offset < start.Offset) throw new ArgumentOutOfRangeException(); Start = start; End = end; }
    /// <summary>The number of UTF-16 code units spanned by the range.</summary>
    public int Length => End.Offset - Start.Offset;
    /// <summary>Creates a range from raw start/end offsets.</summary>
    /// <param name="start">The inclusive start offset.</param>
    /// <param name="end">The exclusive end offset.</param>
    /// <returns>The constructed range.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative, or <paramref name="end"/> precedes <paramref name="start"/>.</exception>
    public static TextRange FromOffsets(int start, int end) => new(new(start), new(end));
}
/// <summary>Which side of a position a caret binds to, disambiguating a position that sits at a
/// line-wrap or grapheme boundary.</summary>
public enum CaretAffinity
{
    /// <summary>The caret associates with the character before the position.</summary>
    Upstream,
    /// <summary>The caret associates with the character after the position.</summary>
    Downstream
}
/// <summary>A caret: a position plus which side of it the caret binds to for rendering and navigation.</summary>
/// <param name="Position">The zero-width offset the caret sits at.</param>
/// <param name="Affinity">Which adjacent character the caret associates with.</param>
public readonly record struct TextCaret(TextPosition Position, CaretAffinity Affinity = CaretAffinity.Downstream);
/// <summary>A single text replacement: replace <see cref="Range"/> with <see cref="Replacement"/>. An
/// empty range is a pure insertion; an empty replacement is a pure deletion.</summary>
/// <param name="Range">The span of existing text being replaced.</param>
/// <param name="Replacement">The text to insert in place of <see cref="Range"/>.</param>
public readonly record struct TextEdit(TextRange Range, string Replacement)
{
    /// <summary>Creates an edit whose replacement text is copied from <paramref name="replacement"/>.</summary>
    /// <param name="range">The span of existing text being replaced.</param>
    /// <param name="replacement">The text to insert, copied into an owned string.</param>
    public TextEdit(TextRange range, ReadOnlySpan<char> replacement) : this(range, replacement.ToString()) { }
}
/// <summary>One line's location within its document/snapshot, plus (when leased from a
/// <see cref="TextSnapshot"/>) its materialized text.</summary>
/// <param name="Number">The zero-based line number.</param>
/// <param name="Start">The line's start offset within the document.</param>
/// <param name="Length">The line's length in UTF-16 code units, excluding any terminating newline.</param>
/// <param name="HasTerminatingNewline">Whether the line ends with a newline sequence (false only for a
/// final line that doesn't end in one).</param>
public readonly record struct TextLine(int Number, long Start, int Length, bool HasTerminatingNewline)
{
    private readonly string? _value; internal TextLine(int number, long start, int length, bool newline, string value) : this(number, start, length, newline) => _value = value;
    /// <summary>The line's existing materialized text.</summary>
    /// <exception cref="ArgumentException">This line has no backing text.</exception>
    internal ReadOnlySpan<char> Text => _value is null ? throw new ArgumentException() : _value.AsSpan();
    /// <summary>Copies this line's text into <paramref name="destination"/>. Only valid on a line
    /// obtained from <see cref="TextSnapshot.GetLine"/> or <see cref="TextDocument.GetLine"/>.</summary>
    /// <param name="destination">The buffer to receive the line's text; must be at least <see cref="Length"/> long.</param>
    /// <exception cref="ArgumentException">This line has no backing text, or <paramref name="destination"/> is shorter than <see cref="Length"/>.</exception>
    public void CopyTo(Span<char> destination) { if (_value is null || destination.Length < _value.Length) throw new ArgumentException(); _value.AsSpan().CopyTo(destination); }
}
/// <summary>Parameters for a <see cref="TextSnapshot.Search"/> call.</summary>
/// <param name="Pattern">The literal text or (when <see cref="Regex"/> is true) regular expression pattern to search for.</param>
/// <param name="Regex">Whether <see cref="Pattern"/> is a .NET regular expression rather than literal text.</param>
/// <param name="CaseSensitive">Whether matching is case-sensitive; matching ignores case by default.</param>
/// <param name="WholeWord">Whether a match must be bounded by non-word characters on both sides.</param>
/// <param name="Timeout">The maximum time to spend searching before returning a timeout <see cref="SearchError"/>; a default value is treated as 100ms.</param>
public readonly record struct SearchQuery(string Pattern, bool Regex = false, bool CaseSensitive = false, bool WholeWord = false, TimeSpan Timeout = default);
/// <summary>One match produced by <see cref="TextSnapshot.Search"/>.</summary>
/// <param name="Range">The matched span within the snapshot.</param>
public readonly record struct SearchMatch(TextRange Range);
/// <summary>A typed search failure (currently only regex timeouts), returned alongside any matches
/// found before the failure.</summary>
/// <param name="Code">A short machine-readable failure code (e.g. "timeout").</param>
/// <param name="Message">A human-readable description of the failure.</param>
/// <param name="Elapsed">How long the search ran before failing.</param>
public readonly record struct SearchError(string Code, string Message, TimeSpan Elapsed);
/// <summary>The outcome of a <see cref="TextSnapshot.Search"/> call: zero or more matches, plus an
/// optional <see cref="SearchError"/> when the search failed partway through.</summary>
public sealed class SearchResults
{
    /// <summary>The matches found before <see cref="Error"/> (if any) occurred.</summary>
    public IReadOnlyList<SearchMatch> Matches { get; }
    /// <summary>The failure that ended the search early, or null if the search completed normally.</summary>
    public SearchError? Error { get; }
    /// <summary>Creates a search result.</summary>
    /// <param name="matches">The matches found.</param>
    /// <param name="error">The failure that ended the search, if any.</param>
    public SearchResults(IReadOnlyList<SearchMatch> matches, SearchError? error = null) { Matches = matches; Error = error; }
}
/// <summary>Owns a document's persistent-tree text storage. Every mutation is versioned and validated
/// against the current grapheme boundaries before it is applied; readers observe a consistent view via
/// <see cref="Snapshot"/> rather than by reading the document directly while it mutates.</summary>
public sealed class TextDocument : IDisposable
{
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    // Live snapshot registrations, held weakly: a snapshot's own root reference is what keeps its segments
    // alive, so the document never pins superseded segments, even for a snapshot dropped without Dispose.
    private readonly HashSet<WeakReference<TextSnapshot>> _snapshots = [];
    private readonly object _snapshotSync = new();
    private int _snapshotPruneAt = MinSnapshotPruneAt;
    private const int MinSnapshotPruneAt = 64;
    private PieceTree _tree;
    private bool _disposed;
    private long _version;
    // Bytes of every segment allocated since the last compaction, maintained per edit so the
    // auto-compaction check never walks the tree; an upper bound on the bytes the tree still references.
    private long _segmentBytes;
    /// <summary>Creates a document seeded with <paramref name="text"/>.</summary>
    /// <param name="text">The initial text content; empty by default.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public TextDocument(string text = "")
    {
        _tree = PieceTree.FromText(text ?? throw new ArgumentNullException(nameof(text)));
        _segmentBytes = (long)text.Length * sizeof(char);
    }
    /// <summary>The document's current edit version, incremented by every successful <see cref="Replace"/>
    /// or <see cref="ApplyEdits"/> call; pass this back as <c>expectedVersion</c> to detect concurrent edits.</summary>
    public long Version => _version;
    /// <summary>The document's current length in UTF-16 code units.</summary>
    public int Length => _tree.Length;
    /// <summary>The document's current number of lines.</summary>
    public int LineCount => _tree.LineCount;

    /// <summary>Diagnostic: bytes of segments the current tree no longer references but a live snapshot
    /// still does. Computed on demand by walking live snapshots, never maintained on the edit path.</summary>
    internal long RetainedSegmentBytes
    {
        get
        {
            var held = new HashSet<PieceTree.Buffer>();
            lock (_snapshotSync)
            {
                _snapshots.RemoveWhere(registration => !registration.TryGetTarget(out _));
                foreach (var registration in _snapshots)
                    if (registration.TryGetTarget(out var snapshot)) held.UnionWith(snapshot.Tree.DistinctBuffers());
            }
            held.ExceptWith(_tree.DistinctBuffers());
            var total = 0L;
            foreach (var buffer in held) total += buffer.SizeBytes;
            return total;
        }
    }

    /// <summary>Diagnostic: raw registration count, including not-yet-pruned registrations of collected snapshots.</summary>
    internal int SnapshotRegistrationCount { get { lock (_snapshotSync) return _snapshots.Count; } }

    /// <summary>Diagnostic: snapshots taken from this document that are neither disposed nor collected.</summary>
    internal int LiveLeaseCount
    {
        get
        {
            lock (_snapshotSync)
            {
                _snapshots.RemoveWhere(registration => !registration.TryGetTarget(out _));
                return _snapshots.Count;
            }
        }
    }
    /// <summary>Leases an immutable view of the document's text at its current version. The tree segments
    /// it references are retained until the snapshot is disposed, even if the document is edited afterward.</summary>
    /// <returns>A snapshot that must be disposed when no longer needed.</returns>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    public TextSnapshot Snapshot() { ThrowIfDisposed(); return new TextSnapshot(this, _tree, _version); }
    /// <summary>Reads a single line via a short-lived snapshot.</summary>
    /// <param name="line">The zero-based line number.</param>
    /// <returns>The requested line, including its materialized text.</returns>
    public TextLine GetLine(int line) { using var s = Snapshot(); return s.GetLine(line); }
    /// <summary>Replaces <paramref name="range"/> with <paramref name="text"/>; equivalent to a
    /// single-edit <see cref="ApplyEdits"/> call.</summary>
    /// <param name="range">The span of existing text to replace.</param>
    /// <param name="text">The replacement text.</param>
    /// <param name="expectedVersion">The version the caller last observed; must match <see cref="Version"/> or the call is rejected.</param>
    /// <returns>The document's new version after the edit.</returns>
    /// <exception cref="DocumentVersionMismatchException"><paramref name="expectedVersion"/> does not match <see cref="Version"/>.</exception>
    /// <exception cref="EditValidationException">The edit is out of bounds or not aligned to a grapheme boundary.</exception>
    public long Replace(TextRange range, ReadOnlySpan<char> text, long expectedVersion) { ApplyEdits([new TextEdit(range, text)], expectedVersion); return _version; }
    /// <summary>Validates then applies <paramref name="edits"/> as a single version bump. Edits are
    /// applied in reverse order internally, but callers must still supply them sorted ascending by start
    /// offset with no overlaps.</summary>
    /// <param name="edits">The edits to apply, sorted ascending by <see cref="TextRange.Start"/> with no overlapping ranges.</param>
    /// <param name="expectedVersion">The version the caller last observed; must match <see cref="Version"/> or the call is rejected.</param>
    /// <returns>The document's new version after the edits are applied.</returns>
    /// <exception cref="DocumentVersionMismatchException"><paramref name="expectedVersion"/> does not match <see cref="Version"/>.</exception>
    /// <exception cref="EditValidationException">An edit is out of order, out of bounds, or not grapheme-aligned.</exception>
    public long ApplyEdits(ReadOnlySpan<TextEdit> edits, long expectedVersion)
    {
        ThrowIfDisposed();
        if (_version != expectedVersion) throw new DocumentVersionMismatchException(expectedVersion, _version);
        Validate(edits);
        var tree = _tree;
        var deletedAnything = false;
        for (var i = edits.Length - 1; i >= 0; i--)
        {
            var edit = edits[i];
            if (edit.Range.Length > 0) deletedAnything = true;
            _segmentBytes += (long)edit.Replacement.Length * sizeof(char);
            tree = tree.Delete(edit.Range.Start.Offset, edit.Range.Length).Insert(edit.Range.Start.Offset, edit.Replacement);
        }
        _tree = tree;
        _version++;
        if (deletedAnything) MaybeAutoCompact();
        return _version;
    }
    /// <summary>Compacts live text into fresh bounded segments. Existing snapshots remain valid and
    /// the document version is unchanged. Must run on the thread that constructed this document.</summary>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Called from a different thread.</exception>
    public void Compact()
    {
        ThrowIfDisposed();
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("TextDocument.Compact() must run on the thread that constructed the document.");
        CompactCore();
    }

    private void CompactCore()
    {
        _tree = _tree.Compact();
        _segmentBytes = (long)_tree.Length * sizeof(char);
    }

    private void MaybeAutoCompact()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId) return;
        var liveBytes = (long)_tree.Length * sizeof(char);
        var deadBytes = _segmentBytes - liveBytes;
        if (deadBytes > Math.Max(1L * 1024 * 1024, liveBytes)) CompactCore();
    }
    internal string GetText() { ThrowIfDisposed(); return _tree.Materialize(); }
    /// <summary>Replays an undo transaction's inverse (<paramref name="undo"/> true) or the transaction
    /// itself as one version bump. History edits restore states the document already held, so they skip
    /// grapheme validation (an undo may legitimately split a cluster that only formed after the edit),
    /// and the new tree is committed only once every edit has applied.</summary>
    internal void ApplyHistory(IReadOnlyList<TextEditRecord> edits, bool undo)
    {
        ThrowIfDisposed();
        var tree = _tree;
        var deletedAnything = false;
        for (var n = 0; n < edits.Count; n++)
        {
            var edit = edits[undo ? edits.Count - 1 - n : n];
            var (remove, insert) = undo ? (edit.Inserted, edit.Removed) : (edit.Removed, edit.Inserted);
            if (edit.Offset < 0 || edit.Offset + remove.Length > tree.Length)
                throw new InvalidOperationException("Undo history no longer matches the document.");
            if (remove.Length > 0) deletedAnything = true;
            _segmentBytes += (long)insert.Length * sizeof(char);
            tree = tree.Delete(edit.Offset, remove.Length).Insert(edit.Offset, insert);
        }
        _tree = tree;
        _version++;
        if (deletedAnything) MaybeAutoCompact();
    }
    private void Validate(ReadOnlySpan<TextEdit> edits) { var prior = -1; for (var i = 0; i < edits.Length; i++) { var e = edits[i]; if (e.Range.End.Offset > _tree.Length || e.Range.Start.Offset < prior || !IsBoundary(e.Range.Start.Offset) || !IsBoundary(e.Range.End.Offset)) throw new EditValidationException(i, e.Range, "Edits must be sorted, in bounds and grapheme aligned."); prior = e.Range.End.Offset; } }
    internal bool IsBoundary(int offset) => _tree.IsGraphemeBoundary(offset);
    internal WeakReference<TextSnapshot> RegisterSnapshot(TextSnapshot snapshot)
    {
        var registration = new WeakReference<TextSnapshot>(snapshot);
        lock (_snapshotSync)
        {
            // Snapshots dropped without Dispose leave dead registrations behind; prune whenever the set doubles
            // so it stays bounded by the live count while registration remains amortized O(1).
            if (_snapshots.Count >= _snapshotPruneAt)
            {
                _snapshots.RemoveWhere(dead => !dead.TryGetTarget(out _));
                _snapshotPruneAt = Math.Max(MinSnapshotPruneAt, _snapshots.Count * 2);
            }
            _snapshots.Add(registration);
        }
        return registration;
    }
    internal void UnregisterSnapshot(WeakReference<TextSnapshot> registration)
    {
        lock (_snapshotSync) _snapshots.Remove(registration);
    }
    /// <summary>Releases the document's text storage. The document must not be used afterward.</summary>
    public void Dispose() { _disposed = true; _tree = PieceTree.Empty; }
    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(TextDocument)); }
}
/// <summary>An immutable lease over a document's text as of one <see cref="Version"/>. Its root keeps every
/// persistent-tree segment it references reachable, so the document may keep editing and compacting
/// meanwhile without affecting this view; the document itself never pins those segments.</summary>
public sealed class TextSnapshot : IDisposable
{
    private readonly TextDocument _owner;
    private readonly PieceTree _tree;
    private readonly WeakReference<TextSnapshot> _registration;
    private int _disposed;
    /// <summary>The document version this snapshot was taken at.</summary>
    public long Version { get; }
    /// <summary>The snapshot's text length in UTF-16 code units.</summary>
    public int Length => _tree.Length;
    internal TextSnapshot(TextDocument owner, PieceTree tree, long version)
    {
        _owner = owner;
        _tree = tree;
        Version = version;
        _registration = owner.RegisterSnapshot(this);
    }
    internal PieceTree Tree => _tree;
    /// <summary>Reads one line's location and text.</summary>
    /// <param name="line">The zero-based line number.</param>
    /// <returns>The requested line.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="line"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The snapshot has been disposed.</exception>
    public TextLine GetLine(int line) { ThrowIfDisposed(); if (line < 0) throw new ArgumentOutOfRangeException(nameof(line)); var (start, length, hasNewline) = _tree.LineSpan(line); return new TextLine(line, start, length, hasNewline, _tree.Substring(start, length)); }
    /// <summary>The zero-based number of the line that contains <paramref name="offset"/>; an offset at a line's
    /// end (before its line break) belongs to that line, and the end of the text to the last line.</summary>
    /// <exception cref="ObjectDisposedException">The snapshot has been disposed.</exception>
    internal int LineContaining(int offset)
    {
        ThrowIfDisposed();
        int low = 0, high = _tree.LineCount - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (_tree.LineSpan(mid).Start <= offset) low = mid; else high = mid - 1;
        }
        return low;
    }
    /// <summary>Copies the text within <paramref name="range"/> into <paramref name="destination"/>.</summary>
    /// <param name="range">The span of text to copy.</param>
    /// <param name="destination">The buffer to receive the copied text; must be at least <see cref="TextRange.Length"/> long.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="range"/> extends past the snapshot's end, or <paramref name="destination"/> is too short.</exception>
    /// <exception cref="ObjectDisposedException">The snapshot has been disposed.</exception>
    public void CopyTo(TextRange range, Span<char> destination) { ThrowIfDisposed(); if (range.End.Offset > _tree.Length || destination.Length < range.Length) throw new ArgumentOutOfRangeException(); _tree.CopyTo(range.Start.Offset, destination[..range.Length]); }
    /// <summary>Searches this snapshot's text for <paramref name="query"/>. Runs entirely against this
    /// one snapshot and never mutates the document, undo history, or version. Literal searches stream
    /// piece-tree chunks; regex searches use one materialized copy bounded by the query timeout.</summary>
    /// <param name="query">The search parameters, including an optional timeout.</param>
    /// <returns>The matches found, plus a timeout <see cref="SearchError"/> if the search exceeded its timeout.</returns>
    /// <exception cref="ObjectDisposedException">The snapshot has been disposed.</exception>
    public SearchResults Search(SearchQuery query)
    {
        ThrowIfDisposed();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new List<SearchMatch>();
        try
        {
            if (query.Regex)
            {
                var timeout = query.Timeout == default ? TimeSpan.FromMilliseconds(100) : query.Timeout;
                var options = query.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                var text = _tree.Materialize();
                foreach (Match match in Regex.Matches(text, query.Pattern, options, timeout))
                    AddIfBoundary(result, text, match.Index, match.Length, query.WholeWord);
            }
            else
            {
                SearchLiteral(query.Pattern, query.CaseSensitive, query.WholeWord, result);
            }
            return new SearchResults(result);
        }
        catch (RegexMatchTimeoutException exception)
        {
            return new SearchResults(result, new SearchError("timeout", exception.Message, sw.Elapsed));
        }
    }

    private void SearchLiteral(string pattern, bool caseSensitive, bool wholeWord, List<SearchMatch> results)
    {
        if (pattern.Length == 0) return;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var overlap = pattern.Length - 1;
        var nextSearchOffset = 0;
        var chunkDocOffset = 0;

        void FindMatches(ReadOnlySpan<char> window, int windowBase, int acceptBeforeLocal)
        {
            var searchFrom = Math.Max(0, nextSearchOffset - windowBase);
            while (searchFrom <= window.Length - pattern.Length)
            {
                var local = window[searchFrom..].IndexOf(pattern, comparison);
                if (local < 0) break;
                var start = searchFrom + local;
                if (start >= acceptBeforeLocal) break;
                var absoluteStart = windowBase + start;
                if (absoluteStart >= nextSearchOffset)
                {
                    if (_tree.IsGraphemeBoundary(absoluteStart) &&
                        _tree.IsGraphemeBoundary(absoluteStart + pattern.Length) &&
                        (!wholeWord || IsWholeWordMatch(absoluteStart, pattern.Length)))
                    {
                        results.Add(new SearchMatch(TextRange.FromOffsets(absoluteStart, absoluteStart + pattern.Length)));
                    }
                    nextSearchOffset = absoluteStart + pattern.Length;
                }
                searchFrom = start + Math.Max(1, pattern.Length);
            }
        }

        _tree.EnumerateChunks(chunk =>
        {
            var chunkLen = chunk.Length;
            if (overlap > 0 && chunkDocOffset > 0)
            {
                var lookback = Math.Min(overlap, chunkDocOffset);
                var headLen = Math.Min(overlap, chunkLen);
                var boundaryLen = lookback + headLen;
                Span<char> boundary = boundaryLen <= 256 ? stackalloc char[boundaryLen] : new char[boundaryLen];
                _tree.CopyTo(chunkDocOffset - lookback, boundary[..lookback]);
                chunk.Span[..headLen].CopyTo(boundary[lookback..]);
                FindMatches(boundary, chunkDocOffset - lookback, lookback);
            }
            FindMatches(chunk.Span, chunkDocOffset, chunkLen);
            chunkDocOffset += chunkLen;
        });
    }

    private bool IsWholeWordMatch(int start, int length)
    {
        if (start > 0 && char.IsLetterOrDigit(CharAt(start - 1))) return false;
        if (start + length < _tree.Length && char.IsLetterOrDigit(CharAt(start + length))) return false;
        return true;
    }

    private char CharAt(int offset)
    {
        Span<char> c = stackalloc char[1];
        _tree.CopyTo(offset, c);
        return c[0];
    }

    private void AddIfBoundary(List<SearchMatch> result, string text, int start, int length, bool wholeWord)
    {
        if (!_tree.IsGraphemeBoundary(start) || !_tree.IsGraphemeBoundary(start + length)) return;
        if (wholeWord && ((start > 0 && char.IsLetterOrDigit(text[start - 1])) ||
                          (start + length < text.Length && char.IsLetterOrDigit(text[start + length])))) return;
        result.Add(new SearchMatch(TextRange.FromOffsets(start, start + length)));
    }
    /// <summary>Releases this snapshot's lease registration with its document. Idempotent and thread-safe.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _owner.UnregisterSnapshot(_registration);
    }
    private void ThrowIfDisposed() { if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(TextSnapshot)); }
}
/// <summary>Base type for editor input commands dispatched to <see cref="EditorState.Apply"/>.</summary>
public abstract record EditorCommand;
/// <summary>Caret movement directions accepted by <see cref="Move"/>.</summary>
public enum MoveDirection
{
    /// <summary>Move one grapheme left.</summary>
    Left,
    /// <summary>Move one grapheme right.</summary>
    Right,
    /// <summary>Move to the start of the previous word.</summary>
    WordLeft,
    /// <summary>Move to the end of the next word: skip whitespace, then cross one word or one run of punctuation.</summary>
    WordRight,
    /// <summary>Move up one visual row: a logical line while <see cref="EditorState.WrapWidth"/> is 0, otherwise a wrapped row, keeping a sticky display column.</summary>
    Up,
    /// <summary>Move down one visual row; see <see cref="Up"/>.</summary>
    Down,
    /// <summary>Move up by <see cref="Move.PageSize"/> visual rows.</summary>
    PageUp,
    /// <summary>Move down by <see cref="Move.PageSize"/> visual rows.</summary>
    PageDown,
    /// <summary>Move to the start of the current line.</summary>
    Home,
    /// <summary>Move to the end of the current line.</summary>
    End,
    /// <summary>Move to the start of the document.</summary>
    DocumentStart,
    /// <summary>Move to the end of the document.</summary>
    DocumentEnd,
    /// <summary>Move to the start of the current visual row. Without wrapping that is the start of the line.</summary>
    VisualLineStart,
    /// <summary>Move to the end of the current visual row: the last grapheme's start on a row that wraps on (its end is the start of the next row), the end of the line on the last row.</summary>
    VisualLineEnd
}
/// <summary>How text passed to <see cref="InsertText"/> arrived: typed or pasted.</summary>
public enum InsertKind
{
    /// <summary>The text was typed, one grapheme/character at a time.</summary>
    Typing,
    /// <summary>The text was inserted in bulk, e.g. from a paste operation.</summary>
    Paste
}
/// <summary>A command to insert text at the caret, or over the current selection if one exists.</summary>
/// <param name="Text">The text to insert.</param>
/// <param name="Kind">Whether the text was typed or pasted.</param>
public sealed record InsertText(string Text, InsertKind Kind = InsertKind.Typing) : EditorCommand;
/// <summary>A command to move the caret, optionally extending the current selection.</summary>
/// <param name="Direction">The direction to move the caret.</param>
/// <param name="ExtendSelection">Whether to extend the current selection to the new caret position rather than collapsing it.</param>
/// <param name="PageSize">The number of visual rows to move for page movement (logical lines while <see cref="EditorState.WrapWidth"/> is 0).</param>
public sealed record Move(MoveDirection Direction, bool ExtendSelection = false, int PageSize = 1) : EditorCommand;
/// <summary>What a <see cref="Delete"/> command removes when there is no active selection.</summary>
public enum DeleteDirection
{
    /// <summary>Deletes the grapheme before the caret.</summary>
    Backward,
    /// <summary>Deletes the grapheme after the caret.</summary>
    Forward,
    /// <summary>Deletes the word before the caret.</summary>
    WordBackward,
    /// <summary>Deletes the word after the caret.</summary>
    WordForward,
    /// <summary>Deletes the current selection.</summary>
    Selection,
    /// <summary>Deletes from the start of the caret's logical line to the caret. At the start of a line it deletes the line break before it, joining the line to the previous one.</summary>
    ToLineStart,
    /// <summary>Deletes from the caret to the end of its logical line. At the end of a line it deletes the line break after it, joining the next line to this one.</summary>
    ToLineEnd
}
/// <summary>A command to delete text: the current selection if one exists, otherwise per <paramref name="Direction"/>.</summary>
/// <param name="Direction">What to delete when there is no active selection.</param>
public sealed record Delete(DeleteDirection Direction) : EditorCommand;
/// <summary>A command that deletes like <see cref="Delete"/> and puts the removed text in <see cref="EditorState.KillRing"/>. A kill directly after another kill
/// accumulates into the same ring entry (a backward kill prepends, a forward kill appends); any other command ends the accumulation. The active selection, if any, is
/// killed whatever the direction. Killing nothing (the caret is at the edge of the document) changes nothing and does not end the accumulation.</summary>
/// <param name="Direction">What to kill when there is no active selection.</param>
public sealed record Kill(DeleteDirection Direction) : EditorCommand;
/// <summary>A command to insert the latest <see cref="EditorState.KillRing"/> entry at the caret (over the selection, if any) as one undo step. It does nothing when the ring is empty.</summary>
public sealed record Yank : EditorCommand;
/// <summary>A command to replace the text a <see cref="Yank"/> just inserted with the next older kill ring entry, rotating the ring. It does nothing unless the previous command was a
/// <see cref="Yank"/> or <see cref="YankPop"/> that left the document unchanged, and the ring holds at least two entries.</summary>
public sealed record YankPop : EditorCommand;
/// <summary>A command to move the caret to an explicit position, optionally extending the current selection.</summary>
/// <param name="Caret">The new caret position and affinity.</param>
/// <param name="ExtendSelection">Whether to extend the current selection to <paramref name="Caret"/> rather than collapsing it.</param>
public sealed record SetCaret(TextCaret Caret, bool ExtendSelection = false) : EditorCommand;
/// <summary>A command to select the document's entire text.</summary>
public sealed record SelectAll : EditorCommand;
/// <summary>A command to replace several non-overlapping ranges at once (for example replace-all). The edits must be sorted ascending by start offset and grapheme aligned; all of them apply as one document version and one undo step. The caret moves to the end of the last replacement.</summary>
/// <param name="Edits">The replacements, sorted ascending with no overlaps.</param>
public sealed record ReplaceRanges(IReadOnlyList<TextEdit> Edits) : EditorCommand;
/// <summary>A command to switch between insert and overtype mode.</summary>
/// <param name="Insert">True for insert mode (existing text shifts right); false for overtype mode (existing text is overwritten).</param>
public sealed record SetInsertMode(bool Insert) : EditorCommand;
/// <summary>A command to undo the last recorded edit, restoring the document's previous text from
/// <see cref="EditorState.UndoHistory"/>.</summary>
public sealed record Undo : EditorCommand;
/// <summary>A command to redo the last undone edit.</summary>
public sealed record Redo : EditorCommand;
/// <summary>A selection anchored at one position and active (moving) at another; unlike
/// <see cref="TextRange"/> its two ends are not ordered start-before-end.</summary>
/// <param name="Anchor">The end of the selection that stays fixed as the user extends it.</param>
/// <param name="Active">The end of the selection that moves as the user extends it; typically where the caret sits.</param>
public readonly record struct TextSelection(TextPosition Anchor, TextPosition Active)
{
    /// <summary>The selection's span as an order-normalized <see cref="TextRange"/>, regardless of
    /// which of <see cref="Anchor"/>/<see cref="Active"/> comes first.</summary>
    public TextRange Range => Anchor.Offset <= Active.Offset ? TextRange.FromOffsets(Anchor.Offset, Active.Offset) : TextRange.FromOffsets(Active.Offset, Anchor.Offset);
}
/// <summary>Base type for side effects an <see cref="EditorState.Apply"/> call requests from its host.
/// Effects are immutable and ordered, and the host dispatches them after <see cref="EditorState.Apply"/>
/// returns - never during rendering.</summary>
public abstract record EditorEffect;
/// <summary>Requests that the host copy the text within <see cref="Range"/> to the system clipboard,
/// omitting plaintext for password/masked controls.</summary>
/// <param name="Range">The span of text to copy.</param>
public sealed record CopyTextEffect(TextRange Range) : EditorEffect;
/// <summary>Requests that the host copy the text within <see cref="Range"/> to the clipboard and then
/// remove it from the document.</summary>
/// <param name="Range">The span of text to cut.</param>
public sealed record CutTextEffect(TextRange Range) : EditorEffect;
/// <summary>Requests that the host paste the system clipboard's contents into the document.</summary>
public sealed record PasteTextEffect : EditorEffect;
/// <summary>Requests that the host scroll its viewport so <see cref="Position"/> is visible.</summary>
/// <param name="Position">The position to bring into view.</param>
public sealed record ScrollIntoViewEffect(TextPosition Position) : EditorEffect;
/// <summary>Requests that the host open its completion/autocomplete UI at the current caret. A <see cref="TextEditor"/> with a <see cref="TextEditor.Completion"/> controller carries it out as <see cref="CompletionController.Open"/> with <c>force: false</c>; without one it does nothing.</summary>
public sealed record OpenCompletionEffect : EditorEffect;
/// <summary>Requests that the host surface a diagnostic (e.g. a validation or syntax error) to the user.</summary>
/// <param name="Code">A short machine-readable diagnostic code.</param>
/// <param name="Message">A human-readable diagnostic message.</param>
public sealed record ReportDiagnosticEffect(string Code, string Message) : EditorEffect;
/// <summary>Requests that the host invalidate rendering per <paramref name="Kind"/>.</summary>
/// <param name="Kind">What aspect of rendering to invalidate.</param>
public sealed record InvalidateEffect(InvalidationKind Kind) : EditorEffect;
/// <summary>The outcome of an <see cref="EditorState.Apply"/> call.</summary>
/// <param name="Handled">Whether the command changed editor state; a no-op command (unrecognized, or
/// rejected because the editor is read-only) returns false.</param>
/// <param name="Invalidation">What the host must redraw/relayout as a result.</param>
/// <param name="Effect">An optional side effect for the host to dispatch after <see cref="EditorState.Apply"/> returns.</param>
public readonly record struct EditorActionResult(bool Handled, InvalidationKind Invalidation, EditorEffect? Effect = null);
/// <summary>One replacement within an undo transaction. Retained bytes scale with changed text,
/// never with the full document.</summary>
internal readonly record struct TextEditRecord(int Offset, string Removed, string Inserted)
{
    internal long RetainedBytes => (long)(Removed.Length + Inserted.Length) * sizeof(char);
}

/// <summary>How <see cref="EditorState"/> groups edits into undo steps.</summary>
public enum UndoCoalescing
{
    /// <summary>Typing, and runs of Backspace or Delete, that follow each other within 750 ms and at the position the last edit left the caret form one step. This is the default.</summary>
    Timed,
    /// <summary>pi's grouping: typed characters form one step until whitespace is typed or any other command (a caret move, a delete, a kill, a yank, a paste, a line break) runs. Each whitespace character,
    /// and each other edit, is a step of its own; the characters typed after whitespace join the step that whitespace started, so typing <c>hello world</c> is undone in two steps: first <c> world</c>, then <c>hello</c>.
    /// The time between edits does not matter.</summary>
    PerWord,
}

// How Record may combine an edit with the open transaction: by the 750 ms rule, by position alone, or not at all.
internal enum GroupRule
{
    Timed,
    Continue,
    StartNew,
}

internal enum EditGroupKind
{
    Typing,
    BackwardDelete,
    ForwardDelete,
    Atomic
}

internal sealed class UndoTransaction(EditGroupKind kind, TextCaret caretBefore, TextSelection? selectionBefore, long timestamp)
{
    internal readonly List<TextEditRecord> Edits = [];
    internal readonly EditGroupKind Kind = kind;
    internal readonly TextCaret CaretBefore = caretBefore;
    internal readonly TextSelection? SelectionBefore = selectionBefore;
    internal TextCaret CaretAfter;
    internal TextSelection? SelectionAfter;
    internal long LastEditTimestamp = timestamp;
    // Atomic ranges the edit at each index took out of the set when it was applied or redone (Forward) and when it was undone (Backward), so the opposite replay can restore them.
    internal Dictionary<int, AtomicRemoval[]>? Forward;
    internal Dictionary<int, AtomicRemoval[]>? Backward;

    internal long RetainedBytes
    {
        get
        {
            var total = 0L;
            foreach (var edit in Edits) total += edit.RetainedBytes;
            return total;
        }
    }
}

internal readonly record struct UndoTransactionView(IReadOnlyList<TextEditRecord> Edits, TextCaret Caret, TextSelection? Selection, UndoTransaction Transaction);

/// <summary>Undo/redo history of grouped edit transactions, retaining changed text rather than
/// whole-document copies.</summary>
public sealed class UndoHistory
{
    internal const long DefaultMaxUndoBytes = 16 * 1024 * 1024;
    private const double GroupingTimeoutMs = 750;
    private readonly List<UndoTransaction> _undo = [];
    private readonly List<UndoTransaction> _redo = [];
    private readonly TimeProvider _timeProvider;
    private readonly long _maxUndoBytes;

    internal UndoHistory(TimeProvider timeProvider, long maxUndoBytes = DefaultMaxUndoBytes)
    {
        _timeProvider = timeProvider;
        _maxUndoBytes = maxUndoBytes;
    }

    private long _retainedBytes;

    internal long RetainedBytes => _retainedBytes;
    internal int UndoCount => _undo.Count;
    internal int RedoCount => _redo.Count;

    internal void Record(TextEditRecord edit, EditGroupKind kind, TextCaret caretBefore, TextSelection? selectionBefore, TextCaret caretAfter, TextSelection? selectionAfter, GroupRule rule = GroupRule.Timed, AtomicRemoval[]? atomics = null)
    {
        foreach (var discarded in _redo) _retainedBytes -= discarded.RetainedBytes;
        _redo.Clear();
        _retainedBytes += edit.RetainedBytes;
        var now = _timeProvider.GetTimestamp();
        var open = _undo.Count > 0 ? _undo[^1] : null;
        if (rule != GroupRule.StartNew && open is not null && CanGroup(open, kind, edit, caretBefore, selectionBefore, now, timed: rule == GroupRule.Timed))
        {
            open.Edits.Add(edit);
            if (atomics is not null) (open.Forward ??= [])[open.Edits.Count - 1] = atomics;
            open.CaretAfter = caretAfter;
            open.SelectionAfter = selectionAfter;
            open.LastEditTimestamp = now;
        }
        else
        {
            var transaction = new UndoTransaction(kind, caretBefore, selectionBefore, now)
            {
                CaretAfter = caretAfter,
                SelectionAfter = selectionAfter
            };
            transaction.Edits.Add(edit);
            if (atomics is not null) (transaction.Forward ??= [])[0] = atomics;
            _undo.Add(transaction);
        }

        var evict = 0;
        while (_retainedBytes > _maxUndoBytes && _undo.Count - evict > 1)
            _retainedBytes -= _undo[evict++].RetainedBytes;
        if (evict > 0) _undo.RemoveRange(0, evict);
    }

    private bool CanGroup(UndoTransaction open, EditGroupKind kind, TextEditRecord edit, TextCaret caretBefore, TextSelection? selectionBefore, long now, bool timed)
    {
        if (kind == EditGroupKind.Atomic || open.Kind != kind) return false;
        if (caretBefore != open.CaretAfter || selectionBefore != open.SelectionAfter) return false;
        if (timed && _timeProvider.GetElapsedTime(open.LastEditTimestamp, now).TotalMilliseconds >= GroupingTimeoutMs) return false;
        var last = open.Edits[^1];
        return kind switch
        {
            EditGroupKind.Typing => edit.Offset == last.Offset + last.Inserted.Length,
            EditGroupKind.BackwardDelete => edit.Offset + edit.Removed.Length == last.Offset,
            EditGroupKind.ForwardDelete => edit.Offset == last.Offset,
            _ => false
        };
    }

    internal UndoTransactionView? PeekUndo()
    {
        if (_undo.Count == 0) return null;
        var transaction = _undo[^1];
        return new UndoTransactionView(transaction.Edits, transaction.CaretBefore, transaction.SelectionBefore, transaction);
    }

    /// <summary>Moves the top undo transaction to the redo stack; call only after it has been replayed.</summary>
    internal void CommitUndo()
    {
        var transaction = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(transaction);
    }

    internal UndoTransactionView? PeekRedo()
    {
        if (_redo.Count == 0) return null;
        var transaction = _redo[^1];
        return new UndoTransactionView(transaction.Edits, transaction.CaretAfter, transaction.SelectionAfter, transaction);
    }

    /// <summary>Moves the top redo transaction to the undo stack; call only after it has been replayed.</summary>
    internal void CommitRedo()
    {
        var transaction = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(transaction);
    }

    /// <summary>Records several edits as one transaction, so one undo (and one redo) reverses all of them. <paramref name="edits"/> must be in the order they are replayed.</summary>
    internal void RecordAtomic(IReadOnlyList<TextEditRecord> edits, TextCaret caretBefore, TextSelection? selectionBefore, TextCaret caretAfter, TextSelection? selectionAfter, IReadOnlyList<AtomicRemoval[]?>? atomics = null)
    {
        foreach (var discarded in _redo) _retainedBytes -= discarded.RetainedBytes;
        _redo.Clear();
        var transaction = new UndoTransaction(EditGroupKind.Atomic, caretBefore, selectionBefore, _timeProvider.GetTimestamp())
        {
            CaretAfter = caretAfter,
            SelectionAfter = selectionAfter
        };
        for (var i = 0; i < edits.Count; i++)
        {
            transaction.Edits.Add(edits[i]);
            _retainedBytes += edits[i].RetainedBytes;
            if (atomics?[i] is { } removed) (transaction.Forward ??= [])[i] = removed;
        }
        _undo.Add(transaction);
        var evict = 0;
        while (_retainedBytes > _maxUndoBytes && _undo.Count - evict > 1)
            _retainedBytes -= _undo[evict++].RetainedBytes;
        if (evict > 0) _undo.RemoveRange(0, evict);
    }
}

/// <summary>Caret, selection and undo/redo state layered over a <see cref="TextDocument"/>.</summary>
public sealed class EditorState : IDisposable
{
    private int? _preferredColumn;
    // Set by a vertical move that Snap pulled to the start of an atomic range: the offset it aimed for (Before), where the caret is (After) and the document version it holds for.
    private (int Before, int After, long Version)? _snap;
    private long _preferredVersion;
    private enum EditAction : byte { None, Kill, Yank, TypeWord }
    // The last command that counts for kill accumulation and yank-pop; Apply sets _lastAction from _nextAction once a command is done.
    private EditAction _lastAction;
    private EditAction _nextAction;
    private int _yankStart;
    private string? _yankText;
    private long _yankVersion;
    /// <summary>The document this editor state edits.</summary>
    public TextDocument Document { get; }
    /// <summary>The current caret position and affinity.</summary>
    public TextCaret Caret { get; private set; }
    /// <summary>The current selection, or null when there is none.</summary>
    public TextSelection? Selection { get; private set; }
    /// <summary>Whether insertion shifts existing text right (true) or overwrites it (false).</summary>
    public bool InsertMode { get; private set; } = true;
    /// <summary>This editor's undo/redo stacks.</summary>
    public UndoHistory UndoHistory { get; }
    /// <summary>Whether insertion and deletion commands are rejected as no-ops.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>The ring that <see cref="Kill"/> fills and <see cref="Yank"/> reads. A new ring by default; pass one ring to several editors to share it.</summary>
    public KillRing KillRing { get; init; } = new();
    /// <summary>How edits are grouped into undo steps: <see cref="UndoCoalescing.Timed"/> (the default) or pi's <see cref="UndoCoalescing.PerWord"/>.</summary>
    public UndoCoalescing Coalescing { get; init; } = UndoCoalescing.Timed;
    /// <summary>The atomic ranges of this editor (paste markers, say): spans the caret skips and a delete removes whole. They follow the text through edits made with <see cref="Apply"/>.</summary>
    public AtomicRangeSet AtomicRanges { get; }
    /// <summary>The width in columns that lines wrap at for the vertical moves (<see cref="MoveDirection.Up"/>, <see cref="MoveDirection.Down"/>, <see cref="MoveDirection.PageUp"/>, <see cref="MoveDirection.PageDown"/>,
    /// <see cref="MoveDirection.VisualLineStart"/> and <see cref="MoveDirection.VisualLineEnd"/>); 0 or less (the default) means no wrapping, so those moves go by logical line. A <see cref="TextArea"/> with
    /// <see cref="TextArea.Wrap"/> set sets it on every render to its width less one column for the caret at the end of a row, so the moves follow what the user sees; set it yourself to drive a headless editor.</summary>
    public int WrapWidth { get; set; }
    /// <summary>How lines wrap at <see cref="WrapWidth"/>; <see cref="TextWrapMode.Word"/> by default. Set by a <see cref="TextArea"/> when it renders.</summary>
    public TextWrapMode WrapMode { get; set; } = TextWrapMode.Word;
    /// <summary>The display column (within its visual row) that Up and Down are trying to return to after crossing shorter rows, or null when there is none. It is forgotten by every command that is not a vertical move,
    /// and by any edit of the document.</summary>
    public int? PreferredColumn => _preferredVersion == Document.Version ? _preferredColumn : null;

    /// <summary>Creates editor state over <paramref name="document"/>, initialized at the document start.</summary>
    /// <param name="document">The document to edit.</param>
    /// <param name="timeProvider">Clock used to group contiguous edits; defaults to system time.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public EditorState(TextDocument document, TimeProvider? timeProvider = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        UndoHistory = new UndoHistory(timeProvider ?? TimeProvider.System);
        AtomicRanges = new AtomicRangeSet(document);
    }

    /// <summary>Applies <paramref name="command"/>, updating caret, selection and document state.</summary>
    public EditorActionResult Apply(EditorCommand command)
    {
        _nextAction = EditAction.None;
        var result = Dispatch(command);
        _lastAction = _nextAction;
        return result;
    }

    private EditorActionResult Dispatch(EditorCommand command)
    {
        if (command is InsertText insert) return Insert(insert.Text, insert.Kind);
        if (command is SetInsertMode mode) { InsertMode = mode.Insert; return new(true, InvalidationKind.Paint); }
        if (command is SelectAll) { ResetPreferredColumn(); Selection = new(new(0), new(Document.Length)); Caret = new(new(Document.Length)); return new(true, InvalidationKind.Paint); }
        if (command is SetCaret set) { ResetPreferredColumn(); if (!set.ExtendSelection) Selection = null; else Selection = new(Selection?.Anchor ?? Caret.Position, set.Caret.Position); Caret = set.Caret; return new(true, InvalidationKind.Paint); }
        if (command is Move move) return MoveCaret(move);
        if (command is Delete del) return DeleteText(del, kill: false);
        if (command is Kill kill) return DeleteText(new Delete(kill.Direction), kill: true);
        if (command is Yank) return YankText();
        if (command is YankPop) return PopYank();
        if (command is Undo) return ApplyUndo();
        if (command is Redo) return ApplyRedo();
        if (command is ReplaceRanges replace) return ReplaceMany(replace.Edits);
        return new(false, InvalidationKind.None);
    }

    private EditorActionResult ReplaceMany(IReadOnlyList<TextEdit> edits)
    {
        if (ReadOnly || edits.Count == 0) return new(false, InvalidationKind.None);
        ResetPreferredColumn();
        var caretBefore = Caret;
        var selectionBefore = Selection;
        // History records are replayed one after another, so they go in descending order of offset: an edit never shifts the
        // offsets of the (earlier-in-document) edits that are replayed after it.
        var records = new List<TextEditRecord>(edits.Count);
        for (var i = edits.Count - 1; i >= 0; i--) records.Add(new TextEditRecord(edits[i].Range.Start.Offset, GetRemovedText(edits[i].Range), edits[i].Replacement));
        Document.ApplyEdits(edits.ToArray(), Document.Version);
        // The ranges follow the edits in the same descending order as the history records.
        var removals = new List<AtomicRemoval[]?>(edits.Count);
        for (var i = edits.Count - 1; i >= 0; i--) removals.Add(AtomicRanges.ApplyEdit(edits[i].Range.Start.Offset, edits[i].Range.Length, edits[i].Replacement.Length));
        var last = edits[^1];
        var shift = 0;
        for (var i = 0; i < edits.Count - 1; i++) shift += edits[i].Replacement.Length - edits[i].Range.Length;
        Caret = new(new(last.Range.Start.Offset + shift + last.Replacement.Length));
        Selection = null;
        UndoHistory.RecordAtomic(records, caretBefore, selectionBefore, Caret, Selection, removals);
        return new(true, InvalidationKind.All);
    }

    private EditorActionResult Insert(string text, InsertKind kind)
    {
        if (ReadOnly) return new(false, InvalidationKind.None);
        ResetPreferredColumn();
        using var snapshot = Document.Snapshot();
        var caret = Math.Clamp(Caret.Position.Offset, 0, snapshot.Length);
        var next = InsertMode ? caret : NextGraphemeOffset(snapshot, caret);
        var range = Selection?.Range ?? TextRange.FromOffsets(caret, next);
        var caretBefore = Caret;
        var selectionBefore = Selection;
        var removed = GetRemovedText(range);
        var groupKind = kind == InsertKind.Typing && Selection is null ? EditGroupKind.Typing : EditGroupKind.Atomic;
        var rule = GroupRule.Timed;
        if (Coalescing == UndoCoalescing.PerWord) (groupKind, rule) = PerWordGrouping(groupKind, text);
        Document.Replace(range, text.AsSpan(), Document.Version);
        var atomics = AtomicRanges.ApplyEdit(range.Start.Offset, range.Length, text.Length);
        Caret = new(new(range.Start.Offset + text.Length));
        Selection = null;
        UndoHistory.Record(new TextEditRecord(range.Start.Offset, removed, text), groupKind, caretBefore, selectionBefore, Caret, Selection, rule, atomics);
        return new(true, InvalidationKind.All);
    }

    // pi's undo grouping for typed text: whitespace always starts a step and non-whitespace joins the step the previous typed character is in; a line break is a
    // step of its own and ends the run, as does every other command (they leave _nextAction at None).
    private (EditGroupKind Kind, GroupRule Rule) PerWordGrouping(EditGroupKind kind, string text)
    {
        if (kind != EditGroupKind.Typing || text.Length == 0 || text.Contains('\n')) return (EditGroupKind.Atomic, GroupRule.StartNew);
        _nextAction = EditAction.TypeWord;
        return (EditGroupKind.Typing, char.IsWhiteSpace(text[0]) || _lastAction != EditAction.TypeWord ? GroupRule.StartNew : GroupRule.Continue);
    }

    private EditorActionResult MoveCaret(Move move)
    {
        using var snapshot = Document.Snapshot();
        var offset = Math.Clamp(Caret.Position.Offset, 0, snapshot.Length);
        if (move.Direction == MoveDirection.Right && offset >= snapshot.Length)
            RememberColumn(snapshot, offset); // as in pi, pressing Right at the very end still makes Up and Down aim for this column
        else if (move.Direction is MoveDirection.Left or MoveDirection.Right or MoveDirection.WordLeft or MoveDirection.WordRight or MoveDirection.Home or MoveDirection.End or
                 MoveDirection.DocumentStart or MoveDirection.DocumentEnd or MoveDirection.VisualLineStart or MoveDirection.VisualLineEnd)
            ResetPreferredColumn();
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var o = move.Direction switch
        {
            MoveDirection.Left => PreviousGraphemeOffset(snapshot, offset),
            MoveDirection.Right => NextGraphemeOffset(snapshot, offset),
            MoveDirection.WordLeft => WordLeftOffset(snapshot, offset),
            MoveDirection.WordRight => WordRightOffset(snapshot, offset),
            MoveDirection.Up => MoveVertically(snapshot, -1, page: false),
            MoveDirection.Down => MoveVertically(snapshot, 1, page: false),
            MoveDirection.PageUp => MoveVertically(snapshot, -(long)Math.Max(1, move.PageSize), page: true),
            MoveDirection.PageDown => MoveVertically(snapshot, Math.Max(1, move.PageSize), page: true),
            MoveDirection.DocumentStart => 0,
            MoveDirection.DocumentEnd => snapshot.Length,
            MoveDirection.Home => (int)line.Start,
            MoveDirection.End => (int)line.Start + line.Length,
            MoveDirection.VisualLineStart => VisualRowEdge(snapshot, offset, end: false),
            MoveDirection.VisualLineEnd => VisualRowEdge(snapshot, offset, end: true),
            _ => offset
        };
        o = AtomicRanges.Snap(o, towardEnd: move.Direction is MoveDirection.Right or MoveDirection.WordRight or MoveDirection.End or MoveDirection.VisualLineEnd);
        if (move.ExtendSelection)
        {
            var anchor = Selection?.Anchor ?? Caret.Position;
            Selection = anchor.Offset == o ? null : new(anchor, new(o));
        }
        else Selection = null;
        Caret = new(new(o));
        return new(true, InvalidationKind.Paint);
    }

    private VisualLineMap NewMap(TextSnapshot snapshot) => new(snapshot, WrapWidth, WrapMode, AtomicRanges);

    // Where the caret is in its visual row: the map, the line, the index of the row in it and the display column in the row.
    private (VisualLineMap Map, VisualLine Line, int RowIndex, int Column) Locate(TextSnapshot snapshot, int offset)
    {
        var map = NewMap(snapshot);
        var number = snapshot.LineContaining(offset);
        var line = map.Line(number);
        var local = offset - line.Start;
        var rowIndex = map.RowIndexAt(number, local);
        var row = line.Rows[rowIndex];
        return (map, line, rowIndex, TextCellMetrics.ColumnAtOffset(VisualLineMap.TextOf(line, row), local - row.Start));
    }

    private void RememberColumn(TextSnapshot snapshot, int offset)
    {
        _preferredColumn = Locate(snapshot, offset).Column;
        _preferredVersion = snapshot.Version;
    }

    private int VisualRowEdge(TextSnapshot snapshot, int offset, bool end)
    {
        var (_, line, rowIndex, _) = Locate(snapshot, offset);
        return line.Start + line.Rows[rowIndex].Start + (end ? VisualLineMap.MaxOffset(line, rowIndex) : 0);
    }

    // The offset a vertical move of `rows` visual rows lands on, keeping the sticky column as pi's editor does (see StickyColumn). A single step that cannot move leaves the caret alone.
    private int MoveVertically(TextSnapshot snapshot, long rows, bool page)
    {
        var offset = Math.Clamp(Caret.Position.Offset, 0, snapshot.Length);
        var (map, line, rowIndex, column) = Locate(snapshot, offset);
        var number = line.Rows[0].Line;
        var (targetNumber, targetRow) = map.Advance(number, rowIndex, rows);
        if (!page && targetNumber == number && targetRow == rowIndex) return offset;
        // A caret an earlier vertical move snapped to the start of an atomic range still aims for the column it was snapped from.
        if (_snap is { } snap && snap.After == offset && snap.Version == snapshot.Version && snap.Before >= line.Start && snap.Before <= line.Start + line.Text.Length)
        {
            var beforeLocal = snap.Before - line.Start;
            var beforeRow = map.RowIndexAt(number, beforeLocal);
            column = TextCellMetrics.ColumnAtOffset(VisualLineMap.TextOf(line, line.Rows[beforeRow]), beforeLocal - line.Rows[beforeRow].Start);
        }
        var target = map.Line(targetNumber);
        var wanted = StickyColumn(snapshot.Version, column, VisualLineMap.MaxColumn(line, rowIndex), VisualLineMap.MaxColumn(target, targetRow));
        var result = target.Start + target.Rows[targetRow].Start + VisualLineMap.OffsetAtColumn(target, targetRow, wanted);
        if (AtomicRanges.Count == 0) { _snap = null; return result; }
        var start = AtomicRanges.Snap(result, towardEnd: false);
        if (rows > 0 && start != result && start < target.Start + target.Rows[targetRow].Start)
        {
            // Moving down into the tail of an atomic range that began on an earlier row: the caret cannot rest there, and snapping back would trap it, so go on to the first row after the range.
            var end = AtomicRanges.Snap(result, towardEnd: true);
            var next = (Line: targetNumber, Row: targetRow);
            while (true)
            {
                var advanced = map.Advance(next.Line, next.Row, 1);
                if (advanced == next) break;
                next = advanced;
                var info = map.Line(next.Line);
                if (info.Start + info.Rows[next.Row].Start >= end)
                {
                    result = info.Start + info.Rows[next.Row].Start + VisualLineMap.OffsetAtColumn(info, next.Row, wanted);
                    start = AtomicRanges.Snap(result, towardEnd: false);
                    break;
                }
            }
        }
        _snap = start != result ? (result, start, snapshot.Version) : null;
        return result;
    }

    // pi's sticky-column table for vertical moves, in display columns of the visual row. The caret is at `column` of a row that can hold it up to `sourceMax`, and the target row up to `targetMax`.
    //   no preferred column, or the caret is not at the end of its row: a shorter target remembers the column and takes its end; otherwise the column is kept and nothing is remembered.
    //   a preferred column, and the caret is at the end of its row (it was clamped): a target that cannot fit the preferred column takes its end and keeps it; otherwise the preferred column is used and forgotten.
    private int StickyColumn(long version, int column, int sourceMax, int targetMax)
    {
        var preferred = _preferredVersion == version ? _preferredColumn : null;
        var tooShort = targetMax < column;
        if (preferred is null || column < sourceMax)
        {
            if (tooShort)
            {
                _preferredColumn = column;
                _preferredVersion = version;
                return targetMax;
            }
            _preferredColumn = null;
            return column;
        }
        if (tooShort || targetMax < preferred) return targetMax;
        _preferredColumn = null;
        return preferred.Value;
    }

    private void ResetPreferredColumn() { _preferredColumn = null; _preferredVersion = 0; _snap = null; }

    // The start of the previous word; at the start of a line, the end of the previous line (the start of the document stays put).
    private static int WordLeftOffset(TextSnapshot snapshot, int offset)
    {
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var local = offset - (int)line.Start;
        if (local <= 0)
        {
            if (lineNumber == 0) return offset;
            var previous = snapshot.GetLine(lineNumber - 1);
            return (int)previous.Start + previous.Length;
        }
        return (int)line.Start + DotTui.Unicode.WordBoundaries.FindWordBackward(line.Text, local);
    }

    // The end of the next word; at the end of a line, the start of the next line (the end of the document stays put).
    private static int WordRightOffset(TextSnapshot snapshot, int offset)
    {
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var local = offset - (int)line.Start;
        if (local >= line.Length)
        {
            if (lineNumber + 1 >= snapshot.Tree.LineCount) return offset;
            return (int)snapshot.GetLine(lineNumber + 1).Start;
        }
        return (int)line.Start + DotTui.Unicode.WordBoundaries.FindWordForward(line.Text, local);
    }

    private static int PreviousGraphemeOffset(TextSnapshot snapshot, int offset)
    {
        if (offset <= 0) return 0;
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var local = offset - (int)line.Start;
        if (local <= 0) return offset - 1;
        var previous = 0;
        var current = 0;
        foreach (var grapheme in GraphemeSegmenter.Segment(line.Text))
        {
            if (current >= local) break;
            previous = current;
            current += grapheme.Length;
        }
        return (int)line.Start + previous;
    }

    private static int NextGraphemeOffset(TextSnapshot snapshot, int offset)
    {
        if (offset >= snapshot.Length) return snapshot.Length;
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var local = offset - (int)line.Start;
        if (local >= line.Length) return offset + 1;
        var current = 0;
        foreach (var grapheme in GraphemeSegmenter.Segment(line.Text))
        {
            var next = current + grapheme.Length;
            if (current >= local) return (int)line.Start + next;
            current = next;
        }
        return (int)line.Start + line.Length;
    }

    private EditorActionResult DeleteText(Delete del, bool kill)
    {
        if (ReadOnly) return new(false, InvalidationKind.None);
        using var snapshot = Document.Snapshot();
        var offset = Math.Clamp(Caret.Position.Offset, 0, snapshot.Length);
        // A delete that would cut an atomic range in two takes all of it; a selection is deleted as it is.
        var range = Selection?.Range ?? AtomicRanges.Expand(del.Direction switch
        {
            DeleteDirection.Backward => TextRange.FromOffsets(PreviousGraphemeOffset(snapshot, offset), offset),
            DeleteDirection.WordBackward => TextRange.FromOffsets(WordLeftOffset(snapshot, offset), offset),
            DeleteDirection.WordForward => TextRange.FromOffsets(offset, WordRightOffset(snapshot, offset)),
            DeleteDirection.ToLineStart => LineStartRange(snapshot, offset),
            DeleteDirection.ToLineEnd => LineEndRange(snapshot, offset),
            _ => TextRange.FromOffsets(offset, NextGraphemeOffset(snapshot, offset)),
        });
        if (range.Length == 0)
        {
            if (kill) _nextAction = _lastAction;
            return new(true, InvalidationKind.Paint);
        }
        ResetPreferredColumn();
        var caretBefore = Caret;
        var selectionBefore = Selection;
        var removed = GetRemovedText(range);
        var groupKind = Selection is not null ? EditGroupKind.Atomic
            : del.Direction is DeleteDirection.Backward or DeleteDirection.WordBackward or DeleteDirection.ToLineStart ? EditGroupKind.BackwardDelete
            : EditGroupKind.ForwardDelete;
        if (Coalescing == UndoCoalescing.PerWord) groupKind = EditGroupKind.Atomic;
        var prepend = Selection is null && del.Direction is DeleteDirection.Backward or DeleteDirection.WordBackward or DeleteDirection.ToLineStart;
        Document.Replace(range, ReadOnlySpan<char>.Empty, Document.Version);
        var atomics = AtomicRanges.ApplyEdit(range.Start.Offset, range.Length, 0);
        Caret = new(range.Start);
        Selection = null;
        UndoHistory.Record(new TextEditRecord(range.Start.Offset, removed, string.Empty), groupKind, caretBefore, selectionBefore, Caret, Selection, atomics: atomics);
        if (kill)
        {
            KillRing.Add(removed, prepend, accumulate: _lastAction == EditAction.Kill);
            _nextAction = EditAction.Kill;
        }
        return new(true, InvalidationKind.All);
    }

    // From the start of the caret's line to the caret, or the line break before the line when the caret is at its start.
    private static TextRange LineStartRange(TextSnapshot snapshot, int offset)
    {
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        if (offset > line.Start) return TextRange.FromOffsets((int)line.Start, offset);
        if (lineNumber == 0) return TextRange.FromOffsets(offset, offset);
        var previous = snapshot.GetLine(lineNumber - 1);
        return TextRange.FromOffsets((int)previous.Start + previous.Length, offset);
    }

    // From the caret to the end of its line, or the line break after the line when the caret is at its end.
    private static TextRange LineEndRange(TextSnapshot snapshot, int offset)
    {
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        var end = (int)line.Start + line.Length;
        if (offset < end) return TextRange.FromOffsets(offset, end);
        if (lineNumber + 1 >= snapshot.Tree.LineCount) return TextRange.FromOffsets(offset, offset);
        return TextRange.FromOffsets(offset, (int)snapshot.GetLine(lineNumber + 1).Start);
    }

    private EditorActionResult Unchanged()
    {
        _nextAction = _lastAction;
        return new(false, InvalidationKind.None);
    }

    private EditorActionResult YankText()
    {
        if (ReadOnly || KillRing.Current is not { } text) return Unchanged();
        ResetPreferredColumn();
        var offset = Math.Clamp(Caret.Position.Offset, 0, Document.Length);
        var range = Selection?.Range ?? TextRange.FromOffsets(offset, offset);
        ReplaceAtomically(range, text);
        _nextAction = EditAction.Yank;
        _yankStart = range.Start.Offset;
        _yankText = text;
        _yankVersion = Document.Version;
        return new(true, InvalidationKind.All);
    }

    private EditorActionResult PopYank()
    {
        // The yanked text is only known to be where it was left while nothing else has edited the document since.
        if (ReadOnly || _lastAction != EditAction.Yank || _yankText is not { } yanked || KillRing.Count <= 1 || _yankVersion != Document.Version) return Unchanged();
        var range = TextRange.FromOffsets(_yankStart, _yankStart + yanked.Length);
        if (!Document.IsBoundary(range.End.Offset)) return Unchanged();
        ResetPreferredColumn();
        var text = KillRing.Rotate()!;
        ReplaceAtomically(range, text);
        _nextAction = EditAction.Yank;
        _yankText = text;
        _yankVersion = Document.Version;
        return new(true, InvalidationKind.All);
    }

    // Replaces range with text as one undo step and puts the caret after the text.
    private void ReplaceAtomically(TextRange range, string text)
    {
        var caretBefore = Caret;
        var selectionBefore = Selection;
        var removed = GetRemovedText(range);
        Document.Replace(range, text.AsSpan(), Document.Version);
        var atomics = AtomicRanges.ApplyEdit(range.Start.Offset, range.Length, text.Length);
        Caret = new(new(range.Start.Offset + text.Length));
        Selection = null;
        UndoHistory.Record(new TextEditRecord(range.Start.Offset, removed, text), EditGroupKind.Atomic, caretBefore, selectionBefore, Caret, Selection, atomics: atomics);
    }

    private EditorActionResult ApplyUndo()
    {
        var transaction = UndoHistory.PeekUndo();
        if (transaction is null) return new(false, InvalidationKind.None);
        ResetPreferredColumn();
        Document.ApplyHistory(transaction.Value.Edits, undo: true);
        ReplayAtomics(transaction.Value.Transaction, undo: true);
        UndoHistory.CommitUndo();
        Caret = transaction.Value.Caret;
        Selection = transaction.Value.Selection;
        return new(true, InvalidationKind.All);
    }

    private EditorActionResult ApplyRedo()
    {
        var transaction = UndoHistory.PeekRedo();
        if (transaction is null) return new(false, InvalidationKind.None);
        ResetPreferredColumn();
        Document.ApplyHistory(transaction.Value.Edits, undo: false);
        ReplayAtomics(transaction.Value.Transaction, undo: false);
        UndoHistory.CommitRedo();
        Caret = transaction.Value.Caret;
        Selection = transaction.Value.Selection;
        return new(true, InvalidationKind.All);
    }

    // Keeps the atomic ranges in step with an undo or redo, edit by edit in the order the document replays them. The ranges the edit being replayed removes are noted for
    // the opposite replay, and the ranges the opposite replay noted when it removed them are put back.
    private void ReplayAtomics(UndoTransaction transaction, bool undo)
    {
        var edits = transaction.Edits;
        for (var n = 0; n < edits.Count; n++)
        {
            var index = undo ? edits.Count - 1 - n : n;
            var edit = edits[index];
            var (remove, insert) = undo ? (edit.Inserted, edit.Removed) : (edit.Removed, edit.Inserted);
            var removed = AtomicRanges.ApplyEdit(edit.Offset, remove.Length, insert.Length);
            var restore = undo ? transaction.Forward : transaction.Backward;
            if (undo) Note(ref transaction.Backward, index, removed); else Note(ref transaction.Forward, index, removed);
            if (restore is not null && restore.TryGetValue(index, out var restored)) AtomicRanges.Restore(restored);
        }
    }

    private static void Note(ref Dictionary<int, AtomicRemoval[]>? map, int index, AtomicRemoval[]? removed)
    {
        if (removed is not null) (map ??= [])[index] = removed;
        else map?.Remove(index);
    }

    private string GetRemovedText(TextRange range)
    {
        if (range.Length == 0) return string.Empty;
        using var snapshot = Document.Snapshot();
        var buffer = new char[range.Length];
        snapshot.CopyTo(range, buffer);
        return new string(buffer);
    }

    /// <summary>Disposes the underlying document.</summary>
    public void Dispose() => Document.Dispose();
}
/// <summary>An <see cref="IWidget"/> that renders an <see cref="EditorState"/>'s lines and its caret, scrolled so the caret is always inside the area. Lines are not wrapped unless <see cref="Wrap"/> is set:
/// then a line that is wider than the area (less a column for the caret) continues on the next row, and the vertical scroll is counted in rows.</summary>
public sealed class TextArea : IWidget
{
    /// <summary>The editor state this widget renders.</summary>
    public EditorState State { get; }
    /// <summary>Creates a widget rendering <paramref name="state"/>.</summary>
    /// <param name="state">The editor state to render.</param>
    public TextArea(EditorState state) => State = state;
    /// <summary>How the caret cell is styled, applied over the cell's existing style (its decorations are kept and added to). Defaults to reverse video.</summary>
    public StylePatch CaretStyle { get; set; } = new(Decorations: TextDecorations.Reverse);
    /// <summary>How selected text is styled, applied over each selected cell. Defaults to reverse video.</summary>
    public StylePatch SelectionStyle { get; set; } = new(Decorations: TextDecorations.Reverse);
    /// <summary>The highlighter that colours each line, or null for plain text. It is run with the state carried from the previous line; start states are cached per document version and only the lines from the first changed one onwards are re-lexed. Highlight styles sit under the selection and caret styles.</summary>
    public ISyntaxHighlighter? Highlighter { get; init; }
    /// <summary>The first line shown, kept between renders so the view only scrolls when the caret leaves it.</summary>
    public int TopLine { get; private set; }
    /// <summary>The first column shown, kept between renders so the view only scrolls when the caret leaves it.</summary>
    public int HorizontalOffset { get; private set; }
    /// <summary>With <see cref="Wrap"/> set, the row of <see cref="TopLine"/> shown first (0 when that line's first row is); always 0 without wrapping.</summary>
    public int TopRow { get; private set; }
    /// <summary>How lines that do not fit the area are laid out; <see cref="TextWrapMode.None"/> (the default) never wraps and scrolls horizontally instead. Each render sets <see cref="EditorState.WrapWidth"/>
    /// and <see cref="EditorState.WrapMode"/> on <see cref="State"/>, so Up, Down, PageUp and PageDown move by the rows shown. Wrapping lays out the lines near the viewport on every render and the whole
    /// document for <see cref="VisualRowCount"/>; it is meant for prompt- and message-sized text.</summary>
    public TextWrapMode Wrap { get; init; } = TextWrapMode.None;
    /// <summary>The display column the vertical moves are heading for; see <see cref="EditorState.PreferredColumn"/>.</summary>
    public int? PreferredColumn => State.PreferredColumn;
    /// <summary>The number of rows the document occupies at the width last set by <see cref="Render"/>: its lines when <see cref="Wrap"/> is <see cref="TextWrapMode.None"/> or nothing has been rendered yet. With wrapping
    /// it lays every line out, so call it when the text changes, not every frame.</summary>
    public int VisualRowCount
    {
        get
        {
            using var snapshot = State.Document.Snapshot();
            return new VisualLineMap(snapshot, State.WrapWidth, Wrap, State.AtomicRanges).RowCount;
        }
    }
    /// <summary>The screen cell the caret was drawn in by the last <see cref="Render"/>, or null when the caret was outside the area.</summary>
    internal Point? CaretCell { get; private set; }

    /// <summary>Draws visible lines and the grapheme under the caret into <paramref name="area"/>.</summary>
    /// <param name="area">The area to render into.</param>
    /// <param name="buffer">The buffer to draw into.</param>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        CaretCell = null;
        if (area.Width <= 0 || area.Height <= 0) return;
        using var snapshot = State.Document.Snapshot();
        var wrapping = Wrap != TextWrapMode.None;
        State.WrapWidth = wrapping ? Math.Max(1, area.Width - 1) : 0;
        State.WrapMode = Wrap;
        var map = new VisualLineMap(snapshot, State.WrapWidth, Wrap, State.AtomicRanges);
        var caretOffset = Math.Clamp(State.Caret.Position.Offset, 0, snapshot.Length);
        var caretLineNumber = snapshot.LineContaining(caretOffset);
        var caretLine = map.Line(caretLineNumber);
        var caretLocalOffset = caretOffset - caretLine.Start;
        var caretRowIndex = map.RowIndexAt(caretLineNumber, caretLocalOffset);
        var caretRow = caretLine.Rows[caretRowIndex];
        var caretText = VisualLineMap.TextOf(caretLine, caretRow).ToString();
        var caretInRow = caretLocalOffset - caretRow.Start;
        var caretColumn = TextCellMetrics.ColumnAtOffset(caretText, caretInRow);
        var caretWidth = 1;
        if (caretInRow < caretText.Length)
        {
            var graphemeOffset = 0;
            foreach (var grapheme in GraphemeSegmenter.Segment(caretText))
            {
                if (graphemeOffset == caretInRow)
                {
                    caretWidth = grapheme == "\t" ? 4 - caretColumn % 4 : Math.Max(0, TextCellMetrics.DefaultWidths.GetWidth(grapheme.AsSpan()));
                    break;
                }
                graphemeOffset += grapheme.Length;
            }
        }
        // Scroll minimally so the caret stays visible: a fresh widget starts at 0 (caret at the bottom/right edge when it is
        // beyond the area), and a widget that is kept between frames does not jump when the caret moves within the view.
        var lineCount = map.LineCount;
        var topLine = Math.Clamp(TopLine, 0, Math.Max(0, lineCount - 1));
        var top = (Line: topLine, Row: wrapping ? Math.Clamp(TopRow, 0, map.Line(topLine).Rows.Length - 1) : 0);
        var caretRef = (Line: caretLineNumber, Row: caretRowIndex);
        if (caretRef.CompareTo(top) < 0) top = caretRef;
        else if (caretRef.CompareTo(map.Advance(top.Line, top.Row, area.Height - 1)) > 0) top = map.Advance(caretRef.Line, caretRef.Row, -(area.Height - 1));
        var horizontalOffset = wrapping ? 0 : Math.Max(0, HorizontalOffset);
        if (!wrapping)
        {
            if (caretColumn < horizontalOffset) horizontalOffset = caretColumn;
            else if (caretColumn + caretWidth > horizontalOffset + area.Width) horizontalOffset = caretColumn + caretWidth - area.Width;
        }
        TopLine = top.Line;
        TopRow = top.Row;
        HorizontalOffset = horizontalOffset;
        var highlighter = Highlighter;
        if (highlighter is not null) EnsureStates(snapshot, map.Advance(top.Line, top.Row, area.Height - 1).Line, highlighter);
        var current = top;
        var caretScreenRow = -1;
        for (var screenRow = 0; screenRow < area.Height; screenRow++)
        {
            var line = map.Line(current.Line);
            var row = line.Rows[current.Row];
            var rowText = VisualLineMap.TextOf(line, row);
            if (current == caretRef) caretScreenRow = screenRow;
            buffer.PutTextLine(new Rect(area.X, area.Y + screenRow, area.Width, 1), rowText, horizontalOffset: horizontalOffset);
            if (highlighter is not null) PaintHighlights(ref buffer, area, screenRow, line.Text, row, horizontalOffset, _startStates[current.Line], highlighter);
            PaintSearchMatches(ref buffer, area, screenRow, line.Start + row.Start, rowText, horizontalOffset);
            if (State.Selection is { } selection) PaintRange(ref buffer, area, screenRow, line.Start + row.Start, rowText, selection.Range, horizontalOffset, SelectionStyle);
            var next = map.Advance(current.Line, current.Row, 1);
            if (next == current) break;
            current = next;
        }
        if (caretScreenRow < 0) return;
        var caretY = area.Y + caretScreenRow;
        var narrowWideCaret = caretWidth == 2 && area.Width == 1;
        var caretX = narrowWideCaret ? area.X : area.X + caretColumn - horizontalOffset;
        if (caretX < area.X || caretX >= area.Right || caretY < area.Y || caretY >= area.Bottom ||
            caretX < 0 || caretX >= buffer.Size.Width || caretY < 0 || caretY >= buffer.Size.Height) return;
        CaretCell = new Point(caretX, caretY);
        var existing = buffer[caretX, caretY];
        if (narrowWideCaret || caretInRow >= caretText.Length)
        {
            buffer.SetCell(caretX, caretY, new Cell(" ", 1, CaretOn(existing.Style)));
        }
        else if (existing.IsContinuation && caretX > 0)
        {
            var lead = buffer[caretX - 1, caretY];
            buffer.SetCell(caretX - 1, caretY, lead with { Style = CaretOn(lead.Style) });
        }
        else
            buffer.SetCell(caretX, caretY, existing with { Style = CaretOn(existing.Style) });
    }
    private Style CaretOn(Style existing)
    {
        var caret = CaretStyle.Apply(existing);
        return caret with { Decorations = caret.Decorations | existing.Decorations };
    }

    /// <summary>How search matches (see <see cref="Highlights"/>) are styled, applied over each matched cell. Defaults to underline.</summary>
    public StylePatch SearchMatchStyle { get; set; } = new(Decorations: TextDecorations.Underline);
    /// <summary>How the active match (see <see cref="ActiveHighlight"/>) is styled, applied over each of its cells. Defaults to bold underline.</summary>
    public StylePatch SearchMatchActiveStyle { get; set; } = new(Decorations: TextDecorations.Underline | TextDecorations.Bold);
    /// <summary>Ranges to mark as search matches, sorted ascending and non-overlapping. They are painted over syntax highlighting and under the selection.</summary>
    public IReadOnlyList<TextRange> Highlights { get; set; } = [];
    /// <summary>The match to emphasise (the current find result), or null.</summary>
    public TextRange? ActiveHighlight { get; set; }

    private void PaintSearchMatches(ref CellBuffer buffer, Rect area, int screenRow, int rowStart, ReadOnlySpan<char> rowText, int horizontalOffset)
    {
        var rowEnd = rowStart + rowText.Length;
        var matches = Highlights;
        if (matches.Count > 0)
        {
            int low = 0, high = matches.Count;
            while (low < high) { var mid = (low + high) / 2; if (matches[mid].End.Offset <= rowStart) low = mid + 1; else high = mid; }
            for (var i = low; i < matches.Count && matches[i].Start.Offset < rowEnd; i++) PaintRange(ref buffer, area, screenRow, rowStart, rowText, matches[i], horizontalOffset, SearchMatchStyle);
        }
        if (ActiveHighlight is { } active && active.Start.Offset < rowEnd && active.End.Offset > rowStart) PaintRange(ref buffer, area, screenRow, rowStart, rowText, active, horizontalOffset, SearchMatchActiveStyle);
    }

    // ---- syntax highlighting ----
    // _startStates[i] is the state a highlighter carries into line i; entries 0.._validLines are valid for _cacheVersion and
    // _cachedText[i] is line i's text for i < _validLines. A version change re-lexes only from the first changed line, and stops as
    // soon as a recomputed state equals the cached one further down (the edit's effect has converged).
    private SyntaxState[] _startStates = [default];
    private string[] _cachedText = [];
    private int _validLines;
    private long _cacheVersion = -1;
    private int _cachedLineCount;
    private ISyntaxHighlighter? _cacheHighlighter;
    private readonly HighlightSpanBuffer _spans = new();

    private static bool SameText(TextSnapshot snapshot, int line, string cached) => snapshot.GetLine(line).Text.SequenceEqual(cached);

    private void EnsureStates(TextSnapshot snapshot, int through, ISyntaxHighlighter highlighter)
    {
        var lineCount = snapshot.Tree.LineCount;
        var need = Math.Min(through, lineCount - 1);
        if (!ReferenceEquals(_cacheHighlighter, highlighter)) { _cacheHighlighter = highlighter; _validLines = 0; _cacheVersion = -1; _startStates[0] = default; }
        if (_startStates.Length < lineCount + 1) Array.Resize(ref _startStates, Math.Max(lineCount + 1, _startStates.Length * 2));
        if (_cachedText.Length < lineCount) Array.Resize(ref _cachedText, Math.Max(lineCount, _cachedText.Length * 2));

        var oldValid = _validLines;
        var first = oldValid;
        var sameCount = lineCount == _cachedLineCount;
        if (_cacheVersion != snapshot.Version)
        {
            first = 0;
            while (first < oldValid && first < lineCount && SameText(snapshot, first, _cachedText[first])) first++;
            _validLines = first;
            _cacheVersion = snapshot.Version;
            _cachedLineCount = lineCount;
        }
        else sameCount = false; // nothing stale beyond _validLines can be trusted without a diff

        var i = first;
        var state = _startStates[i];
        while (i <= need)
        {
            var text = snapshot.GetLine(i).Text.ToString();
            var hadOld = sameCount && i + 1 <= oldValid;
            var oldNext = hadOld ? _startStates[i + 1] : default;
            _cachedText[i] = text;
            _startStates[i] = state;
            _spans.Clear();
            state = highlighter.HighlightLine(text, state, _spans);
            _startStates[i + 1] = state;
            _validLines = i + 1;
            if (hadOld && oldNext.Equals(state))
            {
                // Converged: later lines keep their old states for as long as their text is unchanged.
                var j = i + 1;
                while (j < oldValid && j < lineCount && SameText(snapshot, j, _cachedText[j])) j++;
                _validLines = j;
                state = _startStates[j];
                i = j;
                sameCount = sameCount && j < oldValid;
                continue;
            }
            i++;
        }
    }

    private void PaintHighlights(ref CellBuffer buffer, Rect area, int screenRow, string lineText, VisualRow row, int horizontalOffset, SyntaxState start, ISyntaxHighlighter highlighter)
    {
        _spans.Clear();
        highlighter.HighlightLine(lineText, start, _spans);
        var text = lineText.AsSpan(row.Start, row.Length);
        var y = area.Y + screenRow;
        foreach (var span in _spans.Items)
        {
            var from = Math.Clamp(span.Start - row.Start, 0, row.Length);
            var to = Math.Clamp(span.Start + span.Length - row.Start, from, row.Length);
            if (to <= from) continue;
            var firstColumn = TextCellMetrics.ColumnAtOffset(text, from) - horizontalOffset;
            var lastColumn = TextCellMetrics.ColumnAtOffset(text, to) - horizontalOffset;
            for (var column = Math.Max(0, firstColumn); column < Math.Min(lastColumn, area.Width); column++)
            {
                var x = area.X + column;
                if (x < 0 || x >= buffer.Size.Width || y < 0 || y >= buffer.Size.Height) continue;
                var cell = buffer[x, y];
                if (cell.IsContinuation) continue;
                buffer.SetCell(x, y, cell with { Style = span.Style });
            }
        }
    }

    private static void PaintRange(ref CellBuffer buffer, Rect area, int screenRow, int rowStart, ReadOnlySpan<char> rowText, TextRange range, int horizontalOffset, StylePatch style)
    {
        var from = Math.Max(range.Start.Offset, rowStart) - rowStart;
        var to = Math.Min(range.End.Offset, rowStart + rowText.Length) - rowStart;
        if (to <= from) return;
        var firstColumn = TextCellMetrics.ColumnAtOffset(rowText, from) - horizontalOffset;
        var lastColumn = TextCellMetrics.ColumnAtOffset(rowText, to) - horizontalOffset;
        var y = area.Y + screenRow;
        for (var column = Math.Max(0, firstColumn); column < Math.Min(lastColumn, area.Width); column++)
        {
            var x = area.X + column;
            if (x < 0 || x >= buffer.Size.Width || y < 0 || y >= buffer.Size.Height) continue;
            var cell = buffer[x, y];
            if (cell.IsContinuation) continue;
            buffer.SetCell(x, y, cell with { Style = style.Apply(cell.Style) });
        }
    }

    /// <summary>Maps a screen point inside the area last rendered to a document offset, clamping to the document (a point below the last line maps to the end of the last line). On a row that wraps on, the offset stops at its last grapheme.</summary>
    internal int OffsetAt(TextSnapshot snapshot, Rect area, Point point)
    {
        var map = new VisualLineMap(snapshot, State.WrapWidth, Wrap, State.AtomicRanges);
        var topLine = Math.Clamp(TopLine, 0, map.LineCount - 1);
        var (lineNumber, rowIndex) = map.Advance(topLine, Math.Clamp(TopRow, 0, map.Line(topLine).Rows.Length - 1), point.Y - area.Y);
        var line = map.Line(lineNumber);
        var column = Math.Max(0, HorizontalOffset + point.X - area.X);
        return line.Start + line.Rows[rowIndex].Start + VisualLineMap.OffsetAtColumn(line, rowIndex, column);
    }
}

/// <summary>A retained-mode control that displays and edits an <see cref="EditorState"/>.</summary>
public sealed class TextEditor : Control
{
    private TextArea? _textArea;
    private TextArea Area => _textArea ??= new TextArea(State) { Highlighter = Highlighter, Wrap = Wrap };
    /// <summary>The editor state this control renders.</summary>
    public EditorState State { get; }
    /// <summary>The highlighter that colours each line, or null for plain text; see <see cref="TextArea.Highlighter"/>. Must be set when the editor is created.</summary>
    public ISyntaxHighlighter? Highlighter { get; init; }
    /// <summary>How long lines are laid out; see <see cref="TextArea.Wrap"/>. <see cref="TextWrapMode.None"/> by default, which scrolls horizontally. Must be set when the editor is created.</summary>
    public TextWrapMode Wrap { get; init; }
    /// <summary>Creates a focusable control wrapping <paramref name="state"/>.</summary>
    /// <param name="state">The editor state to render.</param>
    public TextEditor(EditorState state) { State = state; Focusable = true; }

    /// <summary>The completion controller that offers suggestions in this editor, or null (the default). A <see cref="CompletionController"/> attaches itself here when it is created; an editor has at most one.</summary>
    public CompletionController? Completion { get; internal set; }

    internal Application? MountedApplication => IsAttached ? Application : null;

    /// <summary>The screen cell the caret was drawn in by the last frame, or null when it was not on screen.</summary>
    internal Point? CaretCell => Area.CaretCell;

    // The rows below the text that an inline completion popup occupies, and the popup itself.
    private CompletionPopup? _inlinePopup;
    private int _popupRows;

    /// <summary>The part of the bounds the text is drawn in: everything above an inline completion popup.</summary>
    private Rect TextBounds => _popupRows == 0 ? Bounds : new Rect(Bounds.X, Bounds.Y, Bounds.Width, Math.Max(1, Bounds.Height - _popupRows));

    internal void SetInlinePopup(CompletionPopup? popup)
    {
        if (ReferenceEquals(_inlinePopup, popup)) return;
        if (_inlinePopup is { } old) Remove(old);
        _inlinePopup = popup;
        if (popup is null) _popupRows = 0;
        else Add(popup);
        Invalidate();
    }

    /// <summary>Asks for the available space, plus the rows of an inline completion popup when one is open (the result never exceeds the space offered).</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = available.MaxWidth ?? 0;
        var height = available.MaxHeight ?? 0;
        if (_inlinePopup is { } popup)
        {
            var rows = Math.Ceiling(popup.Measure(new MeasureConstraint(available.MaxWidth, available.MaxHeight)).Height);
            height = available.MaxHeight is { } max ? Math.Min(max, height + rows) : height + rows;
        }
        return new DesiredSize(width, height);
    }

    /// <summary>Gives an inline completion popup the bottom rows of the bounds, keeping at least one row for the text.</summary>
    /// <param name="bounds">The rectangle this editor occupies.</param>
    protected override void ArrangeCore(Rect bounds)
    {
        if (_inlinePopup is not { } popup) { _popupRows = 0; return; }
        var room = Math.Max(0, bounds.Height - 1);
        var rows = room == 0 ? 0 : Math.Min(room, (int)Math.Ceiling(popup.Measure(new MeasureConstraint(bounds.Width, room)).Height));
        _popupRows = rows;
        popup.Arrange(rows == 0 ? new Rect(bounds.X, bounds.Bottom, 0, 0) : new Rect(bounds.X, bounds.Bottom - rows, bounds.Width, rows));
    }

    /// <summary>Closes the completion popup, if any.</summary>
    protected override void OnUnmounted()
    {
        Completion?.EditorUnmounted();
    }
    /// <summary>Renders the reusable text-area widget.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame)
    {
        var focused = IsAttached && ReferenceEquals(Application.FocusedControl, this);
        Area.CaretStyle = ThemePatch(ThemeToken.Focus);
        Area.SelectionStyle = ThemePatch(focused ? ThemeToken.Selection : ThemeToken.SelectionInactive);
        Area.SearchMatchStyle = ThemePatch(ThemeToken.SearchMatch);
        Area.SearchMatchActiveStyle = ThemePatch(ThemeToken.SearchMatchActive);
        _bar?.Sync();
        frame.Render(Area, TextBounds);
        Completion?.Rendered();
    }
    private EditorKeymap? _keymap;
    /// <summary>Maps keys to editor commands through the <c>editor.*</c> actions of <see cref="EditorKeybindings"/>. Every editor gets its own registry with the default keys; pass an <see cref="EditorKeymap"/> over a shared
    /// <see cref="KeybindingRegistry"/> (on which <see cref="EditorKeybindings.Define(KeybindingRegistry)"/> has been called) to rebind them. Must be set when the editor is created.</summary>
    public EditorKeymap Keymap
    {
        get => _keymap ??= new EditorKeymap(EditorKeybindings.CreateRegistry());
        init => _keymap = value ?? throw new ArgumentNullException(nameof(value));
    }
    /// <summary>Handles editing and movement keys as <see cref="Keymap"/> maps them (the default keys are listed in <see cref="EditorKeybindings"/>), typed text, and the clipboard, find and replace actions. Releases are ignored,
    /// and only moves repeat.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True if the key was handled.</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action is not (KeyAction.Press or KeyAction.Repeat)) return false;
        if (Completion is { } completion && completion.HandleKey(e)) { Invalidate(); return true; }
        var command = Keymap.Map(e, State, Math.Max(1, TextBounds.Height));
        if (command is not null)
        {
            if (e.Action == KeyAction.Repeat && command is not Move) return false;
            var result = State.Apply(command);
            if (result.Effect is { } effect) _ = RunEffectAsync(effect);
            Completion?.EditorChanged(command);
            Invalidate();
            return true;
        }
        return e.Action == KeyAction.Press && HandleHostAction(Keymap.ActionFor(e, out _));
    }

    // The actions the document cannot carry out alone: they need the clipboard or a bar.
    private bool HandleHostAction(string? action)
    {
        switch (action)
        {
            case EditorKeybindings.Find: ShowFind(replace: false); return true;
            case EditorKeybindings.Replace: ShowFind(replace: true); return true;
            case EditorKeybindings.Copy when State.Selection is { Range.Length: > 0 } selection: _ = RunEffectAsync(new CopyTextEffect(selection.Range)); return true;
            case EditorKeybindings.Cut when State.Selection is { Range.Length: > 0 } selection: _ = RunEffectAsync(new CutTextEffect(selection.Range)); return true;
            case EditorKeybindings.Paste: _ = RunEffectAsync(new PasteTextEffect()); return true;
            default: return false;
        }
    }

    private string TextOf(TextRange range)
    {
        using var snapshot = State.Document.Snapshot();
        var end = Math.Min(range.End.Offset, snapshot.Length);
        var start = Math.Min(range.Start.Offset, end);
        var buffer = new char[end - start];
        snapshot.CopyTo(TextRange.FromOffsets(start, end), buffer);
        return new string(buffer);
    }

    /// <summary>Carries out the host side effects the editor requests: copy and cut write to <see cref="Application.Clipboard"/>, paste reads from it, and <see cref="OpenCompletionEffect"/> opens the <see cref="Completion"/> popup.</summary>
    internal async Task RunEffectAsync(EditorEffect effect)
    {
        try
        {
            switch (effect)
            {
                case CopyTextEffect copy:
                    await Application.Clipboard.WriteTextAsync(TextOf(copy.Range));
                    break;
                case CutTextEffect cut:
                    await Application.Clipboard.WriteTextAsync(TextOf(cut.Range));
                    if (!State.ReadOnly)
                    {
                        State.Apply(new SetCaret(new TextCaret(cut.Range.Start)));
                        State.Apply(new SetCaret(new TextCaret(cut.Range.End), ExtendSelection: true));
                        State.Apply(new Delete(DeleteDirection.Selection));
                    }
                    break;
                case PasteTextEffect:
                    var pasted = await Application.Clipboard.ReadTextAsync();
                    if (pasted.Status == DotTui.Terminal.ClipboardStatus.Success && !string.IsNullOrEmpty(pasted.Text))
                        State.Apply(new InsertText(pasted.Text, InsertKind.Paste));
                    break;
                case OpenCompletionEffect:
                    Completion?.Open(force: false);
                    break;
                default:
                    return;
            }
            Completion?.EditorChanged(null);
            Invalidate();
        }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Selects with the mouse: a press places the caret (focusing the editor), dragging extends the selection and keeps doing so outside the editor (one line per drag event above or below it, scrolling the view), a double click selects the word and a triple click the line.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True if the event was handled.</returns>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Drag or MouseAction.Release)) return false;
        if (e.Action == MouseAction.Release) { ReleasePointer(); return true; }
        if (e.Action == MouseAction.Press && _inlinePopup is { } popup && popup.Bounds.Contains(e.Position)) return false;
        using var snapshot = State.Document.Snapshot();
        if (e.Action == MouseAction.Drag)
        {
            if (e.Position.Y < Bounds.Y) State.Apply(new Move(MoveDirection.Up, ExtendSelection: true));
            else if (e.Position.Y >= TextBounds.Bottom) State.Apply(new Move(MoveDirection.Down, ExtendSelection: true));
            else State.Apply(new SetCaret(new TextCaret(new TextPosition(Area.OffsetAt(snapshot, TextBounds, e.Position))), ExtendSelection: true));
            Completion?.EditorChanged(null);
            Invalidate();
            return true;
        }
        Application.SetFocus(this);
        CapturePointer();
        var offset = Area.OffsetAt(snapshot, TextBounds, e.Position);
        var lineNumber = snapshot.LineContaining(offset);
        var line = snapshot.GetLine(lineNumber);
        if (e.ClickCount == 2 && line.Length > 0)
        {
            var graphemes = GraphemeSegmenter.Segment(line.Text);
            var local = offset - (int)line.Start;
            var index = 0;
            for (var consumed = 0; index < graphemes.Count - 1 && consumed + graphemes[index].Length <= local; index++) consumed += graphemes[index].Length;
            var (from, to) = DotTui.Unicode.WordBoundaries.WordAt(graphemes, index);
            var start = (int)line.Start + graphemes.Take(from).Sum(g => g.Length);
            SelectRange(start, start + graphemes.Skip(from).Take(to - from).Sum(g => g.Length));
        }
        else if (e.ClickCount >= 3)
        {
            var end = lineNumber + 1 < snapshot.Tree.LineCount ? (int)snapshot.GetLine(lineNumber + 1).Start : snapshot.Length;
            SelectRange((int)line.Start, end);
        }
        else if (e.Modifiers.HasFlag(KeyModifiers.Shift)) State.Apply(new SetCaret(new TextCaret(new TextPosition(offset)), ExtendSelection: true));
        else State.Apply(new SetCaret(new TextCaret(new TextPosition(offset))));
        Completion?.EditorChanged(null);
        Invalidate();
        return true;
    }

    private void SelectRange(int start, int end)
    {
        State.Apply(new SetCaret(new TextCaret(new TextPosition(start))));
        State.Apply(new SetCaret(new TextCaret(new TextPosition(end)), ExtendSelection: true));
    }

    internal void SelectRange(TextRange range) { SelectRange(range.Start.Offset, range.End.Offset); Invalidate(); }

    private FindReplaceBar? _bar;

    /// <summary>Shows the find (and, with <paramref name="replace"/>, replace) bar at the top right of the editor, or switches the open bar to that mode and focuses it. A single-line selection pre-fills the search. Escape in the bar closes it and returns focus here. Ctrl+F opens find and Ctrl+H opens replace (a terminal that sends Ctrl+H as Backspace, which is most of them without the Kitty keyboard protocol, cannot deliver it: call this method from your own binding instead).</summary>
    /// <param name="replace">True to show the replace row as well.</param>
    /// <returns>The bar.</returns>
    /// <exception cref="InvalidOperationException">The editor is not mounted in a running application.</exception>
    public FindReplaceBar ShowFind(bool replace)
    {
        if (!IsAttached) throw new InvalidOperationException("ShowFind requires a mounted editor.");
        if (_bar is { } open) { open.SetMode(replace || open.IsReplaceVisible, focusReplace: replace); return open; }
        var bar = new FindReplaceBar(this, replace);
        _bar = bar;
        var width = bar.DesiredWidth(Bounds.Width);
        var anchor = new Rect(Math.Max(0, Bounds.Right - width), Bounds.Y - 1, width, 1);
        var handle = Application.ShowOverlay(bar, OverlayPlacement.Anchored(anchor, AnchorSide.Below), new OverlayOptions { Modal = false, CloseOnEscape = false, CloseOnOutsideClick = false });
        bar.Attach(handle);
        if (State.Selection is { } selection && selection.Range.Length > 0 && selection.Range.Length <= 200)
        {
            using var snapshot = State.Document.Snapshot();
            var buffer = new char[selection.Range.Length];
            snapshot.CopyTo(selection.Range, buffer);
            var text = new string(buffer);
            if (!text.Contains('\n') && !text.Contains('\r')) bar.Prefill(text);
        }
        return bar;
    }

    internal void SetSearch(IReadOnlyList<TextRange> matches, TextRange? active)
    {
        Area.Highlights = matches;
        Area.ActiveHighlight = active;
        Invalidate();
    }

    internal void BarClosed(FindReplaceBar bar) { if (ReferenceEquals(_bar, bar)) _bar = null; }
}
