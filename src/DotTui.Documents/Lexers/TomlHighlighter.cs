// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled lexical highlighter for TOML (see https://toml.io). Tracks
/// whether a line ends inside an unterminated multi-line basic (<c>"""</c>) or literal (<c>'''</c>)
/// string via <see cref="SyntaxState"/>; every other construct is fully re-derivable from the current
/// line alone. Never throws: malformed/truncated input simply yields fewer/no spans for the offending
/// fragment.</summary>
/// <remarks>Continuation state for multi-line basic/literal strings is threaded via the return value:
/// a caller passes the <see cref="SyntaxState"/> returned by one call as <c>previous</c> to the next.</remarks>
public sealed class TomlHighlighter : ISyntaxHighlighter
{
    // SyntaxState.Token: 0 = not inside a multi-line string. 1 = inside a """ multi-line basic string.
    // 2 = inside a ''' multi-line literal string. Payload is unused (the delimiter is implied by Token).
    private const int None = 0;
    private const int InBasicMultiline = 1;
    private const int InLiteralMultiline = 2;

    private readonly Style CommentStyle;
    private readonly Style TableStyle;
    private readonly Style KeyStyle;
    private readonly Style StringStyle;
    private readonly Style BoolStyle;
    private readonly Style NumberStyle;
    private readonly Style DateTimeStyle;
    private readonly Style PunctuationStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public TomlHighlighter(Theme? theme = null)
    {
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        TableStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType, TextDecorations.Bold);
        KeyStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        BoolStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        DateTimeStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxAttribute);
        PunctuationStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var token = previous.Token;
        var i = 0;
        var expectingKey = true;

        if (token is InBasicMultiline or InLiteralMultiline)
        {
            var quote = token == InBasicMultiline ? '"' : '\'';
            var closeAt = FindMultilineClose(line, quote);
            if (closeAt < 0)
            {
                // Whole line remains inside the multi-line string; state carries forward unchanged.
                Emit(output, 0, length, StringStyle);
                return previous;
            }
            var end = Math.Min(length, closeAt + 3);
            Emit(output, 0, end, StringStyle);
            i = end;
            token = None;
            expectingKey = false; // the closed string was itself a value; only punctuation/comment can follow
        }

        token = HighlightRest(line, i, output, expectingKey, token);
        return new SyntaxState(token);
    }

    /// <summary>Scans from <paramref name="start"/> to end of line, classifying comments, table
    /// headers, keys, values, and structural punctuation. Returns the resulting multi-line-string
    /// token (<see cref="None"/> unless a <c>"""</c>/<c>'''</c> opened without closing on this line).</summary>
    private int HighlightRest(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output, bool expectingKey, int token)
    {
        var i = start;
        var length = line.Length;
        var atLineStart = true; // true until we've consumed the key portion (or determined none exists)
        var sawEquals = !expectingKey;

        while (i < length)
        {
            var c = line[i];

            if (c is ' ' or '\t') { i++; continue; }

            if (c == '#')
            {
                Emit(output, i, length - i, CommentStyle);
                return token;
            }

            if (atLineStart && c == '[')
            {
                // Table header: [name] or [[name]] — consume to matching closing bracket(s) on this line.
                var tableStart = i;
                var doubled = i + 1 < length && line[i + 1] == '[';
                var j = doubled ? i + 2 : i + 1;
                while (j < length && line[j] != ']') j++;
                if (j < length)
                {
                    var closeLen = doubled && j + 1 < length && line[j + 1] == ']' ? 2 : 1;
                    var tableEnd = j + closeLen;
                    Emit(output, tableStart, tableEnd - tableStart, TableStyle);
                    i = tableEnd;
                }
                else
                {
                    // Unterminated table header at EOF: highlight what's there, no throw.
                    Emit(output, tableStart, length - tableStart, TableStyle);
                    return token;
                }
                atLineStart = true;
                continue;
            }

            if (!sawEquals)
            {
                // Left-hand side: bare/quoted/dotted key, up to (not including) '='.
                var keyStart = i;
                var eq = FindKeyEquals(line, i);
                if (eq < 0)
                {
                    // No '=' on the remainder of the line — treat rest as key-ish/garbage without throwing.
                    if (i < length) Emit(output, i, length - i, KeyStyle);
                    return token;
                }
                var keyEnd = eq;
                while (keyEnd > keyStart && (line[keyEnd - 1] == ' ' || line[keyEnd - 1] == '\t')) keyEnd--;
                if (keyEnd > keyStart) Emit(output, keyStart, keyEnd - keyStart, KeyStyle);
                Emit(output, eq, 1, PunctuationStyle);
                i = eq + 1;
                sawEquals = true;
                atLineStart = false;
                continue;
            }

            // Value / array / inline-table position.
            switch (c)
            {
                case '"':
                    {
                        var (end, opened) = HighlightBasicString(line, i, output);
                        if (opened) return InBasicMultiline;
                        i = end;
                        continue;
                    }
                case '\'':
                    {
                        var (end, opened) = HighlightLiteralString(line, i, output);
                        if (opened) return InLiteralMultiline;
                        i = end;
                        continue;
                    }
                case '[':
                case ']':
                case '{':
                case '}':
                case ',':
                case '.':
                case '=':
                    Emit(output, i, 1, PunctuationStyle);
                    i++;
                    continue;
                default:
                    i = HighlightBareToken(line, i, output);
                    continue;
            }
        }

        return token;
    }

    /// <summary>Finds the index of '=' that ends the key portion, ignoring '=' inside quoted key
    /// segments. Returns -1 if no unquoted '=' exists on the remainder of the line.</summary>
    private int FindKeyEquals(ReadOnlySpan<char> line, int start)
    {
        var i = start;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '"')
            {
                i++;
                while (i < line.Length && line[i] != '"')
                {
                    if (line[i] == '\\' && i + 1 < line.Length) i++;
                    i++;
                }
                if (i < line.Length) i++;
                continue;
            }
            if (c == '\'')
            {
                i++;
                while (i < line.Length && line[i] != '\'') i++;
                if (i < line.Length) i++;
                continue;
            }
            if (c == '=') return i;
            if (c == '#') return -1;
            i++;
        }
        return -1;
    }

    /// <summary>Highlights a single-line or opens a multi-line basic string starting at a '"' char.
    /// Returns the index just past the consumed text (end of line if unterminated), and whether an
    /// unterminated <c>"""</c> multi-line string was opened.</summary>
    private (int End, bool Opened) HighlightBasicString(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        if (start + 2 < length && line[start + 1] == '"' && line[start + 2] == '"')
        {
            // """ — multi-line basic string opener; look for a close on the same line.
            var closeAt = FindMultilineClose(line[(start + 3)..], '"');
            if (closeAt < 0)
            {
                Emit(output, start, length - start, StringStyle);
                return (length, true);
            }
            var end = Math.Min(length, start + 3 + closeAt + 3);
            Emit(output, start, end - start, StringStyle);
            return (end, false);
        }

        var i = start + 1;
        while (i < length && line[i] != '"')
        {
            if (line[i] == '\\' && i + 1 < length) i++;
            i++;
        }
        if (i < length) i++; // consume closing quote
        Emit(output, start, i - start, StringStyle);
        return (i, false);
    }

    /// <summary>Highlights a single-line or opens a multi-line literal string starting at a ''' char.
    /// Literal strings have no escapes. Returns the index just past the consumed text, and whether an
    /// unterminated <c>'''</c> multi-line string was opened.</summary>
    private (int End, bool Opened) HighlightLiteralString(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        if (start + 2 < length && line[start + 1] == '\'' && line[start + 2] == '\'')
        {
            var closeAt = FindMultilineClose(line[(start + 3)..], '\'');
            if (closeAt < 0)
            {
                Emit(output, start, length - start, StringStyle);
                return (length, true);
            }
            var end = Math.Min(length, start + 3 + closeAt + 3);
            Emit(output, start, end - start, StringStyle);
            return (end, false);
        }

        var i = start + 1;
        while (i < length && line[i] != '\'') i++;
        if (i < length) i++;
        Emit(output, start, i - start, StringStyle);
        return (i, false);
    }

    /// <summary>Finds the index (within <paramref name="text"/>) of a run of three consecutive
    /// <paramref name="quote"/> characters, i.e. the multi-line string terminator. Returns -1 if absent.</summary>
    private int FindMultilineClose(ReadOnlySpan<char> text, char quote)
    {
        for (var i = 0; i + 2 < text.Length; i++)
        {
            if (text[i] == quote && text[i + 1] == quote && text[i + 2] == quote) return i;
        }
        return -1;
    }

    /// <summary>Highlights an unquoted value token: boolean, RFC-3339-shaped date/time, number
    /// (dec/hex/oct/bin, floats, inf/nan), or a bare key fragment (e.g. inside an inline table) —
    /// falls back to no span for characters it cannot classify (never throws).</summary>
    private int HighlightBareToken(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var i = start;
        while (i < length && !IsTokenBoundary(line[i])) i++;
        if (i == start)
        {
            // Defensive only: the caller never dispatches here for a boundary character, but if it did,
            // consume exactly one char rather than looping forever or emitting a zero-length span.
            return start + 1;
        }

        var token = line[start..i];
        if (token.SequenceEqual("true") || token.SequenceEqual("false"))
        {
            Emit(output, start, i - start, BoolStyle);
        }
        else if (LooksLikeDateTime(token))
        {
            Emit(output, start, i - start, DateTimeStyle);
        }
        else if (LooksLikeNumber(token))
        {
            Emit(output, start, i - start, NumberStyle);
        }
        else
        {
            // Bare word we don't classify as a literal (e.g. a bare key fragment inside `{ }`).
            Emit(output, start, i - start, KeyStyle);
        }
        return i;
    }

    private bool IsTokenBoundary(char c) => c is ' ' or '\t' or ',' or ']' or '}' or '#';

    /// <summary>Recognizes the RFC 3339 digit-dash-colon-T shape (date, time, or date-time) without
    /// full calendar validation — sufficient for lexical classification.</summary>
    private bool LooksLikeDateTime(ReadOnlySpan<char> token)
    {
        if (token.Length < 8) return false;
        var hasDateDash = false;
        var hasTimeColon = false;
        var digits = 0;
        foreach (var c in token)
        {
            if (char.IsAsciiDigit(c)) { digits++; continue; }
            switch (c)
            {
                case '-': hasDateDash = true; break;
                case ':': hasTimeColon = true; break;
                case 'T' or 't' or ' ' or 'Z' or 'z' or '.' or '+': break;
                default: return false;
            }
        }
        return digits >= 4 && (hasDateDash || hasTimeColon);
    }

    private bool LooksLikeNumber(ReadOnlySpan<char> token)
    {
        var i = 0;
        if (i < token.Length && (token[i] == '+' || token[i] == '-')) i++;
        if (i >= token.Length) return false;
        var rest = token[i..];
        if (rest.SequenceEqual("inf") || rest.SequenceEqual("nan")) return true;
        if (rest.Length > 2 && rest[0] == '0' && (rest[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B'))
        {
            for (var j = 2; j < rest.Length; j++)
            {
                if (!char.IsAsciiHexDigit(rest[j]) && rest[j] != '_') return false;
            }
            return true;
        }
        var sawDigit = false;
        foreach (var c in rest)
        {
            if (char.IsAsciiDigit(c)) { sawDigit = true; continue; }
            if (c is '_' or '.' or 'e' or 'E' or '+' or '-') continue;
            return false;
        }
        return sawDigit;
    }

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int length, Style style)
    {
        if (length <= 0) return;
        if (start < 0) { length += start; start = 0; }
        if (length <= 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, length, style);
        output.Advance(1);
    }
}
