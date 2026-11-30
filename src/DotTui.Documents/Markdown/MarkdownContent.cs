// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

/// <summary>A retained control that shows Markdown: it measures to the lines the text takes at the width it is offered, draws them in the application's theme, and can grow as a reply streams in.</summary>
/// <remarks>
/// <para>The control renders through a <see cref="MarkdownBlockRenderer"/>: the one in <see cref="Renderer"/>, or by default one built from the application's theme
/// (<see cref="MarkdownStyles.FromTheme(Theme)"/>) that is rebuilt whenever <c>Application.Theme</c> changes. It measures at the width it is offered (80 columns when the width
/// is unbounded, <see cref="DefaultUnconstrainedWidth"/>) and draws at the width it is arranged in, keeping the lines of the last width, text and renderer until one of them changes.
/// Only the rows that intersect the frame's area are drawn, so a long message in a scrolling parent costs nothing off screen.</para>
/// <para>Text added with <see cref="Append"/> is parsed incrementally (see <see cref="IncrementalMarkdownParser"/>), so a long reply streaming in does not reparse everything
/// on each chunk. Setting <see cref="IsStreaming"/> to <see langword="false"/> finishes the text with one full parse. A renderer with transformers renders the whole text each time
/// instead, because a transformer may rewrite any of it.</para>
/// <para>Text that exceeds the parse limits of the renderer's options is shown as plain wrapped text.</para>
/// </remarks>
public class MarkdownContent : Control
{
    /// <summary>The width the text is laid out at when the parent gives it no width limit: 80 columns.</summary>
    public const int DefaultUnconstrainedWidth = 80;

    private readonly StringBuilder _text = new();
    private string? _markdown = string.Empty;
    private bool _isStreaming;
    private IncrementalMarkdownParser? _parser;
    private MarkdownParseOptions? _parserOptions;
    private long _version;

    private Application? _mountedApplication;
    private MarkdownBlockRenderer? _defaultRenderer;
    private Theme? _defaultRendererTheme;

    private IReadOnlyList<StyledText> _lines = [];
    private int _linesWidth = -1;
    private long _linesVersion = -1;
    private MarkdownBlockRenderer? _linesRenderer;
    private bool _linesStreaming;

    /// <summary>The renderer to draw with. Null (the default) builds one from the application's theme, <see cref="Layout"/>, <see cref="CodeHighlighter"/> and <see cref="RendererOptions"/>.</summary>
    public MarkdownBlockRenderer? Renderer { get; init; }

    /// <summary>The layout of the default renderer; null for dotTUI's own look. Not used when <see cref="Renderer"/> is set.</summary>
    public MarkdownLayout? Layout { get; init; }

    /// <summary>Resolves code fence languages for the default renderer, for example a <c>TextMateHighlighterProvider</c>; null draws code unhighlighted. Not used when <see cref="Renderer"/> is set.</summary>
    public ISyntaxHighlighterProvider? CodeHighlighter { get; init; }

    /// <summary>The transformers, custom renderer and parse options of the default renderer. Not used when <see cref="Renderer"/> is set.</summary>
    public MarkdownRendererOptions? RendererOptions { get; init; }

    /// <summary>The Markdown source. Setting it replaces the text and starts parsing afresh.</summary>
    public string Markdown
    {
        get => _markdown ??= _text.ToString();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _text.Clear().Append(value);
            _markdown = value;
            _parser = null;
            Changed();
        }
    }

    /// <summary>Adds <paramref name="chunk"/> to the end of <see cref="Markdown"/> and invalidates the control. Only the end of the text is parsed again.</summary>
    /// <param name="chunk">The text to add; it may end anywhere.</param>
    /// <exception cref="ArgumentNullException"><paramref name="chunk"/> is null.</exception>
    public void Append(string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (chunk.Length == 0) return;
        _text.Append(chunk);
        _markdown = null;
        _parser?.Append(chunk);
        Changed();
    }

    /// <summary>Whether more text is still to come. While true the transformers are told so and the text is parsed incrementally; setting it to false completes the text with one full parse.</summary>
    public bool IsStreaming
    {
        get => _isStreaming;
        set
        {
            if (_isStreaming == value) return;
            _isStreaming = value;
            if (!value) _parser?.Complete();
            Changed();
        }
    }

    /// <inheritdoc/>
    protected override void OnMounted() => _mountedApplication = Application;

    /// <inheritdoc/>
    protected override void OnUnmounted() => _mountedApplication = null;

    /// <inheritdoc/>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = available.MaxWidth is { } max ? (int)Math.Floor(max) : DefaultUnconstrainedWidth;
        if (width <= 0) return new DesiredSize(0, 0);
        var lines = Lines(width);
        var widest = 0;
        foreach (var line in lines) widest = Math.Max(widest, line.DisplayWidth());
        return new DesiredSize(Math.Min(widest, width), lines.Count);
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        if (Bounds.IsEmpty) return;
        var area = Bounds.Intersect(frame.Area);
        if (area.IsEmpty) return;
        var lines = Lines(Bounds.Width);
        var buffer = frame.Buffer;
        var last = Math.Min(lines.Count, area.Bottom - Bounds.Y);
        for (var row = area.Y - Bounds.Y; row < last; row++)
            MarkdownLinePainter.Paint(ref buffer, lines[row], area.X, Bounds.Y + row, area.X - Bounds.X, area.Width);
    }

    private void Changed()
    {
        _version++;
        Invalidate();
    }

    private MarkdownBlockRenderer CurrentRenderer()
    {
        if (Renderer is { } renderer) return renderer;
        var theme = _mountedApplication?.Theme ?? Theme.Dark;
        if (_defaultRenderer is null || !ReferenceEquals(_defaultRendererTheme, theme))
        {
            _defaultRenderer = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(theme), Layout, CodeHighlighter, RendererOptions);
            _defaultRendererTheme = theme;
        }
        return _defaultRenderer;
    }

    private IReadOnlyList<StyledText> Lines(int width)
    {
        width = Math.Max(1, width);
        var renderer = CurrentRenderer();
        if (_linesWidth == width && _linesVersion == _version && ReferenceEquals(_linesRenderer, renderer) && _linesStreaming == _isStreaming) return _lines;

        IReadOnlyList<StyledText> lines;
        try
        {
            if (renderer.Options.Transformers is { Count: > 0 }) lines = renderer.Render(Markdown, width, _isStreaming);
            else
            {
                if (_parser is null || _parserOptions != renderer.ParseOptions)
                {
                    _parserOptions = renderer.ParseOptions;
                    _parser = new IncrementalMarkdownParser(_parserOptions);
                    _parser.Append(Markdown);
                }
                lines = renderer.Render(_parser, width);
            }
        }
        catch (MarkdownLimitException)
        {
            _parser = null;
            lines = new StyledText(Markdown).Wrap(width);
        }

        _lines = lines;
        _linesWidth = width;
        _linesVersion = _version;
        _linesRenderer = renderer;
        _linesStreaming = _isStreaming;
        return lines;
    }
}
