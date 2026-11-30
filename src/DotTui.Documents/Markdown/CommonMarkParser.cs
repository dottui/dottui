// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace DotTui.Documents;

/// <summary>CommonMark 0.31.2 block+inline parser producing <see cref="MarkdownDocument"/>. Implements
/// paragraphs, ATX/setext headings, thematic breaks, block quotes, indented/fenced code blocks, bullet
/// and ordered lists (tight/loose), link reference definitions, backslash escapes, entity/numeric
/// references, code spans, emphasis/strong via the spec's delimiter-stack algorithm, links/images
/// (inline/reference/collapsed/shortcut), autolinks, inert raw HTML, hard/soft line breaks, and the GFM
/// table/strikethrough/task-list extensions. Conformance against the official spec.json fixtures is
/// exercised in tests/DotTui.UnitTests/MarkdownConformanceTests.cs; the documented gap (deep
/// mixed-tab-indentation edge cases: every leading-whitespace run is tab-expanded independently at the
/// point it is examined rather than tracked as one running document column, plus a few HTML-block-type
/// and lazy-continuation corner cases) is reported there honestly, not hidden.</summary>
public static class CommonMarkParser
{
    /// <summary>True when the UTF-8 encoding of <paramref name="text"/> is longer than <paramref name="maxBytes"/>.
    /// Allocation-free: UTF-8 length is always between 1x and 3x the UTF-16 length (a lone surrogate encodes
    /// as the 3-byte replacement character), so only the band in between is actually counted.</summary>
    internal static bool ExceedsUtf8Bytes(ReadOnlySpan<char> text, int maxBytes)
        => text.Length > maxBytes || ((long)text.Length * 3 > maxBytes && System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes);
    /// <summary>Parses CommonMark/GFM source text into a <see cref="MarkdownDocument"/>.</summary>
    /// <param name="input">The Markdown source text.</param>
    /// <param name="options">Parse limits and extension toggles.</param>
    /// <returns>The parsed document, with block content and resolved link reference definitions.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="MarkdownLimitException"><paramref name="input"/> exceeds <c>options.MaxInputBytes</c>.</exception>
    public static MarkdownDocument Parse(string input, MarkdownParseOptions options) => Parse(input, options, null);

