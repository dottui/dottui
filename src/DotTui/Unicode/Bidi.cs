// SPDX-License-Identifier: MIT

namespace DotTui.Unicode;

/// <summary>UAX #9 Bidi_Class values. The numbering matches tools/DotTui.UnicodeGen's BidiClass.dat codes.</summary>
internal enum BidiClass : byte
{
    L = 0, R = 1, AL = 2, EN = 3, ES = 4, ET = 5, AN = 6, CS = 7, NSM = 8, BN = 9, B = 10, S = 11, WS = 12, ON = 13,
    LRE = 14, LRO = 15, RLE = 16, RLO = 17, PDF = 18, LRI = 19, RLI = 20, FSI = 21, PDI = 22,
}

/// <summary>UAX #9 Bidi_Paired_Bracket_Type values, matching BidiBrackets.dat codes.</summary>
internal enum BidiBracketType : byte { None = 0, Open = 1, Close = 2 }

/// <summary>The resolved embedding levels of one text run under the Unicode Bidirectional Algorithm.</summary>
/// <param name="Levels">One level per input unit. Units removed by rule X9 (embedding/override controls and
/// boundary neutrals) are reported as <see cref="BidiAlgorithm.RemovedLevel"/>.</param>
/// <param name="ParagraphLevel">The resolved paragraph embedding level of the first paragraph.</param>
internal readonly record struct BidiResolution(byte[] Levels, byte ParagraphLevel);

/// <summary>A managed implementation of the Unicode Bidirectional Algorithm (UAX #9, Unicode 17.0.0): rules
/// P2-P3, X1-X10, W1-W7, N0-N2, I1-I2 and L1-L2, validated by the permanent conformance tests against the
/// official BidiTest.txt and BidiCharacterTest.txt vectors pinned under data/unicode/17.0.0/.</summary>
internal static class BidiAlgorithm
{
    /// <summary>Level reported for units that rule X9 removes.</summary>
    public const byte RemovedLevel = byte.MaxValue;
    private const int MaxDepth = 125;
    private const int MaxBracketPairs = 63;

    /// <summary>Resolves levels for code points, deriving each class, mirror and bracket from the pinned tables.</summary>
    /// <param name="codepoints">The text as Unicode scalar values.</param>
    /// <param name="paragraphLevel">0 (LTR), 1 (RTL), or -1 to apply P2-P3 (first strong character).</param>
    public static BidiResolution Resolve(ReadOnlySpan<int> codepoints, int paragraphLevel)
    {
        var classes = new BidiClass[codepoints.Length];
        var pairs = new int[codepoints.Length];
        var bracketTypes = new BidiBracketType[codepoints.Length];
        for (var i = 0; i < codepoints.Length; i++)
        {
            classes[i] = UnicodeTables.ClassifyBidi(codepoints[i]);
            var (pair, type) = UnicodeTables.PairedBracket(codepoints[i]);
            // BD16 matches brackets by canonical equivalence: U+2329/U+232A decompose to U+3008/U+3009.
            pairs[i] = type == BidiBracketType.Open ? CanonicalBracket(pair) : type == BidiBracketType.Close ? CanonicalBracket(codepoints[i]) : -1;
            bracketTypes[i] = type;
        }
        return Resolve(classes, pairs, bracketTypes, paragraphLevel);
    }

    private static int CanonicalBracket(int codepoint) => codepoint switch { 0x2329 => 0x3008, 0x232A => 0x3009, _ => codepoint };

    /// <summary>Resolves levels from Bidi_Class values alone (no bracket pairs), as BidiTest.txt specifies.</summary>
    public static BidiResolution Resolve(ReadOnlySpan<BidiClass> classes, int paragraphLevel)
    {
        var none = new int[classes.Length];
        Array.Fill(none, -1);
        return Resolve(classes, none, new BidiBracketType[classes.Length], paragraphLevel);
    }

