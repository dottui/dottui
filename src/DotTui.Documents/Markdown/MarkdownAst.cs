// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>Base of every CommonMark AST node (block or inline). The tree is immutable; parsing builds it
/// once via mutable internal builders and never exposes them.</summary>
public abstract record MarkdownNode;
/// <summary>Base of every block-level CommonMark node: paragraphs, headings, lists, code blocks and the like.</summary>
public abstract record MarkdownBlock : MarkdownNode;
/// <summary>Base of every inline CommonMark node produced within a block's text: runs, emphasis, links and the like.</summary>
public abstract record MarkdownInline : MarkdownNode;

/// <summary>A fully parsed CommonMark document: its top-level blocks plus every resolved link reference definition.</summary>
/// <param name="Blocks">The document's top-level block nodes, in source order.</param>
/// <param name="References">Resolved `[label]: destination "title"` link reference definitions, keyed by case-folded/whitespace-collapsed label.</param>
public sealed record MarkdownDocument(IReadOnlyList<MarkdownBlock> Blocks, IReadOnlyDictionary<string, LinkReference> References)
{
    /// <summary>The source span of each top-level block, parallel to <see cref="Blocks"/>; empty for a document that was not produced by the parser.
    /// A span starts at the first line of the block and ends after its last non-blank character, so it excludes the blank
    /// lines between blocks. Offsets index the string passed to <see cref="Parse"/> (before any line-ending normalisation).
    /// Blocks nested inside quotes and lists carry no spans.</summary>
    public IReadOnlyList<MarkdownSourceSpan> BlockSpans { get; init; } = [];

    /// <summary>Parses <paramref name="input"/> as CommonMark (optionally with GFM extensions) into a <see cref="MarkdownDocument"/>.</summary>
    /// <param name="input">The raw markdown source.</param>
    /// <param name="options">Parsing limits and extension flags, or <see cref="MarkdownParseOptions.Default"/> when omitted.</param>
    /// <returns>The parsed document.</returns>
    public static MarkdownDocument Parse(string input, MarkdownParseOptions? options = null) => CommonMarkParser.Parse(input, options ?? MarkdownParseOptions.Default);
}

/// <summary>A range of the Markdown source text.</summary>
/// <param name="Start">The zero-based UTF-16 offset of the first character.</param>
/// <param name="Length">The number of UTF-16 code units.</param>
public readonly record struct MarkdownSourceSpan(int Start, int Length)
{
    /// <summary>The offset one past the last character.</summary>
    public int End => Start + Length;
}

/// <summary>A resolved `[label]: destination "title"` link reference definition, keyed by
/// case-folded/whitespace-collapsed label per the CommonMark link-label matching rule.</summary>
/// <param name="Label">The reference label as written (before case-folding/whitespace collapsing for lookup).</param>
/// <param name="Destination">The link destination.</param>
/// <param name="Title">The optional link title.</param>
public sealed record LinkReference(string Label, string Destination, string? Title);

/// <summary>Limits and extension flags applied while parsing a <see cref="MarkdownDocument"/>.</summary>
public sealed record MarkdownParseOptions
{
    /// <summary>The maximum nesting depth for container blocks (block quotes, list items) before parsing fails.</summary>
    public int MaxNestingDepth { get; init; } = 256;
    /// <summary>The maximum accepted input size in bytes.</summary>
    public int MaxInputBytes { get; init; } = 16 * 1024 * 1024;
    /// <summary>The maximum accepted length in bytes for a link destination or title.</summary>
    public int MaxLinkTargetBytes { get; init; } = 8 * 1024;
    /// <summary>Whether to enable GitHub Flavored Markdown extensions (tables, strikethrough, task lists, autolinks).</summary>
    public bool Gfm { get; init; } = true;
    /// <summary>When true (and <see cref="Gfm"/> is on) only a run of exactly two tildes delimits strikethrough, the opener must be followed and the closer preceded by non-whitespace, and a single <c>~</c> or a run of three or more is literal text (the behaviour of pi's marked configuration).</summary>
    public bool StrictStrikethrough { get; init; } = false;
    /// <summary>Custom inline constructs, tried in order when the inline parser reaches an extension's trigger; null or empty for none.</summary>
    public IReadOnlyList<IMarkdownInlineExtension>? InlineExtensions { get; init; } = null;
    /// <summary>Custom block constructs, tried in order at each line's block start before the CommonMark block starts; null or empty for none.</summary>
    public IReadOnlyList<IMarkdownBlockExtension>? BlockExtensions { get; init; } = null;

