// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Unicode;

/// <summary>Word boundaries for text editing. <see cref="WordAt"/> finds the word under a position for double-click selection: a word is a run of
/// letters, digits and underscores, and runs of whitespace and runs of other characters (punctuation, symbols) are selected as their own units.
/// <see cref="FindWordBackward"/> and <see cref="FindWordForward"/> (in <c>Editing/WordBoundaries.cs</c>) move the caret by words. Both are
/// deliberate simplifications of UAX #29: the pinned Unicode data does not ship the WordBreak property tables.</summary>
internal static partial class WordBoundaries
{
    private enum Kind { Word, Space, Other }

    private static Kind Classify(string grapheme)
    {
        var rune = Rune.GetRuneAt(grapheme, 0);
        if (Rune.IsLetterOrDigit(rune) || rune.Value == '_') return Kind.Word;
        return Rune.IsWhiteSpace(rune) ? Kind.Space : Kind.Other;
    }

    /// <summary>Returns the half-open grapheme range of the run containing <paramref name="index"/>. An index at the end of the
    /// text selects the last run. Requires at least one grapheme.</summary>
    internal static (int Start, int End) WordAt(IReadOnlyList<string> graphemes, int index)
    {
        var at = Math.Clamp(index, 0, graphemes.Count - 1);
        var kind = Classify(graphemes[at]);
        var start = at;
        while (start > 0 && Classify(graphemes[start - 1]) == kind) start--;
        var end = at + 1;
        while (end < graphemes.Count && Classify(graphemes[end]) == kind) end++;
        return (start, end);
    }
}
