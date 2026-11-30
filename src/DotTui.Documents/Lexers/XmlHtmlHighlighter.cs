// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled lexical highlighter for XML/HTML. Classifies tag delimiters
/// (<c>&lt;</c>, <c>&lt;/</c>, <c>/&gt;</c>, <c>&gt;</c>) and tag names, attribute names distinctly
/// from attribute values, and entity references (<c>&amp;amp;</c>, <c>&amp;#65;</c>, <c>&amp;#x41;</c>)
/// within text content. Tracks whether a line ends inside an unterminated <c>&lt;!-- ... --&gt;</c>
/// comment or <c>&lt;![CDATA[ ... ]]&gt;</c> section via the returned <see cref="SyntaxState"/>;
/// CDATA content is rendered as inert plain text (no tag/entity highlighting inside it). Never
/// throws: malformed or truncated input (an unclosed tag, an unterminated comment/CDATA at end of
/// file, a bare <c>&amp;</c> not forming a real entity) simply yields fewer/no spans for the
/// offending fragment.</summary>
public sealed class XmlHtmlHighlighter : ISyntaxHighlighter
{
    // SyntaxState.Token: 0 = not inside a multi-line construct. 1 = inside a <!-- --> comment.
    // 2 = inside a <![CDATA[ ]]> section. Payload is unused (which construct is implied by Token).
    private const int TokenDefault = 0;
    private const int TokenComment = 1;
    private const int TokenCData = 2;