    /// <summary>Resolves levels. <paramref name="bracketKeys"/> holds, per unit, the canonical closing bracket
    /// that pairs it (for an opener, its pair; for a closer, itself), so opener and closer keys compare equal.</summary>
    public static BidiResolution Resolve(ReadOnlySpan<BidiClass> classes, ReadOnlySpan<int> bracketKeys, ReadOnlySpan<BidiBracketType> bracketTypes, int paragraphLevel)
    {
        var n = classes.Length;
        var levels = new byte[n];
        byte firstParagraphLevel = paragraphLevel >= 0 ? (byte)paragraphLevel : (byte)0;
        var start = 0;
        var first = true;
        // P1: each paragraph (ending with, and including, a paragraph separator) is resolved on its own.
        while (start < n)
        {
            var end = start;
            while (end < n && classes[end] != BidiClass.B) end++;
            if (end < n) end++;
            var level = new Paragraph(classes[start..end].ToArray(), bracketKeys[start..end].ToArray(), bracketTypes[start..end].ToArray(), paragraphLevel).Run(levels.AsSpan(start, end - start));
            if (first) { firstParagraphLevel = level; first = false; }
            start = end;
        }
        return new BidiResolution(levels, firstParagraphLevel);
    }

    /// <summary>Rule L2: the visual order of <paramref name="levels"/> as logical indices, left to right. Units at
    /// <see cref="RemovedLevel"/> take the level of the preceding unit (or the paragraph level) so they stay with
    /// their neighbours; pass <paramref name="omitRemoved"/> to drop them, as the conformance files do.</summary>
    public static int[] VisualOrder(ReadOnlySpan<byte> levels, byte paragraphLevel, bool omitRemoved = false)
    {
        var effective = new byte[levels.Length];
        var previous = paragraphLevel;
        for (var i = 0; i < levels.Length; i++) effective[i] = previous = levels[i] == RemovedLevel ? previous : levels[i];
        var order = new int[levels.Length];
        for (var i = 0; i < order.Length; i++) order[i] = i;
        byte highest = 0, lowestOdd = byte.MaxValue;
        foreach (var level in effective)
        {
            if (level > highest) highest = level;
            if ((level & 1) == 1 && level < lowestOdd) lowestOdd = level;
        }
        for (var level = highest; level >= lowestOdd && lowestOdd != byte.MaxValue; level--)
        {
            for (var i = 0; i < order.Length;)
            {
                if (effective[order[i]] < level) { i++; continue; }
                var j = i;
                while (j < order.Length && effective[order[j]] >= level) j++;
                Array.Reverse(order, i, j - i);
                i = j;
            }
            if (level == 0) break;
        }
        if (!omitRemoved) return order;
        var kept = new List<int>(order.Length);
        foreach (var i in order) if (levels[i] != RemovedLevel) kept.Add(i);
        return [.. kept];
    }

    private static bool IsRemovedByX9(BidiClass c) => c is BidiClass.RLE or BidiClass.LRE or BidiClass.RLO or BidiClass.LRO or BidiClass.PDF or BidiClass.BN;
    private static bool IsIsolateInitiator(BidiClass c) => c is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI;
    private static bool IsNeutralOrIsolate(BidiClass c) => c is BidiClass.B or BidiClass.S or BidiClass.WS or BidiClass.ON or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI;

    private sealed class Paragraph(BidiClass[] initial, int[] bracketKeys, BidiBracketType[] bracketTypes, int requestedLevel)
    {
        private readonly int _n = initial.Length;
        private readonly BidiClass[] _types = (BidiClass[])initial.Clone();
        private readonly byte[] _levels = new byte[initial.Length];
        // X10 compares embedding levels from X1-X8; _levels gains implicit levels as sequences resolve.
        private byte[] _embedding = [];
        private readonly int[] _matchingPdi = new int[initial.Length];
        private readonly int[] _matchingInitiator = new int[initial.Length];
        private byte _paragraphLevel;

        public byte Run(Span<byte> output)
        {
            MatchIsolates();
            _paragraphLevel = requestedLevel >= 0 ? (byte)requestedLevel : (byte)FirstStrong(0, _n, 0);
            ApplyExplicit();
            _embedding = (byte[])_levels.Clone();
            foreach (var sequence in IsolatingRunSequences()) ResolveSequence(sequence);
            ApplyL1();
            for (var i = 0; i < _n; i++) output[i] = IsRemovedByX9(initial[i]) ? RemovedLevel : _levels[i];
            return _paragraphLevel;
        }

        // BD9: an isolate initiator matches the first following PDI at the same isolate depth.
        private void MatchIsolates()
        {
            Array.Fill(_matchingPdi, -1);
            Array.Fill(_matchingInitiator, -1);
            var open = new Stack<int>();
            for (var i = 0; i < _n; i++)
            {
                if (IsIsolateInitiator(initial[i])) open.Push(i);
                else if (initial[i] == BidiClass.PDI && open.Count > 0)
                {
                    var initiator = open.Pop();
                    _matchingPdi[initiator] = i;
                    _matchingInitiator[i] = initiator;
                }
            }
        }

