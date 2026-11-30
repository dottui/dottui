// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Hand-rolled, incremental, per-line lexical highlighter for SQL (a dialect-agnostic subset
/// covering ANSI SQL plus common extensions). Tracks whether a line ends inside an unterminated
/// <c>/* ... */</c> block comment via <see cref="SyntaxState"/>: <c>Token 0</c> means "not inside a
/// block comment", <c>Token 1</c> means "inside a block comment" (<c>Payload</c> is unused - a block
/// comment has no delimiter variant to remember, unlike e.g. a string's quote character). Every other
/// construct (line comments, string literals, quoted identifiers, numbers, keywords) is fully
/// re-derivable from the current line alone, so it never needs to be carried in <see cref="SyntaxState"/>.
/// Never throws: malformed/truncated input (an unterminated string, an unterminated quoted identifier,
/// a dangling block-comment opener) simply yields fewer spans, or - for a still-open block comment at
/// end of line - colors the remainder of the line as a comment and returns <c>Token 1</c> so the caller
/// can carry it into the next line's call.</summary>
public sealed class SqlHighlighter : ISyntaxHighlighter
{
    /// <summary>The <see cref="SyntaxState.Token"/> value meaning the previous line did not end inside
    /// an unterminated block comment.</summary>
    public const int NotInComment = 0;
    /// <summary>The <see cref="SyntaxState.Token"/> value meaning the previous line ended inside an
    /// unterminated <c>/* ... */</c> block comment.</summary>
    public const int InBlockComment = 1;

    private static readonly string[] Keywords =
    [
        "SELECT", "FROM", "WHERE", "JOIN", "LEFT", "RIGHT", "INNER", "OUTER", "ON", "GROUP", "BY", "ORDER", "HAVING",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "ALTER", "DROP", "INDEX", "PRIMARY",
        "KEY", "FOREIGN", "REFERENCES", "NULL", "NOT", "AND", "OR", "IN", "EXISTS", "BETWEEN", "LIKE", "AS", "DISTINCT",
        "UNION", "LIMIT", "OFFSET",
        "FULL", "CROSS", "USING", "WITH", "TOP", "ALL", "ANY", "ASC", "DESC", "IS", "CASE", "WHEN", "THEN", "ELSE",
        "END", "DEFAULT", "CHECK", "UNIQUE", "CASCADE", "VIEW", "TRIGGER", "PROCEDURE", "FUNCTION", "BEGIN",
        "COMMIT", "ROLLBACK", "TRANSACTION", "CAST", "COALESCE",
    ];

    private readonly Style KeywordStyle;
    private readonly Style StringStyle;
    private readonly Style IdentifierStyle;
    private readonly Style CommentStyle;
    private readonly Style NumberStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public SqlHighlighter(Theme? theme = null)
    {
        KeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        IdentifierStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var i = 0;

        if (previous.Token == InBlockComment)
        {
            var close = FindBlockCommentClose(line, 0);
            if (close < 0)
            {
                // Whole line remains inside the block comment.
                Emit(output, 0, length, CommentStyle);
                return new SyntaxState(InBlockComment);
            }
            var end = close + 2;
            Emit(output, 0, end, CommentStyle);
            i = end;
        }

        while (i < length)
        {
            var c = line[i];

            if (c is ' ' or '\t' or '\r') { i++; continue; }

            if (c == '-' && i + 1 < length && line[i + 1] == '-')
            {
                Emit(output, i, length - i, CommentStyle);
                return new SyntaxState(NotInComment);
            }

            if (c == '/' && i + 1 < length && line[i + 1] == '*')
            {
                var close = FindBlockCommentClose(line, i + 2);
                if (close < 0)
                {
                    // Unterminated: consumes the rest of the line and carries into the next line.
                    Emit(output, i, length - i, CommentStyle);
                    return new SyntaxState(InBlockComment);
                }
                var end = close + 2;
                Emit(output, i, end - i, CommentStyle);
                i = end;
                continue;
            }

            if (c == '\'')
            {
                var end = ScanQuoted(line, i, '\'');
                Emit(output, i, end - i, StringStyle);
                i = end;
                continue;
            }

            if (c is '"' or '`')
            {
                var end = ScanQuoted(line, i, c);
                Emit(output, i, end - i, IdentifierStyle);
                i = end;
                continue;
            }

            if (char.IsDigit(c) || (c == '-' && i + 1 < length && char.IsDigit(line[i + 1])))
            {
                var end = ScanNumber(line, i);
                if (end > i)
                {
                    Emit(output, i, end - i, NumberStyle);
                    i = end;
                    continue;
                }
                i++;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                var end = i + 1;
                while (end < length && (char.IsLetterOrDigit(line[end]) || line[end] == '_')) end++;
                if (IsKeyword(line[start..end])) Emit(output, start, end - start, KeywordStyle);
                i = end;
                continue;
            }

            i++;
        }

        return new SyntaxState(NotInComment);
    }

    private bool IsKeyword(ReadOnlySpan<char> word)
    {
        foreach (var keyword in Keywords)
            if (word.Equals(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Scans a quoted run (string literal or quoted identifier) starting at the opening
    /// <paramref name="quote"/> char at index <paramref name="start"/>, honoring SQL's doubled-quote
    /// escape convention (<c>''</c> inside <c>'...'</c>, <c>""</c> inside <c>"..."</c>, etc. - never a
    /// backslash escape). Returns the index just past the closing quote, or <c>line.Length</c> if the
    /// run is unterminated (ran off the end of the line).</summary>
    private int ScanQuoted(ReadOnlySpan<char> line, int start, char quote)
    {
        var length = line.Length;
        var i = start + 1;
        while (i < length)
        {
            if (line[i] == quote)
            {
                if (i + 1 < length && line[i + 1] == quote) { i += 2; continue; } // doubled-quote escape
                return i + 1;
            }
            i++;
        }
        return length;
    }

    /// <summary>Finds the index of the '*' that begins a <c>*/</c> block-comment terminator, searching
    /// from <paramref name="from"/>. Returns -1 if no terminator exists on the remainder of the line.</summary>
    private int FindBlockCommentClose(ReadOnlySpan<char> line, int from)
    {
        for (var i = from; i + 1 < line.Length; i++)
            if (line[i] == '*' && line[i + 1] == '/') return i;
        return -1;
    }

    private int ScanNumber(ReadOnlySpan<char> line, int start)
    {
        var length = line.Length;
        var i = start;
        if (i < length && line[i] == '-') i++;
        var digitsStart = i;
        while (i < length && char.IsDigit(line[i])) i++;
        if (i == digitsStart) return start; // no digits at all: not a number, e.g. a bare '-'
        if (i < length && line[i] == '.')
        {
            var fracStart = i + 1;
            var j = fracStart;
            while (j < length && char.IsDigit(line[j])) j++;
            if (j > fracStart) i = j;
        }
        if (i < length && (line[i] == 'e' || line[i] == 'E'))
        {
            var expCursor = i + 1;
            if (expCursor < length && (line[expCursor] == '+' || line[expCursor] == '-')) expCursor++;
            var expDigitsStart = expCursor;
            while (expCursor < length && char.IsDigit(line[expCursor])) expCursor++;
            if (expCursor > expDigitsStart) i = expCursor;
        }
        return i;
    }

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int len, Style style)
    {
        if (len <= 0 || start < 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, len, style);
        output.Advance(1);
    }
}
