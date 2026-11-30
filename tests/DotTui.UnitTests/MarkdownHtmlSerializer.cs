// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Documents;

namespace DotTui.UnitTests;

/// <summary>Test-only canonical HTML serializer for the CommonMark AST, used exclusively to compare
/// against the official spec.json conformance fixtures (tests/DotTui.UnitTests/MarkdownConformanceTests.cs).
/// Never shipped: terminal rendering (MarkdownView) never emits HTML/escapes - this exists purely so
/// conformance testing is not confused with terminal-wrapping concerns.</summary>
internal static class MarkdownHtmlSerializer
{
    public static string Render(MarkdownDocument doc)
    {
        var sb = new StringBuilder();
        RenderBlocks(doc.Blocks, sb);
        return sb.ToString();
    }

    private static void RenderBlocks(IReadOnlyList<MarkdownBlock> blocks, StringBuilder sb)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownParagraph p: sb.Append("<p>"); RenderInlines(p.Inlines, sb); sb.Append("</p>\n"); break;
                case MarkdownHeading h: sb.Append($"<h{h.Level}>"); RenderInlines(h.Inlines, sb); sb.Append($"</h{h.Level}>\n"); break;
                case MarkdownThematicBreak: sb.Append("<hr />\n"); break;
                case MarkdownCodeBlock cb:
                    sb.Append("<pre><code");
                    if (cb.Fenced && cb.Info is { Length: > 0 } info) sb.Append($" class=\"language-{EscapeHtml(info.Split(' ', '\t')[0], false)}\"");
                    sb.Append('>').Append(EscapeHtml(cb.Code, false)).Append("</code></pre>\n");
                    break;
                case MarkdownHtmlBlock hb: sb.Append(hb.Html).Append('\n'); break;
                case MarkdownBlockQuote bq: sb.Append("<blockquote>\n"); RenderBlocks(bq.Children, sb); sb.Append("</blockquote>\n"); break;
                case MarkdownList list:
                    {
                        var tag = list.Kind == MarkdownListKind.Ordered ? "ol" : "ul";
                        sb.Append('<').Append(tag);
                        if (list.Kind == MarkdownListKind.Ordered && list.Start != 1) sb.Append($" start=\"{list.Start}\"");
                        sb.Append(">\n");
                        foreach (var item in list.Items) RenderListItem(item, list.Tight, sb);
                        sb.Append("</").Append(tag).Append(">\n");
                        break;
                    }
                case MarkdownTable table:
                    {
                        sb.Append("<table>\n<thead>\n<tr>\n");
                        for (var c = 0; c < table.Header.Count; c++) { sb.Append(AlignedCellTag("th", table.Alignments, c)); RenderInlines(table.Header[c], sb); sb.Append("</th>\n"); }
                        sb.Append("</tr>\n</thead>\n");
                        if (table.Rows.Count > 0)
                        {
                            sb.Append("<tbody>\n");
                            foreach (var row in table.Rows)
                            {
                                sb.Append("<tr>\n");
                                for (var c = 0; c < row.Count; c++) { sb.Append(AlignedCellTag("td", table.Alignments, c)); RenderInlines(row[c], sb); sb.Append("</td>\n"); }
                                sb.Append("</tr>\n");
                            }
                            sb.Append("</tbody>\n");
                        }
                        sb.Append("</table>\n");
                        break;
                    }
            }
        }
    }

    private static string AlignedCellTag(string tag, IReadOnlyList<MarkdownTableAlignment> alignments, int col)
    {
        var align = col < alignments.Count ? alignments[col] : MarkdownTableAlignment.None;
        var style = align switch { MarkdownTableAlignment.Left => " style=\"text-align: left\"", MarkdownTableAlignment.Center => " style=\"text-align: center\"", MarkdownTableAlignment.Right => " style=\"text-align: right\"", _ => "" };
        return $"<{tag}{style}>";
    }

    private static void RenderListItem(MarkdownListItem item, bool tight, StringBuilder sb)
    {
        sb.Append("<li>");
        if (item.TaskChecked is { } isChecked) sb.Append($"<input type=\"checkbox\" disabled=\"\" {(isChecked ? "checked=\"\" " : "")}/> ");
        if (tight)
        {
            if (item.Children.Count > 0) RenderTightItemContent(item.Children, sb);
        }
        else
        {
            sb.Append('\n');
            RenderBlocks(item.Children, sb);
        }
        sb.Append("</li>\n");
    }

    private static void RenderTightItemContent(IReadOnlyList<MarkdownBlock> children, StringBuilder sb)
    {
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i] is MarkdownParagraph p) RenderInlines(p.Inlines, sb);
            else { var inner = new StringBuilder(); RenderBlocks([children[i]], inner); sb.Append(inner.ToString().TrimEnd('\n')); }
            if (i < children.Count - 1 && children[i] is MarkdownParagraph) sb.Append('\n');
        }
    }

    private static void RenderInlines(IReadOnlyList<MarkdownInline> inlines, StringBuilder sb)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case MarkdownText t: sb.Append(EscapeHtml(t.Text, false)); break;
                case MarkdownEmphasis e: sb.Append("<em>"); RenderInlines(e.Children, sb); sb.Append("</em>"); break;
                case MarkdownStrong s: sb.Append("<strong>"); RenderInlines(s.Children, sb); sb.Append("</strong>"); break;
                case MarkdownStrikethrough s: sb.Append("<del>"); RenderInlines(s.Children, sb); sb.Append("</del>"); break;
                case MarkdownCodeSpan c: sb.Append("<code>").Append(EscapeHtml(c.Code, false)).Append("</code>"); break;
                case MarkdownLink l:
                    sb.Append("<a href=\"").Append(EscapeUrl(l.Destination)).Append('"');
                    if (l.Title is { } t2) sb.Append(" title=\"").Append(EscapeHtml(t2, true)).Append('"');
                    sb.Append('>'); RenderInlines(l.Children, sb); sb.Append("</a>");
                    break;
                case MarkdownImage img:
                    sb.Append("<img src=\"").Append(EscapeUrl(img.Destination)).Append("\" alt=\"").Append(EscapeHtml(img.AltText, true)).Append('"');
                    if (img.Title is { } t3) sb.Append(" title=\"").Append(EscapeHtml(t3, true)).Append('"');
                    sb.Append(" />");
                    break;
                case MarkdownAutolink a:
                    var href = a.IsEmail ? "mailto:" + a.Destination : a.Destination;
                    sb.Append("<a href=\"").Append(EscapeUrl(href)).Append("\">").Append(EscapeHtml(a.Destination, false)).Append("</a>");
                    break;
                case MarkdownRawHtml h: sb.Append(h.Html); break;
                case MarkdownLineBreak b: sb.Append(b.Hard ? "<br />\n" : "\n"); break;
            }
        }
    }

    private static string EscapeHtml(string s, bool isAttribute)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' when isAttribute => "&quot;", _ => c.ToString() });
        return sb.ToString();
    }

    private static string EscapeUrl(string url)
    {
        var sb = new StringBuilder(url.Length);
        foreach (var b in Encoding.UTF8.GetBytes(url))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-_.~!*'();:@&=+$,/?#[]%".IndexOf(c) >= 0)) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString().Replace("&", "&amp;", StringComparison.Ordinal);
    }
}
