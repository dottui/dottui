// SPDX-License-Identifier: MIT

using DotTui.Editing;

namespace DotTui.Documents;

/// <summary>One layout pass over a parsed document: turns blocks into styled, width-fitted lines. Created per render by <see cref="MarkdownBlockRenderer"/>;
/// holds no state between renders.</summary>
internal sealed class MarkdownBlockFormatter
{
    private enum Container { Root, Quote, TightItem, LooseItem }

    private static readonly StyledText s_blank = new(string.Empty);

    private readonly MarkdownStyles _styles;
    private readonly MarkdownLayout _layout;
    private readonly ISyntaxHighlighterProvider? _code;
    private readonly MarkdownCustomRenderer? _custom;
    private readonly Style _baseStyle;
    private readonly Style _plain;
    private readonly string? _source;
    private readonly IReadOnlyList<MarkdownSourceSpan>? _spans;
    private int _linkDepth;

    public MarkdownBlockFormatter(MarkdownBlockRenderer renderer, MarkdownDocument document, string? source)
    {
        _styles = renderer.Styles;
        _layout = renderer.Layout;
        _code = renderer.CodeHighlighter;
        _custom = renderer.Options.CustomRenderer;
        _baseStyle = renderer.BaseStyle;
        _plain = Style.Default with { Background = _baseStyle.Background };
        _source = source;
        _spans = source is not null && document.BlockSpans.Count == document.Blocks.Count ? document.BlockSpans : null;
    }

    public List<StyledText> Format(MarkdownDocument document, int width)
        => Blocks(document.Blocks, _spans, Math.Max(1, width), Container.Root, Over(_baseStyle, _styles.Text));

    // ---- Styles ------------------------------------------------------------------------------------

    internal static Style Over(Style style, StylePatch patch) => new(
        patch.Foreground ?? style.Foreground,
        patch.Background ?? style.Background,
        style.Decorations | (patch.Decorations ?? TextDecorations.None),
        patch.Underline ?? style.Underline,
        patch.ClearLink ? null : patch.Link ?? style.Link);

    private static int Width(string text) => text.Length == 0 ? 0 : new StyledText(text).DisplayWidth();

    private static StyledText Spaces(int count) => new(new string(' ', count));

    // ---- Blocks ------------------------------------------------------------------------------------

    private List<StyledText> Blocks(IReadOnlyList<MarkdownBlock> blocks, IReadOnlyList<MarkdownSourceSpan>? spans, int width, Container container, Style text)
    {
        var lines = new List<StyledText>();
        var previous = -1;
        for (var i = 0; i < blocks.Count; i++)
        {
            var rendered = Block(blocks[i], width, text, spans is not null ? spans[i] : null);
            if (rendered.Count == 0) continue;
            if (previous >= 0 && NeedsBlankLine(blocks, spans, previous, i, container)) lines.Add(s_blank);
            lines.AddRange(rendered);
            previous = i;
        }
        return lines;
    }

    private bool NeedsBlankLine(IReadOnlyList<MarkdownBlock> blocks, IReadOnlyList<MarkdownSourceSpan>? spans, int previous, int next, Container container)
    {
        if (!_layout.BlankLineAfterBlocks) return false;
        if (container == Container.LooseItem) return true;
        if (container == Container.TightItem) return false;
        var block = blocks[previous];
        // pi spaces headings, paragraphs (except before a list), code, quotes, rules and tables itself; after a list or an HTML block a blank line
        // appears only when the source had one.
        var automatic = block is MarkdownHeading or MarkdownParagraph or MarkdownCodeBlock or MarkdownBlockQuote or MarkdownThematicBreak or MarkdownTable or MarkdownCustomBlock;
        if (block is MarkdownParagraph && blocks[next] is MarkdownList) automatic = false;
        if (automatic) return true;
        if (spans is not null && _source is not null)
        {
            var from = spans[previous].End;
            var to = Math.Min(spans[next].Start, _source.Length);
            if (to <= from) return false;
            var newlines = 0;
            foreach (var c in _source.AsSpan(from, to - from)) if (c == '\n' && ++newlines == 2) return true;
            return false;
        }
        return (block is MarkdownList && blocks[next] is not MarkdownList) || block is MarkdownHtmlBlock;
    }

