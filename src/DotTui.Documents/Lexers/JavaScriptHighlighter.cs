// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Hand-rolled, incremental, per-line lexical highlighter for JavaScript/TypeScript, including
/// JSX/TSX text regions. This is lexical tokenizing only (no compiler-semantic classification, no
/// parser/AST dependency).
///
/// Continuation state is a stack of single-character frames encoded in <see cref="SyntaxState.Payload"/>
/// (<see cref="SyntaxState.Token"/> is unused, always 0). Reading the stack top-to-bottom (rightmost
/// character = current top):
/// <list type="bullet">
/// <item><c>T</c> — inside a template literal's text portion (outside any <c>${...}</c> substitution).</item>
/// <item><c>{</c> — inside "code" context: either top-level code, or inside a <c>${...}</c> substitution
/// (or a nested <c>{ }</c> block within one). A single frame kind covers both cases because, from a
/// single line's perspective, a substitution's closing brace and a nested block's closing brace are
/// otherwise indistinguishable — and a plain stack-based brace matcher resolves both correctly regardless,
/// since closing a nested template inside a substitution just reveals the frame beneath it.</item>
/// <item><c>C</c> — inside an unterminated <c>/* ... */</c> block comment; resumes the frame beneath once
/// <c>*/</c> is found.</item>
/// </list>
/// An empty/null payload means "top-level code, no open construct" (the common case). This lets an
/// arbitrarily nested <c>`outer ${ `inner ${x}` } end`</c> template survive line breaks at any nesting
/// depth: every push/pop is symmetric, so popping a frame always reveals the correct resuming mode.</summary>
public sealed class JavaScriptHighlighter : ISyntaxHighlighter
{
    private const char FrameTemplateText = 'T';
    private const char FrameCode = '{';
    private const char FrameComment = 'C';

