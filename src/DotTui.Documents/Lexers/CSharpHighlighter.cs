// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled lexical highlighter for C# 14. This is the flagship/hardest lexer
/// in the catalog: besides ordinary single-line tokens (keywords, PascalCase types, numbers with
/// hex/binary/digit-separator/suffix forms, <c>//</c> and <c>///</c> line comments) it must track THREE
/// genuinely multi-line constructs through <see cref="SyntaxState"/>:
///
/// <list type="bullet">
/// <item><c>/* ... */</c> block comments (<see cref="TokenBlockComment"/>, payload unused).</item>
/// <item><c>@"..."</c> verbatim strings, which legally span raw newlines in real C# source
/// (<see cref="TokenVerbatimString"/>, payload <c>"0"</c>/<c>"1"</c> = not-interpolated/interpolated).</item>
/// <item><c>"""..."""</c> raw string literals (C# 11+), whose closing delimiter is a run of AT LEAST as
/// many quote characters as the opener (3 or more, chosen by the author) — so the continuation state
/// must remember the exact opening quote count (<see cref="TokenRawString"/>, payload
/// <c>"&lt;quoteCount&gt;n"</c>/<c>"&lt;quoteCount&gt;i"</c>).</item>
/// </list>
///
/// Interpolated strings (<c>$"...{expr}..."</c>, <c>$@"..."</c>/<c>@$"..."</c>, and raw-interpolated
/// <c>$"""...{expr}..."""</c>) are handled by a shared "string body" scanner that recognizes a bare
/// <c>{</c> as opening an interpolation hole (doubled <c>{{</c>/<c>}}</c> stay literal text) and hands
/// off to <see cref="ScanInterpolationHole"/>, which tracks brace DEPTH (not just "next brace") so that
/// nested code — including a fully nested interpolated string, e.g. <c>$"{a}{$"{b}"}"</c> — cannot
/// confuse where the outer hole actually closes: any quote/@/$ encountered while walking a hole is
/// handed to the same string-prefix scanner recursively, so the nested string's own braces are consumed
/// as part of skipping over it rather than counted against the outer hole's depth.
///
/// Scope limit (documented, not a defect): an interpolation hole that itself is left open across a raw
/// or verbatim newline (e.g. a multi-line collection initializer inside <c>{ }</c>) is not tracked into
/// the next line — the outer string's own continuation (block comment / verbatim / raw) still carries
/// forward correctly, but resumption is treated as literal string text rather than "still inside a
/// hole". This keeps the state machine to the two axes <see cref="SyntaxState"/> can cheaply encode
/// (construct kind + delimiter shape) without needing an arbitrary-depth stack in <c>Payload</c>.
///
/// Never throws: every scan function only ever advances an index and clips emitted spans to
/// <c>[0, line.Length)</c>; malformed/truncated input (unterminated string/char/comment at EOF, bare
/// stray quotes, garbage bytes) degrades to "stop coloring the offending fragment", never an exception.
/// </summary>
public sealed class CSharpHighlighter : ISyntaxHighlighter
{
    private const int TokenNormal = 0;
    private const int TokenBlockComment = 1;
    private const int TokenVerbatimString = 2;
    private const int TokenRawString = 3;

