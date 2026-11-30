// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Globalization;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled lexical highlighter for YAML (see https://yaml.org). Classifies
/// mapping keys, plain/quoted scalars (string/bool/null/number), comments, anchors/aliases/tags,
/// document markers (<c>---</c>/<c>...</c>) and sequence item markers (<c>- </c>) from a single line
/// alone. Block scalar indicators (<c>|</c>/<c>&gt;</c>, with optional chomping <c>+</c>/<c>-</c> and an
/// explicit indentation digit) open a multi-line literal/folded block whose established minimum
/// indentation is threaded across lines via <see cref="SyntaxState"/>: every following line indented at
/// least that much (or blank) is rendered as plain block content - never re-parsed as a key/comment -
/// until a non-blank line at a lower indentation ends the block. This is lexical highlighting only; it
/// never throws, even for empty, malformed, or truncated (e.g. never-terminated block/quote) input.</summary>
public sealed class YamlHighlighter : ISyntaxHighlighter
{
    // SyntaxState.Token: 0 = normal (not inside a block scalar). 1 = inside a block scalar whose minimum
    // indentation has not yet been established (Payload = the parent line's indentation, as a string).
    // 2 = inside a block scalar with an established minimum indentation (Payload = that indentation).
    private const int Normal = 0;
    private const int BlockPending = 1;
    private const int BlockActive = 2;