    private enum TokenKind { None, Allow, Value }

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "const", "let", "var", "function", "class", "import", "export", "default", "async", "await",
        "return", "if", "else", "for", "while", "do", "switch", "case", "break", "continue",
        "try", "catch", "finally", "throw", "new", "delete", "typeof", "instanceof", "in", "of",
        "void", "yield", "this", "super", "null", "true", "false", "undefined",
        "static", "get", "set", "extends", "implements", "interface", "type", "enum", "namespace",
        "declare", "abstract", "as", "satisfies", "keyof", "infer", "is", "asserts", "module",
        "public", "private", "protected", "readonly", "override", "out", "package", "from",
    };

    // Keywords that produce a *value* (so a following '/' is division, not a regex start).
    private static readonly HashSet<string> ValueKeywords = new(StringComparer.Ordinal)
    {
        "this", "super", "true", "false", "null", "undefined",
    };

    private static readonly HashSet<string> TypeKeywords = new(StringComparer.Ordinal)
    {
        "string", "number", "boolean", "any", "unknown", "never", "object", "symbol", "bigint",
    };

    private readonly Style KeywordStyle;
    private readonly Style TypeStyle;
    private readonly Style StringStyle;
    private readonly Style CommentStyle;
    private readonly Style NumberStyle;
    private readonly Style RegexStyle;
    private readonly Style TagStyle;
    private readonly Style AttrStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public JavaScriptHighlighter(Theme? theme = null)
    {
        KeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        TypeStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        RegexStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxConstant);
        TagStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxTag, TextDecorations.Bold);
        AttrStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxAttribute);
    }

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var stack = DecodeStack(previous.Payload);
        var spans = new List<HighlightSpan>(8);
        try
        {
            Scan(line, stack, spans);
        }
        catch
        {
            // ISyntaxHighlighter must never throw for any input; fail safe to "no highlighting".
            spans.Clear();
        }

        foreach (var raw in spans)
        {
            var clipped = Clip(line, raw);
            if (clipped is not { } span) continue;
            var buf = output.GetSpan(1);
            buf[0] = span;
            output.Advance(1);
        }

        return new SyntaxState(0, stack.Count == 0 ? null : new string(stack.ToArray()));
    }

    private List<char> DecodeStack(string? payload)
    {
        if (string.IsNullOrEmpty(payload)) return new List<char>(4);
        var list = new List<char>(payload.Length);
        foreach (var c in payload)
            if (c is FrameTemplateText or FrameCode or FrameComment) list.Add(c);
        return list;
    }

    /// <summary>Clips a span to the line's bounds and, defensively, widens it rather than splitting a
    /// UTF-16 surrogate pair at either boundary.</summary>
    private HighlightSpan? Clip(ReadOnlySpan<char> line, HighlightSpan span)
    {
        var n = line.Length;
        var start = Math.Max(0, span.Start);
        var end = Math.Min(n, span.Start + span.Length);
        if (start > 0 && start < n && char.IsLowSurrogate(line[start])) start--;
        if (end > 0 && end < n && char.IsHighSurrogate(line[end - 1])) end++;
        if (end <= start) return null;
        return new HighlightSpan(start, end - start, span.Style);
    }

    private void Scan(ReadOnlySpan<char> line, List<char> stack, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        var lastKind = TokenKind.None;
        while (i < n)
        {
            var top = stack.Count > 0 ? stack[^1] : '\0';
            i = top switch
            {
                FrameComment => ScanBlockComment(line, i, stack, spans),
                FrameTemplateText => ScanTemplateText(line, i, stack, spans),
                _ => ScanCodeToken(line, i, stack, spans, ref lastKind),
            };
        }
    }

    private int ScanBlockComment(ReadOnlySpan<char> line, int i, List<char> stack, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var start = i;
        var close = line[i..].IndexOf("*/", StringComparison.Ordinal);
        if (close >= 0)
        {
            var end = i + close + 2;
            spans.Add(new HighlightSpan(start, end - start, CommentStyle));
            stack.RemoveAt(stack.Count - 1);
            return end;
        }
        if (n > start) spans.Add(new HighlightSpan(start, n - start, CommentStyle));
        return n;
    }

    private int ScanTemplateText(ReadOnlySpan<char> line, int i, List<char> stack, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var start = i;
        while (i < n)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < n) { i += 2; continue; }
            if (c == '`')
            {
                if (i > start) spans.Add(new HighlightSpan(start, i - start, StringStyle));
                spans.Add(new HighlightSpan(i, 1, StringStyle));
                stack.RemoveAt(stack.Count - 1);
                return i + 1;
            }
            if (c == '$' && i + 1 < n && line[i + 1] == '{')
            {
                if (i > start) spans.Add(new HighlightSpan(start, i - start, StringStyle));
                stack.Add(FrameCode);
                return i + 2;
            }
            i++;
        }
        if (n > start) spans.Add(new HighlightSpan(start, n - start, StringStyle));
        return n; // unterminated on this line: the template continues into the next line.
    }

    private int ScanCodeToken(ReadOnlySpan<char> line, int i, List<char> stack, List<HighlightSpan> spans, ref TokenKind lastKind)
    {
        var n = line.Length;
        var c = line[i];

        if (char.IsWhiteSpace(c)) return i + 1;

        if (c == '/' && i + 1 < n && line[i + 1] == '/')
        {
            spans.Add(new HighlightSpan(i, n - i, CommentStyle));
            return n;
        }
        if (c == '/' && i + 1 < n && line[i + 1] == '*')
        {
            var close = line[(i + 2)..].IndexOf("*/", StringComparison.Ordinal);
            if (close >= 0)
            {
                var end = i + 2 + close + 2;
                spans.Add(new HighlightSpan(i, end - i, CommentStyle));
                lastKind = TokenKind.Allow;
                return end;
            }
            spans.Add(new HighlightSpan(i, n - i, CommentStyle));
            stack.Add(FrameComment);
            return n;
        }
        if (c == '`')
        {
            stack.Add(FrameTemplateText);
            return i + 1;
        }
        if (c == '"' || c == '\'')
        {
            lastKind = TokenKind.Value;
            return ScanQuotedString(line, i, c, spans);
        }
        if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1])))
        {
            lastKind = TokenKind.Value;
            return ScanNumber(line, i, spans);
        }
        if (c == '<' && TryScanJsxRun(line, i, spans, out var jsxEnd))
        {
            lastKind = TokenKind.Allow;
            return jsxEnd;
        }
        if (c == '/' && lastKind != TokenKind.Value && TryScanRegex(line, i, spans, out var regexEnd))
        {
            lastKind = TokenKind.Value;
            return regexEnd;
        }
        if (c == '_' || c == '$' || char.IsLetter(c))
        {
            var start = i;
            i++;
            while (i < n && (line[i] == '_' || line[i] == '$' || char.IsLetterOrDigit(line[i]))) i++;
            var word = line[start..i];
            var wordStr = word.ToString();
            if (Keywords.Contains(wordStr))
            {
                spans.Add(new HighlightSpan(start, i - start, KeywordStyle));
                lastKind = ValueKeywords.Contains(wordStr) ? TokenKind.Value : TokenKind.Allow;
            }
            else if (TypeKeywords.Contains(wordStr))
            {
                spans.Add(new HighlightSpan(start, i - start, TypeStyle));
                lastKind = TokenKind.Value;
            }
            else
            {
                lastKind = TokenKind.Value;
            }
            return i;
        }
        if (c == '{')
        {
            stack.Add(FrameCode);
            lastKind = TokenKind.Allow;
            return i + 1;
        }
        if (c == '}')
        {
            if (stack.Count > 0 && stack[^1] == FrameCode) stack.RemoveAt(stack.Count - 1);
            lastKind = TokenKind.Allow;
            return i + 1;
        }
        lastKind = c is ')' or ']' ? TokenKind.Value : TokenKind.Allow;
        return i + 1;
    }

    private int ScanQuotedString(ReadOnlySpan<char> line, int i, char quote, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var start = i;
        i++;
        while (i < n)
        {
            if (line[i] == '\\' && i + 1 < n) { i += 2; continue; }
            if (line[i] == quote) { i++; break; }
            i++;
        }
        spans.Add(new HighlightSpan(start, i - start, StringStyle));
        return i;
    }

    private int ScanNumber(ReadOnlySpan<char> line, int i, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var start = i;
        if (line[i] == '0' && i + 1 < n && (line[i + 1] is 'x' or 'X'))
        {
            i += 2;
            while (i < n && (Uri.IsHexDigit(line[i]) || line[i] == '_')) i++;
        }
        else if (line[i] == '0' && i + 1 < n && (line[i + 1] is 'b' or 'B'))
        {
            i += 2;
            while (i < n && (line[i] is '0' or '1' or '_')) i++;
        }
        else if (line[i] == '0' && i + 1 < n && (line[i + 1] is 'o' or 'O'))
        {
            i += 2;
            while (i < n && ((line[i] >= '0' && line[i] <= '7') || line[i] == '_')) i++;
        }
        else
        {
            while (i < n && (char.IsDigit(line[i]) || line[i] == '_')) i++;
            if (i < n && line[i] == '.')
            {
                i++;
                while (i < n && (char.IsDigit(line[i]) || line[i] == '_')) i++;
            }
            if (i < n && (line[i] is 'e' or 'E'))
            {
                var j = i + 1;
                if (j < n && (line[j] is '+' or '-')) j++;
                if (j < n && char.IsDigit(line[j]))
                {
                    i = j;
                    while (i < n && char.IsDigit(line[i])) i++;
                }
            }
        }
        if (i < n && line[i] == 'n') i++; // BigInt suffix
        spans.Add(new HighlightSpan(start, i - start, NumberStyle));
        return i;
    }

    /// <summary>Best-effort regex-literal recognition: the caller only invokes this when the preceding
    /// significant token suggests division cannot apply. Scans for an unescaped closing <c>/</c> (honoring
    /// <c>[...]</c> character classes, where <c>/</c> is literal) followed by flag letters; if no closing
    /// delimiter is found on this line, it is not a regex.</summary>
    private bool TryScanRegex(ReadOnlySpan<char> line, int i, List<HighlightSpan> spans, out int next)
    {
        var n = line.Length;
        var j = i + 1;
        if (j >= n || line[j] == '/' || line[j] == '*') { next = i; return false; }
        var inClass = false;
        while (j < n)
        {
            var c = line[j];
            if (c == '\\' && j + 1 < n) { j += 2; continue; }
            if (c == '[') { inClass = true; j++; continue; }
            if (c == ']') { inClass = false; j++; continue; }
            if (c == '/' && !inClass)
            {
                j++;
                while (j < n && char.IsLetter(line[j])) j++;
                spans.Add(new HighlightSpan(i, j - i, RegexStyle));
                next = j;
                return true;
            }
            j++;
        }
        next = i;
        return false;
    }

    /// <summary>Best-effort JSX/TSX recognition: triggers only on <c>&lt;</c> immediately followed by a
    /// letter/underscore (opening tag) or <c>/</c> then a letter/underscore (closing tag), matched against
    /// a later <c>&gt;</c> found within a bounded scan of the current line — never across lines, and never
    /// for a bare comparison like <c>a &lt; b</c>. On a match, the tag name and attribute names are
    /// highlighted distinctly; everything from the closing <c>&gt;</c> to the next <c>&lt;</c> (or end of
    /// line) is left unstyled as plain JSX text, per the conservative single-line heuristic.</summary>
    private bool TryScanJsxRun(ReadOnlySpan<char> line, int i, List<HighlightSpan> spans, out int next)
    {
        var n = line.Length;
        var nameStart = i + 1;
        if (nameStart < n && line[nameStart] == '/') nameStart++;
        if (nameStart >= n || !(char.IsLetter(line[nameStart]) || line[nameStart] == '_'))
        {
            next = i;
            return false;
        }

        var scanLimit = Math.Min(n, i + 512);
        var gt = -1;
        for (var k = nameStart; k < scanLimit; k++)
        {
            if (line[k] == '>') { gt = k; break; }
            if (line[k] == '<') break; // nested '<' before a '>' — bail, not a simple tag run.
        }
        if (gt < 0)
        {
            next = i;
            return false;
        }

        var nameEnd = nameStart;
        while (nameEnd < gt && (char.IsLetterOrDigit(line[nameEnd]) || line[nameEnd] is '_' or '.' or ':' or '-')) nameEnd++;
        if (nameEnd == nameStart)
        {
            next = i;
            return false;
        }
        spans.Add(new HighlightSpan(nameStart, nameEnd - nameStart, TagStyle));

        var closingTag = nameStart > i + 1;
        if (!closingTag) ScanJsxAttributes(line, nameEnd, gt, spans);

        var end = gt + 1;
        while (end < n && line[end] != '<') end++;
        next = end;
        return true;
    }

    private void ScanJsxAttributes(ReadOnlySpan<char> line, int start, int gt, List<HighlightSpan> spans)
    {
        var k = start;
        while (k < gt)
        {
            var ch = line[k];
            if (char.IsWhiteSpace(ch) || ch is '/' or '>') { k++; continue; }
            if (ch == '_' || char.IsLetter(ch))
            {
                var attrStart = k;
                k++;
                while (k < gt && (char.IsLetterOrDigit(line[k]) || line[k] is '_' or '-')) k++;
                spans.Add(new HighlightSpan(attrStart, k - attrStart, AttrStyle));

                var probe = k;
                while (probe < gt && char.IsWhiteSpace(line[probe])) probe++;
                if (probe < gt && line[probe] == '=')
                {
                    probe++;
                    while (probe < gt && char.IsWhiteSpace(line[probe])) probe++;
                    if (probe < gt && (line[probe] == '"' || line[probe] == '\''))
                    {
                        var quote = line[probe];
                        var valueStart = probe;
                        probe++;
                        while (probe < gt && line[probe] != quote) probe++;
                        if (probe < gt) probe++; // include closing quote
                        spans.Add(new HighlightSpan(valueStart, probe - valueStart, StringStyle));
                        k = probe;
                    }
                    else if (probe < gt && line[probe] == '{')
                    {
                        var depth = 1;
                        probe++;
                        while (probe < gt && depth > 0)
                        {
                            if (line[probe] == '{') depth++;
                            else if (line[probe] == '}') depth--;
                            probe++;
                        }
                        k = probe;
                    }
                }
                continue;
            }
            k++;
        }
    }
}
