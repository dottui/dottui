// SPDX-License-Identifier: MIT

using DotTui.Unicode;

namespace DotTui.Documents;

/// <summary>A grapheme-index range within one <see cref="DiffLine"/>'s text, marking the portion that
/// differs from its paired line in a changed replace block (see <see cref="DiffLine.Changes"/>).</summary>
public readonly record struct IntralineSpan(int Start, int Length);

/// <summary>One line of a diff. <c>Kind</c> is ' ' (context/unchanged), '-' (removed) or '+' (added).
/// <c>Changes</c> is populated only for lines that are part of a 1:1-paired replace block, giving the
/// grapheme-index ranges that differ from the paired line on the other side.</summary>
public sealed record DiffLine(string Text, char Kind, IReadOnlyList<IntralineSpan>? Changes = null, bool NoNewlineAtEnd = false);

/// <summary>One contiguous hunk of context/changed lines. <c>OldStart</c>/<c>NewStart</c> are 1-based line
/// numbers (unified-diff convention); <c>OldCount</c>/<c>NewCount</c> are the hunk's line counts on each
/// side. <c>IsCoarse</c> marks a hunk produced after <see cref="DiffOptions.MaxWork"/> was exhausted: it is
/// a correct but unrefined single replace of the remaining region, not a minimal edit script.</summary>
public sealed record DiffHunk(IReadOnlyList<DiffLine> Lines, bool IsCoarse = false, int OldStart = 0, int OldCount = 0, int NewStart = 0, int NewCount = 0);

/// <summary>A parsed or produced multi-hunk diff for one file pair.</summary>
public sealed record DiffFile(string? OldPath, string? NewPath, IReadOnlyList<DiffHunk> Hunks);

/// <summary>Bounds for a <see cref="TextDiff.Compare"/> run.</summary>
public sealed record DiffOptions
{
    /// <summary>Upper bound on Myers edit-graph diagonal probes before falling back to a coarse, correct-but-unrefined replace for the remaining region.</summary>
    public int MaxWork { get; init; } = 10_000_000;
    /// <summary>Number of unchanged lines of context kept around each change when grouping into hunks.</summary>
    public int ContextLines { get; init; } = 3;
}

/// <summary>Thrown by <see cref="TextDiff.ParseUnifiedPatch"/> for a malformed patch: bounds-checked
/// parsing, never partial/hidden success.</summary>
public sealed class DiffParseException(int lineNumber, string message) : FormatException(message)
{
    /// <summary>The 1-based source line at which the malformed input was detected.</summary>
    public int LineNumber { get; } = lineNumber;
}

/// <summary>Myers line diff (prefix/suffix trimmed, bounded by <see cref="DiffOptions.MaxWork"/> with a
/// correct coarse fallback) plus grapheme-level intraline diffs on 1:1-paired replace blocks, hunk
/// grouping with context lines, and a bounds-checked unified-patch parser. Unified and side-by-side
/// rendering share this one model: DiffView (Documents.cs) walks the same DiffHunk/DiffLine sequence.</summary>
public static class TextDiff
{
    /// <summary>Computes a line-level diff between <paramref name="oldText"/> and <paramref name="newText"/>, with grapheme-level intraline spans on 1:1-paired replace blocks.</summary>
    /// <param name="oldText">The original text.</param>
    /// <param name="newText">The new text.</param>
    /// <param name="options">Work-bound and context-line settings; defaults are used when omitted.</param>
    /// <returns>The resulting hunks, grouped with context lines.</returns>
    public static IReadOnlyList<DiffHunk> Compare(string oldText, string newText, DiffOptions? options = null)
    {
        options ??= new DiffOptions();
        var a = SplitLines(oldText, out var oldHasTrailingNewline);
        var b = SplitLines(newText, out var newHasTrailingNewline);
        var ops = MyersDiff(a, b, options.MaxWork, out var coarse);
        return GroupIntoHunks(ops, a, b, options, coarse, oldHasTrailingNewline, newHasTrailingNewline);
    }

    // ---- Line splitting ------------------------------------------------------------------------------

    private static string[] SplitLines(string text, out bool hasTrailingNewline)
    {
        if (text.Length == 0) { hasTrailingNewline = true; return []; }
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        hasTrailingNewline = normalized.EndsWith('\n');
        var parts = normalized.Split('\n');
        var count = hasTrailingNewline ? parts.Length - 1 : parts.Length;
        return parts[..count];
    }

