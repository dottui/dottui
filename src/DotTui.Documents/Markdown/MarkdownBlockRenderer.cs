// SPDX-License-Identifier: MIT

using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

/// <summary>Turns Markdown into styled, width-fitted lines: themed emphasis and links, wrapped lists and block quotes, highlighted code blocks and
/// width-aware tables. The lines are plain <see cref="StyledText"/> values, so they can be painted by <see cref="MarkdownContent"/>, written above an inline viewport,
/// or drawn by anything else.</summary>
/// <remarks>
/// <para>A renderer is immutable apart from its cache: the styles, layout, highlighter provider and options are fixed at construction, so a theme change means building
/// a new renderer (<see cref="MarkdownContent"/> does that itself). One renderer can be shared by several views and threads.</para>
/// <para>The text overload caches its result, an LRU of 64 entries keyed by (source, width, streaming), so repainting an unchanged message costs a dictionary lookup.
/// A source that ends in a partial closing fence (<c>``</c> of an unclosed <c>```</c> block) is shown with the fence line not yet in the code, so a streamed code block does not
/// grow a stray line before its closing fence arrives.</para>
/// </remarks>
public sealed class MarkdownBlockRenderer
{
    private const int CacheCapacity = 64;

    private readonly MarkdownParseOptions _parse;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(string Markdown, int Width, bool IsStreaming), LinkedListNode<CacheEntry>> _cache = [];
    private readonly LinkedList<CacheEntry> _recent = new();

    private readonly record struct CacheEntry((string Markdown, int Width, bool IsStreaming) Key, IReadOnlyList<StyledText> Lines);

    /// <summary>Creates a renderer.</summary>
    /// <param name="styles">The styles of each element, usually <see cref="MarkdownStyles.FromTheme(Theme)"/>.</param>
    /// <param name="layout">How blocks are decorated and spaced; null for the default <see cref="MarkdownLayout"/>.</param>
    /// <param name="code">Resolves a code fence's language to a highlighter, for example a <c>TextMateHighlighterProvider</c>; null, or a language it does not know, shows the code in <see cref="MarkdownStyles.CodeBlock"/> unhighlighted.</param>
    /// <param name="options">Source transformers, a renderer for extension nodes and parse options; null for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="styles"/> is null.</exception>
    public MarkdownBlockRenderer(MarkdownStyles styles, MarkdownLayout? layout = null, ISyntaxHighlighterProvider? code = null, MarkdownRendererOptions? options = null)
    {
        Styles = styles ?? throw new ArgumentNullException(nameof(styles));
        Layout = layout ?? new MarkdownLayout();
        CodeHighlighter = code;
        Options = options ?? new MarkdownRendererOptions();
        var parse = Options.Parse ?? MarkdownParseOptions.Default;
        _parse = parse with { PreserveBackslashEscapes = Layout.PreserveBackslashEscapes, BareAutolinks = parse.Gfm };
    }

    /// <summary>The styles this renderer draws with.</summary>
    public MarkdownStyles Styles { get; }

    /// <summary>The layout this renderer follows.</summary>
    public MarkdownLayout Layout { get; }

    /// <summary>The options this renderer was built with.</summary>
    public MarkdownRendererOptions Options { get; }

    /// <summary>The highlighter provider code blocks are resolved through, or null.</summary>
    public ISyntaxHighlighterProvider? CodeHighlighter { get; }

    /// <summary>The style every paragraph, list item and table cell starts from, before <see cref="MarkdownStyles.Text"/> is laid over it: for example a muted, italic style for a
    /// model's reasoning. Headings, block quotes and code keep only its background. Default <see cref="Style.Default"/>.</summary>
    public Style BaseStyle { get; init; } = Style.Default;

    /// <summary>An application value handed to every <see cref="IMarkdownTransformer"/> as <see cref="MarkdownTransformContext.Tag"/>. It is not part of the cache key: use one renderer per tag value.</summary>
    public object? Tag { get; init; }