    /// <summary>The default parse options: 256 levels of nesting, a 16 MiB input cap, 8 KiB link targets, GFM extensions enabled, no custom extensions.</summary>
    public static readonly MarkdownParseOptions Default = new();

    /// <summary>Keeps the backslash of an escaped punctuation character in the text (<c>\"</c> stays <c>\"</c>). Set by <see cref="MarkdownBlockRenderer"/> for <see cref="MarkdownLayout.PreserveBackslashEscapes"/>.</summary>
    internal bool PreserveBackslashEscapes { get; init; }

    /// <summary>Recognises bare <c>http://</c> and <c>https://</c> URLs and email addresses as autolinks (GFM extended autolinks). Off for <see cref="MarkdownDocument.Parse"/>, which follows the CommonMark corpus; on for <see cref="MarkdownBlockRenderer"/>.</summary>
    internal bool BareAutolinks { get; init; }
}

/// <summary>Thrown when parsing exceeds a configured <see cref="MarkdownParseOptions"/> limit.</summary>
/// <param name="message">The exception message.</param>
public sealed class MarkdownLimitException(string message) : InvalidOperationException(message);

// ---- Block nodes -----------------------------------------------------------------------------

/// <summary>A paragraph: one or more contiguous lines of text, parsed as inline content.</summary>
/// <param name="Inlines">The paragraph's inline content.</param>
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
/// <summary>An ATX (<c>#</c>-prefixed) or setext (underlined) heading.</summary>
/// <param name="Level">The heading level, 1 through 6.</param>
/// <param name="Inlines">The heading's inline content.</param>
public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
/// <summary>A thematic break (horizontal rule), e.g. a line of three or more <c>-</c>, <c>*</c> or <c>_</c> characters.</summary>
public sealed record MarkdownThematicBreak : MarkdownBlock;
/// <summary>A block quote (<c>&gt;</c>-prefixed lines), containing nested block content.</summary>
/// <param name="Children">The quoted block content.</param>
public sealed record MarkdownBlockQuote(IReadOnlyList<MarkdownBlock> Children) : MarkdownBlock;
/// <summary>A fenced (```` ``` ````/<c>~~~</c>) or indented code block.</summary>
/// <param name="Info">The fenced code block's info string (typically a language tag), or null for an indented block or a fenced block with no info string.</param>
/// <param name="Code">The block's literal text content.</param>
/// <param name="Fenced">True for a fenced code block, false for an indented one.</param>
public sealed record MarkdownCodeBlock(string? Info, string Code, bool Fenced) : MarkdownBlock;
/// <summary>A raw HTML block, passed through verbatim.</summary>
/// <param name="Html">The block's raw HTML source.</param>
public sealed record MarkdownHtmlBlock(string Html) : MarkdownBlock;

/// <summary>Whether a <see cref="MarkdownList"/> is bullet (unordered) or ordered.</summary>
public enum MarkdownListKind
{
    /// <summary>A bullet (unordered) list, e.g. marked with <c>-</c>, <c>*</c> or <c>+</c>.</summary>
    Bullet,

    /// <summary>An ordered list, e.g. marked with <c>1.</c> or <c>1)</c>.</summary>
    Ordered
}