    private readonly Style KeyStyle;
    private readonly Style StringStyle;
    private readonly Style CommentStyle;
    private readonly Style NumberStyle;
    private readonly Style BoolNullStyle;
    private readonly Style ReferenceStyle;
    private readonly Style TagStyle;
    private readonly Style DocumentMarkerStyle;
    private readonly Style SequenceMarkerStyle;
    private readonly Style BlockIndicatorStyle;
    private readonly Style BlockScalarStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public YamlHighlighter(Theme? theme = null)
    {
        KeyStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction, TextDecorations.Bold);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        BoolNullStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        ReferenceStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxConstant);
        TagStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType);
        DocumentMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation, TextDecorations.Bold);
        SequenceMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
        BlockIndicatorStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxOperator, TextDecorations.Bold);
        BlockScalarStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back in
    /// as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        try
        {
            return previous.Token is BlockPending or BlockActive
                ? ContinueBlockScalar(line, previous, output)
                : HighlightNormal(line, output);
        }
        catch
        {
            return default;
        }
    }

    private SyntaxState ContinueBlockScalar(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var indent = CountIndent(line);
        var blank = indent == length;

        if (previous.Token == BlockPending)
        {
            if (blank) return previous;
            var parentIndent = ParseNonNegativeInt(previous.Payload);
            if (indent > parentIndent)
            {
                Emit(output, 0, length, BlockScalarStyle, length);
                return new SyntaxState(BlockActive, indent.ToString(CultureInfo.InvariantCulture));
            }
            // The block scalar is empty (its very first content line is not more indented than the
            // parent): the block never had any body, so this line ends it and is ordinary YAML.
            return HighlightNormal(line, output);
        }

        var minIndent = ParseNonNegativeInt(previous.Payload);
        if (blank) return previous;
        if (indent >= minIndent)
        {
            Emit(output, 0, length, BlockScalarStyle, length);
            return previous;
        }
        return HighlightNormal(line, output);
    }

    private SyntaxState HighlightNormal(ReadOnlySpan<char> line, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;

        // Document markers are only meaningful at absolute column 0 (no indentation).
        if (length >= 3 && line[0] == '-' && line[1] == '-' && line[2] == '-' && (length == 3 || line[3] == ' '))
        {
            Emit(output, 0, 3, DocumentMarkerStyle, length);
            return ScanTokens(line, 3, output, allowKey: true);
        }
        if (length >= 3 && line[0] == '.' && line[1] == '.' && line[2] == '.' && (length == 3 || line[3] == ' '))
        {
            Emit(output, 0, 3, DocumentMarkerStyle, length);
            return ScanTokens(line, 3, output, allowKey: false);
        }

        var pos = CountIndent(line);
        while (pos < length && line[pos] == '-' && (pos + 1 == length || line[pos + 1] == ' '))
        {
            Emit(output, pos, 1, SequenceMarkerStyle, length);
            pos++;
            while (pos < length && line[pos] == ' ') pos++;
        }

        return ScanTokens(line, pos, output, allowKey: true);
    }

    /// <summary>Scans from <paramref name="start"/> to end of line, classifying comments, quoted/plain
    /// scalars (recognizing a trailing unquoted "key:" as a mapping key while <paramref name="allowKey"/>
    /// holds), anchors, aliases, tags, and block scalar indicators. Returns the <see cref="SyntaxState"/>
    /// that should carry into the next line (non-default only if a block indicator was found).</summary>
    private SyntaxState ScanTokens(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output, bool allowKey)
    {
        var length = line.Length;
        var pos = start;
        var pending = default(SyntaxState);

        while (pos < length)
        {
            var c = line[pos];
            if (c == ' ') { pos++; continue; }

            if (c == '#')
            {
                Emit(output, pos, length - pos, CommentStyle, length);
                return pending;
            }

            if (c == '\'' || c == '"')
            {
                var qStart = pos;
                var qEnd = ScanQuoted(line, pos, c, length);
                if (allowKey)
                {
                    var look = qEnd;
                    while (look < length && line[look] == ' ') look++;
                    if (look < length && line[look] == ':' && (look + 1 == length || line[look + 1] == ' '))
                    {
                        Emit(output, qStart, qEnd - qStart, KeyStyle, length);
                        pos = look + 1;
                        allowKey = false;
                        continue;
                    }
                }
                Emit(output, qStart, qEnd - qStart, StringStyle, length);
                pos = qEnd;
                allowKey = false;
                continue;
            }

            if (c == '&' || c == '*')
            {
                var end = ScanBareToken(line, pos + 1, length);
                Emit(output, pos, end - pos, ReferenceStyle, length);
                pos = Math.Max(end, pos + 1);
                allowKey = false;
                continue;
            }

            if (c == '!')
            {
                var end = ScanTag(line, pos, length);
                Emit(output, pos, end - pos, TagStyle, length);
                pos = Math.Max(end, pos + 1);
                allowKey = false;
                continue;
            }

            if (c == '|' || c == '>')
            {
                var end = ScanBlockIndicatorEnd(line, pos, length, out var explicitIndent);
                Emit(output, pos, end - pos, BlockIndicatorStyle, length);
                var parentIndent = CountIndent(line);
                pending = explicitIndent > 0
                    ? new SyntaxState(BlockActive, (parentIndent + explicitIndent).ToString(CultureInfo.InvariantCulture))
                    : new SyntaxState(BlockPending, parentIndent.ToString(CultureInfo.InvariantCulture));
                pos = Math.Max(end, pos + 1);
                allowKey = false;
                continue;
            }

            var tokenStart = pos;
            var tokenEnd = ScanPlainScalar(line, pos, length, allowKey, out var isKey);
            if (isKey)
            {
                var keyEnd = TrimTrailingSpaces(line, tokenStart, tokenEnd);
                if (keyEnd > tokenStart) Emit(output, tokenStart, keyEnd - tokenStart, KeyStyle, length);
                pos = tokenEnd + 1; // skip past the colon
                allowKey = false;
                continue;
            }
            if (tokenEnd <= tokenStart) { pos++; continue; } // defensive: guarantee forward progress
            var valueEnd = TrimTrailingSpaces(line, tokenStart, tokenEnd);
            ClassifyAndEmitScalar(line, tokenStart, valueEnd, output, length);
            pos = tokenEnd;
            allowKey = false;
        }

        return pending;
    }

    /// <summary>Scans an unquoted token starting at <paramref name="start"/>. Stops (without consuming)
    /// at a space immediately followed by '#' (a comment), or - while <paramref name="allowKey"/> holds -
    /// at an unquoted ':' followed by a space or end of line (a mapping key separator, reported via
    /// <paramref name="isKey"/> with the returned index pointing at the colon itself).</summary>
    private int ScanPlainScalar(ReadOnlySpan<char> line, int start, int length, bool allowKey, out bool isKey)
    {
        isKey = false;
        var pos = start;
        while (pos < length)
        {
            var c = line[pos];
            if (c == ' ')
            {
                if (pos + 1 < length && line[pos + 1] == '#') return pos;
                pos++;
                continue;
            }
            if (allowKey && c == ':' && (pos + 1 == length || line[pos + 1] == ' '))
            {
                isKey = true;
                return pos;
            }
            pos++;
        }
        return pos;
    }

    private int ScanQuoted(ReadOnlySpan<char> line, int start, char quote, int length)
    {
        var pos = start + 1;
        if (quote == '\'')
        {
            while (pos < length)
            {
                if (line[pos] == '\'')
                {
                    if (pos + 1 < length && line[pos + 1] == '\'') { pos += 2; continue; }
                    return pos + 1;
                }
                pos++;
            }
            return length;
        }
        while (pos < length)
        {
            if (line[pos] == '\\') { pos += 2; continue; }
            if (line[pos] == '"') return pos + 1;
            pos++;
        }
        return length;
    }

    private int ScanBareToken(ReadOnlySpan<char> line, int start, int length)
    {
        var pos = start;
        while (pos < length && !IsFlowDelimiter(line[pos])) pos++;
        return pos;
    }

    private int ScanTag(ReadOnlySpan<char> line, int start, int length)
    {
        var pos = start + 1; // skip the leading '!'
        if (pos < length && line[pos] == '<')
        {
            pos++;
            while (pos < length && line[pos] != '>') pos++;
            if (pos < length) pos++;
            return pos;
        }
        if (pos < length && line[pos] == '!') pos++; // secondary tag "!!"
        while (pos < length && !IsFlowDelimiter(line[pos])) pos++;
        return pos;
    }

    private bool IsFlowDelimiter(char c) => c is ' ' or '\t' or ',' or '{' or '}' or '[' or ']';

    private int ScanBlockIndicatorEnd(ReadOnlySpan<char> line, int pos, int length, out int explicitIndent)
    {
        explicitIndent = -1;
        var p = pos + 1;
        for (var k = 0; k < 2 && p < length; k++)
        {
            var c = line[p];
            if (c == '+' || c == '-') p++;
            else if (c is >= '1' and <= '9') { explicitIndent = c - '0'; p++; }
            else break;
        }
        return p;
    }

    private void ClassifyAndEmitScalar(ReadOnlySpan<char> line, int start, int end, IBufferWriter<HighlightSpan> output, int lineLength)
    {
        if (end <= start) return;
        var token = line[start..end];
        if (IsBooleanOrNull(token)) { Emit(output, start, end - start, BoolNullStyle, lineLength); return; }
        if (LooksLikeNumber(token)) { Emit(output, start, end - start, NumberStyle, lineLength); return; }
    }

    private bool IsBooleanOrNull(ReadOnlySpan<char> token)
    {
        if (token.Length == 1 && token[0] == '~') return true;
        return token.Length switch
        {
            2 => Eq(token, "no") || Eq(token, "on"),
            3 => Eq(token, "yes") || Eq(token, "off"),
            4 => Eq(token, "true") || Eq(token, "null"),
            5 => Eq(token, "false"),
            _ => false,
        };
    }

    private bool Eq(ReadOnlySpan<char> token, string value) => token.Equals(value, StringComparison.OrdinalIgnoreCase);

    private bool LooksLikeNumber(ReadOnlySpan<char> token)
    {
        if (token.Length == 0) return false;
        var i = 0;
        if (token[i] == '+' || token[i] == '-') i++;
        if (i >= token.Length) return false;

        var rest = token[i..];
        if (Eq(rest, ".inf") || Eq(token, ".nan")) return true;

        if (i + 1 < token.Length && token[i] == '0' && (token[i + 1] == 'x' || token[i + 1] == 'X'))
            return AllMatch(token, i + 2, static c => Uri.IsHexDigit(c) || c == '_');
        if (i + 1 < token.Length && token[i] == '0' && (token[i + 1] == 'o' || token[i + 1] == 'O'))
            return AllMatch(token, i + 2, static c => c is >= '0' and <= '7' || c == '_');
        if (i + 1 < token.Length && token[i] == '0' && (token[i + 1] == 'b' || token[i + 1] == 'B'))
            return AllMatch(token, i + 2, static c => c is '0' or '1' or '_');

        var sawDigit = false;
        var sawDot = false;
        var sawExp = false;
        for (var j = i; j < token.Length; j++)
        {
            var c = token[j];
            if (c is >= '0' and <= '9') { sawDigit = true; continue; }
            if (c == '_') continue;
            if (c == '.' && !sawDot && !sawExp) { sawDot = true; continue; }
            if ((c == 'e' || c == 'E') && sawDigit && !sawExp)
            {
                sawExp = true;
                if (j + 1 < token.Length && (token[j + 1] == '+' || token[j + 1] == '-')) j++;
                continue;
            }
            return false;
        }
        return sawDigit;
    }

    private bool AllMatch(ReadOnlySpan<char> token, int from, Func<char, bool> predicate)
    {
        if (from >= token.Length) return false;
        for (var j = from; j < token.Length; j++)
            if (!predicate(token[j])) return false;
        return true;
    }

    private int CountIndent(ReadOnlySpan<char> line)
    {
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        return i;
    }

    private int TrimTrailingSpaces(ReadOnlySpan<char> line, int start, int end)
    {
        while (end > start && line[end - 1] == ' ') end--;
        return end;
    }

    private int ParseNonNegativeInt(string? payload)
        => int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : 0;

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int len, Style style, int lineLength)
    {
        if (start < 0) { len += start; start = 0; }
        if (len <= 0 || start >= lineLength) return;
        if (start + len > lineLength) len = lineLength - start;
        if (len <= 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, len, style);
        output.Advance(1);
    }
}
