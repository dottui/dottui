// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Hand-written, incremental, per-line lexical (not semantic) highlighter for CSS.
/// The only multi-line construct in CSS is the C-style block comment (<c>/* ... */</c>); that state
/// (plus, as a design convenience, the current curly-brace nesting depth used to disambiguate selector
/// tokens from property/value tokens across line boundaries) is carried in <see cref="SyntaxState.Token"/>
/// and returned from <see cref="HighlightLine"/> for the caller to pass back in as <c>previous</c> on the
/// next line.</summary>
public sealed class CssHighlighter : ISyntaxHighlighter
{
    private const int CommentFlag = 1;

    private readonly Style CommentStyle;
    private readonly Style StringStyle;
    private readonly Style AtRuleStyle;
    private readonly Style ElementSelectorStyle;
    private readonly Style ClassSelectorStyle;
    private readonly Style IdSelectorStyle;
    private readonly Style PseudoSelectorStyle;
    private readonly Style PropertyStyle;
    private readonly Style ValueKeywordStyle;
    private readonly Style NumberStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public CssHighlighter(Theme? theme = null)
    {
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        AtRuleStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        ElementSelectorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxTag);
        ClassSelectorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType);
        IdSelectorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxConstant);
        PseudoSelectorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxAttribute);
        PropertyStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction);
        ValueKeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxVariable);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var braceDepth = Math.Max(0, previous.Token >> 1);
        var insideComment = (previous.Token & CommentFlag) != 0;
        var i = 0;

        void Emit(int start, int length, Style style)
        {
            var clampedStart = Math.Max(0, start);
            var end = Math.Min(n, start + length);
            if (end <= clampedStart) return;
            var span = output.GetSpan(1);
            span[0] = new HighlightSpan(clampedStart, end - clampedStart, style);
            output.Advance(1);
        }

        if (insideComment)
        {
            var closeAt = FindCommentEnd(line, 0);
            if (closeAt < 0)
            {
                Emit(0, n, CommentStyle);
                return new SyntaxState((braceDepth << 1) | CommentFlag);
            }
            Emit(0, closeAt, CommentStyle);
            i = closeAt;
            insideComment = false;
        }

        while (i < n)
        {
            var c = line[i];

            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (c == '/' && i + 1 < n && line[i + 1] == '*')
            {
                var closeAt = FindCommentEnd(line, i + 2);
                if (closeAt < 0)
                {
                    Emit(i, n - i, CommentStyle);
                    return new SyntaxState((braceDepth << 1) | CommentFlag);
                }
                Emit(i, closeAt - i, CommentStyle);
                i = closeAt;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                var quote = c;
                var j = i + 1;
                while (j < n && line[j] != quote)
                {
                    if (line[j] == '\\' && j + 1 < n) j += 2;
                    else j++;
                }
                var end = j < n ? j + 1 : j;
                Emit(i, end - i, StringStyle);
                i = end;
                continue;
            }

            if (c == '@')
            {
                var j = i + 1;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '-')) j++;
                if (j > i + 1) { Emit(i, j - i, AtRuleStyle); i = j; continue; }
                i++;
                continue;
            }

            if (c == '#')
            {
                var j = i + 1;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '-' || line[j] == '_')) j++;
                if (j > i + 1)
                {
                    if (braceDepth == 0)
                    {
                        Emit(i, j - i, IdSelectorStyle);
                    }
                    else
                    {
                        var body = line.Slice(i + 1, j - i - 1);
                        if ((body.Length == 3 || body.Length == 4 || body.Length == 6 || body.Length == 8) && IsPureHex(body))
                            Emit(i, j - i, new Style(ParseHexColor(body), Color.Default));
                    }
                    i = j;
                }
                else i++;
                continue;
            }

            if (c == ':' && braceDepth == 0)
            {
                var doubled = i + 1 < n && line[i + 1] == ':';
                var j = i + (doubled ? 2 : 1);
                var start = j;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '-')) j++;
                if (j > start) { Emit(i, j - i, PseudoSelectorStyle); i = j; continue; }
                i++;
                continue;
            }

            var isNumberStart = char.IsDigit(c)
                || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1]))
                || ((c == '-' || c == '+') && i + 1 < n && (char.IsDigit(line[i + 1]) || (line[i + 1] == '.' && i + 2 < n && char.IsDigit(line[i + 2]))));
            if (isNumberStart)
            {
                var j = i;
                if (line[j] == '-' || line[j] == '+') j++;
                while (j < n && char.IsDigit(line[j])) j++;
                if (j < n && line[j] == '.') { j++; while (j < n && char.IsDigit(line[j])) j++; }
                while (j < n && char.IsLetter(line[j])) j++;
                if (j < n && line[j] == '%') j++;
                Emit(i, j - i, NumberStyle);
                i = j;
                continue;
            }

            if (c == '.' && braceDepth == 0)
            {
                var j = i + 1;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '-' || line[j] == '_')) j++;
                if (j > i + 1) { Emit(i, j - i, ClassSelectorStyle); i = j; continue; }
                i++;
                continue;
            }

            if (c == '*' && braceDepth == 0) { Emit(i, 1, ElementSelectorStyle); i++; continue; }

            if (char.IsLetter(c) || c == '-' || c == '_')
            {
                var j = i;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '-' || line[j] == '_')) j++;
                if (braceDepth == 0)
                {
                    Emit(i, j - i, ElementSelectorStyle);
                }
                else
                {
                    var k = j;
                    while (k < n && line[k] == ' ') k++;
                    var isProperty = k < n && line[k] == ':';
                    Emit(i, j - i, isProperty ? PropertyStyle : ValueKeywordStyle);
                }
                i = j;
                continue;
            }

            if (c == '{') { braceDepth++; i++; continue; }
            if (c == '}') { braceDepth = Math.Max(0, braceDepth - 1); i++; continue; }

            i++;
        }

        return new SyntaxState(braceDepth << 1);
    }

    private int FindCommentEnd(ReadOnlySpan<char> line, int from)
    {
        for (var k = from; k + 1 < line.Length; k++)
            if (line[k] == '*' && line[k + 1] == '/') return k + 2;
        return -1;
    }

    private bool IsPureHex(ReadOnlySpan<char> s)
    {
        foreach (var ch in s)
            if (!IsHexDigit(ch)) return false;
        return true;
    }

    private bool IsHexDigit(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private byte HexNibble(char c) => (byte)(c <= '9' ? c - '0' : (char.ToLowerInvariant(c) - 'a' + 10));

    private Color ParseHexColor(ReadOnlySpan<char> hex)
    {
        byte r, g, b;
        if (hex.Length == 3 || hex.Length == 4)
        {
            r = (byte)(HexNibble(hex[0]) * 17);
            g = (byte)(HexNibble(hex[1]) * 17);
            b = (byte)(HexNibble(hex[2]) * 17);
        }
        else
        {
            r = (byte)((HexNibble(hex[0]) << 4) | HexNibble(hex[1]));
            g = (byte)((HexNibble(hex[2]) << 4) | HexNibble(hex[3]));
            b = (byte)((HexNibble(hex[4]) << 4) | HexNibble(hex[5]));
        }
        return Color.Rgb(r, g, b);
    }
}