    private readonly Style KeywordStyle;
    private readonly Style TypeStyle;
    private readonly Style StringStyle;
    private readonly Style NumberStyle;
    private readonly Style CommentStyle;
    private readonly Style DocCommentStyle;
    private readonly Style InterpolationStyle;
    private readonly Style BracketStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public CSharpHighlighter(Theme? theme = null)
    {
        KeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword);
        TypeStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxType);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        DocCommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic | TextDecorations.Bold);
        InterpolationStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction);
        BracketStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxPunctuation);
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        // Reserved keywords (control flow, modifiers, built-in types, operators).
        "abstract","as","base","bool","break","byte","case","catch","char","checked","class","const","continue",
        "decimal","default","delegate","do","double","else","enum","event","explicit","extern","false","finally",
        "fixed","float","for","foreach","goto","if","implicit","in","int","interface","internal","is","lock",
        "long","namespace","new","null","object","operator","out","override","params","private","protected",
        "public","readonly","ref","return","sbyte","sealed","short","sizeof","stackalloc","static","string",
        "struct","switch","this","throw","true","try","typeof","uint","ulong","unchecked","unsafe","ushort",
        "using","virtual","void","volatile","while",
        // Contextual keywords (var/record/required/init/partial and friends).
        "add","alias","and","ascending","args","async","await","by","descending","dynamic","equals","file",
        "from","get","global","group","init","into","join","let","managed","nameof","nint","not","notnull",
        "nuint","on","or","orderby","partial","record","remove","required","scoped","select","set","unmanaged",
        "value","var","when","where","with","yield",
    };

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        try
        {
            return HighlightCore(line, previous, output);
        }
        catch
        {
            return new SyntaxState(TokenNormal);
        }
    }

    private SyntaxState HighlightCore(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = 0;

        switch (previous.Token)
        {
            case TokenBlockComment:
                {
                    var closeAt = FindBlockCommentEnd(line, 0);
                    if (closeAt < 0)
                    {
                        Emit(output, 0, n, CommentStyle);
                        return new SyntaxState(TokenBlockComment);
                    }
                    Emit(output, 0, closeAt, CommentStyle);
                    i = closeAt;
                    break;
                }
            case TokenVerbatimString:
                {
                    var interpolated = previous.Payload == "1";
                    var (end, terminated) = ScanVerbatimStringBody(line, 0, 0, interpolated, output);
                    if (!terminated) return new SyntaxState(TokenVerbatimString, interpolated ? "1" : "0");
                    i = end;
                    break;
                }
            case TokenRawString:
                {
                    var (quoteCount, interpolated) = ParseRawPayload(previous.Payload);
                    var (end, terminated) = ScanRawStringBody(line, 0, 0, quoteCount, interpolated, output);
                    if (!terminated) return new SyntaxState(TokenRawString, EncodeRawPayload(quoteCount, interpolated));
                    i = end;
                    break;
                }
        }

        while (i < n)
        {
            var c = line[i];

            if (c == '/' && i + 1 < n && line[i + 1] == '/')
            {
                var isDoc = i + 2 < n && line[i + 2] == '/';
                Emit(output, i, n - i, isDoc ? DocCommentStyle : CommentStyle);
                break;
            }

            if (c == '/' && i + 1 < n && line[i + 1] == '*')
            {
                var closeAt = FindBlockCommentEnd(line, i + 2);
                if (closeAt < 0)
                {
                    Emit(output, i, n - i, CommentStyle);
                    return new SyntaxState(TokenBlockComment);
                }
                Emit(output, i, closeAt - i, CommentStyle);
                i = closeAt;
                continue;
            }

            if (c == '\'')
            {
                i = ScanCharLiteral(line, i, output);
                continue;
            }

            if (c == '"' || c == '@' || c == '$')
            {
                var (end, kind, interpolated, quoteCount, terminated) = ScanStringPrefixed(line, i, output);
                if (end <= i) { i++; continue; }
                if (!terminated && kind == TokenVerbatimString) return new SyntaxState(TokenVerbatimString, interpolated ? "1" : "0");
                if (!terminated && kind == TokenRawString) return new SyntaxState(TokenRawString, EncodeRawPayload(quoteCount, interpolated));
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                i = ScanNumber(line, i, output);
                continue;
            }

            if (c == '_' || char.IsLetter(c))
            {
                i = ScanIdentifierOrKeyword(line, i, output);
                continue;
            }

            if (c == '[' || c == ']')
            {
                Emit(output, i, 1, BracketStyle);
                i++;
                continue;
            }

            i++;
        }

        return new SyntaxState(TokenNormal);
    }

    /// <summary>Dispatches on the <c>@</c>/<c>$</c> prefix combination and opening-quote run length
    /// starting at <paramref name="i"/>: 0 quotes with a preceding lone <c>@</c> is a verbatim escaped
    /// identifier (<c>@class</c>); 1 quote is a regular or verbatim string; exactly 2 quotes is an empty
    /// string; 3+ quotes opens a raw string whose closing delimiter must repeat that exact count.</summary>
    private (int End, int Kind, bool Interpolated, int QuoteCount, bool Terminated) ScanStringPrefixed(ReadOnlySpan<char> line, int i, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var j = i;
        var isVerbatim = false;
        var dollarCount = 0;
        while (j < n)
        {
            if (line[j] == '@' && !isVerbatim) { isVerbatim = true; j++; continue; }
            if (line[j] == '$') { dollarCount++; j++; continue; }
            break;
        }

        var q = 0;
        while (j + q < n && line[j + q] == '"') q++;

        if (q == 0)
        {
            if (isVerbatim && j < n && (line[j] == '_' || char.IsLetter(line[j])))
            {
                var end = ScanVerbatimIdentifier(line, i, j, output);
                return (end, TokenNormal, false, 0, true);
            }
            // Stray '@'/'$' not forming a literal (invalid C#, but must not crash or stall progress).
            return (Math.Max(j, i + 1), TokenNormal, false, 0, true);
        }

        var interpolated = dollarCount > 0;

        if (q == 1)
        {
            var contentStart = j + 1;
            if (isVerbatim)
            {
                var (end, terminated) = ScanVerbatimStringBody(line, i, contentStart, interpolated, output);
                return (end, TokenVerbatimString, interpolated, 0, terminated);
            }
            var (rend, _) = ScanRegularStringBody(line, i, contentStart, interpolated, output);
            // A raw newline inside a non-verbatim, non-raw string is illegal C#; fall back to Normal
            // for the next line regardless (never legally continues) rather than mis-tracking it.
            return (rend, TokenNormal, interpolated, 0, true);
        }

        if (q == 2)
        {
            Emit(output, i, (j + 2) - i, StringStyle);
            return (j + 2, TokenNormal, interpolated, 0, true);
        }

        var rawContentStart = j + q;
        var (end2, terminated2) = ScanRawStringBody(line, i, rawContentStart, q, interpolated, output);
        return (end2, TokenRawString, interpolated, q, terminated2);
    }

    /// <summary>Regular (non-verbatim, non-raw) string body: backslash-escapes, terminated by an
    /// unescaped <c>"</c>. Cannot legally span a raw newline in C#, so reaching end-of-line without a
    /// closing quote is reported as unterminated purely so the caller can stop styling — no
    /// continuation state is carried for it.</summary>
    private (int End, bool Terminated) ScanRegularStringBody(ReadOnlySpan<char> line, int spanStart, int contentStart, bool interpolated, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = contentStart;
        var segStart = spanStart;
        while (i < n)
        {
            var c = line[i];
            if (c == '\\')
            {
                i++;
                if (i < n) i = SkipEscapeBody(line, i);
                continue;
            }
            if (c == '"')
            {
                i++;
                Emit(output, segStart, i - segStart, StringStyle);
                return (i, true);
            }
            if (interpolated && c == '{')
            {
                if (i + 1 < n && line[i + 1] == '{') { i += 2; continue; }
                Emit(output, segStart, i - segStart, StringStyle);
                i = ScanInterpolationHole(line, i + 1, output);
                segStart = i;
                continue;
            }
            if (interpolated && c == '}')
            {
                if (i + 1 < n && line[i + 1] == '}') { i += 2; continue; }
                i++;
                continue;
            }
            i++;
        }
        Emit(output, segStart, i - segStart, StringStyle);
        return (i, false);
    }

    /// <summary>Verbatim string body (<c>@"..."</c>): no backslash escapes (backslash is a literal
    /// character); <c>""</c> is an escaped quote. Legally spans raw newlines, so an unterminated line
    /// carries <see cref="TokenVerbatimString"/> forward.</summary>
    private (int End, bool Terminated) ScanVerbatimStringBody(ReadOnlySpan<char> line, int spanStart, int contentStart, bool interpolated, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = contentStart;
        var segStart = spanStart;
        while (i < n)
        {
            var c = line[i];
            if (c == '"')
            {
                if (i + 1 < n && line[i + 1] == '"') { i += 2; continue; }
                i++;
                Emit(output, segStart, i - segStart, StringStyle);
                return (i, true);
            }
            if (interpolated && c == '{')
            {
                if (i + 1 < n && line[i + 1] == '{') { i += 2; continue; }
                Emit(output, segStart, i - segStart, StringStyle);
                i = ScanInterpolationHole(line, i + 1, output);
                segStart = i;
                continue;
            }
            if (interpolated && c == '}')
            {
                if (i + 1 < n && line[i + 1] == '}') { i += 2; continue; }
                i++;
                continue;
            }
            i++;
        }
        Emit(output, segStart, i - segStart, StringStyle);
        return (i, false);
    }

    /// <summary>Raw string body (<c>"""..."""</c> or longer): content is completely literal — no escape
    /// mechanism at all, not even doubled quotes — until a run of AT LEAST <paramref name="quoteCount"/>
    /// consecutive quote characters is found, which is consumed (exactly <paramref name="quoteCount"/>
    /// of it) as the closing delimiter. Legally spans raw newlines, so an unterminated line carries
    /// <see cref="TokenRawString"/> (with the exact opening quote count) forward.</summary>
    private (int End, bool Terminated) ScanRawStringBody(ReadOnlySpan<char> line, int spanStart, int contentStart, int quoteCount, bool interpolated, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = contentStart;
        var segStart = spanStart;
        while (i < n)
        {
            var c = line[i];
            if (c == '"')
            {
                var j = i;
                while (j < n && line[j] == '"') j++;
                var runLength = j - i;
                if (runLength >= quoteCount)
                {
                    var closeEnd = i + quoteCount;
                    Emit(output, segStart, closeEnd - segStart, StringStyle);
                    return (closeEnd, true);
                }
                i = j;
                continue;
            }
            if (interpolated && c == '{')
            {
                if (i + 1 < n && line[i + 1] == '{') { i += 2; continue; }
                Emit(output, segStart, i - segStart, StringStyle);
                i = ScanInterpolationHole(line, i + 1, output);
                segStart = i;
                continue;
            }
            if (interpolated && c == '}')
            {
                if (i + 1 < n && line[i + 1] == '}') { i += 2; continue; }
                i++;
                continue;
            }
            i++;
        }
        Emit(output, segStart, i - segStart, StringStyle);
        return (i, false);
    }

    /// <summary>Scans an interpolation hole's expression, starting right after its opening <c>{</c>
    /// (implicit depth 1). Tracks brace depth so nested code (object/collection initializers, nested
    /// lambdas) doesn't close the hole early, and hands any quote/<c>@</c>/<c>$</c> it meets to the
    /// string-prefix scanner recursively so a fully nested string literal — including one with its own
    /// interpolation holes — is skipped as a unit rather than having its braces counted against this
    /// hole's depth. Returns the index just past the matching <c>}</c>, or <c>line.Length</c> if the
    /// hole never closes on this line (documented scope limit: not tracked into the next line).</summary>
    private int ScanInterpolationHole(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = start;
        var holeStart = start;
        var depth = 1;
        while (i < n && depth > 0)
        {
            var c = line[i];
            if (c == '"' || c == '\'' || c == '@' || c == '$')
            {
                if (c == '\'')
                {
                    Emit(output, holeStart, i - holeStart, InterpolationStyle);
                    i = ScanCharLiteral(line, i, output);
                    holeStart = i;
                    continue;
                }
                var (end, _, _, _, _) = ScanStringPrefixed(line, i, output);
                if (end > i)
                {
                    Emit(output, holeStart, i - holeStart, InterpolationStyle);
                    i = end;
                    holeStart = i;
                    continue;
                }
                i++;
                continue;
            }
            if (c == '{') { depth++; i++; continue; }
            if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    Emit(output, holeStart, i - holeStart, InterpolationStyle);
                    return i + 1;
                }
                i++;
                continue;
            }
            i++;
        }
        Emit(output, holeStart, i - holeStart, InterpolationStyle);
        return i;
    }

    /// <summary>Char literal: <c>'x'</c>, <c>'\n'</c>, <c>'\uXXXX'</c>, etc. Always single-line and
    /// always advances past at least the opening quote, so malformed input (missing closing quote,
    /// empty <c>''</c>) can never stall the caller's loop.</summary>
    private int ScanCharLiteral(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = start + 1;
        if (i >= n)
        {
            Emit(output, start, n - start, StringStyle);
            return n;
        }
        if (line[i] == '\\')
        {
            i++;
            if (i < n) i = SkipEscapeBody(line, i);
        }
        else
        {
            i++;
        }
        if (i < n && line[i] == '\'')
        {
            i++;
        }
        Emit(output, start, i - start, StringStyle);
        return i;
    }

    /// <summary>Consumes the body of a backslash escape whose backslash has already been consumed:
    /// <c>\u</c> takes up to 4 hex digits, <c>\U</c> up to 8, <c>\x</c> up to 4 (variable-length), and
    /// every other escape letter is a single literal character.</summary>
    private int SkipEscapeBody(ReadOnlySpan<char> line, int i)
    {
        var n = line.Length;
        var e = line[i];
        if (e == 'u' || e == 'x')
        {
            i++;
            var k = 0;
            while (i < n && k < 4 && IsHexDigit(line[i])) { i++; k++; }
            return i;
        }
        if (e == 'U')
        {
            i++;
            var k = 0;
            while (i < n && k < 8 && IsHexDigit(line[i])) { i++; k++; }
            return i;
        }
        return i + 1;
    }

    /// <summary>Scans a verbatim-escaped identifier (<c>@if</c>, <c>@class</c>): never keyword-colored
    /// since <c>@</c> is precisely the escape that turns a reserved word back into a plain identifier.
    /// <paramref name="atStart"/> (the <c>@</c> itself) anchors the emitted span; <paramref name="wordStart"/>
    /// is where the identifier's own characters begin.</summary>
    private int ScanVerbatimIdentifier(ReadOnlySpan<char> line, int atStart, int wordStart, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = wordStart;
        while (i < n && (line[i] == '_' || char.IsLetterOrDigit(line[i]))) i++;
        if (i > wordStart && char.IsUpper(line[wordStart])) Emit(output, atStart, i - atStart, TypeStyle);
        return i;
    }

    /// <summary>Scans an identifier and classifies it: reserved/contextual keyword, or (heuristically)
    /// a type when it starts with an uppercase letter (PascalCase convention); anything else is left
    /// unstyled (default foreground), matching ordinary local/parameter naming.</summary>
    private int ScanIdentifierOrKeyword(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = start;
        while (i < n && (line[i] == '_' || char.IsLetterOrDigit(line[i]))) i++;
        var word = line[start..i];
        if (Keywords.Contains(word.ToString()))
        {
            Emit(output, start, i - start, KeywordStyle);
        }
        else if (word.Length > 0 && char.IsUpper(word[0]))
        {
            Emit(output, start, i - start, TypeStyle);
        }
        return i;
    }

    /// <summary>Scans a numeric literal: decimal (with optional <c>.</c> fraction, <c>e</c>/<c>E</c>
    /// exponent), <c>0x</c>/<c>0X</c> hex, or <c>0b</c>/<c>0B</c> binary, all allowing <c>_</c> digit
    /// separators, followed by an optional run of type-suffix letters (<c>u U l L f F d D m M</c>).</summary>
    private int ScanNumber(ReadOnlySpan<char> line, int start, IBufferWriter<HighlightSpan> output)
    {
        var n = line.Length;
        var i = start;
        if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'x' || line[i + 1] == 'X'))
        {
            i += 2;
            while (i < n && (IsHexDigit(line[i]) || line[i] == '_')) i++;
        }
        else if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'b' || line[i + 1] == 'B'))
        {
            i += 2;
            while (i < n && (line[i] == '0' || line[i] == '1' || line[i] == '_')) i++;
        }
        else
        {
            while (i < n && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            if (i + 1 < n && line[i] == '.' && char.IsAsciiDigit(line[i + 1]))
            {
                i++;
                while (i < n && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            }
            if (i < n && (line[i] == 'e' || line[i] == 'E'))
            {
                var k = i + 1;
                if (k < n && (line[k] == '+' || line[k] == '-')) k++;
                if (k < n && char.IsAsciiDigit(line[k]))
                {
                    i = k;
                    while (i < n && char.IsAsciiDigit(line[i])) i++;
                }
            }
        }
        while (i < n && "uUlLfFdDmM".IndexOf(line[i]) >= 0) i++;
        Emit(output, start, i - start, NumberStyle);
        return i;
    }

    private bool IsHexDigit(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private int FindBlockCommentEnd(ReadOnlySpan<char> line, int from)
    {
        if (from >= line.Length) return -1;
        var idx = line[from..].IndexOf("*/", StringComparison.Ordinal);
        return idx < 0 ? -1 : from + idx + 2;
    }

    private string EncodeRawPayload(int quoteCount, bool interpolated) => quoteCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + (interpolated ? "i" : "n");

    private (int QuoteCount, bool Interpolated) ParseRawPayload(string? payload)
    {
        if (string.IsNullOrEmpty(payload)) return (3, false);
        var interpolated = payload[^1] == 'i';
        return int.TryParse(payload[..^1], out var q) && q >= 3 ? (q, interpolated) : (3, interpolated);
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