        // P2-P3: the first L/R/AL in [start, end), skipping isolate contents; `fallback` when there is none.
        private int FirstStrong(int start, int end, int fallback)
        {
            for (var i = start; i < end; i++)
            {
                var c = initial[i];
                if (c == BidiClass.L) return 0;
                if (c is BidiClass.R or BidiClass.AL) return 1;
                if (IsIsolateInitiator(c)) { if (_matchingPdi[i] < 0) return fallback; i = _matchingPdi[i]; }
            }
            return fallback;
        }

        // X1-X8.
        private void ApplyExplicit()
        {
            var stackLevel = new byte[MaxDepth + 2];
            var stackOverride = new BidiClass[MaxDepth + 2];
            var stackIsolate = new bool[MaxDepth + 2];
            var depth = 0;
            stackLevel[0] = _paragraphLevel; stackOverride[0] = BidiClass.ON; stackIsolate[0] = false;
            int overflowIsolates = 0, overflowEmbeddings = 0, validIsolates = 0;

            for (var i = 0; i < _n; i++)
            {
                var c = initial[i];
                switch (c)
                {
                    case BidiClass.RLE or BidiClass.LRE or BidiClass.RLO or BidiClass.LRO:
                        {
                            var rtl = c is BidiClass.RLE or BidiClass.RLO;
                            var next = rtl ? (stackLevel[depth] + 1) | 1 : (stackLevel[depth] + 2) & ~1;
                            if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                            {
                                depth++;
                                stackLevel[depth] = (byte)next;
                                stackOverride[depth] = c == BidiClass.RLO ? BidiClass.R : c == BidiClass.LRO ? BidiClass.L : BidiClass.ON;
                                stackIsolate[depth] = false;
                            }
                            else if (overflowIsolates == 0) overflowEmbeddings++;
                            _levels[i] = stackLevel[depth];
                            break;
                        }
                    case BidiClass.RLI or BidiClass.LRI or BidiClass.FSI:
                        {
                            _levels[i] = stackLevel[depth];
                            if (stackOverride[depth] != BidiClass.ON) _types[i] = stackOverride[depth];
                            var rtl = c == BidiClass.RLI
                                || (c == BidiClass.FSI && FirstStrong(i + 1, _matchingPdi[i] < 0 ? _n : _matchingPdi[i], 0) == 1);
                            var next = rtl ? (stackLevel[depth] + 1) | 1 : (stackLevel[depth] + 2) & ~1;
                            if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                            {
                                validIsolates++;
                                depth++;
                                stackLevel[depth] = (byte)next;
                                stackOverride[depth] = BidiClass.ON;
                                stackIsolate[depth] = true;
                            }
                            else overflowIsolates++;
                            break;
                        }
                    case BidiClass.PDI:
                        if (overflowIsolates > 0) overflowIsolates--;
                        else if (validIsolates > 0)
                        {
                            overflowEmbeddings = 0;
                            while (!stackIsolate[depth]) depth--;
                            depth--;
                            validIsolates--;
                        }
                        _levels[i] = stackLevel[depth];
                        if (stackOverride[depth] != BidiClass.ON) _types[i] = stackOverride[depth];
                        break;
                    case BidiClass.PDF:
                        if (overflowIsolates > 0) { }
                        else if (overflowEmbeddings > 0) overflowEmbeddings--;
                        else if (!stackIsolate[depth] && depth > 0) depth--;
                        _levels[i] = stackLevel[depth];
                        break;
                    case BidiClass.B:
                        _levels[i] = _paragraphLevel;
                        break;
                    case BidiClass.BN:
                        _levels[i] = stackLevel[depth];
                        break;
                    default:
                        _levels[i] = stackLevel[depth];
                        if (stackOverride[depth] != BidiClass.ON) _types[i] = stackOverride[depth];
                        break;
                }
            }
        }

