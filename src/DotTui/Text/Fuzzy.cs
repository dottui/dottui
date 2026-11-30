// SPDX-License-Identifier: MIT

namespace DotTui;

/// <summary>The outcome of <see cref="Fuzzy.Match"/>.</summary>
/// <param name="IsMatch">True when every query character appears in the text, in order.</param>
/// <param name="Score">The match cost: lower is better, and negative values are good matches. It is 0 when <paramref name="IsMatch"/> is false and for an empty query.</param>
public readonly record struct FuzzyResult(bool IsMatch, double Score);

/// <summary>Fuzzy subsequence matching and ranking, scored exactly as pi's <c>fuzzyMatch</c> and <c>fuzzyFilter</c> so lists order the same way.</summary>
/// <remarks>
/// <para>A text matches when all query characters appear in it in order, not necessarily next to each other. Matching works on UTF-16 code
/// units after invariant lower-casing (as <c>String.prototype.toLowerCase</c> and <c>indexOf</c> do), so it is case-insensitive and never
/// treats a surrogate pair as one character.</para>
/// <para>The score is the sum, per matched query character at text index <c>i</c>, of: <c>-5 * n</c> when it directly follows the previous match
/// (<c>n</c> counts the run so far; a match at index 0 counts as following a match, so it opens a run with <c>n</c> = 1), <c>2 * gap</c> for the
/// characters skipped since the previous match when it does not (nothing for the first match), <c>-10</c> when it follows whitespace or one of
/// <c>- _ . / :</c> (or starts the text), and <c>0.1 * i</c>. A query equal to the whole
/// (lower-cased) text subtracts a further 100. When the query is letters followed by digits, or digits followed by letters, and does not match
/// directly, the swapped form (<c>codex52</c> becomes <c>52codex</c>) is tried and scores 5 higher.</para>
/// </remarks>
public static class Fuzzy
{
    /// <summary>Scores <paramref name="text"/> against <paramref name="query"/>.</summary>
    /// <param name="query">The characters to find. An empty query matches everything with score 0.</param>
    /// <param name="text">The text searched.</param>
    /// <returns>Whether the text matches and, if so, its score (lower is better).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> or <paramref name="text"/> is null.</exception>
    public static FuzzyResult Match(string query, string text)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(text);
        return MatchLowered(query.ToLowerInvariant(), text.ToLowerInvariant());
    }

    /// <summary>Keeps the items whose text matches every token of <paramref name="query"/>, best match first.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items to filter.</param>
    /// <param name="query">The query. It is trimmed and split at whitespace and <c>/</c>; every token must match the item's text, and the token scores add up.
    /// A query with no tokens returns <paramref name="items"/> unchanged.</param>
    /// <param name="text">Returns the text matched for an item.</param>
    /// <returns>The matching items ordered by total score ascending (lower is better). Items with equal scores keep their input order.
    /// <paramref name="items"/> itself is returned when the query has no tokens.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> items, string query, Func<T, string> text)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(text);

        var tokens = Tokenize(query);
        if (tokens.Count == 0) return items;

        var scored = new List<(double Score, int Index)>();
        for (var i = 0; i < items.Count; i++)
        {
            var textLower = text(items[i]).ToLowerInvariant();
            var total = 0d;
            var all = true;
            foreach (var token in tokens)
            {
                var match = MatchLowered(token, textLower);
                if (!match.IsMatch) { all = false; break; }
                total += match.Score;
            }
            if (all) scored.Add((total, i));
        }

        scored.Sort(static (a, b) =>
        {
            var byScore = a.Score.CompareTo(b.Score);
            return byScore != 0 ? byScore : a.Index.CompareTo(b.Index);
        });

        var ordered = new T[scored.Count];
        for (var i = 0; i < ordered.Length; i++) ordered[i] = items[scored[i].Index];
        return ordered;
    }

    private static List<string> Tokenize(string query)
    {
        var tokens = new List<string>();
        var start = -1;
        for (var i = 0; i <= query.Length; i++)
        {
            var separator = i == query.Length || query[i] == '/' || IsWhiteSpace(query[i]);
            if (!separator && start < 0) start = i;
            else if (separator && start >= 0)
            {
                tokens.Add(query[start..i].ToLowerInvariant());
                start = -1;
            }
        }
        return tokens;
    }

    private static FuzzyResult MatchLowered(string queryLower, string textLower)
    {
        var primary = MatchQuery(queryLower, textLower);
        if (primary.IsMatch) return primary;

        var swapped = Swap(queryLower);
        if (swapped is null) return primary;

        var swappedMatch = MatchQuery(swapped, textLower);
        return swappedMatch.IsMatch ? new FuzzyResult(true, swappedMatch.Score + 5) : primary;
    }

    private static FuzzyResult MatchQuery(string query, string text)
    {
        if (query.Length == 0) return new FuzzyResult(true, 0);
        if (query.Length > text.Length) return default;

        var queryIndex = 0;
        var score = 0d;
        var lastMatch = -1;
        var consecutive = 0;

        while (queryIndex < query.Length)
        {
            var i = text.IndexOf(query[queryIndex], lastMatch + 1);
            if (i < 0) break;

            var isWordBoundary = i == 0 || IsBoundaryChar(text[i - 1]);

            if (lastMatch == i - 1)
            {
                consecutive++;
                score -= consecutive * 5;
            }
            else
            {
                consecutive = 0;
                if (lastMatch >= 0) score += (i - lastMatch - 1) * 2;
            }

            if (isWordBoundary) score -= 10;
            score += i * 0.1;

            lastMatch = i;
            queryIndex++;
        }

        if (queryIndex < query.Length) return default;
        if (string.Equals(query, text, StringComparison.Ordinal)) score -= 100;
        return new FuzzyResult(true, score);
    }

    /// <summary>The digits-then-letters form of a letters-then-digits query (<c>[a-z]+[0-9]+</c>) and the reverse, or null for any other query.</summary>
    private static string? Swap(string query)
    {
        var split = 0;
        while (split < query.Length && IsAsciiLower(query[split])) split++;
        if (split > 0 && split < query.Length && AllDigits(query, split)) return string.Concat(query.AsSpan(split), query.AsSpan(0, split));

        split = 0;
        while (split < query.Length && IsAsciiDigit(query[split])) split++;
        if (split > 0 && split < query.Length && AllAsciiLower(query, split)) return string.Concat(query.AsSpan(split), query.AsSpan(0, split));

        return null;

        static bool AllDigits(string s, int from) { for (var i = from; i < s.Length; i++) if (!IsAsciiDigit(s[i])) return false; return true; }
        static bool AllAsciiLower(string s, int from) { for (var i = from; i < s.Length; i++) if (!IsAsciiLower(s[i])) return false; return true; }
    }

    private static bool IsAsciiLower(char c) => c is >= 'a' and <= 'z';

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static bool IsBoundaryChar(char c) => c is '-' or '_' or '.' or '/' or ':' || IsWhiteSpace(c);

    /// <summary>ECMAScript <c>\s</c> (white space plus line terminators); it differs from <see cref="char.IsWhiteSpace(char)"/> at U+0085, U+001C to U+001F and U+FEFF.</summary>
    private static bool IsWhiteSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF' => true,
        >= '\u2000' and <= '\u200A' => true,
        _ => false,
    };
}
