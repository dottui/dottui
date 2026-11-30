// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

/// <summary>Hand-rolled, incremental, per-line lexical highlighter for JSON (RFC 8259).
/// JSON has no legal multi-line token (strings cannot contain a raw newline), so
/// <see cref="SyntaxState"/> is never threaded across lines for continuation purposes here;
/// every line is lexed independently from a clean state. Malformed/unterminated input
/// (e.g. a string missing its closing quote, or a trailing backslash) is tolerated without
/// throwing, and simply stops producing spans for the unterminated fragment.</summary>
public sealed class JsonHighlighter : ISyntaxHighlighter
{
    private readonly Style KeyStyle;
    private readonly Style StringStyle;
    private readonly Style NumberStyle;
    private readonly Style LiteralStyle;
    private readonly Style PunctuationStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public JsonHighlighter(Theme? theme = null)
    {
        KeyStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction, TextDecorations.Bold);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        LiteralStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        PunctuationStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
    }

    /// <summary>Highlights one line. JSON has no legal multi-line token, so the returned
    /// <see cref="SyntaxState"/> is always <c>default</c> and <paramref name="previous"/> is
    /// ignored.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var i = 0;
        var length = line.Length;
        while (i < length)
        {
            var c = line[i];
            if (c is ' ' or '\t' or '\r') { i++; continue; }

            if (c == '"')
            {
                var start = i;
                var end = ScanString(line, start);
                // end == -1 means unterminated at EOL: still emit a span for what we have,
                // covering the whole remainder of the line, without throwing.
                var stop = end < 0 ? length : end;
                Emit(output, start, stop - start, IsKey(line, stop < length ? stop : length) ? KeyStyle : StringStyle);
                if (end < 0) return default; // unterminated string consumes rest of line; nothing legal follows
                i = end;
                continue;
            }

            if (c is '-' or (>= '0' and <= '9'))
            {
                var start = i;
                var next = ScanNumber(line, start);
                if (next > start)
                {
                    Emit(output, start, next - start, NumberStyle);
                    i = next;
                    continue;
                }
                i++;
                continue;
            }

            if (c is 't' or 'f' or 'n')
            {
                var (matched, len) = MatchLiteral(line, i);
                if (matched)
                {
                    Emit(output, i, len, LiteralStyle);
                    i += len;
                    continue;
                }
                i++;
                continue;
            }

            if (c is '{' or '}' or '[' or ']' or ':' or ',')
            {
                Emit(output, i, 1, PunctuationStyle);
                i++;
                continue;
            }

            i++;
        }
        return default;
    }

    /// <summary>Scans a JSON string starting at the opening quote index <paramref name="start"/>.
    /// Returns the index just past the closing quote, or -1 if the string is unterminated
    /// (ran off the end of the line, including ending on a dangling escape backslash).</summary>
    private int ScanString(ReadOnlySpan<char> line, int start)
    {
        var i = start + 1;
        var length = line.Length;
        while (i < length)
        {
            var c = line[i];
            if (c == '"') return i + 1;
            if (c == '\\')
            {
                if (i + 1 >= length) return -1; // trailing backslash: malformed, unterminated
                var esc = line[i + 1];
                if (esc == 'u')
                {
                    // \uXXXX — consume up to 4 hex digits defensively; short/invalid sequences
                    // just advance past what is available without throwing.
                    var hexEnd = Math.Min(i + 6, length);
                    var j = i + 2;
                    while (j < hexEnd && Uri.IsHexDigit(line[j])) j++;
                    i = j;
                    continue;
                }
                i += 2;
                continue;
            }
            i++;
        }
        return -1;
    }

    /// <summary>A string span is an object key iff, skipping trailing whitespace after its
    /// closing quote, the next character is ':'.</summary>
    private bool IsKey(ReadOnlySpan<char> line, int afterQuote)
    {
        var i = afterQuote;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
        return i < line.Length && line[i] == ':';
    }

    private int ScanNumber(ReadOnlySpan<char> line, int start)
    {
        var i = start;
        var length = line.Length;
        if (i < length && line[i] == '-') i++;
        var digitsStart = i;
        while (i < length && line[i] is >= '0' and <= '9') i++;
        if (i == digitsStart) return start; // no digits at all: not a number, e.g. bare '-'
        if (i < length && line[i] == '.')
        {
            var fracStart = i + 1;
            var j = fracStart;
            while (j < length && line[j] is >= '0' and <= '9') j++;
            if (j > fracStart) i = j;
        }
        if (i < length && (line[i] == 'e' || line[i] == 'E'))
        {
            var expCursor = i + 1;
            if (expCursor < length && (line[expCursor] == '+' || line[expCursor] == '-')) expCursor++;
            var expDigitsStart = expCursor;
            while (expCursor < length && line[expCursor] is >= '0' and <= '9') expCursor++;
            if (expCursor > expDigitsStart) i = expCursor;
        }
        return i;
    }

    private (bool Matched, int Length) MatchLiteral(ReadOnlySpan<char> line, int start)
    {
        ReadOnlySpan<char> remaining = line[start..];
        int len;
        if (remaining.StartsWith("true", StringComparison.Ordinal)) len = 4;
        else if (remaining.StartsWith("false", StringComparison.Ordinal)) len = 5;
        else if (remaining.StartsWith("null", StringComparison.Ordinal)) len = 4;
        else return (false, 0);
        var after = start + len;
        if (after < line.Length && (char.IsLetterOrDigit(line[after]) || line[after] == '_')) return (false, 0);
        return (true, len);
    }

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int len, Style style)
    {
        if (len <= 0 || start < 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, len, style);
        output.Advance(1);
    }
}