        // X9-X10 / BD13: level runs over the units X9 keeps, chained across matched isolate initiator/PDI pairs.
        private List<int[]> IsolatingRunSequences()
        {
            var runs = new List<List<int>>();
            var runOf = new int[_n];
            List<int>? current = null;
            var currentLevel = -1;
            for (var i = 0; i < _n; i++)
            {
                if (IsRemovedByX9(initial[i])) continue;
                if (current is null || _embedding[i] != currentLevel) { current = []; runs.Add(current); currentLevel = _embedding[i]; }
                current.Add(i);
                runOf[i] = runs.Count - 1;
            }

            var sequences = new List<int[]>();
            foreach (var run in runs)
            {
                if (initial[run[0]] == BidiClass.PDI && _matchingInitiator[run[0]] >= 0) continue;
                var sequence = new List<int>(run);
                while (true)
                {
                    var last = sequence[^1];
                    if (!IsIsolateInitiator(initial[last]) || _matchingPdi[last] < 0) break;
                    sequence.AddRange(runs[runOf[_matchingPdi[last]]]);
                }
                sequences.Add([.. sequence]);
            }
            return sequences;
        }

        private void ResolveSequence(int[] seq)
        {
            var count = seq.Length;
            var level = _embedding[seq[0]];
            var before = seq[0] - 1;
            while (before >= 0 && IsRemovedByX9(initial[before])) before--;
            var prevLevel = before >= 0 ? _embedding[before] : _paragraphLevel;
            var lastUnit = seq[^1];
            int succLevel;
            if (IsIsolateInitiator(initial[lastUnit])) succLevel = _paragraphLevel;
            else
            {
                var after = lastUnit + 1;
                while (after < _n && IsRemovedByX9(initial[after])) after++;
                succLevel = after < _n ? _embedding[after] : _paragraphLevel;
            }
            var sos = (Math.Max(prevLevel, level) & 1) == 1 ? BidiClass.R : BidiClass.L;
            var eos = (Math.Max(succLevel, level) & 1) == 1 ? BidiClass.R : BidiClass.L;

            var t = new BidiClass[count];
            for (var k = 0; k < count; k++) t[k] = _types[seq[k]];
            var beforeWeak = (BidiClass[])t.Clone();

            // W1: NSM takes the previous type (ON after an isolate initiator or PDI; sos at the start).
            for (var k = 0; k < count; k++)
                if (t[k] == BidiClass.NSM)
                    t[k] = k == 0 ? sos : t[k - 1] is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI ? BidiClass.ON : t[k - 1];
            // W2: EN after AL (through any non-strong run) becomes AN.
            var lastStrong = sos;
            for (var k = 0; k < count; k++)
            {
                if (t[k] is BidiClass.L or BidiClass.R or BidiClass.AL) lastStrong = t[k];
                else if (t[k] == BidiClass.EN && lastStrong == BidiClass.AL) t[k] = BidiClass.AN;
            }
            // W3: AL becomes R.
            for (var k = 0; k < count; k++) if (t[k] == BidiClass.AL) t[k] = BidiClass.R;
            // W4: a single ES between ENs becomes EN; a single CS between two ENs or two ANs takes their type.
            for (var k = 1; k < count - 1; k++)
            {
                if (t[k] == BidiClass.ES && t[k - 1] == BidiClass.EN && t[k + 1] == BidiClass.EN) t[k] = BidiClass.EN;
                else if (t[k] == BidiClass.CS && t[k - 1] == t[k + 1] && t[k - 1] is BidiClass.EN or BidiClass.AN) t[k] = t[k - 1];
            }
            // W5: a run of ETs adjacent to an EN becomes EN.
            for (var k = 0; k < count;)
            {
                if (t[k] != BidiClass.ET) { k++; continue; }
                var end = k;
                while (end < count && t[end] == BidiClass.ET) end++;
                if ((k > 0 && t[k - 1] == BidiClass.EN) || (end < count && t[end] == BidiClass.EN))
                    for (var m = k; m < end; m++) t[m] = BidiClass.EN;
                k = end;
            }
            // W6: remaining separators and terminators become ON.
            for (var k = 0; k < count; k++) if (t[k] is BidiClass.ES or BidiClass.ET or BidiClass.CS) t[k] = BidiClass.ON;
            // W7: EN after L (or an L sos) becomes L.
            lastStrong = sos;
            for (var k = 0; k < count; k++)
            {
                if (t[k] is BidiClass.L or BidiClass.R) lastStrong = t[k];
                else if (t[k] == BidiClass.EN && lastStrong == BidiClass.L) t[k] = BidiClass.L;
            }

            var embedding = (level & 1) == 1 ? BidiClass.R : BidiClass.L;
            ResolveBrackets(seq, t, beforeWeak, sos, embedding);

            // N1-N2: a run of neutrals and isolate controls takes the direction of equal strong neighbours
            // (EN/AN count as R), otherwise the embedding direction.
            for (var k = 0; k < count;)
            {
                if (!IsNeutralOrIsolate(t[k])) { k++; continue; }
                var end = k;
                while (end < count && IsNeutralOrIsolate(t[end])) end++;
                var leading = k == 0 ? sos : StrongForNeutrals(t[k - 1]);
                var trailing = end == count ? eos : StrongForNeutrals(t[end]);
                var resolved = leading == trailing ? leading : embedding;
                for (var m = k; m < end; m++) t[m] = resolved;
                k = end;
            }

            // I1-I2.
            for (var k = 0; k < count; k++)
            {
                var i = seq[k];
                if ((level & 1) == 0)
                {
                    if (t[k] == BidiClass.R) _levels[i] = (byte)(level + 1);
                    else if (t[k] is BidiClass.AN or BidiClass.EN) _levels[i] = (byte)(level + 2);
                }
                else if (t[k] is BidiClass.L or BidiClass.EN or BidiClass.AN) _levels[i] = (byte)(level + 1);
            }
        }