    private readonly Style TagDelimiterStyle;
    private readonly Style TagNameStyle;
    private readonly Style AttributeNameStyle;
    private readonly Style AttributeValueStyle;
    private readonly Style EntityStyle;
    private readonly Style CommentStyle;
    private readonly Style CDataStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public XmlHtmlHighlighter(Theme? theme = null)
    {
        TagDelimiterStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
        TagNameStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxTag, TextDecorations.Bold);
        AttributeNameStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxAttribute);
        AttributeValueStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        EntityStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxConstant, TextDecorations.Bold);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        CDataStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var mode = previous.Token is TokenComment or TokenCData ? previous.Token : TokenDefault;
        var i = 0;

        while (i < length)
        {
            if (mode == TokenComment)
            {
                var rel = line[i..].IndexOf("-->");
                if (rel < 0)
                {
                    Emit(output, i, length - i, CommentStyle);
                    break;
                }
                var closeEnd = i + rel + 3;
                Emit(output, i, closeEnd - i, CommentStyle);
                i = closeEnd;
                mode = TokenDefault;
                continue;
            }

            if (mode == TokenCData)
            {
                var rel = line[i..].IndexOf("]]>");
                if (rel < 0)
                {
                    Emit(output, i, length - i, CDataStyle);
                    break;
                }
                var closeEnd = i + rel + 3;
                Emit(output, i, closeEnd - i, CDataStyle);
                i = closeEnd;
                mode = TokenDefault;
                continue;
            }

            var c = line[i];
            if (c == '<')
            {
                if (line[i..].StartsWith("<!--"))
                {
                    mode = TokenComment;
                    continue;
                }
                if (line[i..].StartsWith("<![CDATA["))
                {
                    mode = TokenCData;
                    continue;
                }
                i = ScanTag(line, i, output);
                continue;
            }
            if (c == '&')
            {
                var entityLength = TryMatchEntity(line, i);
                if (entityLength > 0)
                {
                    Emit(output, i, entityLength, EntityStyle);
                    i += entityLength;
                    continue;
                }
            }
            i++;
        }

        return new SyntaxState(mode);
    }

    /// <summary>Scans a tag starting at the opening <c>&lt;</c> at <paramref name="start"/>: the
    /// delimiter(s), the tag name, and every attribute name/value pair, up to and including the
    /// closing <c>&gt;</c> or <c>/&gt;</c>. Returns the index just past the tag, or the line length
    /// if the tag is unterminated (runs off the end of the line).</summary>
    private int ScanTag(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var length = line.Length;
        var i = start;

        var isClosing = i + 1 < length && line[i + 1] == '/';
        var delimLength = isClosing ? 2 : 1;
        Emit(output, i, delimLength, TagDelimiterStyle);
        i += delimLength;

        var nameStart = i;
        while (i < length && IsNameChar(line[i])) i++;
        if (i > nameStart) Emit(output, nameStart, i - nameStart, TagNameStyle);

        while (true)
        {
            while (i < length && char.IsWhiteSpace(line[i])) i++;
            if (i >= length) return i;

            if (line[i] == '/' && i + 1 < length && line[i + 1] == '>')
            {
                Emit(output, i, 2, TagDelimiterStyle);
                return i + 2;
            }
            if (line[i] == '>')
            {
                Emit(output, i, 1, TagDelimiterStyle);
                return i + 1;
            }
            if (!IsNameChar(line[i]))
            {
                // Malformed tag content (e.g. a stray '/' or quote outside an attribute value):
                // skip one character rather than looping forever or throwing.
                i++;
                continue;
            }

            var attrNameStart = i;
            while (i < length && IsNameChar(line[i])) i++;
            Emit(output, attrNameStart, i - attrNameStart, AttributeNameStyle);

            var afterName = i;
            while (i < length && char.IsWhiteSpace(line[i])) i++;
            if (i >= length || line[i] != '=')
            {
                i = afterName;
                continue;
            }
            i++;
            while (i < length && char.IsWhiteSpace(line[i])) i++;

            if (i < length && (line[i] == '"' || line[i] == '\''))
            {
                var quote = line[i];
                var valueStart = i;
                i++;
                while (i < length && line[i] != quote) i++;
                if (i < length)
                {
                    i++;
                    Emit(output, valueStart, i - valueStart, AttributeValueStyle);
                }
                else
                {
                    // Unterminated attribute value: highlight the rest of the line as the value
                    // and stop scanning this tag (it cannot close on this line).
                    Emit(output, valueStart, length - valueStart, AttributeValueStyle);
                    return length;
                }
            }
            else if (i < length)
            {
                var valueStart = i;
                while (i < length && !char.IsWhiteSpace(line[i]) && line[i] != '>' &&
                       !(line[i] == '/' && i + 1 < length && line[i + 1] == '>')) i++;
                if (i > valueStart) Emit(output, valueStart, i - valueStart, AttributeValueStyle);
            }
        }
    }

    /// <summary>Matches an entity reference starting at the <c>&amp;</c> at <paramref name="start"/>:
    /// a named entity (<c>&amp;amp;</c>), a decimal numeric reference (<c>&amp;#65;</c>), or a hex
    /// numeric reference (<c>&amp;#x41;</c>). Returns the total matched length including the
    /// leading <c>&amp;</c> and trailing <c>;</c>, or 0 if no well-formed entity starts here.</summary>
    private int TryMatchEntity(ReadOnlySpan<char> line, int start)
    {
        var length = line.Length;
        var i = start + 1;
        if (i >= length) return 0;

        if (line[i] == '#')
        {
            i++;
            var isHex = i < length && (line[i] == 'x' || line[i] == 'X');
            if (isHex) i++;
            var digitsStart = i;
            while (i < length && i - digitsStart < 8 && (isHex ? IsHexDigit(line[i]) : char.IsAsciiDigit(line[i]))) i++;
            if (i == digitsStart || i >= length || line[i] != ';') return 0;
            return i + 1 - start;
        }

        var nameStart = i;
        while (i < length && i - nameStart < 32 && char.IsLetterOrDigit(line[i])) i++;
        if (i == nameStart || i >= length || line[i] != ';') return 0;
        return i + 1 - start;
    }

    private bool IsHexDigit(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ':';

    private void Emit(IBufferWriter<HighlightSpan> output, int start, int length, Style style)
    {
        if (length <= 0 || start < 0) return;
        var span = output.GetSpan(1);
        span[0] = new HighlightSpan(start, length, style);
        output.Advance(1);
    }
}
