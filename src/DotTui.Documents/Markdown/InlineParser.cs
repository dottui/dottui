// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DotTui.Documents;

/// <summary>CommonMark inline parser: tokenizes text into code spans/autolinks/raw HTML/breaks/delimiter
/// runs/brackets in one left-to-right pass (backslash escapes and entity/numeric references are resolved
/// during this pass, since they take priority over every other construct), resolves links/images via a
/// bracket stack (deactivating earlier link openers once a link is created, per "links may not contain
/// other links"), then runs the spec's delimiter-stack algorithm for emphasis/strong/GFM strikethrough.
///
/// Tokens live in a fixed-size array for the whole parse; matched ranges are never physically removed or
/// reindexed (which would invalidate every other stored index) - instead a doubly linked list
/// (<c>next</c>/<c>prev</c>) tracks which token slots are still "active", and resolving a construct
/// unlinks its interior tokens while overwriting one stable anchor slot with the resolved node.</summary>
internal static class InlineParser
{
    private abstract class Tok { public int Start, End; }
    private sealed class TextTok(string text) : Tok { public string Text = text; }
    private sealed class CodeSpanTok(string code) : Tok { public string Code = code; }
    private sealed class RawHtmlTok(string html) : Tok { public string Html = html; }
    private sealed class AutolinkTok(string dest, bool email) : Tok { public string Dest = dest; public bool Email = email; }
    private sealed class BreakTok(bool hard) : Tok { public bool Hard = hard; }
    private sealed class DelimTok : Tok { public char Ch; public int Count; public bool CanOpen; public bool CanClose; }
    private sealed class BracketTok : Tok { public bool IsImage; public bool Active = true; }
    private sealed class CloseBracketTok : Tok;
    private sealed class ResolvedTok(MarkdownInline node) : Tok { public MarkdownInline Node = node; }

    // atEnd: true when `text` ends at the end of the whole input, so a custom inline construct left unterminated by the end
    // of the text may still be growing.
    public static IReadOnlyList<MarkdownInline> Parse(string text, IReadOnlyDictionary<string, LinkReference> refs, MarkdownParseOptions options, bool atEnd = false)
    {
        var tokens = Tokenize(text, options, atEnd);
        if (tokens.Count == 0) return [];
        var n = tokens.Count;
        var next = new int[n]; var prev = new int[n];
        for (var i = 0; i < n; i++) { next[i] = i + 1 < n ? i + 1 : -1; prev[i] = i - 1; }
        ResolveLinksAndImages(tokens, next, prev, text, refs, options, 0, n);
        ProcessEmphasis(tokens, next, prev, 0, n);
        return Flatten(tokens, next, 0, n);
    }