    /// <summary>Parses <paramref name="input"/> with <paramref name="seedReferences"/> already defined, as if their definitions
    /// preceded it in the same document (the first definition of a label wins, so a definition in <paramref name="input"/> never
    /// overrides a seeded one). The result's <see cref="MarkdownDocument.References"/> contains the seeds plus the definitions
    /// found in <paramref name="input"/>, and its <see cref="MarkdownDocument.BlockSpans"/> index <paramref name="input"/>.
    /// Used by the incremental parser to re-parse only the tail of a growing document.</summary>
    internal static MarkdownDocument Parse(string input, MarkdownParseOptions options, IReadOnlyDictionary<string, LinkReference>? seedReferences)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ExceedsUtf8Bytes(input, options.MaxInputBytes)) throw new MarkdownLimitException($"Input exceeds MaxInputBytes={options.MaxInputBytes}.");
        var host = new BlockHost(input, options);
        var doc = new DocumentNode();
        var openStack = new List<ContainerNode> { doc };
        var childStarts = new List<int>(); // source offset of the first line of each top-level child
        for (host.Index = 0; host.Index < host.Lines.Count; host.Index++)
        {
            var lineStart = host.OrigStarts[host.Index];
            ProcessLine(ExpandLeadingTabs(host.Lines[host.Index]), doc, openStack, options, host);
            while (childStarts.Count < doc.Children.Count) childStarts.Add(lineStart);
        }
        CloseFrom(openStack, 0, options);

        var references = seedReferences is null
            ? new Dictionary<string, LinkReference>(StringComparer.Ordinal)
            : new Dictionary<string, LinkReference>(seedReferences, StringComparer.Ordinal);
        ExtractReferences(doc.Children, references);
        var blockChildren = new List<int>();
        var blocks = BuildBlocks(doc.Children, references, options, 0, true, blockChildren);
        var spans = new MarkdownSourceSpan[blocks.Count];
        for (var i = 0; i < spans.Length; i++)
        {
            var child = blockChildren[i];
            var start = childStarts[child];
            var end = child + 1 < childStarts.Count ? childStarts[child + 1] : input.Length;
            while (end > start && input[end - 1] is ' ' or '\t' or '\r' or '\n') end--;
            spans[i] = new MarkdownSourceSpan(start, end - start);
        }
        return new MarkdownDocument(blocks, references) { BlockSpans = spans };
    }

    // ---- Line splitting / tab handling / extension host ---------------------------------------

    /// <summary>The input split into lines (CRLF and CR normalised to LF, a final line terminator not producing an empty last
    /// line), plus the offsets block extensions need to see the normalised source and to resume parsing after a multi-line node.</summary>
    private sealed class BlockHost
    {
        public BlockHost(string input, MarkdownParseOptions options)
        {
            BlockExtensions = options.BlockExtensions ?? [];
            var normalized = new System.Text.StringBuilder(input.Length);
            var o = 0;
            while (true)
            {
                OrigStarts.Add(o);
                NormStarts.Add(normalized.Length);
                var e = o;
                while (e < input.Length && input[e] != '\n' && input[e] != '\r') e++;
                normalized.Append(input, o, e - o);
                Lines.Add(input.Substring(o, e - o));
                if (e >= input.Length) break;
                o = e + (input[e] == '\r' && e + 1 < input.Length && input[e + 1] == '\n' ? 2 : 1);
                normalized.Append('\n');
                if (o >= input.Length) break;
            }
            Normalized = normalized.ToString();
        }

        public string Normalized { get; }
        public List<string> Lines { get; } = [];
        public List<int> NormStarts { get; } = [];
        public List<int> OrigStarts { get; } = [];
        public IReadOnlyList<IMarkdownBlockExtension> BlockExtensions { get; }
        /// <summary>Index of the line being processed; a block extension that consumes several lines moves it forward.</summary>
        public int Index { get; set; }

        /// <summary>Resumes parsing just after a multi-line extension node that ended at <paramref name="normEnd"/> in <see cref="Normalized"/>:
        /// whatever follows on the node's last line becomes a fresh line.</summary>
        public void AdvancePast(int normEnd)
        {
            var j = Index;
            while (j + 1 < Lines.Count && NormStarts[j + 1] < normEnd) j++;
            var inLine = normEnd - NormStarts[j];
            if (inLine >= Lines[j].Length || Lines[j].AsSpan(inLine).IsWhiteSpace()) { Index = j; return; }
            Lines[j] = Lines[j][inLine..];
            NormStarts[j] = normEnd;
            OrigStarts[j] += inLine;
            Index = j - 1;
        }
    }

    /// <summary>Expands this string's own leading run of spaces/tabs into spaces (tab stops every 4
    /// columns, measured from this string's own start). Applied every time a new "current line" view is
    /// established (a fresh raw line, or the remainder after stripping a block-quote/list-item prefix),
    /// so every subsequent leading-whitespace decision downstream is plain space-counting - never tab
    /// arithmetic - at the cost of not tracking one running column across the whole physical line for
    /// deeply mixed tab/prefix nesting (a documented, narrow gap).</summary>
    private static string ExpandLeadingTabs(string line)
    {
        var i = 0; var column = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            if (line[i] == '\t') column = ((column / 4) + 1) * 4; else column++;
            i++;
        }
        return i == 0 ? line : new string(' ', column) + line[i..];
    }

    private static int LeadingSpaces(string s) { var i = 0; while (i < s.Length && s[i] == ' ') i++; return i; }
    private static bool IsBlank(string line) => line.AsSpan().Trim(" \t").IsEmpty;

    // ---- Open container tree -------------------------------------------------------------------

    private abstract class ContainerNode { public List<object> Children { get; } = []; public bool LastLineBlank; }
    private sealed class DocumentNode : ContainerNode;
    private sealed class BlockQuoteNode : ContainerNode;
    private sealed class ListNode : ContainerNode { public MarkdownListKind Kind; public char Marker; public int Start; public bool Tight = true; }
    private sealed class ListItemNode : ContainerNode { public int ContentColumn; public bool? TaskChecked; }
    private sealed class ParagraphNode : ContainerNode { public List<string> Lines { get; } = []; public bool Closed; }
    private sealed class HeadingAtxNode : ContainerNode { public int Level; public string Text = ""; }
    private sealed class ThematicBreakNode : ContainerNode;
    private sealed class CodeBlockNode : ContainerNode { public bool Fenced; public string? Info; public List<string> Lines { get; } = []; public char FenceChar; public int FenceLength; public int FenceIndent; public bool Closed; }
    private sealed class HtmlBlockNode : ContainerNode { public int Type; public List<string> Lines { get; } = []; public bool Closed; }
    private sealed class CustomBlockNode(MarkdownCustomBlock node) : ContainerNode { public MarkdownCustomBlock Node { get; } = node; }

    private static readonly Regex ThematicBreakRegex = new(@"^(?:-[ \t]*){3,}$|^(?:_[ \t]*){3,}$|^(?:\*[ \t]*){3,}$", RegexOptions.Compiled);
    private static readonly Regex AtxHeadingRegex = new(@"^(#{1,6})(?:[ \t]+(.*?))?[ \t]*$", RegexOptions.Compiled);
    private static readonly Regex AtxTrailingHashRegex = new(@"(?:^|[ \t])#+[ \t]*$", RegexOptions.Compiled);
    private static readonly Regex SetextUnderlineRegex = new(@"^(=+|-+)[ \t]*$", RegexOptions.Compiled);
    private static readonly Regex FenceOpenRegex = new(@"^(`{3,}|~{3,})[ \t]*([^`]*)$", RegexOptions.Compiled);
    private static readonly Regex BulletMarkerRegex = new(@"^([-+*])(?:[ \t]+|$)", RegexOptions.Compiled);
    private static readonly Regex OrderedMarkerRegex = new(@"^(\d{1,9})([.)])(?:[ \t]+|$)", RegexOptions.Compiled);
    private static readonly Regex TaskListRegex = new(@"^\[([ xX])\][ \t]+", RegexOptions.Compiled);

    private static void ProcessLine(string rawLine, DocumentNode doc, List<ContainerNode> openStack, MarkdownParseOptions options, BlockHost host)
    {
        var remaining = rawLine;
        var matched = 1; // openStack[0] (document) always matches
        for (var i = 1; i < openStack.Count; i++)
        {
            var container = openStack[i];
            if (container is BlockQuoteNode)
            {
                var spaces = LeadingSpaces(remaining);
                if (spaces > 3 || spaces >= remaining.Length || remaining[spaces] != '>') break;
                var rest = remaining[(spaces + 1)..];
                remaining = ExpandLeadingTabs(rest.Length > 0 && rest[0] == ' ' ? rest[1..] : rest);
                matched = i + 1;
            }
            else if (container is ListItemNode li)
            {
                if (IsBlank(remaining)) { matched = i + 1; continue; }
                var spaces = LeadingSpaces(remaining);
                if (spaces < li.ContentColumn) break;
                remaining = remaining[li.ContentColumn..];
                matched = i + 1;
            }
            else if (container is ListNode) { matched = i + 1; }
        }

        var lastMatched = openStack[matched - 1];
        var remainingBlank = IsBlank(remaining);
        var deepestLeaf = LastLeaf(openStack[^1]); // the open paragraph of an unmatched quote or item is what a lazy continuation line extends
        var canLazyContinue = matched < openStack.Count && deepestLeaf is ParagraphNode { Closed: false } && !remainingBlank;

        if (matched < openStack.Count && !canLazyContinue)
        {
            CloseFrom(openStack, matched, options);
        }
        else if (canLazyContinue)
        {
            if (WouldOpenNewBlock(remaining, interruptingParagraph: lastMatched is not ListNode)) CloseFrom(openStack, matched, options);
        }

        var leaf = LastLeaf(openStack[^1]);

        if (leaf is CodeBlockNode { Fenced: true } fenced && !fenced.Closed)
        {
            var trimmed = remaining.TrimStart(' ', '\t');
            var indent = remaining.Length - trimmed.Length;
            var fenceRun = trimmed.TrimEnd(' ', '\t');
            if (indent <= 3 && fenceRun.Length >= fenced.FenceLength && fenceRun.Length > 0 && fenceRun.All(c => c == fenced.FenceChar))
            { fenced.Closed = true; return; }
            var strip = Math.Min(fenced.FenceIndent, indent);
            fenced.Lines.Add(remaining[strip..]);
            return;
        }
        if (leaf is CodeBlockNode { Fenced: false } indented && remainingBlank) { indented.Lines.Add(""); return; }
        if (leaf is HtmlBlockNode hb)
        {
            if (hb.Type is 6 or 7)
            {
                if (!remainingBlank) { hb.Lines.Add(remaining); return; }
                // else: a blank line ends a type 6/7 HTML block; fall through without consuming it.
            }
            else if (!hb.Closed)
            {
                hb.Lines.Add(remaining);
                if (HtmlBlockClosesImmediately(hb.Type, remaining)) hb.Closed = true;
                return;
            }
        }

        if (TryOpenBlocks(remaining, openStack, options, host)) return;

        // A ListNode is never a valid direct container for a paragraph (only ListItemNode is) - if
        // nothing above matched as list-item content and nothing new opened, the list is fully done.
        while (openStack[^1] is ListNode staleList) { FinalizeContainer(staleList); openStack.RemoveAt(openStack.Count - 1); }

        var target = LastLeaf(openStack[^1]);
        if (remainingBlank)
        {
            if (target is ParagraphNode openPara) openPara.Closed = true;
            if (target is ContainerNode leafNode) leafNode.LastLineBlank = true;
            for (var i = openStack.Count - 1; i >= 1; i--) openStack[i].LastLineBlank = true;
            return;
        }
        if (target is ParagraphNode { Closed: false } p) { p.Lines.Add(remaining); return; }
        var para = new ParagraphNode();
        para.Lines.Add(remaining);
        openStack[^1].Children.Add(para);
    }

    private static object? LastLeaf(ContainerNode node) => node.Children.Count > 0 ? node.Children[^1] : null;

    private static void CloseFrom(List<ContainerNode> openStack, int index, MarkdownParseOptions options)
    {
        for (var i = openStack.Count - 1; i >= index; i--) FinalizeContainer(openStack[i]);
        openStack.RemoveRange(index, openStack.Count - index);
    }

    private static void FinalizeContainer(ContainerNode node)
    {
        if (node is not ListNode list) return;
        var tight = true;
        for (var i = 0; i < list.Children.Count; i++)
        {
            if (list.Children[i] is not ListItemNode item) continue;
            if (item.LastLineBlank && i < list.Children.Count - 1) tight = false;
            for (var j = 0; j < item.Children.Count - 1; j++)
                if (item.Children[j] is ContainerNode c && c.LastLineBlank) tight = false;
        }
        list.Tight = tight;
    }

    /// <summary>A ListNode can only validly contain ListItemNode children - if a non-item block is about
    /// to be added directly to the currently-open ListNode (because list-item continuation already
    /// failed for this line, but the line also is not itself a new item marker), the list is finished:
    /// close it so the new block attaches to whatever container is above it instead of silently being
    /// dropped (a ListNode's children that are not ListItemNode are filtered out at AST build time).</summary>
    private static void PopStaleList(List<ContainerNode> openStack)
    {
        if (openStack[^1] is ListNode stale) { FinalizeContainer(stale); openStack.RemoveAt(openStack.Count - 1); }
    }

    /// <summary>Cheap "would this line, if not consumed as lazy paragraph continuation, actually open a
    /// new block?" probe used only to decide lazy-continuation eligibility - never mutates state.</summary>
    private static bool WouldOpenNewBlock(string remaining, bool interruptingParagraph)
    {
        if (IsBlank(remaining)) return true;
        var trimmed = remaining.TrimStart(' ', '\t');
        var indent = remaining.Length - trimmed.Length;
        if (indent >= 4) return false; // indented code cannot interrupt a paragraph
        if (trimmed.Length > 0 && trimmed[0] == '>') return true;
        if (ThematicBreakRegex.IsMatch(trimmed)) return true;
        if (AtxHeadingRegex.IsMatch(trimmed)) return true;
        if (FenceOpenRegex.IsMatch(trimmed)) return true;
        var bullet = BulletMarkerRegex.Match(trimmed);
        if (bullet.Success) return true;
        var ordered = OrderedMarkerRegex.Match(trimmed);
        if (ordered.Success && (!interruptingParagraph || ordered.Groups[1].Value == "1")) return true;
        return false;
    }

    /// <summary>Offers the current block start to the registered block extensions. At the top level (only the document and
    /// stale list containers open) the extension sees the normalised source from the line's first non-blank character to the
    /// end of the input and may consume several lines; inside a quote or list item it sees the rest of the current line and
    /// must consume all of it.</summary>
    private static bool TryOpenBlockExtension(string trimmed, List<ContainerNode> openStack, BlockHost host)
    {
        var topLevel = openStack.All(c => c is DocumentNode or ListNode);
        foreach (var extension in host.BlockExtensions)
        {
            if (topLevel)
            {
                var line = host.Lines[host.Index];
                var position = host.NormStarts[host.Index] + (line.Length - line.AsSpan().TrimStart(" \t").Length);
                var source = host.Normalized.AsSpan(position);
                if (!extension.TryParse(source, true, out var consumed, out var node) || consumed < 1 || consumed > source.Length) continue;
                PopStaleList(openStack);
                openStack[^1].Children.Add(new CustomBlockNode(node));
                host.AdvancePast(position + consumed);
                return true;
            }
            else
            {
                var source = trimmed.AsSpan();
                if (!extension.TryParse(source, host.Index == host.Lines.Count - 1, out var consumed, out var node)
                    || consumed < 1 || consumed > source.Length || !source[consumed..].IsWhiteSpace()) continue;
                PopStaleList(openStack);
                openStack[^1].Children.Add(new CustomBlockNode(node));
                return true;
            }
        }
        return false;
    }

    /// <summary>Attempts to open zero or more new block containers/leaves at the current position. Returns
    /// false (no mutation) when the line does not start any recognized block - the caller then treats it
    /// as paragraph text.</summary>
    private static bool TryOpenBlocks(string remaining, List<ContainerNode> openStack, MarkdownParseOptions options, BlockHost host)
    {
        if (openStack.Count > options.MaxNestingDepth) throw new MarkdownLimitException($"Block nesting exceeds MaxNestingDepth={options.MaxNestingDepth}.");
        var deepestLeaf = LastLeaf(openStack[^1]);
        var interruptingParagraph = deepestLeaf is ParagraphNode { Closed: false };
        var trimmed = remaining.TrimStart(' ', '\t');
        var indent = remaining.Length - trimmed.Length;

        if (indent >= 4 && !interruptingParagraph)
        {
            PopStaleList(openStack);
            var content = remaining[4..];
            if (LastLeaf(openStack[^1]) is CodeBlockNode { Fenced: false } existing) existing.Lines.Add(content);
            else { var cb = new CodeBlockNode { Fenced = false }; cb.Lines.Add(content); openStack[^1].Children.Add(cb); }
            return true;
        }

        if (IsBlank(trimmed)) return false;
        if (indent >= 4) return false; // every remaining block start requires 0-3 leading spaces
        if (host.BlockExtensions.Count > 0 && TryOpenBlockExtension(trimmed, openStack, host)) return true;

        if (interruptingParagraph && deepestLeaf is ParagraphNode { Closed: false, Lines.Count: > 0 } openPara)
        {
            var setextEarly = SetextUnderlineRegex.Match(trimmed);
            if (setextEarly.Success)
            {
                var level = setextEarly.Groups[1].Value[0] == '=' ? 1 : 2;
                var text = string.Join('\n', openPara.Lines).Trim(' ', '\t');
                openStack[^1].Children.RemoveAt(openStack[^1].Children.Count - 1);
                openStack[^1].Children.Add(new HeadingAtxNode { Level = level, Text = text });
                return true;
            }
        }

        if (ThematicBreakRegex.IsMatch(trimmed))
        {
            PopStaleList(openStack);
            openStack[^1].Children.Add(new ThematicBreakNode());
            return true;
        }

        var atx = AtxHeadingRegex.Match(trimmed);
        if (atx.Success)
        {
            var level = atx.Groups[1].Value.Length;
            var text = atx.Groups[2].Success ? atx.Groups[2].Value : "";
            text = AtxTrailingHashRegex.Replace(text, "").TrimEnd(' ', '\t');
            PopStaleList(openStack);
            openStack[^1].Children.Add(new HeadingAtxNode { Level = level, Text = text });
            return true;
        }

        var fence = FenceOpenRegex.Match(trimmed);
        if (fence.Success && !(fence.Groups[1].Value[0] == '`' && fence.Groups[2].Value.Contains('`')))
        {
            var info = InlineParser.UnescapeAndDecode(fence.Groups[2].Value.Trim(' ', '\t'));
            PopStaleList(openStack);
            openStack[^1].Children.Add(new CodeBlockNode { Fenced = true, FenceChar = fence.Groups[1].Value[0], FenceLength = fence.Groups[1].Value.Length, FenceIndent = indent, Info = info.Length == 0 ? null : info });
            return true;
        }

        if (trimmed.Length > 0 && trimmed[0] == '>')
        {
            PopStaleList(openStack);
            var bq = new BlockQuoteNode();
            openStack[^1].Children.Add(bq);
            openStack.Add(bq);
            var rest = trimmed[1..];
            var inner = ExpandLeadingTabs(rest.Length > 0 && rest[0] == ' ' ? rest[1..] : rest);
            if (!TryOpenBlocks(inner, openStack, options, host) && !IsBlank(inner))
            { var para = new ParagraphNode(); para.Lines.Add(inner); openStack[^1].Children.Add(para); }
            return true;
        }


        var bullet = BulletMarkerRegex.Match(trimmed);
        var ordered = OrderedMarkerRegex.Match(trimmed);
        var isList = bullet.Success || ordered.Success;
        if (isList && interruptingParagraph && ordered.Success && ordered.Groups[1].Value != "1") isList = false;
        if (isList && interruptingParagraph && bullet.Success)
        {
            // A bullet cannot interrupt a paragraph if it would otherwise be parsed as a blank list item
            // (marker immediately followed by nothing but whitespace to end of line) - CommonMark's rule
            // against surprising empty-item interruption.
            var afterBulletBlank = IsBlank(trimmed[bullet.Groups[1].Value.Length..]);
            if (afterBulletBlank) isList = false;
        }
        if (isList)
        {
            char marker; MarkdownListKind kind; int start; int markerLen;
            if (bullet.Success) { marker = bullet.Groups[1].Value[0]; kind = MarkdownListKind.Bullet; start = 0; markerLen = bullet.Groups[1].Value.Length; }
            else { marker = ordered.Groups[2].Value[0]; kind = MarkdownListKind.Ordered; start = int.Parse(ordered.Groups[1].Value); markerLen = ordered.Groups[0].Value.TrimEnd(' ', '\t').Length; }

            var afterMarker = trimmed[markerLen..];
            var isBlankAfterMarker = IsBlank(afterMarker);
            var spacesAfter = isBlankAfterMarker ? 1 : Math.Min(Math.Max(LeadingSpaces(afterMarker), 1), 4);
            var contentColumn = indent + markerLen + spacesAfter;

            ListNode? existingList = openStack[^1] as ListNode;
            if (existingList is not null && (existingList.Marker != marker || existingList.Kind != kind))
            { FinalizeContainer(existingList); openStack.RemoveAt(openStack.Count - 1); existingList = null; }
            existingList ??= LastLeaf(openStack[^1]) as ListNode;
            if (existingList is null || existingList.Marker != marker || existingList.Kind != kind)
            {
                existingList = new ListNode { Marker = marker, Kind = kind, Start = start };
                openStack[^1].Children.Add(existingList);
            }
            var itemRemaining = isBlankAfterMarker ? "" : ExpandLeadingTabs(remaining[Math.Min(contentColumn, remaining.Length)..]);
            bool? taskChecked = null;
            if (options.Gfm && TaskListRegex.Match(itemRemaining) is { Success: true } taskMatch)
            {
                taskChecked = taskMatch.Groups[1].Value is "x" or "X";
                itemRemaining = itemRemaining[taskMatch.Length..];
            }
            var item = new ListItemNode { ContentColumn = contentColumn, TaskChecked = taskChecked };
            existingList.Children.Add(item);
            if (openStack[^1] != existingList) openStack.Add(existingList);
            openStack.Add(item);
            if (!TryOpenBlocks(itemRemaining, openStack, options, host) && !IsBlank(itemRemaining))
            { var para = new ParagraphNode(); para.Lines.Add(itemRemaining); openStack[^1].Children.Add(para); }
            return true;
        }

        if (HtmlBlockOpenType(trimmed, interruptingParagraph) is { } htmlType)
        {
            var hb = new HtmlBlockNode { Type = htmlType };
            hb.Lines.Add(remaining);
            if (HtmlBlockClosesImmediately(htmlType, remaining)) hb.Closed = true;
            PopStaleList(openStack);
            openStack[^1].Children.Add(hb);
            return true;
        }


        return false;
    }

    private static readonly (Regex Open, bool CanInterruptParagraph)[] HtmlBlockRules =
    [
        (new Regex(@"^<(?:script|pre|style|textarea)(?:[ \t>]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled), true),
        (new Regex(@"^<!--", RegexOptions.Compiled), true),
        (new Regex(@"^<\?", RegexOptions.Compiled), true),
        (new Regex(@"^<![A-Za-z]", RegexOptions.Compiled), true),
        (new Regex(@"^<!\[CDATA\[", RegexOptions.Compiled), true),
        (new Regex(@"^</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[ \t/>]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled), true),
    ];
    private static readonly Regex HtmlBlockType7Open = new(@"^(?:<[A-Za-z][A-Za-z0-9-]*(?:[ \t]+[A-Za-z_:][A-Za-z0-9_.:-]*(?:[ \t]*=[ \t]*(?:[^\s""'=<>`]+|'[^']*'|""[^""]*""))?)*[ \t]*/?>|</[A-Za-z][A-Za-z0-9-]*[ \t]*>)[ \t]*$", RegexOptions.Compiled);

    private static int? HtmlBlockOpenType(string trimmed, bool interruptingParagraph)
    {
        for (var i = 0; i < HtmlBlockRules.Length; i++)
            if (HtmlBlockRules[i].Open.IsMatch(trimmed)) return i + 1;
        if (!interruptingParagraph && HtmlBlockType7Open.IsMatch(trimmed)) return 7;
        return null;
    }

    private static bool HtmlBlockClosesImmediately(int type, string line) => type switch
    {
        1 => line.Contains("</script>", StringComparison.OrdinalIgnoreCase) || line.Contains("</pre>", StringComparison.OrdinalIgnoreCase) || line.Contains("</style>", StringComparison.OrdinalIgnoreCase) || line.Contains("</textarea>", StringComparison.OrdinalIgnoreCase),
        2 => line.Contains("-->", StringComparison.Ordinal),
        3 => line.Contains("?>", StringComparison.Ordinal),
        4 => line.Contains('>'),
        5 => line.Contains("]]>", StringComparison.Ordinal),
        _ => false,
    };

    // ---- Link reference definitions (extracted before any inline parsing, document-wide) -----------

    private static readonly Regex ReferenceDefinitionRegex = new(
        @"^[ ]{0,3}\[((?:[^\[\]\\]|\\.)+)\]:[ \t]*\n?[ \t]*(<(?:[^<>\n\\]|\\.)*>|(?:[^ \t\n\\]|\\.)+)(?:[ \t]*\n?[ \t]+(?:""((?:[^""\\]|\\.)*)""|'((?:[^'\\]|\\.)*)'|\(((?:[^)\\]|\\.)*)\)))?[ \t]*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static void ExtractReferences(List<object> children, Dictionary<string, LinkReference> references)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case ParagraphNode p: StripReferenceDefinitions(p, references); break;
                case BlockQuoteNode bq: ExtractReferences(bq.Children, references); break;
                case ListNode list: foreach (var item in list.Children) if (item is ListItemNode li) ExtractReferences(li.Children, references); break;
            }
        }
    }

    private static void StripReferenceDefinitions(ParagraphNode p, Dictionary<string, LinkReference> references)
    {
        while (p.Lines.Count > 0)
        {
            var consumedAny = false;
            for (var take = Math.Min(3, p.Lines.Count); take >= 1; take--)
            {
                var candidate = string.Join('\n', p.Lines.GetRange(0, take));
                var m = ReferenceDefinitionRegex.Match(candidate);
                if (!m.Success) continue;
                var label = NormalizeLabel(InlineParser.UnescapeAndDecode(m.Groups[1].Value));
                var dest = m.Groups[2].Value;
                dest = dest.StartsWith('<') && dest.EndsWith('>') ? dest[1..^1] : dest;
                dest = InlineParser.UnescapeAndDecode(dest);
                string? title = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Success ? m.Groups[5].Value : null;
                if (title is not null) title = InlineParser.UnescapeAndDecode(title);
                if (label.Length > 0) references.TryAdd(label, new LinkReference(label, dest, title));
                p.Lines.RemoveRange(0, take);
                consumedAny = true;
                break;
            }
            if (!consumedAny) break;
        }
    }

    internal static string NormalizeLabel(string label) => Regex.Replace(label.Trim(), @"\s+", " ").ToUpperInvariant();

    // ---- Builder tree -> immutable AST ---------------------------------------------------------

    // atEnd: true when the last child of `children` ends at the end of the whole input, so its inline text may still be
    // growing (passed to inline extensions as their atEnd argument).
    private static IReadOnlyList<MarkdownBlock> BuildBlocks(List<object> children, IReadOnlyDictionary<string, LinkReference> refs, MarkdownParseOptions options, int depth, bool atEnd, List<int>? blockChildren = null)
    {
        if (depth > options.MaxNestingDepth) throw new MarkdownLimitException($"Block nesting exceeds MaxNestingDepth={options.MaxNestingDepth}.");
        var result = new List<MarkdownBlock>();
        for (var index = 0; index < children.Count; index++)
        {
            var blocksBefore = result.Count;
            var childAtEnd = atEnd && index == children.Count - 1;
            switch (children[index])
            {
                case ThematicBreakNode: result.Add(new MarkdownThematicBreak()); break;
                case HeadingAtxNode h: result.Add(new MarkdownHeading(h.Level, InlineParser.Parse(h.Text, refs, options, childAtEnd))); break;
                case CodeBlockNode { Fenced: true } cb: result.Add(new MarkdownCodeBlock(cb.Info, cb.Lines.Count == 0 ? "" : string.Join('\n', cb.Lines) + "\n", true)); break;
                case CodeBlockNode { Fenced: false } cb: result.Add(new MarkdownCodeBlock(null, TrimIndentedBlanks(cb.Lines), false)); break;
                case HtmlBlockNode hb: result.Add(new MarkdownHtmlBlock(string.Join('\n', hb.Lines))); break;
                case CustomBlockNode custom: result.Add(custom.Node); break;
                case BlockQuoteNode bq: result.Add(new MarkdownBlockQuote(BuildBlocks(bq.Children, refs, options, depth + 1, childAtEnd))); break;
                case ListNode list:
                    {
                        var items = new List<MarkdownListItem>();
                        for (var itemIndex = 0; itemIndex < list.Children.Count; itemIndex++)
                            if (list.Children[itemIndex] is ListItemNode item)
                                items.Add(new MarkdownListItem(BuildBlocks(item.Children, refs, options, depth + 1, childAtEnd && itemIndex == list.Children.Count - 1), item.TaskChecked));
                        result.Add(new MarkdownList(list.Kind, list.Marker, list.Start, list.Tight, items));
                        break;
                    }
                case ParagraphNode { Lines.Count: 0 }: break;
                case ParagraphNode p:
                    if (options.Gfm && TryParseGfmTable(p.Lines, refs, options) is { } table) result.Add(table);
                    else result.Add(new MarkdownParagraph(InlineParser.Parse(string.Join('\n', p.Lines).Trim(' ', '\t'), refs, options, childAtEnd)));
                    break;
            }
            if (blockChildren is not null && result.Count > blocksBefore) blockChildren.Add(index); // index of the child each block came from
        }
        return result;
    }

    private static string TrimIndentedBlanks(List<string> lines)
    {
        var start = 0; var end = lines.Count;
        while (start < end && lines[start].Length == 0) start++;
        while (end > start && lines[end - 1].Length == 0) end--;
        return end > start ? string.Join('\n', lines.GetRange(start, end - start)) + "\n" : "";
    }

    // ---- GFM tables -------------------------------------------------------------------------------

    private static readonly Regex TableDelimiterCell = new(@"^:?-+:?$", RegexOptions.Compiled);

    private static MarkdownTable? TryParseGfmTable(List<string> lines, IReadOnlyDictionary<string, LinkReference> refs, MarkdownParseOptions options)
    {
        if (lines.Count < 2) return null;
        var headerCells = SplitTableRow(lines[0]);
        if (headerCells is null || headerCells.Count == 0) return null;
        var delimiterLine = lines[1].Trim();
        if (!delimiterLine.Contains('-')) return null;
        var delimiterCells = SplitTableRow(lines[1]);
        if (delimiterCells is null || delimiterCells.Count != headerCells.Count) return null;
        if (!delimiterCells.All(c => TableDelimiterCell.IsMatch(c.Trim()))) return null;
        var alignments = new List<MarkdownTableAlignment>();
        foreach (var cell in delimiterCells)
        {
            var c = cell.Trim();
            var left = c.StartsWith(':'); var right = c.EndsWith(':');
            alignments.Add(left && right ? MarkdownTableAlignment.Center : left ? MarkdownTableAlignment.Left : right ? MarkdownTableAlignment.Right : MarkdownTableAlignment.None);
        }
        var header = headerCells.Select(c => InlineParser.Parse(c.Trim(), refs, options)).ToList();
        var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
        for (var i = 2; i < lines.Count; i++)
        {
            var cells = SplitTableRow(lines[i]);
            if (cells is null) break;
            var row = new List<IReadOnlyList<MarkdownInline>>();
            for (var c = 0; c < headerCells.Count; c++) row.Add(InlineParser.Parse(c < cells.Count ? cells[c].Trim() : "", refs, options));
            rows.Add(row);
        }
        return new MarkdownTable(alignments, header, rows);
    }

    private static List<string>? SplitTableRow(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0) return null;
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        var start = trimmed.StartsWith('|') ? 1 : 0;
        for (var i = start; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '\\' && i + 1 < trimmed.Length) { current.Append(trimmed[i]).Append(trimmed[i + 1]); i++; continue; }
            if (trimmed[i] == '|') { cells.Add(current.ToString()); current.Clear(); continue; }
            current.Append(trimmed[i]);
        }
        var last = current.ToString();
        if (last.Trim().Length > 0 || cells.Count == 0) cells.Add(last);
        return cells;
    }
}
