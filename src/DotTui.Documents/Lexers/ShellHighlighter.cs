// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Incremental, hand-rolled lexical highlighter for POSIX shell / bash. Classifies comments,
/// keywords/builtins, single- and double-quoted strings (with <c>\</c>-escapes and <c>$VAR</c>/<c>${VAR}</c>/
/// <c>$(...)</c>/backtick expansions inside double quotes), bare variable expansion, command substitution,
/// and numeric literals. Heredocs (<c>&lt;&lt;EOF</c>, <c>&lt;&lt;-EOF</c>, <c>&lt;&lt;'EOF'</c>) are the one
/// inherently multi-line construct: opening a heredoc on a line carries <see cref="SyntaxState"/> forward
/// (Token = <see cref="InHeredoc"/>, Payload = strip-tabs flag + quoted flag + the exact terminator text) so
/// every following line is rendered as plain heredoc body - never re-interpreted as shell syntax - until a
/// line consisting of exactly the terminator (tab-stripped for the <c>&lt;&lt;-</c> form) is seen. A quoted
/// heredoc delimiter (<c>&lt;&lt;'EOF'</c>/<c>&lt;&lt;"EOF"</c>/<c>&lt;&lt;\EOF</c>) disables expansion
/// highlighting inside the body, matching real shell semantics. Only the first heredoc redirect on a given
/// line is tracked (stacked heredocs, e.g. <c>cmd &lt;&lt;A &lt;&lt;B</c>, are not modeled). Never throws:
/// malformed/truncated input yields fewer/no spans for the offending fragment.</summary>
public sealed class ShellHighlighter : ISyntaxHighlighter
{
    // SyntaxState.Token: 0 = normal top-level shell context. 1 = inside an open heredoc body.
    private const int Normal = 0;
    private const int InHeredoc = 1;

    private readonly Style KeywordStyle;
    private readonly Style StringStyle;
    private readonly Style EscapeStyle;
    private readonly Style CommentStyle;
    private readonly Style VariableStyle;
    private readonly Style SubstitutionStyle;
    private readonly Style NumberStyle;
    private readonly Style HeredocMarkerStyle;
    private readonly Style HeredocBodyStyle;

