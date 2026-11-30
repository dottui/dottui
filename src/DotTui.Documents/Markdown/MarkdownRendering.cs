// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>What <see cref="IMarkdownTransformer"/> is told about the render it takes part in.</summary>
/// <param name="AvailableWidth">The width, in columns, the Markdown will be laid out at.</param>
/// <param name="IsStreaming">Whether the text is still arriving (see <see cref="MarkdownBlockRenderer.Render(string, int, bool)"/>).</param>
/// <param name="Tag">The renderer's <see cref="MarkdownBlockRenderer.Tag"/>: whatever the application attached to it, such as the message being rendered.</param>
public readonly record struct MarkdownTransformContext(int AvailableWidth, bool IsStreaming, object? Tag);

/// <summary>Rewrites Markdown source before it is parsed, for example to turn a custom directive into plain Markdown at the width it will be shown at.</summary>
/// <remarks>Transformers run in the order they are listed in <see cref="MarkdownRendererOptions.Transformers"/>, each given the previous one's output. An exception thrown by a
/// transformer propagates out of <see cref="MarkdownBlockRenderer.Render(string, int, bool)"/>. The result is cached per (source, width, streaming), so a transformer
/// runs again only for a source or width it has not seen.</remarks>
public interface IMarkdownTransformer
{
    /// <summary>Returns the Markdown to render in place of <paramref name="markdown"/>.</summary>
    /// <param name="markdown">The source text.</param>
    /// <param name="context">The width and streaming state of this render.</param>
    /// <returns>The replacement source; return <paramref name="markdown"/> itself for no change.</returns>
    string Transform(string markdown, MarkdownTransformContext context);
}

/// <summary>Draws a node a <see cref="IMarkdownInlineExtension"/> or <see cref="IMarkdownBlockExtension"/> produced. Registered through <see cref="MarkdownRendererOptions.CustomRenderer"/>.</summary>
/// <param name="node">The <see cref="MarkdownCustomInline"/> or <see cref="MarkdownCustomBlock"/> to draw.</param>
/// <param name="width">The columns available to the node. A block renderer may use all of it; an inline one is spliced into running text and can ignore it.</param>
/// <param name="baseStyle">The style of the text around the node: lay your own styles over it.</param>
/// <returns>The lines to show, or null to show the node's <c>Text</c> in <paramref name="baseStyle"/>. For a block the lines are used as they are (not wrapped); for an
/// inline node their runs are joined without a separator and spliced into the surrounding text, so return one line.</returns>
/// <remarks>A node with <c>Pending</c> set is never given to the renderer: it is shown as its <c>Raw</c> source in the surrounding style until the construct closes.</remarks>
public delegate IReadOnlyList<StyledText>? MarkdownCustomRenderer(MarkdownNode node, int width, Style baseStyle);

/// <summary>The hooks of a <see cref="MarkdownBlockRenderer"/> that are about Markdown content rather than looks.</summary>
public sealed record MarkdownRendererOptions
{
    /// <summary>Source rewriters, run in order before parsing; null for none.</summary>
    public IReadOnlyList<IMarkdownTransformer>? Transformers { get; init; } = null;
    /// <summary>Draws extension nodes; null shows their <c>Text</c>.</summary>
    public MarkdownCustomRenderer? CustomRenderer { get; init; } = null;
    /// <summary>Parse limits and extensions (<see cref="MarkdownParseOptions.InlineExtensions"/>, <see cref="MarkdownParseOptions.StrictStrikethrough"/>); null for the defaults.</summary>
    public MarkdownParseOptions? Parse { get; init; } = null;
}
