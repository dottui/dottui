// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Documents;

/// <summary>The styles <see cref="MarkdownBlockRenderer"/> draws each Markdown element in. Every member is a <see cref="StylePatch"/> laid over
/// the text it applies to: foreground and background replace what is there, decorations add to it, so <c>**bold *and italic***</c> is bold and italic.</summary>
/// <param name="Text">Paragraph, list item and table cell text.</param>
/// <param name="Heading">Headings of level 2 and deeper (drawn bold).</param>
/// <param name="Heading1">Level 1 headings.</param>
/// <param name="Link">Link text (drawn underlined).</param>
/// <param name="LinkUrl">The <c>(url)</c> shown after a link's text with <see cref="LinkDisplay.UrlAfterText"/>.</param>
/// <param name="Code">Inline code spans.</param>
/// <param name="CodeBlock">Code block text; syntax highlighting lays its token styles over it.</param>
/// <param name="CodeBlockBorder">The fence lines around a code block.</param>
/// <param name="Quote">Block quote text (drawn italic).</param>
/// <param name="QuoteBorder">The bar before each line of a block quote.</param>
/// <param name="Rule">Thematic breaks.</param>
/// <param name="ListBullet">List bullets and ordered-list numbers.</param>
/// <param name="Bold">Added to strong emphasis (and headings).</param>
/// <param name="Italic">Added to emphasis (and block quotes).</param>
/// <param name="Strikethrough">Added to strikethrough text.</param>
/// <param name="Underline">Added to link text.</param>
/// <param name="TableBorder">Table borders and dividers.</param>
/// <param name="TableHeader">Table header cells (drawn bold).</param>
/// <param name="TaskMarker">The <c>[x]</c> or <c>[ ]</c> of a task list item.</param>
public sealed record MarkdownStyles(
    StylePatch Text,
    StylePatch Heading,
    StylePatch Heading1,
    StylePatch Link,
    StylePatch LinkUrl,
    StylePatch Code,
    StylePatch CodeBlock,
    StylePatch CodeBlockBorder,
    StylePatch Quote,
    StylePatch QuoteBorder,
    StylePatch Rule,
    StylePatch ListBullet,
    StylePatch Bold,
    StylePatch Italic,
    StylePatch Strikethrough,
    StylePatch Underline,
    StylePatch TableBorder,
    StylePatch TableHeader,
    StylePatch TaskMarker)
{
    /// <summary>Builds the styles from a theme's tokens: <see cref="ThemeToken.Text"/>, the Markdown tokens (<see cref="ThemeToken.MarkdownHeading"/>,
    /// <see cref="ThemeToken.MarkdownLink"/>, and so on), <see cref="ThemeToken.Border"/> for table borders and <see cref="ThemeToken.Title"/> for table headers.
    /// Level 1 headings add bold and underline to the heading patch. Bold, italic, strikethrough and underline are decoration-only patches.</summary>
    /// <param name="theme">The theme to read.</param>
    /// <returns>Styles that follow <paramref name="theme"/>; build a new renderer when the theme changes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="theme"/> is null.</exception>
    public static MarkdownStyles FromTheme(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var heading = theme.GetPatch(ThemeToken.MarkdownHeading);
        return new MarkdownStyles(
            Text: theme.GetPatch(ThemeToken.Text),
            Heading: heading,
            Heading1: heading with { Decorations = (heading.Decorations ?? TextDecorations.None) | TextDecorations.Bold | TextDecorations.Underline },
            Link: theme.GetPatch(ThemeToken.MarkdownLink),
            LinkUrl: theme.GetPatch(ThemeToken.MarkdownLinkUrl),
            Code: theme.GetPatch(ThemeToken.MarkdownCode),
            CodeBlock: theme.GetPatch(ThemeToken.MarkdownCodeBlock),
            CodeBlockBorder: theme.GetPatch(ThemeToken.MarkdownCodeBlockBorder),
            Quote: theme.GetPatch(ThemeToken.MarkdownQuote),
            QuoteBorder: theme.GetPatch(ThemeToken.MarkdownQuoteBorder),
            Rule: theme.GetPatch(ThemeToken.MarkdownRule),
            ListBullet: theme.GetPatch(ThemeToken.MarkdownListBullet),
            Bold: new StylePatch(Decorations: TextDecorations.Bold),
            Italic: new StylePatch(Decorations: TextDecorations.Italic),
            Strikethrough: new StylePatch(Decorations: TextDecorations.Strike),
            Underline: new StylePatch(Decorations: TextDecorations.Underline),
            TableBorder: theme.GetPatch(ThemeToken.Border),
            TableHeader: theme.GetPatch(ThemeToken.Title),
            TaskMarker: theme.GetPatch(ThemeToken.MarkdownListBullet));
    }
}