    /// <summary>Backslash-unescapes and decodes HTML entities/numeric references, used for non-inline
    /// contexts (fence info strings, link destinations/titles extracted by the block parser).</summary>
    public static string UnescapeAndDecode(string s)
    {
        var sb = new StringBuilder(s.Length);
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == '\\' && i + 1 < s.Length && IsAsciiPunctuation(s[i + 1])) { sb.Append(s[i + 1]); i += 2; continue; }
            if (s[i] == '&') { var (consumed, decoded) = TryEntity(s, i); if (consumed > 0) { sb.Append(decoded); i += consumed; continue; } }
            sb.Append(s[i]); i++;
        }
        return sb.ToString();
    }

    private static bool IsAsciiPunctuation(char c) => (c >= '!' && c <= '/') || (c >= ':' && c <= '@') || (c >= '[' && c <= '`') || (c >= '{' && c <= '~');
    private static bool IsUnicodeWhitespace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
    private static bool IsUnicodePunctuation(char c) => IsAsciiPunctuation(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    // ---- Tokenize ---------------------------------------------------------------------------------

    private static List<Tok> Tokenize(string text, MarkdownParseOptions options, bool atEnd)
    {
        var tokens = new List<Tok>();
        var sb = new StringBuilder();
        var sbStart = 0;
        void Flush(int end) { if (sb.Length > 0) { tokens.Add(new TextTok(sb.ToString()) { Start = sbStart, End = end }); sb.Clear(); } }

        var i = 0; var n = text.Length;
        while (i < n)
        {
            var c = text[i];
            if (sb.Length == 0) sbStart = i;

            if (c == '\\' && i + 1 < n && text[i + 1] == '\n') { Flush(i); tokens.Add(new BreakTok(true) { Start = i, End = i + 2 }); i += 2; while (i < n && text[i] == ' ') i++; continue; }
            if (c == '\\' && i + 1 < n && IsAsciiPunctuation(text[i + 1])) { if (options.PreserveBackslashEscapes) sb.Append('\\'); sb.Append(text[i + 1]); i += 2; continue; }
            if (c == '\\') { sb.Append(c); i++; continue; }

            if (c == '\n')
            {
                var trail = 0; while (sb.Length - trail > 0 && sb[sb.Length - 1 - trail] == ' ') trail++;
                var hard = trail >= 2;
                if (hard) sb.Length -= trail;
                Flush(i);
                tokens.Add(new BreakTok(hard) { Start = i, End = i + 1 });
                i++;
                while (i < n && text[i] == ' ') i++;
                continue;
            }

            if (c == '`')
            {
                var runStart = i; while (i < n && text[i] == '`') i++;
                var fenceLen = i - runStart;
                var closeIdx = FindBacktickRun(text, i, fenceLen);
                if (closeIdx < 0) { sb.Append(text, runStart, fenceLen); continue; }
                Flush(runStart);
                var content = NormalizeCodeSpanContent(text[i..closeIdx]);
                tokens.Add(new CodeSpanTok(content) { Start = runStart, End = closeIdx + fenceLen });
                i = closeIdx + fenceLen;
                continue;
            }

            if (options.InlineExtensions is { Count: > 0 } extensions)
            {
                var accepted = false;
                foreach (var extension in extensions)
                {
                    if (extension.Trigger != c || !extension.TryParse(text.AsSpan(i), atEnd, out var consumed, out var custom) || consumed < 1 || consumed > n - i) continue;
                    Flush(i);
                    tokens.Add(new ResolvedTok(custom) { Start = i, End = i + consumed });
                    i += consumed;
                    accepted = true;
                    break;
                }
                if (accepted) continue;
            }

            if (c == '<')
            {
                var (consumed, tok) = TryAutolinkOrRawHtml(text, i);
                if (tok is not null) { Flush(i); tok.Start = i; tok.End = i + consumed; tokens.Add(tok); i += consumed; continue; }
                sb.Append(c); i++; continue;
            }

            if (c == '&')
            {
                var (consumed, decoded) = TryEntity(text, i);
                if (consumed > 0) { sb.Append(decoded); i += consumed; continue; }
                sb.Append(c); i++; continue;
            }

            if (c is '*' or '_')
            {
                var runStart = i; while (i < n && text[i] == c) i++;
                Flush(runStart);
                var count = i - runStart;
                var before = runStart > 0 ? text[runStart - 1] : '\0';
                var after = i < n ? text[i] : '\0';
                var (canOpen, canClose) = ClassifyDelimiter(c, before, after);
                tokens.Add(new DelimTok { Ch = c, Count = count, CanOpen = canOpen, CanClose = canClose, Start = runStart, End = i });
                continue;
            }

            if (options.Gfm && c == '~' && i + 1 < n && text[i + 1] == '~')
            {
                if (options.StrictStrikethrough)
                {
                    // Only a run of exactly two tildes delimits; any other run is literal text.
                    var runStart = i; while (i < n && text[i] == '~') i++;
                    if (i - runStart != 2) { sb.Append('~', i - runStart); continue; }
                    Flush(runStart);
                    var afterWhitespace = i >= n || IsUnicodeWhitespace(text[i]);
                    var beforeWhitespace = runStart == 0 || IsUnicodeWhitespace(text[runStart - 1]);
                    tokens.Add(new DelimTok { Ch = '~', Count = 2, CanOpen = !afterWhitespace, CanClose = !beforeWhitespace, Start = runStart, End = i });
                    continue;
                }
                Flush(i);
                var before = i > 0 ? text[i - 1] : '\0';
                var after = i + 2 < n ? text[i + 2] : '\0';
                var (canOpen, canClose) = ClassifyDelimiter('~', before, after);
                tokens.Add(new DelimTok { Ch = '~', Count = 2, CanOpen = canOpen, CanClose = canClose, Start = i, End = i + 2 });
                i += 2; continue;
            }

            if (c == '[') { Flush(i); tokens.Add(new BracketTok { IsImage = false, Start = i, End = i + 1 }); i++; continue; }
            if (c == '!' && i + 1 < n && text[i + 1] == '[') { Flush(i); tokens.Add(new BracketTok { IsImage = true, Start = i, End = i + 2 }); i += 2; continue; }
            if (c == ']') { Flush(i); tokens.Add(new CloseBracketTok { Start = i, End = i + 1 }); i++; continue; }

            if (options.BareAutolinks && char.IsAsciiLetterOrDigit(c))
            {
                var (consumed, tok) = TryBareAutolink(text, i);
                if (tok is not null) { Flush(i); tok.Start = i; tok.End = i + consumed; tokens.Add(tok); i += consumed; continue; }
            }

            sb.Append(c); i++;
        }
        Flush(n);
        return tokens;
    }

    private static int FindBacktickRun(string text, int from, int length)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] != '`') { i++; continue; }
            var start = i; while (i < text.Length && text[i] == '`') i++;
            if (i - start == length) return start;
        }
        return -1;
    }

    private static string NormalizeCodeSpanContent(string content)
    {
        var oneLine = content.Replace('\n', ' ');
        if (oneLine.Length >= 2 && oneLine[0] == ' ' && oneLine[^1] == ' ' && oneLine.Trim(' ').Length > 0) return oneLine[1..^1];
        return oneLine;
    }

    private static (bool CanOpen, bool CanClose) ClassifyDelimiter(char ch, char before, char after)
    {
        var beforeWs = before == '\0' || IsUnicodeWhitespace(before);
        var afterWs = after == '\0' || IsUnicodeWhitespace(after);
        var beforePunct = !beforeWs && IsUnicodePunctuation(before);
        var afterPunct = !afterWs && IsUnicodePunctuation(after);
        var leftFlanking = !afterWs && (!afterPunct || beforeWs || beforePunct);
        var rightFlanking = !beforeWs && (!beforePunct || afterWs || afterPunct);
        if (ch == '_')
        {
            var canOpen = leftFlanking && (!rightFlanking || beforePunct);
            var canClose = rightFlanking && (!leftFlanking || afterPunct);
            return (canOpen, canClose);
        }
        return (leftFlanking, rightFlanking);
    }

    private static readonly Regex BareUrl = new(@"\Ghttps?://[^\s<]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareEmail = new(@"\G[A-Za-z0-9._+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+", RegexOptions.Compiled);
    private static readonly Regex TrailingEntity = new(@"&[A-Za-z0-9]+;$", RegexOptions.Compiled);

    /// <summary>GFM extended autolinks: an <c>http://</c> or <c>https://</c> URL, or an email address, that starts a word (after whitespace, <c>*</c>, <c>_</c>, <c>~</c>
    /// or <c>(</c>) and is not wrapped in angle brackets. Trailing punctuation, an unbalanced <c>)</c> and a trailing entity are not part of the link.</summary>
    private static (int Consumed, Tok? Token) TryBareAutolink(string text, int pos)
    {
        if (pos > 0 && !(IsUnicodeWhitespace(text[pos - 1]) || text[pos - 1] is '*' or '_' or '~' or '(')) return (0, null);
        var url = BareUrl.Match(text, pos);
        if (url.Success)
        {
            var end = TrimBareUrl(url.Value);
            return end > url.Value.IndexOf("://", StringComparison.Ordinal) + 3 ? (end, new AutolinkTok(url.Value[..end], false)) : (0, null);
        }
        var email = BareEmail.Match(text, pos);
        if (!email.Success) return (0, null);
        var emailEnd = email.Length;
        while (emailEnd > 0 && email.Value[emailEnd - 1] is '.' or '-' or '_') emailEnd--;
        return emailEnd > email.Value.IndexOf('@') + 1 ? (emailEnd, new AutolinkTok(email.Value[..emailEnd], true)) : (0, null);
    }

    private static int TrimBareUrl(string url)
    {
        var end = url.Length;
        while (end > 0)
        {
            var ch = url[end - 1];
            if (ch is '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"') { end--; continue; }
            if (ch == ')')
            {
                var balance = 0;
                for (var k = 0; k < end; k++) balance += url[k] == '(' ? 1 : url[k] == ')' ? -1 : 0;
                if (balance >= 0) break;
                end--;
                continue;
            }
            if (ch == ';' && TrailingEntity.Match(url[..end]) is { Success: true } entity) { end = entity.Index; continue; }
            break;
        }
        return end;
    }

    private static readonly Regex NamedEntity = new(@"\G&([A-Za-z][A-Za-z0-9]{1,31});", RegexOptions.Compiled);
    private static readonly Regex NumericEntity = new(@"\G&#([0-9]{1,7});", RegexOptions.Compiled);
    private static readonly Regex HexEntity = new(@"\G&#[xX]([0-9A-Fa-f]{1,6});", RegexOptions.Compiled);

    private static (int Consumed, string Decoded) TryEntity(string text, int pos)
    {
        var hex = HexEntity.Match(text, pos);
        if (hex.Success && hex.Index == pos) { var cp = Convert.ToInt32(hex.Groups[1].Value, 16); return (hex.Length, CodepointToString(cp)); }
        var num = NumericEntity.Match(text, pos);
        if (num.Success && num.Index == pos) { var cp = int.Parse(num.Groups[1].Value); return (num.Length, CodepointToString(cp)); }
        var named = NamedEntity.Match(text, pos);
        if (named.Success && named.Index == pos)
        {
            var decoded = System.Net.WebUtility.HtmlDecode("&" + named.Groups[1].Value + ";");
            if (decoded.Length > 0 && decoded != "&" + named.Groups[1].Value + ";") return (named.Length, decoded);
        }
        return (0, "");
    }

    private static string CodepointToString(int cp)
    {
        if (cp == 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) return "\uFFFD";
        return char.ConvertFromUtf32(cp);
    }

    private static readonly Regex AbsoluteUri = new(@"\G<([A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*)>", RegexOptions.Compiled);
    private static readonly Regex EmailAutolink = new(@"\G<([A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+)>", RegexOptions.Compiled);
    private static readonly Regex HtmlTag = new(@"\G</?[A-Za-z][A-Za-z0-9-]*(?:[ \t\n]+[A-Za-z_:][A-Za-z0-9_.:-]*(?:[ \t\n]*=[ \t\n]*(?:[^\s""'=<>`]+|'[^']*'|""[^""]*""))?)*[ \t\n]*/?>|\G<!--(?:(?!-->).)*-->|\G<\?(?:(?!\?>).)*\?>|\G<![A-Za-z](?:(?!>).)*>|\G<!\[CDATA\[(?:(?!\]\]>).)*\]\]>", RegexOptions.Compiled | RegexOptions.Singleline);

    private static (int Consumed, Tok? Token) TryAutolinkOrRawHtml(string text, int pos)
    {
        var abs = AbsoluteUri.Match(text, pos);
        if (abs.Success && abs.Index == pos) return (abs.Length, new AutolinkTok(abs.Groups[1].Value, false));
        var email = EmailAutolink.Match(text, pos);
        if (email.Success && email.Index == pos) return (email.Length, new AutolinkTok(email.Groups[1].Value, true));
        var html = HtmlTag.Match(text, pos);
        if (html.Success && html.Index == pos) return (html.Length, new RawHtmlTok(html.Value));
        return (0, null);
    }

    // ---- Linked-list bookkeeping over the fixed token array ----------------------------------------

    private static void Unlink(int[] next, int[] prev, int i)
    {
        var p = prev[i]; var nx = next[i];
        if (p != -1) next[p] = nx;
        if (nx != -1) prev[nx] = p;
    }

    /// <summary>Unlinks every token strictly between <paramref name="from"/> (exclusive) and
    /// <paramref name="to"/> (exclusive) - i.e. the still-linked interior once a construct spanning
    /// [from, to] has been resolved into a single node anchored at <paramref name="from"/>.</summary>
    private static void UnlinkInterior(int[] next, int[] prev, int from, int to)
    {
        var k = next[from];
        while (k != to && k != -1) { var nk = next[k]; Unlink(next, prev, k); k = nk; }
    }

    // ---- Link/image bracket resolution -------------------------------------------------------------

    private static readonly Regex InlineLinkTail = new(
        @"\G\([ \t\n]*(?:<((?:[^<>\n\\]|\\.)*)>|((?:[^\s()\\]|\\.|\((?:[^()\\]|\\.|(?<D>\()|(?<-D>\)))*(?(D)(?!))\))*))(?:[ \t\n]+(?:""((?:[^""\\]|\\.)*)""|'((?:[^'\\]|\\.)*)'|\(((?:[^)\\]|\\.)*)\)))?[ \t\n]*\)",
        RegexOptions.Compiled);

    private static void ResolveLinksAndImages(List<Tok> tokens, int[] next, int[] prev, string sourceText, IReadOnlyDictionary<string, LinkReference> refs, MarkdownParseOptions options, int start, int end)
    {
        var brackets = new List<int>();
        for (var i = start; i != end && i != -1; i = next[i])
        {
            if (tokens[i] is BracketTok) { brackets.Add(i); continue; }
            if (tokens[i] is not CloseBracketTok closeTok) continue;

            var openIndex = -1;
            for (var b = brackets.Count - 1; b >= 0; b--)
                if (((BracketTok)tokens[brackets[b]]).Active) { openIndex = brackets[b]; break; }
            if (openIndex < 0) continue;
            var opener = (BracketTok)tokens[openIndex];

            var closeEnd = closeTok.End;
            var linkTextRaw = string.Concat(Walk(tokens, next, next[openIndex], i).Select(RawSlice));

            string? dest = null, title = null; var isValid = false;
            var lastConsumedToken = i; var tailEndCharOffset = -1;

            // The inline "(dest title)" tail is matched against the ORIGINAL source text (not
            // reconstructed token content): tokenizing already resolved backslash escapes and `<...>`
            // raw-HTML/autolinks eagerly, which would otherwise corrupt or fragment exactly the
            // characters this grammar needs to see raw (e.g. `\)` inside a destination, or `<foo>` that
            // only becomes a real autolink when it is NOT sitting inside a link destination).
            var tail = InlineLinkTail.Match(sourceText, closeEnd);
            if (tail.Success && tail.Index == closeEnd)
            {
                dest = tail.Groups[1].Success ? UnescapeAndDecode(tail.Groups[1].Value) : UnescapeAndDecode(tail.Groups[2].Value);
                title = tail.Groups[3].Success ? tail.Groups[3].Value : tail.Groups[4].Success ? tail.Groups[4].Value : tail.Groups[5].Success ? tail.Groups[5].Value : null;
                if (title is not null) title = UnescapeAndDecode(title);
                isValid = true; tailEndCharOffset = closeEnd + tail.Length;
            }

            var afterClose = next[i];
            if (!isValid && afterClose != -1 && tokens[afterClose] is BracketTok { IsImage: false })
            {
                var labelCloseIdx = -1;
                for (var k = next[afterClose]; k != -1; k = next[k])
                {
                    if (tokens[k] is CloseBracketTok) { labelCloseIdx = k; break; }
                    if (tokens[k] is BracketTok) break; // an unescaped nested '[' disqualifies this as a simple reference label
                }
                if (labelCloseIdx != -1)
                {
                    var labelRaw = string.Concat(Walk(tokens, next, next[afterClose], labelCloseIdx).Select(RawSlice));
                    var effectiveLabel = labelRaw.Length == 0 ? linkTextRaw : labelRaw;
                    if (refs.TryGetValue(CommonMarkParser.NormalizeLabel(UnescapeAndDecode(effectiveLabel)), out var reference))
                    { dest = reference.Destination; title = reference.Title; isValid = true; lastConsumedToken = labelCloseIdx; }
                }
            }

            if (!isValid && (afterClose == -1 || tokens[afterClose] is not BracketTok { IsImage: false }))
            {
                // Shortcut reference: no explicit second bracket at all - the link text itself is the label.
                if (refs.TryGetValue(CommonMarkParser.NormalizeLabel(UnescapeAndDecode(linkTextRaw)), out var reference))
                { dest = reference.Destination; title = reference.Title; isValid = true; }
            }

            if (dest is not null && CommonMarkParser.ExceedsUtf8Bytes(dest, options.MaxLinkTargetBytes)) throw new MarkdownLimitException($"Link target exceeds MaxLinkTargetBytes={options.MaxLinkTargetBytes}.");
            if (title is not null && CommonMarkParser.ExceedsUtf8Bytes(title, options.MaxLinkTargetBytes)) throw new MarkdownLimitException($"Link title exceeds MaxLinkTargetBytes={options.MaxLinkTargetBytes}.");
            if (!isValid) { opener.Active = false; brackets.Remove(openIndex); continue; }

            var childStart = next[openIndex];
            ProcessEmphasis(tokens, next, prev, childStart, i);
            var children = Flatten(tokens, next, childStart, i);
            MarkdownInline node = opener.IsImage
                ? new MarkdownImage(dest!, title, string.Concat(children.Select(PlainText)))
                : new MarkdownLink(dest!, title, children);

            var closeIndex = i;
            if (tailEndCharOffset >= 0)
            {
                UnlinkInterior(next, prev, openIndex, closeIndex);
                Unlink(next, prev, closeIndex);
                tokens[openIndex] = new ResolvedTok(node) { Start = opener.Start, End = closeEnd };
                ConsumeCharRange(tokens, next, prev, next[openIndex], tailEndCharOffset);
            }
            else
            {
                var stopAt = next[lastConsumedToken];
                UnlinkInterior(next, prev, openIndex, stopAt);
                if (openIndex != lastConsumedToken) Unlink(next, prev, lastConsumedToken);
                tokens[openIndex] = new ResolvedTok(node) { Start = opener.Start, End = closeEnd };
            }

            if (!opener.IsImage)
                foreach (var b in brackets) if (b < openIndex && tokens[b] is BracketTok earlier) earlier.Active = false;
            brackets.RemoveAll(b => b <= closeIndex || b <= lastConsumedToken);
            i = openIndex;
        }
    }

    /// <summary>Unlinks (or, for a <see cref="TextTok"/> straddling the boundary, trims) every token
    /// starting at <paramref name="fromToken"/> whose character range falls at or before
    /// <paramref name="uptoExclusive"/> - used to consume a link/image tail matched against the raw
    /// source text, which may span tokens the tokenizer had already classified as raw HTML/autolinks/
    /// delimiters before link resolution ran.</summary>
    private static void ConsumeCharRange(List<Tok> tokens, int[] next, int[] prev, int fromToken, int uptoExclusive)
    {
        var k = fromToken;
        while (k != -1 && tokens[k].Start < uptoExclusive)
        {
            var nk = next[k];
            if (tokens[k].End <= uptoExclusive || tokens[k] is not TextTok t) Unlink(next, prev, k);
            else tokens[k] = new TextTok(t.Text[(uptoExclusive - t.Start)..]) { Start = uptoExclusive, End = t.End };
            k = nk;
        }
    }


    private static IEnumerable<Tok> Walk(List<Tok> tokens, int[] next, int start, int end)
    {
        for (var i = start; i != end && i != -1; i = next[i]) yield return tokens[i];
    }

    private static string RawSlice(Tok tok) => tok switch { TextTok t => t.Text, CodeSpanTok c => c.Code, AutolinkTok a => a.Dest, _ => "" };

    private static string PlainText(MarkdownInline inline) => inline switch
    {
        MarkdownText t => t.Text,
        MarkdownEmphasis e => string.Concat(e.Children.Select(PlainText)),
        MarkdownStrong s => string.Concat(s.Children.Select(PlainText)),
        MarkdownStrikethrough s => string.Concat(s.Children.Select(PlainText)),
        MarkdownCodeSpan c => c.Code,
        MarkdownLink l => string.Concat(l.Children.Select(PlainText)),
        MarkdownImage img => img.AltText,
        MarkdownCustomInline custom => custom.Text,
        _ => "",
    };

    // ---- Emphasis (delimiter stack algorithm, CommonMark spec appendix) -----------------------------

    private static void ProcessEmphasis(List<Tok> tokens, int[] next, int[] prev, int start, int end)
    {
        var openers = new List<int>();
        var current = start;
        while (current != end && current != -1)
        {
            if (tokens[current] is not DelimTok closer) { current = next[current]; continue; }
            if (!closer.CanClose) { if (closer.CanOpen) openers.Add(current); current = next[current]; continue; }

            var openerIdx = -1;
            for (var k = openers.Count - 1; k >= 0; k--)
            {
                var cand = (DelimTok)tokens[openers[k]];
                if (cand.Ch != closer.Ch) continue;
                var eitherCanBoth = (cand.CanOpen && cand.CanClose) || (closer.CanOpen && closer.CanClose);
                var sumMultipleOf3 = (cand.Count + closer.Count) % 3 == 0;
                var bothMultipleOf3 = cand.Count % 3 == 0 && closer.Count % 3 == 0;
                if (eitherCanBoth && sumMultipleOf3 && !bothMultipleOf3) continue;
                openerIdx = openers[k]; break;
            }
            if (openerIdx < 0)
            {
                if (closer.CanOpen) openers.Add(current);
                current = next[current];
                continue;
            }

            var opener = (DelimTok)tokens[openerIdx];
            while (openers.Count > 0 && openers[^1] != openerIdx) openers.RemoveAt(openers.Count - 1);

            var useStrong = opener.Count >= 2 && closer.Count >= 2;
            var take = useStrong ? 2 : 1;
            opener.Count -= take; closer.Count -= take;

            var childStart = next[openerIdx];
            ProcessEmphasis(tokens, next, prev, childStart, current);
            var children = Flatten(tokens, next, childStart, current);
            MarkdownInline node = opener.Ch == '~' ? new MarkdownStrikethrough(children) : useStrong ? new MarkdownStrong(children) : new MarkdownEmphasis(children);

            UnlinkInterior(next, prev, childStart, current);
            tokens[childStart] = new ResolvedTok(node) { Start = opener.Start + opener.Count, End = closer.End - closer.Count };

            if (opener.Count == 0) { Unlink(next, prev, openerIdx); openers.RemoveAll(o => o == openerIdx); }
            else openers.Add(openerIdx);

            current = closer.Count == 0 ? next[current] : current; // a leftover closer count keeps trying at the same position
        }
    }

    // ---- Flatten resolved token stream into the immutable inline AST --------------------------------

    private static IReadOnlyList<MarkdownInline> Flatten(List<Tok> tokens, int[] next, int start, int end)
    {
        var result = new List<MarkdownInline>();
        for (var i = start; i != end && i != -1; i = next[i])
        {
            switch (tokens[i])
            {
                case TextTok t: AppendText(result, t.Text); break;
                case CodeSpanTok c: result.Add(new MarkdownCodeSpan(c.Code)); break;
                case RawHtmlTok h: result.Add(new MarkdownRawHtml(h.Html)); break;
                case AutolinkTok a: result.Add(new MarkdownAutolink(a.Dest, a.Email)); break;
                case BreakTok b: result.Add(new MarkdownLineBreak(b.Hard)); break;
                case ResolvedTok r: result.Add(r.Node); break;
                case DelimTok d when d.Count > 0: AppendText(result, new string(d.Ch, d.Count)); break;
                case BracketTok bt: AppendText(result, bt.IsImage ? "![" : "["); break;
                case CloseBracketTok: AppendText(result, "]"); break;
            }
        }
        return result;
    }

    private static void AppendText(List<MarkdownInline> result, string text)
    {
        if (text.Length == 0) return;
        if (result.Count > 0 && result[^1] is MarkdownText prev) { result[^1] = new MarkdownText(prev.Text + text); return; }
        result.Add(new MarkdownText(text));
    }
}
