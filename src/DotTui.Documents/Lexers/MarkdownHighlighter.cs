// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled LEXICAL highlighter for raw Markdown source (distinct from the
/// project's block/inline CommonMark AST parser in <c>Markdown/CommonMarkParser.cs</c>, which this type
/// deliberately does not depend on). Recognizes, per line: ATX headings (<c>#</c>-<c>######</c>),
/// blockquote markers (<c>&gt;</c>, including nesting), list markers (<c>-</c>/<c>*</c>/<c>+</c>/<c>1.</c>),
/// inline code spans (single backtick-run pairs), inline emphasis/strong (<c>*</c>/<c>_</c>/<c>**</c>/<c>__</c>),
/// and link/image syntax (a bracketed label followed by a parenthesized target, optionally prefixed <c>!</c> for images). Fenced code blocks (3+ backticks or tildes)
/// are the only multi-line construct: <see cref="SyntaxState"/> carries the fence character and length
/// across lines so every line up to the matching closing fence renders as plain code content with no
/// further Markdown token interpretation. Never throws: malformed/truncated input simply yields fewer or
/// no spans for the offending fragment.</summary>
public sealed class MarkdownHighlighter : ISyntaxHighlighter
{
    // SyntaxState.Token: 0 = normal (not inside a fenced code block). 1 = inside a fenced code block;
    // Payload encodes the fence as "<char><length>", e.g. "`3" or "~4".
    private const int Normal = 0;
    private const int InFence = 1;

    private readonly Style[] HeadingStyles;