/// <summary>One item of a <see cref="MarkdownList"/>.</summary>
/// <param name="Children">The item's block content.</param>
/// <param name="TaskChecked">For a GFM task list item, whether its checkbox is checked; null for a non-task item.</param>
public sealed record MarkdownListItem(IReadOnlyList<MarkdownBlock> Children, bool? TaskChecked = null);
/// <summary>A bullet or ordered list.</summary>
/// <param name="Kind">Whether the list is bullet or ordered.</param>
/// <param name="Marker">The marker shared by every item: the bullet character (<c>-</c>, <c>*</c>, <c>+</c>) for a bullet list, or the delimiter punctuation (<c>.</c> or <c>)</c>) for an ordered list.</param>
/// <param name="Start">The starting number for an ordered list (ignored for a bullet list).</param>
/// <param name="Tight">True when the list is "tight" (no blank lines between items, so item paragraphs render without surrounding spacing).</param>
/// <param name="Items">The list's items.</param>
public sealed record MarkdownList(MarkdownListKind Kind, char Marker, int Start, bool Tight, IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

/// <summary>The column alignment of a <see cref="MarkdownTable"/> column, from its header delimiter row.</summary>
public enum MarkdownTableAlignment
{
    /// <summary>No alignment was specified.</summary>
    None,

    /// <summary>Left alignment (<c>:---</c>).</summary>
    Left,

    /// <summary>Center alignment (<c>:---:</c>).</summary>
    Center,

    /// <summary>Right alignment (<c>---:</c>).</summary>
    Right
}

/// <summary>A GFM table.</summary>
/// <param name="Alignments">Each column's alignment, in column order.</param>
/// <param name="Header">The header row's cells, each a run of inline content.</param>
/// <param name="Rows">The body rows, each a list of cells, each a run of inline content.</param>
public sealed record MarkdownTable(IReadOnlyList<MarkdownTableAlignment> Alignments, IReadOnlyList<IReadOnlyList<MarkdownInline>> Header, IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;

// ---- Inline nodes ------------------------------------------------------------------------------

/// <summary>A run of literal text.</summary>
/// <param name="Text">The text content.</param>
public sealed record MarkdownText(string Text) : MarkdownInline;
/// <summary>Emphasized (<c>*italic*</c>) inline content.</summary>
/// <param name="Children">The emphasized inline content.</param>
public sealed record MarkdownEmphasis(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;
/// <summary>Strongly emphasized (<c>**bold**</c>) inline content.</summary>
/// <param name="Children">The strongly emphasized inline content.</param>
public sealed record MarkdownStrong(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;
/// <summary>GFM strikethrough (<c>~~text~~</c>) inline content.</summary>
/// <param name="Children">The struck-through inline content.</param>
public sealed record MarkdownStrikethrough(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;
/// <summary>An inline code span (<c>`code`</c>).</summary>
/// <param name="Code">The span's literal text content.</param>
public sealed record MarkdownCodeSpan(string Code) : MarkdownInline;
/// <summary>An inline link.</summary>
/// <param name="Destination">The link destination.</param>
/// <param name="Title">The optional link title.</param>
/// <param name="Children">The link's inline label content.</param>
public sealed record MarkdownLink(string Destination, string? Title, IReadOnlyList<MarkdownInline> Children) : MarkdownInline;
/// <summary>An inline image.</summary>
/// <param name="Destination">The image source.</param>
/// <param name="Title">The optional image title.</param>
/// <param name="AltText">The image's alt text, flattened from its inline label content.</param>
public sealed record MarkdownImage(string Destination, string? Title, string AltText) : MarkdownInline;
/// <summary>An autolink (<c>&lt;https://…&gt;</c> or a bare recognized URI/email).</summary>
/// <param name="Destination">The link destination.</param>
/// <param name="IsEmail">True when the autolink is an email address (rendered with a <c>mailto:</c> destination).</param>
public sealed record MarkdownAutolink(string Destination, bool IsEmail) : MarkdownInline;
/// <summary>A raw inline HTML tag, passed through verbatim.</summary>
/// <param name="Html">The tag's raw HTML source.</param>
public sealed record MarkdownRawHtml(string Html) : MarkdownInline;
/// <summary>A line break within a paragraph.</summary>
/// <param name="Hard">True for a hard line break (backslash or two-or-more trailing spaces), false for a soft line break (a single newline).</param>
public sealed record MarkdownLineBreak(bool Hard) : MarkdownInline;
