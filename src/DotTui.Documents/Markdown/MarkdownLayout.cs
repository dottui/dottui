// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>How <see cref="MarkdownBlockRenderer"/> shows a link.</summary>
public enum LinkDisplay
{
    /// <summary>The link text carries the destination as an OSC 8 hyperlink (<see cref="Style.Link"/>) and the URL is not printed. A terminal without
    /// hyperlink support shows just the text.</summary>
    Osc8,

    /// <summary>The URL is printed after the link text as <c>text (url)</c>, unless the text already is the URL (an autolink, or <c>mailto:</c>
    /// stripped). No hyperlink is attached, so it reads the same on every terminal.</summary>
    UrlAfterText,
}

/// <summary>The shape of rendered Markdown: which decorations a block gets, how lists are marked and how much space separates blocks.
/// The default is dotTUI's own look, close to the plain layout <see cref="MarkdownView"/> always had; <see cref="Pi"/> reproduces pi's.</summary>
public sealed record MarkdownLayout
{
    /// <summary>Whether a code block is bracketed by <c>```lang</c> and <c>```</c> lines (every code block, indented ones included). Default <see langword="false"/>.</summary>
    public bool ShowCodeFences { get; init; }

    /// <summary>Text put before each line of a code block. Default two spaces.</summary>
    public string CodeBlockIndent { get; init; } = "  ";

    /// <summary>The first heading level that gets a <c>#</c> prefix (<c>#</c> repeated by the level, then a space). Levels below it are drawn without one.
    /// Default 1: every heading is prefixed.</summary>
    public int HeadingPrefixFromLevel { get; init; } = 1;

    /// <summary>The marker of a bullet list item, including the space after it, by nesting depth (the list wraps around when it is shorter than the
    /// depth). Null keeps the source's marker character (<c>-</c>, <c>*</c> or <c>+</c>) followed by a space. Default null.</summary>
    public IReadOnlyList<string>? Bullets { get; init; }

    /// <summary>Text put before each line of a block quote. Default <c>"│ "</c>.</summary>
    public string QuotePrefix { get; init; } = "│ ";

    /// <summary>The glyph a thematic break is drawn with, repeated across the width. Default <c>"─"</c>.</summary>
    public string RuleGlyph { get; init; } = "─";

    /// <summary>How links are shown. Default <see cref="LinkDisplay.Osc8"/>.</summary>
    public LinkDisplay Links { get; init; } = LinkDisplay.Osc8;

    /// <summary>Whether a list keeps the source's delimiter (<c>1)</c> stays <c>1)</c>, and a bullet list shows its source marker when <see cref="Bullets"/>
    /// is null). When false every ordered item is <c>N.</c>. Numbers always count up from the list's start number: the syntax tree stores only the first one,
    /// so a source that numbers <c>4.</c> then <c>3.</c> renders <c>4.</c> then <c>5.</c>. Default <see langword="true"/>.</summary>
    public bool PreserveOrderedListMarkers { get; init; } = true;

    /// <summary>Whether a backslash that escapes punctuation stays in the output (<c>\"</c> is shown as <c>\"</c>). Only effective when the renderer parses the
    /// text itself (<see cref="MarkdownBlockRenderer.Render(string, int, bool)"/>), because a <see cref="MarkdownDocument"/> does not keep the backslash. Default <see langword="false"/>.</summary>
    public bool PreserveBackslashEscapes { get; init; }

    /// <summary>Whether one blank line follows each block that has another after it, and loose list items are separated by blank lines. Default
    /// <see langword="false"/>: blocks follow each other directly.</summary>
    public bool BlankLineAfterBlocks { get; init; }

    /// <summary>The narrowest a table column may be squeezed to before the table is shown as its source lines instead. Default 3.</summary>
    public int TableMinColumnWidth { get; init; } = 3;

    /// <summary>How far a nested list is indented from its parent list, in columns. 0 aligns it under the text of the parent item. Default 0.</summary>
    public int NestedListIndent { get; init; }

    /// <summary>Whether a line break inside a paragraph (a newline in the source) stays a line break. When false it is a space and the paragraph reflows.
    /// Hard breaks (a trailing backslash or two spaces) are always line breaks. Default <see langword="false"/>.</summary>
    public bool PreserveSoftLineBreaks { get; init; }

    /// <summary>The widest a thematic break is drawn, in columns. Default <see cref="int.MaxValue"/>: the full width.</summary>
    public int RuleMaxWidth { get; init; } = int.MaxValue;

    /// <summary>Whether a divider line is drawn between table body rows, not only under the header. Default <see langword="false"/>.</summary>
    public bool TableRowDividers { get; init; }

    /// <summary>pi's layout: fences shown, a two-space code indent, <c>#</c> prefixes from level 3, <c>- </c> bullets, four-column list nesting, normalised ordered
    /// markers, a blank line between blocks, soft line breaks kept, rules at most 80 columns, a divider between every table row and tables squeezed down to one column
    /// per cell before the raw fallback. The ported <c>markdown.test.ts</c> cases define it.</summary>
    public static MarkdownLayout Pi { get; } = new()
    {
        ShowCodeFences = true,
        CodeBlockIndent = "  ",
        HeadingPrefixFromLevel = 3,
        Bullets = Array.AsReadOnly(["- "]),
        QuotePrefix = "│ ",
        RuleGlyph = "─",
        Links = LinkDisplay.Osc8,
        PreserveOrderedListMarkers = false,
        PreserveBackslashEscapes = false,
        BlankLineAfterBlocks = true,
        TableMinColumnWidth = 1,
        NestedListIndent = 4,
        PreserveSoftLineBreaks = true,
        RuleMaxWidth = 80,
        TableRowDividers = true,
    };
}
