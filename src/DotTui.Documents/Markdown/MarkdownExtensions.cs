// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;

namespace DotTui.Documents;

/// <summary>Teaches the inline parser a custom construct (for example <c>$x^2$</c> maths) that starts at a trigger character.
/// Registered through <see cref="MarkdownParseOptions.InlineExtensions"/>.</summary>
/// <remarks>The parser offers an extension its candidate whenever it reaches <see cref="Trigger"/> in running text. A
/// backslash-escaped trigger and text inside code spans are never offered. Extensions are tried in registration order and the
/// first one that accepts wins; a declined candidate is parsed as ordinary CommonMark.</remarks>
public interface IMarkdownInlineExtension
{
    /// <summary>The character at which the parser offers a candidate to <see cref="TryParse"/>.</summary>
    char Trigger { get; }

    /// <summary>Tries to parse a custom inline node at the start of <paramref name="s"/>.</summary>
    /// <param name="s">The rest of the enclosing block's inline text, starting at the trigger character.</param>
    /// <param name="atEnd"><see langword="true"/> when <paramref name="s"/> reaches the end of the whole input, so a construct that is not
    /// yet terminated may still be growing (streaming); the extension may then return a node with
    /// <see cref="MarkdownCustomInline.Pending"/> set. <see langword="false"/> means more text follows the candidate.</param>
    /// <param name="consumed">The number of characters of <paramref name="s"/> the node covers; must be between 1 and <c>s.Length</c>.</param>
    /// <param name="node">The parsed node.</param>
    /// <returns><see langword="true"/> to accept the candidate; <see langword="false"/> to leave it to CommonMark.</returns>
    bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [NotNullWhen(true)] out MarkdownCustomInline? node);
}

/// <summary>Teaches the block parser a custom construct (for example a <c>$$ ... $$</c> maths block) that starts at the first
/// non-blank character of a line. Registered through <see cref="MarkdownParseOptions.BlockExtensions"/>.</summary>
/// <remarks>Extensions are offered every line that could start a block, before any CommonMark block start is considered
/// (so an extension may even interrupt a paragraph). A line indented four or more columns and a line inside a fenced code
/// block or an HTML block are never offered. Extensions are tried in registration order and the first one that accepts wins.
/// <para>At the top level of the document <c>s</c> runs to the end of the input, so an extension can consume several lines;
/// text of the final consumed line that follows <c>consumed</c> is parsed as a fresh line. Inside block quotes and list items
/// the extension sees only the remainder of the current line and must consume all of it (trailing whitespace aside),
/// otherwise the candidate is ignored.</para></remarks>
public interface IMarkdownBlockExtension
{
    /// <summary>Tries to parse a custom block node at the start of <paramref name="s"/>.</summary>
    /// <param name="s">The source starting at the first non-blank character of the line.</param>
    /// <param name="atEnd"><see langword="true"/> when <paramref name="s"/> reaches the end of the whole input (always the case at the top level),
    /// so an unterminated construct may still be growing; the extension may then return a node with <see cref="MarkdownCustomBlock.Pending"/> set.</param>
    /// <param name="consumed">The number of characters of <paramref name="s"/> the node covers; must be between 1 and <c>s.Length</c>.</param>
    /// <param name="node">The parsed node.</param>
    /// <returns><see langword="true"/> to accept the candidate; <see langword="false"/> to leave it to CommonMark.</returns>
    bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, [NotNullWhen(true)] out MarkdownCustomBlock? node);
}

/// <summary>An inline node produced by an <see cref="IMarkdownInlineExtension"/>.</summary>
/// <param name="Kind">The extension-defined node kind, for example <c>"latex"</c>.</param>
/// <param name="Raw">The source text the node covers.</param>
/// <param name="Text">The node's display text (what a renderer without a custom renderer shows).</param>
/// <param name="Pending">True while the construct is unterminated at the end of the input and may still be growing.</param>
public sealed record MarkdownCustomInline(string Kind, string Raw, string Text, bool Pending) : MarkdownInline;

/// <summary>A block node produced by an <see cref="IMarkdownBlockExtension"/>.</summary>
/// <param name="Kind">The extension-defined node kind, for example <c>"latex-block"</c>.</param>
/// <param name="Raw">The source text the node covers.</param>
/// <param name="Text">The node's display text (what a renderer without a custom renderer shows).</param>
/// <param name="Pending">True while the construct is unterminated at the end of the input and may still be growing.</param>
public sealed record MarkdownCustomBlock(string Kind, string Raw, string Text, bool Pending) : MarkdownBlock;