        private static BidiClass StrongForNeutrals(BidiClass c) => c is BidiClass.EN or BidiClass.AN ? BidiClass.R : c;

        // BD16 + N0: pair brackets whose current type is ON, then resolve each pair from its contents and context.
        private void ResolveBrackets(int[] seq, BidiClass[] t, BidiClass[] beforeWeak, BidiClass sos, BidiClass embedding)
        {
            var count = seq.Length;
            var pairs = new List<(int Open, int Close)>();
            var stack = new List<(int Key, int Position)>();
            for (var k = 0; k < count; k++)
            {
                var i = seq[k];
                if (bracketTypes[i] == BidiBracketType.None || t[k] != BidiClass.ON) continue;
                if (bracketTypes[i] == BidiBracketType.Open)
                {
                    if (stack.Count == MaxBracketPairs) break;
                    stack.Add((bracketKeys[i], k));
                    continue;
                }
                for (var s = stack.Count - 1; s >= 0; s--)
                {
                    if (stack[s].Key != bracketKeys[i]) continue;
                    pairs.Add((stack[s].Position, k));
                    stack.RemoveRange(s, stack.Count - s);
                    break;
                }
            }
            pairs.Sort((a, b) => a.Open.CompareTo(b.Open));

            var opposite = embedding == BidiClass.L ? BidiClass.R : BidiClass.L;
            foreach (var (open, close) in pairs)
            {
                var foundEmbedding = false;
                var foundOpposite = false;
                for (var k = open + 1; k < close; k++)
                {
                    var strong = StrongForBrackets(t[k]);
                    if (strong == embedding) { foundEmbedding = true; break; }
                    if (strong == opposite) foundOpposite = true;
                }
                BidiClass? resolved = null;
                if (foundEmbedding) resolved = embedding;
                else if (foundOpposite)
                {
                    var context = sos;
                    for (var k = open - 1; k >= 0; k--)
                    {
                        var strong = StrongForBrackets(t[k]);
                        if (strong is BidiClass.L or BidiClass.R) { context = strong.Value; break; }
                    }
                    resolved = context == opposite ? opposite : embedding;
                }
                if (resolved is not { } direction) continue;
                SetBracket(open, direction);
                SetBracket(close, direction);
            }

            // Units that were NSM before W1 and follow a bracket that N0 changed take the bracket's new type.
            void SetBracket(int k, BidiClass direction)
            {
                t[k] = direction;
                for (var m = k + 1; m < count && beforeWeak[m] == BidiClass.NSM; m++) t[m] = direction;
            }
        }

        private static BidiClass? StrongForBrackets(BidiClass c) => c switch
        {
            BidiClass.L => BidiClass.L,
            BidiClass.R or BidiClass.EN or BidiClass.AN => BidiClass.R,
            _ => null,
        };

        // L1: separators, and whitespace/isolate controls (with X9-removed units) before them or at line end,
        // reset to the paragraph level. Uses the original classes, before any override.
        private void ApplyL1()
        {
            var trailing = true;
            for (var i = _n - 1; i >= 0; i--)
            {
                var c = initial[i];
                if (c is BidiClass.S or BidiClass.B) { _levels[i] = _paragraphLevel; trailing = true; continue; }
                if (trailing && (c is BidiClass.WS or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI || IsRemovedByX9(c)))
                {
                    _levels[i] = _paragraphLevel;
                    continue;
                }
                trailing = false;
            }
        }
    }
}