    private readonly Style BlockquoteStyle;
    private readonly Style ListMarkerStyle;
    private readonly Style FenceMarkerStyle;
    private readonly Style InfoStringStyle;
    private readonly Style CodeBlockStyle;
    private readonly Style CodeSpanStyle;
    private readonly Style EmphasisMarkerStyle;
    private readonly Style EmphasisTextStyle;
    private readonly Style StrongTextStyle;
    private readonly Style LinkDelimStyle;
    private readonly Style LinkTextStyle;
    private readonly Style LinkUrlStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public MarkdownHighlighter(Theme? theme = null)
    {
        BlockquoteStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        ListMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber, TextDecorations.Bold);
        FenceMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
        InfoStringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        CodeBlockStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        CodeSpanStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        EmphasisMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
        EmphasisTextStyle = SyntaxStyles.Of(theme, ThemeToken.Text, TextDecorations.Italic);
        StrongTextStyle = SyntaxStyles.Of(theme, ThemeToken.Text, TextDecorations.Bold);
        LinkDelimStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
        LinkTextStyle = SyntaxStyles.Of(theme, ThemeToken.Link, TextDecorations.Underline);
        LinkUrlStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString, TextDecorations.Underline);
        HeadingStyles =
        [
            SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold),
            SyntaxStyles.Of(theme, ThemeToken.SyntaxType, TextDecorations.Bold),
            SyntaxStyles.Of(theme, ThemeToken.SyntaxString, TextDecorations.Bold),
            SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber, TextDecorations.Bold),
            SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction, TextDecorations.Bold),
            SyntaxStyles.Of(theme, ThemeToken.SyntaxAttribute, TextDecorations.Bold),
        ];
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        try
        {
            return Analyze(line, previous, output);
        }
        catch
        {
            return default;
        }
    }

    private SyntaxState Analyze(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        if (previous.Token == InFence && TryParseFencePayload(previous.Payload, out var fenceChar, out var fenceLen))
        {
            if (TryMatchFenceMarker(line, out var closeStart, out var closeChar, out var closeLen, out var closeAfter)
                && closeChar == fenceChar && closeLen >= fenceLen && IsBlank(line, closeAfter))
            {
                Emit(output, line, closeStart, line.Length - closeStart, FenceMarkerStyle);
                return default;
            }

            Emit(output, line, 0, line.Length, CodeBlockStyle);
            return previous;
        }

        if (TryMatchFenceMarker(line, out var openStart, out var openChar, out var openLen, out var openAfter)
            && !(openChar == '`' && line[openAfter..].Contains('`')))
        {
            Emit(output, line, openStart, openLen, FenceMarkerStyle);
            if (openAfter < line.Length) Emit(output, line, openAfter, line.Length - openAfter, InfoStringStyle);
            return new SyntaxState(InFence, $"{openChar}{openLen}");
        }

        HighlightNormalLine(line, output);
        return default;
    }

    /// <summary>Handles a line known not to be inside (or opening) a fenced code block: blockquote
    /// markers, a list marker, an ATX heading, then a generic inline scan over whatever remains.</summary>
    private void HighlightNormalLine(ReadOnlySpan<char> line, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = 0;

        while (true)
        {
            int j = i, ws = 0;
            while (j < n && ws < 3 && line[j] == ' ') { j++; ws++; }
            if (j >= n || line[j] != '>') break;
            var markerEnd = j + 1;
            if (markerEnd < n && line[markerEnd] == ' ') markerEnd++;
            Emit(output, line, i, markerEnd - i, BlockquoteStyle);
            i = markerEnd;
        }

        {
            int j = i, ws = 0;
            while (j < n && ws < 3 && line[j] == ' ') { j++; ws++; }
            if (j < n && (line[j] == '-' || line[j] == '*' || line[j] == '+') && (j + 1 >= n || line[j + 1] == ' ' || line[j + 1] == '\t'))
            {
                var markerEnd = j + 1;
                if (markerEnd < n && (line[markerEnd] == ' ' || line[markerEnd] == '\t')) markerEnd++;
                Emit(output, line, i, markerEnd - i, ListMarkerStyle);
                i = markerEnd;
            }
            else
            {
                var k = j;
                while (k < n && k - j < 9 && char.IsAsciiDigit(line[k])) k++;
                if (k > j && k < n && (line[k] == '.' || line[k] == ')') && (k + 1 >= n || line[k + 1] == ' ' || line[k + 1] == '\t'))
                {
                    var markerEnd = k + 1;
                    if (markerEnd < n && (line[markerEnd] == ' ' || line[markerEnd] == '\t')) markerEnd++;
                    Emit(output, line, i, markerEnd - i, ListMarkerStyle);
                    i = markerEnd;
                }
            }
        }

        {
            int j = i, ws = 0;
            while (j < n && ws < 3 && line[j] == ' ') { j++; ws++; }
            var k = j;
            while (k < n && k - j < 6 && line[k] == '#') k++;
            var level = k - j;
            if (level is >= 1 and <= 6 && (k >= n || line[k] == ' ' || line[k] == '\t'))
            {
                var markerEnd = k;
                if (markerEnd < n && (line[markerEnd] == ' ' || line[markerEnd] == '\t')) markerEnd++;
                var headingStyle = HeadingStyles[Math.Clamp(level, 1, 6) - 1];
                Emit(output, line, i, markerEnd - i, headingStyle);

                var textStart = markerEnd;
                var textEnd = n;
                while (textEnd > textStart && (line[textEnd - 1] == ' ' || line[textEnd - 1] == '\t')) textEnd--;
                var hashEnd = textEnd;
                while (hashEnd > textStart && line[hashEnd - 1] == '#') hashEnd--;
                if (hashEnd < textEnd && (hashEnd == textStart || line[hashEnd - 1] == ' ' || line[hashEnd - 1] == '\t'))
                {
                    textEnd = hashEnd;
                    while (textEnd > textStart && (line[textEnd - 1] == ' ' || line[textEnd - 1] == '\t')) textEnd--;
                }

                if (textEnd > textStart) Emit(output, line, textStart, textEnd - textStart, headingStyle);
                i = markerEnd;
            }
        }

        ScanInline(line, i, n, output);
    }

    /// <summary>Best-effort, non-nested scan for inline code spans, emphasis/strong runs, and
    /// link/image syntax across <c>line[start..end)</c>.</summary>
    private void ScanInline(ReadOnlySpan<char> line, int start, int end, IBufferWriter<HighlightSpan> output)
    {
        var i = start;
        while (i < end)
        {
            var c = line[i];

            if (c == '`')
            {
                var runStart = i;
                var runLen = 0;
                while (i < end && line[i] == '`') { i++; runLen++; }

                var j = i;
                var closeStart = -1;
                while (j < end)
                {
                    if (line[j] == '`')
                    {
                        var k = j;
                        var len2 = 0;
                        while (k < end && line[k] == '`') { k++; len2++; }
                        if (len2 == runLen) { closeStart = j; i = k; break; }
                        j = k;
                    }
                    else j++;
                }

                if (closeStart >= 0) Emit(output, line, runStart, i - runStart, CodeSpanStyle);
                continue;
            }

            if (c == '[' || (c == '!' && i + 1 < end && line[i + 1] == '['))
            {
                var linkStart = i;
                var bracketOpen = c == '!' ? i + 1 : i;
                var textContentStart = bracketOpen + 1;
                var j = textContentStart;
                var bracketClose = -1;
                while (j < end)
                {
                    if (line[j] == '\\' && j + 1 < end) { j += 2; continue; }
                    if (line[j] == ']') { bracketClose = j; break; }
                    j++;
                }

                if (bracketClose >= 0 && bracketClose + 1 < end && line[bracketClose + 1] == '(')
                {
                    var parenOpen = bracketClose + 1;
                    var urlContentStart = parenOpen + 1;
                    var k = urlContentStart;
                    var depth = 0;
                    var parenClose = -1;
                    while (k < end)
                    {
                        if (line[k] == '\\' && k + 1 < end) { k += 2; continue; }
                        if (line[k] == '(') { depth++; k++; continue; }
                        if (line[k] == ')')
                        {
                            if (depth == 0) { parenClose = k; break; }
                            depth--; k++; continue;
                        }
                        k++;
                    }

                    if (parenClose >= 0)
                    {
                        Emit(output, line, linkStart, bracketOpen + 1 - linkStart, LinkDelimStyle);
                        if (bracketClose > textContentStart) Emit(output, line, textContentStart, bracketClose - textContentStart, LinkTextStyle);
                        Emit(output, line, bracketClose, parenOpen + 1 - bracketClose, LinkDelimStyle);
                        if (parenClose > urlContentStart) Emit(output, line, urlContentStart, parenClose - urlContentStart, LinkUrlStyle);
                        Emit(output, line, parenClose, 1, LinkDelimStyle);
                        i = parenClose + 1;
                        continue;
                    }
                }

                i++;
                continue;
            }

            if (c == '*' || c == '_')
            {
                var runStart = i;
                var runLen = 0;
                while (i < end && line[i] == c) { i++; runLen++; }
                var markerLen = runLen >= 2 ? 2 : 1;

                var leftOk = runStart == start || !char.IsLetterOrDigit(line[runStart - 1]);
                if (c == '_' && !leftOk) continue;

                var contentStart = runStart + runLen;
                var j = contentStart;
                var closeStart = -1;
                while (j < end)
                {
                    if (line[j] == c)
                    {
                        var k = j;
                        var len2 = 0;
                        while (k < end && line[k] == c) { k++; len2++; }
                        if (len2 >= markerLen) { closeStart = j; break; }
                        j = k;
                    }
                    else j++;
                }

                if (closeStart > contentStart)
                {
                    var rightOk = true;
                    if (c == '_')
                    {
                        var after = closeStart + markerLen;
                        rightOk = after >= end || !char.IsLetterOrDigit(line[after]);
                    }

                    if (rightOk)
                    {
                        var contentStyle = markerLen >= 2 ? StrongTextStyle : EmphasisTextStyle;
                        Emit(output, line, runStart, contentStart - runStart, EmphasisMarkerStyle);
                        Emit(output, line, contentStart, closeStart - contentStart, contentStyle);
                        Emit(output, line, closeStart, markerLen, EmphasisMarkerStyle);
                        i = closeStart + markerLen;
                        continue;
                    }
                }

                continue;
            }

            i++;
        }
    }

    /// <summary>Matches a fence-marker line: up to 3 leading spaces, then a run of 3+ identical
    /// backtick/tilde characters. Used for both opening and closing fence detection.</summary>
    private bool TryMatchFenceMarker(ReadOnlySpan<char> line, out int fenceStart, out char fenceChar, out int fenceLen, out int afterFenceIndex)
    {
        fenceStart = 0; fenceChar = '\0'; fenceLen = 0; afterFenceIndex = 0;
        var n = line.Length;
        int j = 0, ws = 0;
        while (j < n && ws < 3 && line[j] == ' ') { j++; ws++; }
        if (j >= n) return false;
        var c = line[j];
        if (c != '`' && c != '~') return false;
        var k = j;
        var len = 0;
        while (k < n && line[k] == c) { k++; len++; }
        if (len < 3) return false;
        fenceStart = j; fenceChar = c; fenceLen = len; afterFenceIndex = k;
        return true;
    }

    private bool TryParseFencePayload(string? payload, out char fenceChar, out int fenceLen)
    {
        fenceChar = '`'; fenceLen = 3;
        if (string.IsNullOrEmpty(payload) || payload.Length < 2) return false;
        var c = payload[0];
        if (c != '`' && c != '~') return false;
        if (!int.TryParse(payload.AsSpan(1), out var len) || len < 3) return false;
        fenceChar = c; fenceLen = len;
        return true;
    }

    private bool IsBlank(ReadOnlySpan<char> line, int from)
    {
        for (var i = from; i < line.Length; i++)
            if (line[i] != ' ' && line[i] != '\t') return false;
        return true;
    }

    private void Emit(IBufferWriter<HighlightSpan> output, ReadOnlySpan<char> line, int start, int length, Style style)
    {
        if (length <= 0) return;
        if (start < 0) { length += start; start = 0; }
        if (start >= line.Length || length <= 0) return;
        if (start + length > line.Length) length = line.Length - start;
        if (length <= 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, length, style);
        output.Advance(1);
    }
}