    /// <summary>Creates the highlighter, resolving each token kind's style from <paramref name="theme"/> once.</summary>
    /// <param name="theme">The theme supplying the <c>Syntax*</c> token styles; <see cref="Theme.Dark"/> when omitted.</param>
    public ShellHighlighter(Theme? theme = null)
    {
        KeywordStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxKeyword, TextDecorations.Bold);
        StringStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
        EscapeStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxConstant, TextDecorations.Bold);
        CommentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
        VariableStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxVariable);
        SubstitutionStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxFunction);
        NumberStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxNumber);
        HeredocMarkerStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString, TextDecorations.Underline);
        HeredocBodyStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxString);
    }

    private static readonly string[] Keywords =
    [
        "if", "then", "else", "elif", "fi", "for", "while", "do", "done", "case", "esac",
        "function", "in", "return", "exit", "local", "export", "readonly", "set", "unset",
    ];

    /// <summary>Highlights one line and returns the <see cref="SyntaxState"/> that must be passed back
    /// in as <paramref name="previous"/> for the next line.</summary>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var spans = new List<HighlightSpan>();
        var next = default(SyntaxState);
        try
        {
            if (previous.Token == InHeredoc && TryDecodeHeredoc(previous.Payload, out var stripTabs, out var quoted, out var terminator) && terminator.Length > 0)
                next = HighlightHeredocLine(line, stripTabs, quoted, terminator, spans);
            else
                next = HighlightNormalLine(line, spans);
        }
        catch
        {
            spans.Clear();
            next = default;
        }

        foreach (var span in spans)
        {
            var start = Math.Max(0, span.Start);
            var end = Math.Min(line.Length, span.Start + span.Length);
            if (end <= start) continue;
            var w = output.GetSpan(1);
            w[0] = new HighlightSpan(start, end - start, span.Style);
            output.Advance(1);
        }
        return next;
    }

    private SyntaxState HighlightNormalLine(ReadOnlySpan<char> line, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        PendingHeredoc? pending = null;
        while (i < n)
        {
            var c = line[i];
            if (c is ' ' or '\t') { i++; continue; }
            if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                Emit(spans, i, n - i, CommentStyle);
                break;
            }
            if (c == '\'') { i = HighlightSingleQuoted(line, i, spans); continue; }
            if (c == '"') { i = HighlightDoubleQuoted(line, i, spans); continue; }
            if (c == '`') { i = HighlightBacktick(line, i, spans); continue; }
            if (c == '$') { i = HighlightDollar(line, i, spans); continue; }
            if (c == '<' && i + 1 < n && line[i + 1] == '<' && pending is null)
            {
                if (i + 2 < n && line[i + 2] == '<') { i += 3; continue; } // here-string '<<<', not a heredoc
                i = ParseHeredocOperator(line, i, spans, out pending);
                continue;
            }
            if (char.IsLetterOrDigit(c) || c == '_') { i = HighlightWordToken(line, i, spans); continue; }
            i++;
        }
        return pending is { } p ? new SyntaxState(InHeredoc, EncodeHeredoc(p)) : default;
    }

    private SyntaxState HighlightHeredocLine(ReadOnlySpan<char> line, bool stripTabs, bool quoted, string terminator, List<HighlightSpan> spans)
    {
        var compare = line;
        if (stripTabs)
        {
            var t = 0;
            while (t < compare.Length && compare[t] == '\t') t++;
            compare = compare[t..];
        }
        if (compare.SequenceEqual(terminator))
        {
            Emit(spans, 0, line.Length, HeredocMarkerStyle);
            return default;
        }
        if (quoted) Emit(spans, 0, line.Length, HeredocBodyStyle);
        else HighlightHeredocExpansions(line, spans);
        return new SyntaxState(InHeredoc, EncodeHeredoc(new PendingHeredoc(stripTabs, quoted, terminator)));
    }

    private void HighlightHeredocExpansions(ReadOnlySpan<char> line, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        var literalStart = 0;
        while (i < n)
        {
            var c = line[i];
            if (c == '$')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, HeredocBodyStyle);
                var next = HighlightDollar(line, i, spans);
                if (next == i + 1) Emit(spans, i, 1, HeredocBodyStyle);
                i = next;
                literalStart = i;
                continue;
            }
            if (c == '`')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, HeredocBodyStyle);
                i = HighlightBacktick(line, i, spans);
                literalStart = i;
                continue;
            }
            if (c == '\\' && i + 1 < n && line[i + 1] is '$' or '`' or '\\')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, HeredocBodyStyle);
                Emit(spans, i, 2, EscapeStyle);
                i += 2;
                literalStart = i;
                continue;
            }
            i++;
        }
        if (n > literalStart) Emit(spans, literalStart, n - literalStart, HeredocBodyStyle);
    }

    /// <summary>Parses a heredoc redirect operator (<c>&lt;&lt;</c>, optionally <c>&lt;&lt;-</c>) starting at
    /// <paramref name="start"/> plus its delimiter word, emitting a marker span and producing
    /// <paramref name="pending"/> describing the heredoc to open (null if no delimiter follows).</summary>
    private int ParseHeredocOperator(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans, out PendingHeredoc? pending)
    {
        var n = line.Length;
        var i = start + 2;
        var strip = false;
        if (i < n && line[i] == '-') { strip = true; i++; }
        while (i < n && (line[i] == ' ' || line[i] == '\t')) i++;
        if (i >= n) { pending = null; Emit(spans, start, i - start, HeredocMarkerStyle); return i; }

        if (line[i] is '\'' or '"')
        {
            var q = line[i];
            var j = i + 1;
            while (j < n && line[j] != q) j++;
            var terminator = line[(i + 1)..Math.Min(j, n)].ToString();
            var end = j < n ? j + 1 : n;
            Emit(spans, start, end - start, HeredocMarkerStyle);
            pending = terminator.Length > 0 ? new PendingHeredoc(strip, true, terminator) : null;
            return end;
        }

        var k = i;
        var sawBackslash = false;
        Span<char> scratch = stackalloc char[Math.Min(n - i, 256)];
        var written = 0;
        while (k < n && !char.IsWhiteSpace(line[k]) && line[k] is not ('<' or '>' or '|' or '&' or ';'))
        {
            if (line[k] == '\\' && k + 1 < n)
            {
                sawBackslash = true;
                if (written < scratch.Length) scratch[written++] = line[k + 1];
                k += 2;
                continue;
            }
            if (written < scratch.Length) scratch[written++] = line[k];
            k++;
        }
        Emit(spans, start, k - start, HeredocMarkerStyle);
        var word = scratch[..written].ToString();
        pending = word.Length > 0 ? new PendingHeredoc(strip, sawBackslash, word) : null;
        return k;
    }

    /// <summary>Highlights a fully literal <c>'...'</c> string: no escapes, no expansions.</summary>
    private int HighlightSingleQuoted(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = start + 1;
        while (i < n && line[i] != '\'') i++;
        var end = i < n ? i + 1 : n;
        Emit(spans, start, end - start, StringStyle);
        return end;
    }

    /// <summary>Highlights a <c>"..."</c> string: literal runs get <see cref="StringStyle"/>, <c>\</c>-escapes
    /// get <see cref="EscapeStyle"/>, and <c>$VAR</c>/<c>${VAR}</c>/<c>$(...)</c>/backtick expansions get their
    /// own distinct styles via <see cref="HighlightDollar"/>/<see cref="HighlightBacktick"/>.</summary>
    private int HighlightDoubleQuoted(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = start + 1;
        var literalStart = i;
        while (i < n)
        {
            var c = line[i];
            if (c == '"')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, StringStyle);
                return i + 1;
            }
            if (c == '\\')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, StringStyle);
                var len = i + 1 < n ? 2 : 1;
                Emit(spans, i, len, EscapeStyle);
                i += len;
                literalStart = i;
                continue;
            }
            if (c == '$')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, StringStyle);
                var next = HighlightDollar(line, i, spans);
                if (next == i + 1) Emit(spans, i, 1, StringStyle);
                i = next;
                literalStart = i;
                continue;
            }
            if (c == '`')
            {
                if (i > literalStart) Emit(spans, literalStart, i - literalStart, StringStyle);
                i = HighlightBacktick(line, i, spans);
                literalStart = i;
                continue;
            }
            i++;
        }
        if (n > literalStart) Emit(spans, literalStart, n - literalStart, StringStyle);
        return n;
    }

    /// <summary>Highlights a legacy backtick command substitution, terminated by an unescaped backtick.</summary>
    private int HighlightBacktick(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = start + 1;
        while (i < n && line[i] != '`')
        {
            if (line[i] == '\\' && i + 1 < n) i++;
            i++;
        }
        var end = i < n ? i + 1 : n;
        Emit(spans, start, end - start, SubstitutionStyle);
        return end;
    }

    /// <summary>Highlights a <c>$</c> construct: <c>${VAR}</c>/<c>$VAR</c>/positional (<c>$1</c>..<c>$9</c>)/
    /// special (<c>$@ $# $? $$ $! $- $*</c>) parameters get <see cref="VariableStyle"/>; <c>$(...)</c> command
    /// substitution gets <see cref="SubstitutionStyle"/>. Returns <paramref name="start"/> + 1 (just past the
    /// bare '$') when nothing recognizable follows, so callers can still advance without an infinite loop.</summary>
    private int HighlightDollar(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = start + 1;
        if (i >= n) return i;
        var c = line[i];
        if (c == '(')
        {
            var close = FindMatchingParen(line, i);
            var end = close < 0 ? n : close + 1;
            Emit(spans, start, end - start, SubstitutionStyle);
            return end;
        }
        if (c == '{')
        {
            var close = FindMatchingBrace(line, i);
            var end = close < 0 ? n : close + 1;
            Emit(spans, start, end - start, VariableStyle);
            return end;
        }
        if (char.IsDigit(c))
        {
            Emit(spans, start, 2, VariableStyle);
            return i + 1;
        }
        if (c is '@' or '#' or '?' or '$' or '!' or '-' or '*')
        {
            Emit(spans, start, 2, VariableStyle);
            return i + 1;
        }
        if (char.IsLetter(c) || c == '_')
        {
            var j = i;
            while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
            Emit(spans, start, j - start, VariableStyle);
            return j;
        }
        return i;
    }

    /// <summary>Finds the index of the '(' matching the one at <paramref name="openIndex"/>, skipping over
    /// quoted content (parens inside quotes never count) and supporting nesting (e.g. arithmetic
    /// <c>$((...))</c> or nested command substitution). Returns -1 if unterminated by end of line.</summary>
    private int FindMatchingParen(ReadOnlySpan<char> line, int openIndex)
    {
        var n = line.Length;
        var depth = 0;
        for (var k = openIndex; k < n; k++)
        {
            var c = line[k];
            if (c == '\'') { k++; while (k < n && line[k] != '\'') k++; continue; }
            if (c == '"') { k++; while (k < n && line[k] != '"') { if (line[k] == '\\' && k + 1 < n) k++; k++; } continue; }
            if (c == '(') depth++;
            else if (c == ')') { depth--; if (depth == 0) return k; }
        }
        return -1;
    }

    /// <summary>Same as <see cref="FindMatchingParen"/> but for <c>{</c>/<c>}</c> (parameter expansion).</summary>
    private int FindMatchingBrace(ReadOnlySpan<char> line, int openIndex)
    {
        var n = line.Length;
        var depth = 0;
        for (var k = openIndex; k < n; k++)
        {
            var c = line[k];
            if (c == '\'') { k++; while (k < n && line[k] != '\'') k++; continue; }
            if (c == '"') { k++; while (k < n && line[k] != '"') { if (line[k] == '\\' && k + 1 < n) k++; k++; } continue; }
            if (c == '{') depth++;
            else if (c == '}') { depth--; if (depth == 0) return k; }
        }
        return -1;
    }

    /// <summary>Highlights one identifier/number word: an all-digit run gets <see cref="NumberStyle"/>, an
    /// exact keyword/builtin match gets <see cref="KeywordStyle"/>, anything else gets no span.</summary>
    private int HighlightWordToken(ReadOnlySpan<char> line, int start, List<HighlightSpan> spans)
    {
        var n = line.Length;
        var i = start;
        while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
        var word = line[start..i];
        if (IsAllDigits(word)) Emit(spans, start, i - start, NumberStyle);
        else if (IsKeyword(word)) Emit(spans, start, i - start, KeywordStyle);
        return i;
    }

    private bool IsAllDigits(ReadOnlySpan<char> word)
    {
        if (word.Length == 0) return false;
        foreach (var c in word) if (!char.IsDigit(c)) return false;
        return true;
    }

    private bool IsKeyword(ReadOnlySpan<char> word)
    {
        foreach (var k in Keywords) if (word.SequenceEqual(k)) return true;
        return false;
    }

    private void Emit(List<HighlightSpan> spans, int start, int length, Style style)
    {
        if (length <= 0) return;
        spans.Add(new HighlightSpan(start, length, style));
    }

    /// <summary>Payload encoding for an open heredoc: <c>[0]</c> = strip-leading-tabs flag (<c>&lt;&lt;-</c>),
    /// <c>[1]</c> = quoted-delimiter flag (disables expansion highlighting in the body), <c>[2..]</c> = the
    /// exact terminator text.</summary>
    private string EncodeHeredoc(PendingHeredoc p) => (p.StripTabs ? '1' : '0').ToString() + (p.Quoted ? '1' : '0') + p.Terminator;

    private bool TryDecodeHeredoc(string? payload, out bool stripTabs, out bool quoted, out string terminator)
    {
        if (payload is { Length: >= 2 })
        {
            stripTabs = payload[0] == '1';
            quoted = payload[1] == '1';
            terminator = payload[2..];
            return true;
        }
        stripTabs = false;
        quoted = false;
        terminator = "";
        return false;
    }

    private readonly record struct PendingHeredoc(bool StripTabs, bool Quoted, string Terminator);
}