    /// <summary>The parse options this renderer uses (<see cref="MarkdownRendererOptions.Parse"/> with <see cref="MarkdownLayout.PreserveBackslashEscapes"/> applied).</summary>
    internal MarkdownParseOptions ParseOptions => _parse;

    /// <summary>Renders Markdown source at <paramref name="width"/>: runs the transformers, parses, lays out.</summary>
    /// <param name="markdown">The Markdown source.</param>
    /// <param name="width">The columns available; at least 1.</param>
    /// <param name="isStreaming">Whether more text is still to come. Only transformers see it, and it is part of the cache key.</param>
    /// <returns>The lines, none wider than <paramref name="width"/> except an unbreakable character or a line a custom renderer returned; empty for blank input. The list is cached and must not be modified.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="markdown"/> is null.</exception>
    /// <exception cref="MarkdownLimitException">The text exceeds a limit in <see cref="MarkdownRendererOptions.Parse"/>.</exception>
    public IReadOnlyList<StyledText> Render(string markdown, int width, bool isStreaming = false)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        width = Math.Max(1, width);
        var key = (markdown, width, isStreaming);
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var hit))
            {
                _recent.Remove(hit);
                _recent.AddFirst(hit);
                return hit.Value.Lines;
            }
        }

        var lines = RenderUncached(markdown, width, isStreaming);
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var existing)) { _recent.Remove(existing); _cache.Remove(key); }
            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, lines));
            _recent.AddFirst(node);
            _cache[key] = node;
            if (_cache.Count > CacheCapacity)
            {
                var oldest = _recent.Last!;
                _recent.RemoveLast();
                _cache.Remove(oldest.Value.Key);
            }
        }
        return lines;
    }

    /// <summary>Renders an already parsed document at <paramref name="width"/>. Transformers do not run and nothing is cached.</summary>
    /// <param name="document">The document to lay out.</param>
    /// <param name="width">The columns available; at least 1.</param>
    /// <returns>The lines, as for <see cref="Render(string, int, bool)"/>.</returns>
    /// <remarks>A document does not keep its source, so blank lines the source had after a list or an HTML block are not known and <see cref="MarkdownLayout.BlankLineAfterBlocks"/>
    /// puts one after each, and <see cref="MarkdownLayout.PreserveBackslashEscapes"/> has no effect.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public IReadOnlyList<StyledText> Render(MarkdownDocument document, int width)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new MarkdownBlockFormatter(this, document, null).Format(document, width);
    }

    /// <summary>Lays out a document parsed from <paramref name="source"/>, which lets the blank-line rules and the table fallback use the source text.</summary>
    internal IReadOnlyList<StyledText> Render(MarkdownDocument document, string source, int width)
        => new MarkdownBlockFormatter(this, document, source).Format(document, width);

    /// <summary>Lays out what <paramref name="parser"/> has parsed so far, as <see cref="Render(string, int, bool)"/> would lay out its <see cref="IncrementalMarkdownParser.Source"/>
    /// (without the transformers). <paramref name="parser"/> must have been built with <see cref="ParseOptions"/>.</summary>
    internal IReadOnlyList<StyledText> Render(IncrementalMarkdownParser parser, int width)
    {
        var source = parser.Source;
        if (string.IsNullOrWhiteSpace(source)) return [];
        return Render(MarkdownPartialFence.Stabilize(parser.Document, source, _parse), source, width);
    }

    /// <summary>Runs the transformers over <paramref name="markdown"/>.</summary>
    internal string Transform(string markdown, int width, bool isStreaming)
    {
        if (Options.Transformers is not { Count: > 0 } transformers) return markdown;
        var context = new MarkdownTransformContext(width, isStreaming, Tag);
        foreach (var transformer in transformers) markdown = transformer.Transform(markdown, context);
        return markdown;
    }

    private IReadOnlyList<StyledText> RenderUncached(string markdown, int width, bool isStreaming)
    {
        var text = Transform(markdown, width, isStreaming);
        if (string.IsNullOrWhiteSpace(text)) return [];
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var document = MarkdownPartialFence.Stabilize(CommonMarkParser.Parse(text, _parse, null), text, _parse);
        return Render(document, text, width);
    }
}
