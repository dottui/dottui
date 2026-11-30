// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Hand-rolled, incremental, per-line lexical highlighter for Python. Tracks whether a line ends
/// inside an unterminated triple-quoted string (and whether that string is an f-string) via
/// <see cref="SyntaxState"/>, returned from <see cref="HighlightLine"/>, so multi-line docstrings/
/// triple-quoted strings highlight correctly across calls: pass the returned state as the next call's
/// <c>previous</c> argument.</summary>
public sealed class PythonHighlighter : ISyntaxHighlighter
{
    private const int TokenNone = 0;
    private const int TokenTripleSingle = 1;
    private const int TokenTripleDouble = 2;
    private const int TokenTripleSingleF = 3;
    private const int TokenTripleDoubleF = 4;

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "def", "class", "if", "elif", "else", "for", "while", "try", "except", "finally", "with", "as",
        "import", "from", "return", "yield", "lambda", "pass", "break", "continue", "global", "nonlocal",
        "raise", "assert", "async", "await", "not", "and", "or", "is", "in", "None", "True", "False", "del",
    };

    private readonly Style KeywordStyle;
    private readonly Style StringStyle;
    private readonly Style CommentStyle;
    private readonly Style NumberStyle;
    private readonly Style DecoratorStyle;
    private readonly Style InterpolationStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public PythonHighlighter(Theme? theme = null)
    {
        KeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        DecoratorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction, TextDecorations.Bold);
        InterpolationStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = 0;
        var checkDecorator = previous.Token == TokenNone;

        if (previous.Token != TokenNone)
        {
            var contIsF = previous.Token is TokenTripleSingleF or TokenTripleDoubleF;
            var contQuote = previous.Token is TokenTripleSingle or TokenTripleSingleF ? '\'' : '"';
            var closeIdx = FindClosing(line, 0, contQuote, triple: true);
            if (closeIdx < 0)
            {
                if (contIsF) EmitFStringContent(line, 0, n, output);
                else Emit(output, 0, n, StringStyle);
                return previous;
            }

            if (contIsF) EmitFStringContent(line, 0, closeIdx, output);
            else if (closeIdx > 0) Emit(output, 0, closeIdx, StringStyle);
            Emit(output, closeIdx, 3, StringStyle);
            i = closeIdx + 3;
        }

        if (checkDecorator)
        {
            var j = i;
            while (j < n && (line[j] == ' ' || line[j] == '\t')) j++;
            if (j < n && line[j] == '@')
            {
                var start = j;
                j++;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_' || line[j] == '.')) j++;
                Emit(output, start, j - start, DecoratorStyle);
                i = j;
            }
        }

        while (i < n)
        {
            var c = line[i];
            if (c == '#')
            {
                Emit(output, i, n - i, CommentStyle);
                i = n;
                break;
            }
            if (c == '\'' || c == '"')
            {
                var (consumed, opens, state) = ScanString(line, i, i, output);
                i = consumed;
                if (opens) return state;
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1])))
            {
                var start = i;
                i = ScanNumber(line, i);
                if (i == start) { i++; continue; }
                Emit(output, start, i - start, NumberStyle);
                continue;
            }
            if (c == '_' || char.IsLetter(c))
            {
                var start = i;
                i++;
                while (i < n && (line[i] == '_' || char.IsLetterOrDigit(line[i]))) i++;
                var word = line[start..i];
                if (i < n && (line[i] == '\'' || line[i] == '"') && IsStringPrefix(word))
                {
                    var (consumed, opens, state) = ScanString(line, start, i, output);
                    i = consumed;
                    if (opens) return state;
                    continue;
                }
                if (IsKeyword(word)) Emit(output, start, i - start, KeywordStyle);
                continue;
            }
            i++;
        }

        return new SyntaxState(TokenNone);
    }

    /// <summary>Scans a (possibly prefixed) string literal starting at <paramref name="quoteStart"/>
    /// (prefix, if any, spans <c>[prefixStart, quoteStart)</c>). Returns the index just past what was
    /// consumed on this line, whether the string opened an unterminated triple-quoted construct, and — if
    /// so — the <see cref="SyntaxState"/> to carry into the next line.</summary>
    private (int Consumed, bool Opens, SyntaxState State) ScanString(
        ReadOnlySpan<char> line, int prefixStart, int quoteStart, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var quote = line[quoteStart];
        var isF = false;
        for (var k = prefixStart; k < quoteStart; k++)
        {
            if (line[k] is 'f' or 'F') { isF = true; break; }
        }

        var triple = quoteStart + 3 <= n && line[quoteStart + 1] == quote && line[quoteStart + 2] == quote;
        var contentStart = triple ? quoteStart + 3 : quoteStart + 1;
        var quoteLen = triple ? 3 : 1;

        var closeIdx = FindClosing(line, contentStart, quote, triple);
        var terminated = closeIdx >= 0;
        var contentEnd = terminated ? closeIdx : n;
        var totalEnd = terminated ? contentEnd + quoteLen : n;

        if (isF)
        {
            if (contentStart > prefixStart) Emit(output, prefixStart, contentStart - prefixStart, StringStyle);
            EmitFStringContent(line, contentStart, contentEnd, output);
            if (terminated) Emit(output, contentEnd, quoteLen, StringStyle);
        }
        else
        {
            Emit(output, prefixStart, totalEnd - prefixStart, StringStyle);
        }

        if (triple && !terminated)
        {
            var token = (quote == '\'' ? TokenTripleSingle : TokenTripleDouble) + (isF ? 2 : 0);
            return (n, true, new SyntaxState(token));
        }
        return (totalEnd, false, default);
    }

    /// <summary>Finds the index of the closing quote (single char, or the first char of a matching triple
    /// quote) starting the search at <paramref name="start"/>, honoring backslash escapes. Returns -1 if
    /// unterminated within the line.</summary>
    private int FindClosing(ReadOnlySpan<char> line, int start, char quote, bool triple)
    {
        var n = line.Length;
        var i = start;
        while (i < n)
        {
            var c = line[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == quote)
            {
                if (!triple) return i;
                if (i + 3 <= n && line[i + 1] == quote && line[i + 2] == quote) return i;
            }
            i++;
        }
        return -1;
    }

    /// <summary>Highlights the interior <c>[start, end)</c> of an f-string: literal text (including escaped
    /// <c>{{</c>/<c>}}</c>) as <see cref="StringStyle"/>, and each balanced <c>{expr}</c> substitution
    /// (including its braces) as <see cref="InterpolationStyle"/>.</summary>
    private void EmitFStringContent(ReadOnlySpan<char> line, int start, int end, IBufferWriter<HighlightSpan> output)
    {
        var i = start;
        var plainStart = start;
        while (i < end)
        {
            var c = line[i];
            if (c == '{')
            {
                if (i + 1 < end && line[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }
                if (i > plainStart) Emit(output, plainStart, i - plainStart, StringStyle);
                var exprStart = i;
                var depth = 1;
                var j = i + 1;
                while (j < end)
                {
                    if (line[j] == '{') depth++;
                    else if (line[j] == '}') { depth--; if (depth == 0) break; }
                    j++;
                }
                var exprEnd = j < end ? j + 1 : end;
                Emit(output, exprStart, exprEnd - exprStart, InterpolationStyle);
                i = exprEnd;
                plainStart = i;
                continue;
            }
            if (c == '}' && i + 1 < end && line[i + 1] == '}')
            {
                i += 2;
                continue;
            }
            i++;
        }
        if (end > plainStart) Emit(output, plainStart, end - plainStart, StringStyle);
    }

    private int ScanNumber(ReadOnlySpan<char> line, int start)
    {
        var n = line.Length;
        var i = start;
        if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'x' || line[i + 1] == 'X'))
        {
            i += 2;
            while (i < n && (IsHexDigit(line[i]) || line[i] == '_')) i++;
            return i;
        }
        if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'o' || line[i + 1] == 'O'))
        {
            i += 2;
            while (i < n && ((line[i] >= '0' && line[i] <= '7') || line[i] == '_')) i++;
            return i;
        }
        if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'b' || line[i + 1] == 'B'))
        {
            i += 2;
            while (i < n && (line[i] == '0' || line[i] == '1' || line[i] == '_')) i++;
            return i;
        }

        while (i < n && (char.IsDigit(line[i]) || line[i] == '_')) i++;
        if (i < n && line[i] == '.')
        {
            i++;
            while (i < n && (char.IsDigit(line[i]) || line[i] == '_')) i++;
        }
        if (i < n && (line[i] == 'e' || line[i] == 'E'))
        {
            var j = i + 1;
            if (j < n && (line[j] == '+' || line[j] == '-')) j++;
            if (j < n && char.IsDigit(line[j]))
            {
                i = j;
                while (i < n && (char.IsDigit(line[i]) || line[i] == '_')) i++;
            }
        }
        if (i < n && (line[i] == 'j' || line[i] == 'J')) i++;
        return i;
    }

    private bool IsHexDigit(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private bool IsStringPrefix(ReadOnlySpan<char> word)
    {
        if (word.Length == 1)
        {
            var c = char.ToLowerInvariant(word[0]);
            return c is 'r' or 'b' or 'f' or 'u';
        }
        if (word.Length == 2)
        {
            var a = char.ToLowerInvariant(word[0]);
            var b = char.ToLowerInvariant(word[1]);
            if (a == 'r' && (b == 'b' || b == 'f')) return true;
            if (b == 'r' && (a == 'b' || a == 'f')) return true;
        }
        return false;
    }

    private bool IsKeyword(ReadOnlySpan<char> word) => Keywords.Contains(word.ToString());

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int length, Style style)
    {
        if (length <= 0 || start < 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, length, style);
        output.Advance(1);
    }
}