    // ---- Myers O(ND) diff with prefix/suffix trimming and a bounded work budget ------------------------

    private readonly record struct Op(char Kind, int AIndex, int BIndex);

    private static List<Op> MyersDiff(string[] a, string[] b, int maxWork, out bool coarse)
    {
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;

        var ops = new List<Op>(prefix);
        for (var i = 0; i < prefix; i++) ops.Add(new Op(' ', i, i));

        var midA = a[prefix..(a.Length - suffix)];
        var midB = b[prefix..(b.Length - suffix)];
        var midOps = MyersCore(midA, midB, maxWork, out coarse);
        foreach (var op in midOps) ops.Add(new Op(op.Kind, op.AIndex < 0 ? -1 : op.AIndex + prefix, op.BIndex < 0 ? -1 : op.BIndex + prefix));

        for (var i = 0; i < suffix; i++) ops.Add(new Op(' ', a.Length - suffix + i, b.Length - suffix + i));
        return ops;
    }

    /// <summary>Classic greedy Myers edit-graph search (Myers 1986). Returns edit ops for the middle
    /// (already prefix/suffix-trimmed) region. Aborts and reports <paramref name="coarse"/> once the
    /// number of edit-graph diagonal probes exceeds <paramref name="maxWork"/>, emitting one correct
    /// (but unrefined) full-replace op for the remaining region rather than hanging on pathological input.</summary>
    private static List<Op> MyersCore(string[] a, string[] b, long maxWork, out bool coarse)
    {
        coarse = false;
        var n = a.Length; var m = b.Length;
        var result = new List<Op>();
        if (n == 0 && m == 0) return result;
        if (n == 0) { for (var j = 0; j < m; j++) result.Add(new Op('+', -1, j)); return result; }
        if (m == 0) { for (var i = 0; i < n; i++) result.Add(new Op('-', i, -1)); return result; }

        var max = n + m;
        var offset = max;
        var v = new int[2 * max + 1];
        var trace = new List<int[]>();
        var work = 0L;
        var found = -1;

        for (var d = 0; d <= max; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                work++;
                if (work > maxWork)
                {
                    coarse = true;
                    result.Clear();
                    for (var i = 0; i < n; i++) result.Add(new Op('-', i, -1));
                    for (var j = 0; j < m; j++) result.Add(new Op('+', -1, j));
                    return result;
                }
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])) x = v[offset + k + 1];
                else x = v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[x] == b[y]) { x++; y++; }
                v[offset + k] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
            if (found >= 0) break;
        }

        var backOps = new List<Op>();
        var curX = n; var curY = m;
        for (var d = found; d > 0; d--)
        {
            var vd = trace[d];
            var k = curX - curY;
            var prevK = (k == -d || (k != d && vd[offset + k - 1] < vd[offset + k + 1])) ? k + 1 : k - 1;
            var prevX = vd[offset + prevK];
            var prevY = prevX - prevK;
            while (curX > prevX && curY > prevY) { backOps.Add(new Op(' ', curX - 1, curY - 1)); curX--; curY--; }
            if (curX == prevX) backOps.Add(new Op('+', -1, curY - 1)); else backOps.Add(new Op('-', curX - 1, -1));
            curX = prevX; curY = prevY;
        }
        while (curX > 0 && curY > 0) { backOps.Add(new Op(' ', curX - 1, curY - 1)); curX--; curY--; }
        backOps.Reverse();
        result.AddRange(backOps);
        return result;
    }

    // ---- Grapheme-level intraline diff on one paired (removed,added) line -----------------------------

    private static (IReadOnlyList<IntralineSpan> OldSpans, IReadOnlyList<IntralineSpan> NewSpans) IntralineDiff(string oldLine, string newLine, long maxWork)
    {
        var oldGraphemes = GraphemeBreaker.Segment(oldLine).ToArray();
        var newGraphemes = GraphemeBreaker.Segment(newLine).ToArray();
        var gOps = MyersCore(oldGraphemes, newGraphemes, maxWork, out _);

        var oldSpans = new List<IntralineSpan>();
        var newSpans = new List<IntralineSpan>();
        var oldOffset = 0; var newOffset = 0;
        var oldRunStart = -1; var oldRunLen = 0; var newRunStart = -1; var newRunLen = 0;
        foreach (var op in gOps)
        {
            if (op.Kind == '-')
            {
                if (oldRunStart < 0) oldRunStart = oldOffset;
                oldRunLen += oldGraphemes[op.AIndex].Length;
                oldOffset += oldGraphemes[op.AIndex].Length;
            }
            else if (op.Kind == '+')
            {
                if (newRunStart < 0) newRunStart = newOffset;
                newRunLen += newGraphemes[op.BIndex].Length;
                newOffset += newGraphemes[op.BIndex].Length;
            }
            else
            {
                if (oldRunStart >= 0) { oldSpans.Add(new IntralineSpan(oldRunStart, oldRunLen)); oldRunStart = -1; oldRunLen = 0; }
                if (newRunStart >= 0) { newSpans.Add(new IntralineSpan(newRunStart, newRunLen)); newRunStart = -1; newRunLen = 0; }
                oldOffset += oldGraphemes[op.AIndex].Length;
                newOffset += newGraphemes[op.BIndex].Length;
            }
        }
        if (oldRunStart >= 0) oldSpans.Add(new IntralineSpan(oldRunStart, oldRunLen));
        if (newRunStart >= 0) newSpans.Add(new IntralineSpan(newRunStart, newRunLen));
        return (oldSpans, newSpans);
    }

    // ---- Hunk grouping with context lines, materializing DiffLine text and intraline pairing ------------

    private static List<DiffHunk> GroupIntoHunks(List<Op> ops, string[] a, string[] b, DiffOptions options, bool coarse, bool oldHasTrailingNewline, bool newHasTrailingNewline)
    {
        var n = ops.Count;
        var hunks = new List<DiffHunk>();
        var i = 0;
        while (i < n)
        {
            if (ops[i].Kind == ' ') { i++; continue; }
            var changeStart = i;
            while (i < n && ops[i].Kind != ' ') i++;
            var changeEnd = i;

            var hunkStart = Math.Max(0, changeStart - options.ContextLines);
            var hunkEnd = Math.Min(n, changeEnd + options.ContextLines);
            while (true)
            {
                var nextChangeStart = hunkEnd;
                while (nextChangeStart < n && ops[nextChangeStart].Kind == ' ') nextChangeStart++;
                if (nextChangeStart >= n || nextChangeStart - hunkEnd > 2 * options.ContextLines) break;
                var lookaheadEnd = nextChangeStart;
                while (lookaheadEnd < n && ops[lookaheadEnd].Kind != ' ') lookaheadEnd++;
                hunkEnd = Math.Min(n, lookaheadEnd + options.ContextLines);
            }

            var lines = new List<DiffLine>();
            int? oldStart = null, newStart = null; var oldCount = 0; var newCount = 0;
            for (var k = hunkStart; k < hunkEnd;)
            {
                var op = ops[k];
                if (op.Kind == ' ')
                {
                    oldStart ??= op.AIndex + 1; newStart ??= op.BIndex + 1; oldCount++; newCount++;
                    var noNewline = !oldHasTrailingNewline && op.AIndex == a.Length - 1;
                    lines.Add(new DiffLine(a[op.AIndex], ' ', null, noNewline));
                    k++;
                    continue;
                }

                // Pair a contiguous run of removed lines with the immediately following run of added
                // lines 1:1 for intraline diffing (the standard "replace block" heuristic).
                var removedStart = k;
                while (k < hunkEnd && ops[k].Kind == '-') k++;
                var removedEnd = k;
                var addedStart = k;
                while (k < hunkEnd && ops[k].Kind == '+') k++;
                var addedEnd = k;
                var pairCount = Math.Min(removedEnd - removedStart, addedEnd - addedStart);

                for (var p = 0; p < removedEnd - removedStart; p++)
                {
                    var rOp = ops[removedStart + p];
                    oldStart ??= rOp.AIndex + 1; oldCount++;
                    var noNewline = !oldHasTrailingNewline && rOp.AIndex == a.Length - 1;
                    IReadOnlyList<IntralineSpan>? changes = null;
                    if (p < pairCount) changes = IntralineDiff(a[rOp.AIndex], b[ops[addedStart + p].BIndex], options.MaxWork).OldSpans;
                    lines.Add(new DiffLine(a[rOp.AIndex], '-', changes, noNewline));
                }
                for (var p = 0; p < addedEnd - addedStart; p++)
                {
                    var aOp = ops[addedStart + p];
                    newStart ??= aOp.BIndex + 1; newCount++;
                    var noNewline = !newHasTrailingNewline && aOp.BIndex == b.Length - 1;
                    IReadOnlyList<IntralineSpan>? changes = null;
                    if (p < pairCount) changes = IntralineDiff(a[ops[removedStart + p].AIndex], b[aOp.BIndex], options.MaxWork).NewSpans;
                    lines.Add(new DiffLine(b[aOp.BIndex], '+', changes, noNewline));
                }
            }
            hunks.Add(new DiffHunk(lines, coarse, oldStart ?? 1, oldCount, newStart ?? 1, newCount));
            i = hunkEnd;
        }
        return hunks;
    }

    // ---- Unified patch parsing -------------------------------------------------------------------------

    private static readonly System.Text.RegularExpressions.Regex HunkHeader =
        new(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Parses unified-diff text (as produced by <c>diff -u</c>/<c>git diff</c>) into
    /// <see cref="DiffFile"/> entries. Malformed hunk headers or a hunk whose body doesn't match its
    /// declared line counts raise <see cref="DiffParseException"/> naming the offending 1-based source
    /// line, never a partially-applied or silently-truncated result.</summary>
    public static IReadOnlyList<DiffFile> ParseUnifiedPatch(string patchText)
    {
        ArgumentNullException.ThrowIfNull(patchText);
        var lines = patchText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var files = new List<DiffFile>();
        string? oldPath = null; string? newPath = null;
        List<DiffHunk>? hunks = null;
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                if (hunks is not null) files.Add(new DiffFile(oldPath, newPath, hunks));
                oldPath = StripPatchPathPrefix(line[4..]);
                newPath = null; hunks = [];
                i++;
                if (i >= lines.Length || !lines[i].StartsWith("+++ ", StringComparison.Ordinal)) throw new DiffParseException(i + 1, "Expected a '+++' file header after '---'.");
                newPath = StripPatchPathPrefix(lines[i][4..]);
                i++;
                continue;
            }
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                if (hunks is null) throw new DiffParseException(i + 1, "Hunk header found before any '---'/'+++' file headers.");
                var m = HunkHeader.Match(line);
                if (!m.Success) throw new DiffParseException(i + 1, $"Malformed hunk header: '{line}'.");
                var oldStart = int.Parse(m.Groups[1].Value);
                var oldCount = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;
                var newStart = int.Parse(m.Groups[3].Value);
                var newCount = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 1;
                i++;
                var body = new List<DiffLine>();
                var seenOld = 0; var seenNew = 0;
                while (i < lines.Length && lines[i].Length > 0 && (lines[i][0] is ' ' or '-' or '+' || lines[i].StartsWith("\\ No newline", StringComparison.Ordinal)))
                {
                    var body_line = lines[i];
                    if (body_line.StartsWith("\\ No newline", StringComparison.Ordinal))
                    {
                        if (body.Count == 0) throw new DiffParseException(i + 1, "'\\ No newline' marker with no preceding line.");
                        var last = body[^1];
                        body[^1] = last with { NoNewlineAtEnd = true };
                        i++;
                        continue;
                    }
                    var kind = body_line[0];
                    var text = body_line.Length > 1 ? body_line[1..] : "";
                    body.Add(new DiffLine(text, kind));
                    if (kind == ' ') { seenOld++; seenNew++; } else if (kind == '-') seenOld++; else seenNew++;
                    i++;
                }
                if (seenOld != oldCount) throw new DiffParseException(i, $"Hunk header declared {oldCount} old-side line(s) but body has {seenOld}.");
                if (seenNew != newCount) throw new DiffParseException(i, $"Hunk header declared {newCount} new-side line(s) but body has {seenNew}.");
                hunks!.Add(new DiffHunk(body, false, oldStart, oldCount, newStart, newCount));
                continue;
            }
            i++;
        }
        if (hunks is not null) files.Add(new DiffFile(oldPath, newPath, hunks));
        return files;
    }

    private static string StripPatchPathPrefix(string pathField)
    {
        var path = pathField.Split('\t')[0].Trim();
        return path is "/dev/null" ? path : path;
    }
}
