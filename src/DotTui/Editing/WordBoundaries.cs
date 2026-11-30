// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;

namespace DotTui.Unicode;

// Word movement for the editor, a port of pi's word-navigation.ts. pi segments with Intl.Segmenter (UAX #29 plus a dictionary for CJK) and treats
// the characters of its PUNCTUATION_REGEX as boundaries even inside a word-like segment. This port segments graphemes with a small UAX #29
// approximation instead, and because it never joins across the characters of that regex (letters around '.', ':', ''' and ',' are separate
// segments) pi's "split at the last punctuation inside the segment" step has nothing left to do.
internal static partial class WordBoundaries
{
    private enum Category : byte { Space, Other, Letter, Digit, Katakana, Han, Hiragana, ExtendNumLet }

    private readonly record struct Run(int Start, int End, bool IsWordLike, bool IsWhitespace);

    /// <summary>The caret offset after moving one word backward from <paramref name="cursor"/> in <paramref name="text"/>: it skips whitespace, then
    /// either one word-like segment or one run of punctuation. A <paramref name="cursor"/> at or before 0 returns 0.</summary>
    internal static int FindWordBackward(ReadOnlySpan<char> text, int cursor)
    {
        cursor = Math.Min(cursor, text.Length);
        if (cursor <= 0) return 0;
        var runs = Split(text[..cursor]);
        var index = runs.Count - 1;
        var result = cursor;
        while (index >= 0 && runs[index].IsWhitespace) result = runs[index--].Start;
        if (index < 0) return result;
        if (runs[index].IsWordLike) return runs[index].Start;
        while (index >= 0 && !runs[index].IsWordLike && !runs[index].IsWhitespace) result = runs[index--].Start;
        return result;
    }

    /// <summary>The caret offset after moving one word forward from <paramref name="cursor"/> in <paramref name="text"/>: it skips whitespace, then
    /// either one word-like segment or one run of punctuation. A <paramref name="cursor"/> at or after the end returns the text length.</summary>
    internal static int FindWordForward(ReadOnlySpan<char> text, int cursor)
    {
        if (cursor >= text.Length) return text.Length;
        cursor = Math.Max(cursor, 0);
        // Segment the whole text, not the tail: the two-character Han units are anchored at the start of a run, so the units do not depend on where the caret is.
        var runs = Split(text);
        var index = 0;
        while (index < runs.Count && runs[index].End <= cursor) index++;
        var result = cursor;
        while (index < runs.Count && runs[index].IsWhitespace) result = runs[index++].End;
        if (index >= runs.Count) return result;
        if (runs[index].IsWordLike) return runs[index].End;
        while (index < runs.Count && !runs[index].IsWordLike && !runs[index].IsWhitespace) result = runs[index++].End;
        return result;
    }

    // Segments text into words, whitespace runs and single punctuation or symbol graphemes.
    private static List<Run> Split(ReadOnlySpan<char> text)
    {
        var graphemes = GraphemeSegmenter.Segment(text);
        var count = graphemes.Count;
        var categories = new Category[count];
        for (var i = 0; i < count; i++) categories[i] = CategoryOf(graphemes[i]);
        var runs = new List<Run>();
        var offset = 0;
        var next = 0;
        while (next < count)
        {
            var first = next;
            var start = offset;
            var last = categories[next];
            offset += graphemes[next].Length;
            next++;
            while (next < count)
            {
                var candidate = categories[next];
                if (Joins(last, candidate, next - first))
                {
                    offset += graphemes[next].Length;
                    last = candidate;
                    next++;
                }
                else if (next + 1 < count && JoinsAcross(last, graphemes[next], categories[next + 1]))
                {
                    offset += graphemes[next].Length + graphemes[next + 1].Length;
                    last = categories[next + 1];
                    next += 2;
                }
                else break;
            }
            var category = categories[first];
            var whitespace = category == Category.Space;
            // ICU reports a lone underscore as punctuation; two or more make a word.
            var wordLike = !whitespace && category != Category.Other && !(category == Category.ExtendNumLet && next - first == 1);
            runs.Add(new Run(start, offset, wordLike, whitespace));
        }
        return runs;
    }

    // Whether a grapheme of category b continues a segment whose last grapheme is a and which already holds length graphemes (UAX #29 WB5, WB8-10, WB13, WB13a-b).
    private static bool Joins(Category a, Category b, int length) => a switch
    {
        Category.Space => b == Category.Space,
        Category.Letter or Category.Digit => b is Category.Letter or Category.Digit or Category.ExtendNumLet,
        Category.ExtendNumLet => b is Category.Letter or Category.Digit or Category.ExtendNumLet or Category.Katakana,
        Category.Katakana => b is Category.Katakana or Category.ExtendNumLet,
        // Without a dictionary a run of Han characters is cut into the two-character units that make up most Chinese words.
        Category.Han => b == Category.Han && length == 1,
        _ => false,
    };

    // Whether the grapheme between two word characters (WB6-7, WB11-12) keeps them in one word: a letter pair around a MidLetter or MidNumLet
    // character, a digit pair around a MidNum or MidNumLet one. The ASCII ones ('.', ':', ''' and ',' and ';') are left out on purpose, see above.
    private static bool JoinsAcross(Category before, string middle, Category after)
    {
        if (middle.Length != 1) return false;
        var c = middle[0];
        if (before == Category.Letter && after == Category.Letter) return c is '\u00B7' or '\u0387' or '\u055F' or '\u05F4' or '\u2027' or '\uFE13' or '\uFE55' or '\uFF1A' || IsMidNumLet(c);
        if (before == Category.Digit && after == Category.Digit) return c is '\u060C' or '\u060D' or '\u066C' or '\u07F8' or '\u2044' or '\uFE10' or '\uFE14' or '\uFE50' or '\uFE54' or '\uFF0C' or '\uFF1B' || IsMidNumLet(c);
        return false;
    }

    private static bool IsMidNumLet(char c) => c is '\u2018' or '\u2019' or '\u2024' or '\uFE52' or '\uFF07' or '\uFF0E';

    private static Category CategoryOf(string grapheme)
    {
        var rune = Rune.GetRuneAt(grapheme, 0);
        if (Rune.IsWhiteSpace(rune) || rune.Value == 0xFEFF) return Category.Space;
        var value = rune.Value;
        if (IsHan(value)) return Category.Han;
        if (value is >= 0x3041 and <= 0x3096 or >= 0x309D and <= 0x309F) return Category.Hiragana;
        if (value is >= 0x30A1 and <= 0x30FA or >= 0x30FC and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9D or 0x309B or 0x309C) return Category.Katakana;
        switch (Rune.GetUnicodeCategory(rune))
        {
            case UnicodeCategory.DecimalDigitNumber: return Category.Digit;
            case UnicodeCategory.ConnectorPunctuation: return Category.ExtendNumLet;
            case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark:
                return Category.Letter;
            default: return Category.Other;
        }
    }

    private static bool IsHan(int value) =>
        value is >= 0x2E80 and <= 0x2FDF or 0x3005 or 0x3007 or >= 0x3021 and <= 0x3029 or >= 0x3038 and <= 0x303B
            or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF;
}
