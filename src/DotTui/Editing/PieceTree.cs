// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Unicode;

namespace DotTui.Editing;

/// <summary>Immutable, persistent (path-copying) AVL-balanced piece tree over immutable text segments:
/// initial text, per-edit replacements and bounded compacted chunks. Every edit produces a new root via O(log n)
/// Split+Concat; an existing root - retained by a live <see cref="TextSnapshot"/> lease - is never mutated,
/// so background readers stay safe while the owning <see cref="TextDocument"/> keeps editing. Each node
/// caches its subtree's UTF-16 length and '\n' count so line lookups are O(log n) tree descents instead of
/// O(document length) scans, and edits never copy the whole document.</summary>
internal sealed class PieceTree
{
    // One immutable text segment containing initial text, an edit replacement or a compacted chunk.
    // Strings are immutable in .NET, so each Buffer retains its source without copying it.
    internal sealed class Buffer
    {
        public readonly string Text;
        public readonly int[] NewlineOffsets;

        public Buffer(string text)
        {
            Text = text;
            var offsets = new List<int>();
            for (var i = 0; i < text.Length; i++) if (text[i] == '\n') offsets.Add(i);
            NewlineOffsets = [.. offsets];
        }

        public long SizeBytes => (long)Text.Length * sizeof(char);
    }

    // A contiguous slice of one Buffer, with its own newline-offset sub-range cached so splitting a piece
    // never rescans its characters - only a binary search over the already-computed newline table.
    private sealed class Piece
    {
        public readonly Buffer Buffer;
        public readonly int Start;
        public readonly int Length;
        public readonly int NewlineLow;
        public readonly int NewlineHigh;
        public int NewlineCount => NewlineHigh - NewlineLow;

        public Piece(Buffer buffer, int start, int length)
            : this(buffer, start, length, LowerBound(buffer.NewlineOffsets, start), LowerBound(buffer.NewlineOffsets, start + length)) { }

        private Piece(Buffer buffer, int start, int length, int newlineLow, int newlineHigh)
        { Buffer = buffer; Start = start; Length = length; NewlineLow = newlineLow; NewlineHigh = newlineHigh; }

        public Piece Slice(int offset, int length) => new(Buffer, Start + offset, length);

        private static int LowerBound(int[] sortedOffsets, int value)
        {
            var i = Array.BinarySearch(sortedOffsets, value);
            return i >= 0 ? i : ~i;
        }
    }

    // Either a leaf (Piece set, no children) or an internal join node (Piece null, at least one child set).
    private sealed class Node
    {
        public readonly Piece? Piece;
        public readonly Node? Left;
        public readonly Node? Right;
        public readonly int Height;
        public readonly int Length;
        public readonly int Newlines;

        public Node(Piece piece) { Piece = piece; Height = 1; Length = piece.Length; Newlines = piece.NewlineCount; }
        public Node(Node? left, Node? right)
        {
            Left = left; Right = right;
            Height = 1 + Math.Max(H(left), H(right));
            Length = Len(left) + Len(right);
            Newlines = Nl(left) + Nl(right);
        }
    }

    private static int H(Node? n) => n?.Height ?? 0;
    private static int Len(Node? n) => n?.Length ?? 0;
    private static int Nl(Node? n) => n?.Newlines ?? 0;
    private static Node Leaf(Piece piece) => new(piece);

    private readonly Node? _root;
    private PieceTree(Node? root) => _root = root;

    public static readonly PieceTree Empty = new(null);
    public static PieceTree FromText(string text) => text.Length == 0 ? Empty : new PieceTree(Leaf(new Piece(new Buffer(text), 0, text.Length)));

    public int Length => Len(_root);
    public int NewlineCount => Nl(_root);
    public int LineCount => NewlineCount + 1;

    public PieceTree Insert(int offset, ReadOnlySpan<char> text)
    {
        if (text.Length == 0) return this;
        var (l, r) = Split(_root, offset);
        var piece = new Piece(new Buffer(text.ToString()), 0, text.Length);
        return new PieceTree(Concat(Concat(l, Leaf(piece)), r));
    }

    public PieceTree Delete(int start, int length)
    {
        if (length == 0) return this;
        var (l, mid) = Split(_root, start);
        var (_, r) = Split(mid, length);
        return new PieceTree(Concat(l, r));
    }

    public void CopyTo(int start, Span<char> destination)
    {
        if (start < 0 || start + destination.Length > Length) throw new ArgumentOutOfRangeException(nameof(start));
        CopyCore(_root, start, destination);
    }

    public string Substring(int start, int length)
    {
        if (length == 0) return string.Empty;
        var chars = new char[length];
        CopyTo(start, chars);
        return new string(chars);
    }

    public string Materialize() => Substring(0, Length);

    /// <summary>Returns (start offset, length, has-terminating-newline) for the given 0-based line number,
    /// found via an O(log n) newline-index descent - never a scan of preceding lines' text.</summary>
    public (int Start, int Length, bool HasTerminatingNewline) LineSpan(int line)
    {
        if (line < 0 || line >= LineCount) throw new ArgumentOutOfRangeException(nameof(line));
        var start = line == 0 ? 0 : NthNewline(_root!, line - 1, 0) + 1;
        var hasNewline = line < NewlineCount;
        var end = hasNewline ? NthNewline(_root!, line, 0) : Length;
        return (start, end - start, hasNewline);
    }