    private List<StyledText> Block(MarkdownBlock block, int width, Style text, MarkdownSourceSpan? span = null)
    {
        switch (block)
        {
            case MarkdownHeading heading: return HeadingLines(heading, width);
            case MarkdownParagraph paragraph: return Wrap(Inline(paragraph.Inlines, text, width), width);
            case MarkdownThematicBreak: return RuleLines(width);
            case MarkdownCodeBlock code: return CodeLines(code, width);
            case MarkdownHtmlBlock html: return Wrap(new StyledText(html.Html.Trim(), text), width);
            case MarkdownBlockQuote quote: return QuoteLines(quote, width);
            case MarkdownList list: return ListLines(list, width, 0, 0, text);
            case MarkdownTable table: return TableLines(table, width, text, span);
            case MarkdownCustomBlock custom: return CustomBlockLines(custom, width, text);
            default: return [];
        }
    }

    private static List<StyledText> Wrap(StyledText text, int width)
    {
        var lines = new List<StyledText>(text.Wrap(Math.Max(1, width)));
        return lines;
    }

    private List<StyledText> HeadingLines(MarkdownHeading heading, int width)
    {
        var style = heading.Level == 1
            ? Over(Over(_plain, _styles.Heading), _styles.Heading1)
            : Over(Over(_plain, _styles.Heading), _styles.Bold);
        var builder = new StyledTextBuilder();
        if (heading.Level >= _layout.HeadingPrefixFromLevel) builder.Append(new string('#', heading.Level) + " ", style);
        Inlines(builder, heading.Inlines, style, width);
        return Wrap(builder.Build(), width);
    }

    private List<StyledText> RuleLines(int width)
    {
        var glyph = _layout.RuleGlyph.Length == 0 ? "─" : _layout.RuleGlyph;
        var glyphWidth = Math.Max(1, Width(glyph));
        var count = Math.Max(1, Math.Min(width, _layout.RuleMaxWidth) / glyphWidth);
        return [new StyledText(string.Concat(Enumerable.Repeat(glyph, count)), Over(_plain, _styles.Rule))];
    }

    private List<StyledText> QuoteLines(MarkdownBlockQuote quote, int width)
    {
        var prefix = _layout.QuotePrefix;
        var prefixWidth = Width(prefix);
        if (width <= prefixWidth) return [];
        var style = Over(Over(_plain, _styles.Quote), _styles.Italic);
        var inner = Blocks(quote.Children, null, width - prefixWidth, Container.Quote, style);
        while (inner.Count > 0 && inner[^1].Count == 0) inner.RemoveAt(inner.Count - 1);
        var border = new StyledText(prefix, Over(_plain, _styles.QuoteBorder));
        var lines = new List<StyledText>(inner.Count);
        foreach (var line in inner) lines.Add(StyledText.Concat(border, line));
        return lines;
    }

    private List<StyledText> CustomBlockLines(MarkdownCustomBlock node, int width, Style text)
    {
        if (!node.Pending && _custom is not null && _custom(node, width, text) is { } rendered) return [.. rendered];
        var shown = node.Pending ? node.Raw.Trim() : node.Text;
        return Wrap(new StyledText(shown, text), width);
    }

    // ---- Code --------------------------------------------------------------------------------------