    /// <summary>Returns whether <paramref name="offset"/> is an extended grapheme cluster boundary,
    /// consulting only a bounded window of text around it (never the whole document) via the framework's
    /// pinned Unicode 17.0.0 tables - never OS ICU/StringInfo.</summary>
    public bool IsGraphemeBoundary(int offset)
    {
        if (offset == 0 || offset == Length) return true;
        const int Window = 64;
        var start = Math.Max(0, offset - Window);
        var end = Math.Min(Length, offset + Window);
        var slice = Substring(start, end - start);
        return GraphemeBreaker.IsBoundary(slice, offset - start);
    }

    private static void CopyCore(Node? node, int start, Span<char> destination)
    {
        if (destination.IsEmpty || node is null) return;
        if (node.Piece is { } piece) { piece.Buffer.Text.AsSpan(piece.Start + start, destination.Length).CopyTo(destination); return; }
        var leftLen = Len(node.Left);
        if (start < leftLen)
        {
            var fromLeft = Math.Min(destination.Length, leftLen - start);
            CopyCore(node.Left, start, destination[..fromLeft]);
            if (fromLeft < destination.Length) CopyCore(node.Right, 0, destination[fromLeft..]);
        }
        else CopyCore(node.Right, start - leftLen, destination);
    }

    private static int NthNewline(Node node, int n, int baseOffset)
    {
        if (node.Piece is { } piece) return baseOffset + (piece.Buffer.NewlineOffsets[piece.NewlineLow + n] - piece.Start);
        var leftNl = Nl(node.Left);
        return n < leftNl ? NthNewline(node.Left!, n, baseOffset) : NthNewline(node.Right!, n - leftNl, baseOffset + Len(node.Left));
    }

    private static (Node? Left, Node? Right) Split(Node? node, int offset)
    {
        if (node is null) return (null, null);
        if (node.Piece is { } piece)
        {
            if (offset <= 0) return (null, node);
            if (offset >= piece.Length) return (node, null);
            return (Leaf(piece.Slice(0, offset)), Leaf(piece.Slice(offset, piece.Length - offset)));
        }
        var leftLen = Len(node.Left);
        if (offset < leftLen) { var (ll, lr) = Split(node.Left, offset); return (ll, Concat(lr, node.Right)); }
        if (offset > leftLen) { var (rl, rr) = Split(node.Right, offset - leftLen); return (Concat(node.Left, rl), rr); }
        return (node.Left, node.Right);
    }

    // AVL "join": combines two balanced trees into one balanced tree in O(|height(a)-height(b)|) plus
    // O(1) rotations per level, without rescanning either side's content - the persistent tree's merge
    // half of "split/merge/rebalance around edits without copying the document".
    private static Node? Concat(Node? a, Node? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        if (Math.Abs(a.Height - b.Height) <= 1) return new Node(a, b);
        if (a.Height > b.Height) return Rebalance(new Node(a.Left, Concat(a.Right, b)));
        return Rebalance(new Node(Concat(a, b.Left), b.Right));
    }

    private static Node Rebalance(Node node)
    {
        var balance = H(node.Left) - H(node.Right);
        if (balance > 1) return H(node.Left!.Left) >= H(node.Left.Right) ? RotateRight(node) : RotateRight(new Node(RotateLeft(node.Left), node.Right));
        if (balance < -1) return H(node.Right!.Right) >= H(node.Right.Left) ? RotateLeft(node) : RotateLeft(new Node(node.Left, RotateRight(node.Right)));
        return node;
    }

    private static Node RotateRight(Node node) { var pivot = node.Left!; return new Node(pivot.Left, new Node(pivot.Right, node.Right)); }
    private static Node RotateLeft(Node node) { var pivot = node.Right!; return new Node(new Node(node.Left, pivot.Left), pivot.Right); }

    internal HashSet<Buffer> DistinctBuffers()
    {
        var seen = new HashSet<Buffer>();
        CollectBuffers(_root, seen);
        return seen;
    }

    private static void CollectBuffers(Node? node, HashSet<Buffer> seen)
    {
        if (node is null) return;
        if (node.Piece is { } piece) { seen.Add(piece.Buffer); return; }
        CollectBuffers(node.Left, seen);
        CollectBuffers(node.Right, seen);
    }

    internal PieceTree Compact()
    {
        var pieces = new List<Piece>();
        CollectPieces(_root, pieces);
        if (pieces.Count == 0) return this;

        const int ChunkChars = 32 * 1024;
        Node? result = null;
        var sb = new StringBuilder(Math.Min(ChunkChars, Length));

        void Flush()
        {
            if (sb.Length == 0) return;
            var buffer = new Buffer(sb.ToString());
            result = Concat(result, Leaf(new Piece(buffer, 0, buffer.Text.Length)));
            sb.Clear();
        }

        foreach (var piece in pieces)
        {
            var span = piece.Buffer.Text.AsSpan(piece.Start, piece.Length);
            var offset = 0;
            while (offset < span.Length)
            {
                var take = Math.Min(ChunkChars - sb.Length, span.Length - offset);
                sb.Append(span.Slice(offset, take));
                offset += take;
                if (sb.Length == ChunkChars) Flush();
            }
        }
        Flush();
        return new PieceTree(result);
    }

    private static void CollectPieces(Node? node, List<Piece> pieces)
    {
        if (node is null) return;
        if (node.Piece is { } piece) { pieces.Add(piece); return; }
        CollectPieces(node.Left, pieces);
        CollectPieces(node.Right, pieces);
    }

    internal void EnumerateChunks(Action<ReadOnlyMemory<char>> visit) => VisitChunks(_root, visit);

    private static void VisitChunks(Node? node, Action<ReadOnlyMemory<char>> visit)
    {
        if (node is null) return;
        if (node.Piece is { } piece) { visit(piece.Buffer.Text.AsMemory(piece.Start, piece.Length)); return; }
        VisitChunks(node.Left, visit);
        VisitChunks(node.Right, visit);
    }
}