    private List<StyledText> CodeLines(MarkdownCodeBlock block, int width)
    {
        var codeStyle = Over(_plain, _styles.CodeBlock);
        var borderStyle = Over(_plain, _styles.CodeBlockBorder);
        var language = FirstWord(block.Info);
        var lines = new List<StyledText>();
        if (_layout.ShowCodeFences) lines.AddRange(Wrap(new StyledText("```" + language, borderStyle), width));

        var source = block.Code;
        if (source.EndsWith('\n')) source = source[..^1];
        var highlighter = language.Length > 0 ? _code?.ForLanguage(language) : null;
        var state = default(SyntaxState);
        var spans = new List<HighlightSpan>();
        var writer = new HighlightSpanWriter(spans);
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Replace("\t", "    ", StringComparison.Ordinal);
            StyledText styled;
            if (highlighter is null) styled = new StyledText(_layout.CodeBlockIndent + line, codeStyle);
            else
            {
                spans.Clear();
                state = highlighter.HighlightLine(line, state, writer);
                styled = HighlightedLine(line, spans, codeStyle);
            }
            lines.AddRange(Wrap(styled, width));
        }
        if (_layout.ShowCodeFences) lines.AddRange(Wrap(new StyledText("```", borderStyle), width));
        return lines;
    }

    private StyledText HighlightedLine(string line, List<HighlightSpan> spans, Style codeStyle)
    {
        var builder = new StyledTextBuilder();
        builder.Append(_layout.CodeBlockIndent, codeStyle);
        if (spans.Count == 0 || line.Length == 0) return builder.Append(line, codeStyle).Build();

        var styles = new Style[line.Length];
        Array.Fill(styles, codeStyle);
        foreach (var span in spans)
        {
            var end = Math.Min(line.Length, span.Start + span.Length);
            for (var i = Math.Max(0, span.Start); i < end; i++)
            {
                var s = span.Style;
                styles[i] = new Style(
                    s.Foreground.Kind == ColorKind.Default ? codeStyle.Foreground : s.Foreground,
                    s.Background.Kind == ColorKind.Default ? codeStyle.Background : s.Background,
                    codeStyle.Decorations | s.Decorations,
                    s.Underline,
                    s.Link ?? codeStyle.Link);
            }
        }
        var runStart = 0;
        for (var i = 1; i <= line.Length; i++)
        {
            if (i < line.Length && styles[i] == styles[runStart]) continue;
            builder.Append(line[runStart..i], styles[runStart]);
            runStart = i;
        }
        return builder.Build();
    }

    private static string FirstWord(string? info)
    {
        if (string.IsNullOrWhiteSpace(info)) return string.Empty;
        var trimmed = info.AsSpan().Trim();
        var end = trimmed.IndexOfAny(' ', '\t');
        return (end < 0 ? trimmed : trimmed[..end]).ToString();
    }

    // ---- Lists -------------------------------------------------------------------------------------

    private List<StyledText> ListLines(MarkdownList list, int width, int depth, int indent, Style text)
    {
        var lines = new List<StyledText>();
        var bulletStyle = Over(_plain, _styles.ListBullet);
        var taskStyle = Over(_plain, _styles.TaskMarker);
        var container = list.Tight ? Container.TightItem : Container.LooseItem;
        for (var i = 0; i < list.Items.Count; i++)
        {
            var item = list.Items[i];
            string bullet;
            if (list.Kind == MarkdownListKind.Ordered)
                bullet = $"{list.Start + i}{(_layout.PreserveOrderedListMarkers ? list.Marker : '.')} ";
            else if (_layout.Bullets is { Count: > 0 } bullets) bullet = bullets[depth % bullets.Count];
            else bullet = list.Marker + " ";
            var task = item.TaskChecked is { } isChecked ? $"[{(isChecked ? 'x' : ' ')}] " : string.Empty;
            var markerWidth = Width(bullet) + Width(task);
            var prefixWidth = indent + markerWidth;
            var first = StyledText.Concat(Spaces(indent), new StyledText(bullet, bulletStyle), new StyledText(task, taskStyle));
            if (prefixWidth >= width)
            {
                lines.Add(first);
            }
            else
            {
                var continuation = Spaces(prefixWidth);
                var itemWidth = width - prefixWidth;
                var any = false;
                foreach (var child in item.Children)
                {
                    List<StyledText> childLines;
                    if (child is MarkdownList nested)
                    {
                        childLines = ListLines(nested, width, depth + 1, indent + (_layout.NestedListIndent > 0 ? _layout.NestedListIndent : markerWidth), text);
                        if (childLines.Count == 0) continue;
                        if (!any) { lines.Add(first); any = true; }
                        else if (_layout.BlankLineAfterBlocks && container == Container.LooseItem) lines.Add(s_blank);
                        lines.AddRange(childLines);
                        continue;
                    }
                    childLines = Block(child, itemWidth, text);
                    if (childLines.Count == 0) continue;
                    if (any && _layout.BlankLineAfterBlocks && container == Container.LooseItem) lines.Add(s_blank);
                    foreach (var line in childLines)
                    {
                        if (line.Count == 0) lines.Add(s_blank);
                        else lines.Add(StyledText.Concat(any ? continuation : first, line));
                        any = true;
                    }
                }
                if (!any) lines.Add(first);
            }
            if (!list.Tight && _layout.BlankLineAfterBlocks && i < list.Items.Count - 1) lines.Add(s_blank);
        }
        return lines;
    }

    // ---- Tables ------------------------------------------------------------------------------------

    private List<StyledText> TableLines(MarkdownTable table, int width, Style text, MarkdownSourceSpan? span)
    {
        var columns = table.Header.Count;
        if (columns == 0) return [];
        var header = Over(Over(text, _styles.TableHeader), _styles.Bold);
        var cells = new List<IReadOnlyList<StyledText>>(table.Rows.Count + 1)
        {
            table.Header.Select(cell => Inline(cell, header, width)).ToArray(),
        };
        foreach (var row in table.Rows)
            cells.Add(Enumerable.Range(0, columns).Select(c => c < row.Count ? Inline(row[c], text, width) : s_blank).ToArray());

        if (MarkdownTableLayout.ColumnWidths(cells, columns, width, _layout.TableMinColumnWidth) is { } widths)
            return MarkdownTableLayout.Grid(cells, table.Alignments, widths, _layout.TableRowDividers, Over(_plain, _styles.TableBorder), _plain);

        var raw = span is { } s && _source is not null && s.End <= _source.Length
            ? _source.Substring(s.Start, s.Length).Split('\n').Select(line => line.TrimEnd('\r'))
            : MarkdownTableLayout.SourceLines(table);
        var lines = new List<StyledText>();
        foreach (var line in raw) lines.AddRange(Wrap(new StyledText(line, text), width));
        return lines;
    }

    // ---- Inlines -----------------------------------------------------------------------------------

    private StyledText Inline(IReadOnlyList<MarkdownInline> inlines, Style style, int width)
    {
        var builder = new StyledTextBuilder();
        Inlines(builder, inlines, style, width);
        return builder.Build();
    }

    private void Inlines(StyledTextBuilder builder, IReadOnlyList<MarkdownInline> inlines, Style style, int width)
    {
        foreach (var inline in inlines) InlineNode(builder, inline, style, width);
    }

    private void InlineNode(StyledTextBuilder builder, MarkdownInline inline, Style style, int width)
    {
        switch (inline)
        {
            case MarkdownText t: builder.Append(t.Text, style); break;
            case MarkdownEmphasis e: Inlines(builder, e.Children, Over(style, _styles.Italic), width); break;
            case MarkdownStrong s: Inlines(builder, s.Children, Over(style, _styles.Bold), width); break;
            case MarkdownStrikethrough s: Inlines(builder, s.Children, Over(style, _styles.Strikethrough), width); break;
            case MarkdownCodeSpan c: builder.Append(c.Code, Over(style, _styles.Code)); break;
            case MarkdownLink l: LinkNode(builder, l.Destination, l.Children, null, style, width); break;
            case MarkdownAutolink a when _linkDepth > 0: builder.Append(a.Destination, style); break;
            case MarkdownAutolink a:
                {
                    var display = a.Destination.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? a.Destination[7..] : a.Destination;
                    var href = a.IsEmail && !a.Destination.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? "mailto:" + a.Destination : a.Destination;
                    LinkNode(builder, href, null, display, style, width);
                    break;
                }
            case MarkdownImage img: builder.Append(img.AltText.Length > 0 ? img.AltText : img.Destination, style); break;
            case MarkdownRawHtml h: builder.Append(h.Html, style); break;
            case MarkdownLineBreak b: builder.Append(b.Hard || _layout.PreserveSoftLineBreaks ? "\n" : " ", style); break;
            case MarkdownCustomInline c: CustomInlineNode(builder, c, style, width); break;
        }
    }

    private void LinkNode(StyledTextBuilder builder, string destination, IReadOnlyList<MarkdownInline>? children, string? plainText, Style style, int width)
    {
        var linkStyle = Over(Over(style, _styles.Link), _styles.Underline);
        var osc8 = _layout.Links == LinkDisplay.Osc8;
        if (osc8 && destination.Length > 0) linkStyle = linkStyle with { Link = destination };
        string label;
        if (children is not null)
        {
            _linkDepth++;
            Inlines(builder, children, linkStyle, width);
            _linkDepth--;
            label = MarkdownView.PlainText(children);
        }
        else
        {
            builder.Append(plainText ?? destination, linkStyle);
            label = plainText ?? destination;
        }
        if (osc8) return;
        var comparable = destination.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? destination[7..] : destination;
        if (label == destination || label == comparable) return;
        builder.Append($" ({destination})", Over(style, _styles.LinkUrl));
    }

    private void CustomInlineNode(StyledTextBuilder builder, MarkdownCustomInline node, Style style, int width)
    {
        if (node.Pending) { builder.Append(node.Raw, style); return; }
        if (_custom?.Invoke(node, width, style) is { } lines)
        {
            foreach (var line in lines) builder.Append(line);
            return;
        }
        builder.Append(node.Text, style);
    }
}
