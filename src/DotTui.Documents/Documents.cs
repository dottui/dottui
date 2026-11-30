// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.Documents;

using DotTui;

/// <summary>Draws a parsed <see cref="MarkdownDocument"/> through a <see cref="MarkdownBlockRenderer"/>: headings, wrapped paragraphs, lists, block quotes, code blocks, thematic breaks
/// and tables laid out to the width of the drawing <see cref="Rect"/>, in the dark theme's Markdown styles unless <see cref="Renderer"/> says otherwise.</summary>
/// <remarks>The lines are laid out once per width and kept between frames. For a retained control that follows the application's theme, use <see cref="MarkdownContent"/>.</remarks>
public sealed class MarkdownView : IWidget
{
    private static readonly MarkdownBlockRenderer s_default = new(MarkdownStyles.FromTheme(Theme.Dark));
    private int _width = -1;
    private IReadOnlyList<StyledText> _lines = [];

    /// <summary>The parsed document this view renders.</summary>
    public MarkdownDocument Document { get; }
    /// <summary>The renderer that lays the document out: its styles, layout and code highlighting. Null (the default) uses <see cref="MarkdownStyles.FromTheme(Theme)"/> of <see cref="Theme.Dark"/> and the default <see cref="MarkdownLayout"/>.</summary>
    public MarkdownBlockRenderer? Renderer { get; init; }
    /// <summary>Creates a view over an already-parsed <paramref name="document"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public MarkdownView(MarkdownDocument document) => Document = document ?? throw new ArgumentNullException(nameof(document));
    /// <summary>Renders <see cref="Document"/>'s blocks into <paramref name="buffer"/>, wrapped to <paramref name="area"/>'s width and clipped to its height.
    /// A custom block is drawn by the renderer's custom renderer, or as its <c>Text</c>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.IsEmpty) return;
        if (_width != area.Width)
        {
            _lines = (Renderer ?? s_default).Render(Document, area.Width);
            _width = area.Width;
        }
        MarkdownLinePainter.Paint(ref buffer, _lines, area);
    }
    /// <summary>Concatenates the rendered plain text of a run of inline nodes, discarding all styling.</summary>
    /// <param name="inlines">The inline nodes to flatten.</param>
    /// <returns>The plain-text concatenation of <paramref name="inlines"/>.</returns>
    public static string PlainText(IReadOnlyList<MarkdownInline> inlines) => string.Concat(inlines.Select(PlainTextOne));
    private static string PlainTextOne(MarkdownInline inline) => inline switch
    {
        MarkdownText t => t.Text,
        MarkdownEmphasis e => PlainText(e.Children),
        MarkdownStrong s => PlainText(s.Children),
        MarkdownStrikethrough s => PlainText(s.Children),
        MarkdownCodeSpan c => c.Code,
        MarkdownLink l => PlainText(l.Children),
        MarkdownImage img => img.AltText,
        MarkdownAutolink a => a.Destination,
        MarkdownRawHtml h => h.Html,
        MarkdownLineBreak => " ",
        MarkdownCustomInline c => c.Text,
        _ => "",
    };
}
/// <summary>Markdown that arrives in pieces, parsed incrementally (see <see cref="IncrementalMarkdownParser"/>) and drawn like a <see cref="MarkdownView"/>. <see cref="Append"/> adds text;
/// the next <see cref="Document"/> read or <see cref="Render"/> parses from the start of the last top-level block rather than from the start of the text, so a long reply stays cheap
/// to show. The document is the one a one-shot parse of everything appended so far would give, at every point: an unfinished fence, emphasis run or reference definition is
/// shown as the text so far implies, never as a stale partial parse.</summary>
public sealed class StreamingMarkdownView : IWidget
{
    private static readonly MarkdownBlockRenderer s_default = new(MarkdownStyles.FromTheme(Theme.Dark));
    private IncrementalMarkdownParser? _parser;
    private long _version;
    private long _renderedVersion = -1;
    private int _width = -1;
    private IReadOnlyList<StyledText> _lines = [];

    /// <summary>The renderer that lays the text out; null (the default) is the same renderer <see cref="MarkdownView"/> uses.</summary>
    public MarkdownBlockRenderer? Renderer { get; init; }
    private IncrementalMarkdownParser Parser => _parser ??= new IncrementalMarkdownParser((Renderer ?? s_default).ParseOptions);
    /// <summary>The document for all text appended so far, parsed on demand.</summary>
    public MarkdownDocument Document => Parser.Document;
    /// <summary>Appends <paramref name="chunk"/> to the accumulated source; the next <see cref="Document"/> or <see cref="Render"/> parses it.</summary>
    public void Append(ReadOnlySpan<char> chunk)
    {
        Parser.Append(chunk);
        _version++;
    }
    /// <summary>Draws the text appended so far, as a <see cref="MarkdownView"/> draws a document.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.IsEmpty) return;
        if (_width != area.Width || _renderedVersion != _version)
        {
            _lines = (Renderer ?? s_default).Render(Parser, area.Width);
            _width = area.Width;
            _renderedVersion = _version;
        }
        MarkdownLinePainter.Paint(ref buffer, _lines, area);
    }
}
/// <summary>Renders a column of right-aligned line numbers, for pairing beside a <see cref="CodeView"/> or similar text widget.</summary>
public sealed class LineNumberGutter : IWidget
{
    /// <summary>The line number displayed on the first row.</summary>
    public int FirstLine { get; init; } = 1;
    /// <summary>The number of lines to display.</summary>
    public int LineCount { get; init; }
    /// <summary>Renders up to <see cref="LineCount"/> right-aligned line numbers starting at <see cref="FirstLine"/>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var width = Math.Max(1, (FirstLine + Math.Max(0, LineCount - 1)).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        for (var row = 0; row < area.Height && row < LineCount; row++)
        {
            var number = (FirstLine + row).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width);
            buffer.PutText(new Point(area.X, area.Y + row), number, new Style(Color.Rgb(120, 120, 120), Color.Default));
        }
    }
}
/// <summary>Minimal fallback highlighter that only marks <c>//</c> line comments; used by <see cref="CodeView"/> when no highlighter is supplied.</summary>
public sealed class BasicSyntaxHighlighter : ISyntaxHighlighter
{
    private readonly Style _commentStyle;
    /// <summary>Creates the highlighter, styling comments with the <see cref="ThemeToken.SyntaxComment"/> token of <paramref name="theme"/>.</summary>
    /// <param name="theme">The theme to resolve comment styling from; <see cref="Theme.Dark"/> when omitted.</param>
    public BasicSyntaxHighlighter(Theme? theme = null) => _commentStyle = SyntaxStyles.Of(theme, ThemeToken.SyntaxComment, TextDecorations.Italic);
    /// <inheritdoc/>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        var offset = line.IndexOf("//", StringComparison.Ordinal);
        if (offset >= 0)
        {
            var span = output.GetSpan(1);
            span[0] = new HighlightSpan(offset, line.Length - offset, _commentStyle);
            output.Advance(1);
        }
        return default;
    }
}
/// <summary>Renders source text with per-line syntax highlighting.</summary>
public sealed class CodeView : IWidget
{
    private readonly ISyntaxHighlighter? _highlighter;
    private ISyntaxHighlighter? _fallback;
    /// <summary>The source text being rendered.</summary>
    public string Source { get; }
    /// <summary>The theme used for the default <see cref="BasicSyntaxHighlighter"/> and the base text style. <see cref="DotTui.Styling.Theme.Dark"/> when <see langword="null"/>. A caller-supplied highlighter keeps whatever theme it was constructed with.</summary>
    public Theme? Theme { get; init; } = DotTui.Styling.Theme.Dark;
    /// <summary>The highlighter used to style each line: the one supplied at construction, or a <see cref="BasicSyntaxHighlighter"/> built from <see cref="Theme"/>.</summary>
    public ISyntaxHighlighter Highlighter => _highlighter ?? (_fallback ??= new BasicSyntaxHighlighter(Theme));
    /// <summary>Creates a view over <paramref name="source"/>, using <paramref name="highlighter"/> or a <see cref="BasicSyntaxHighlighter"/> if none is supplied.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public CodeView(string source, ISyntaxHighlighter? highlighter = null) { Source = source ?? throw new ArgumentNullException(nameof(source)); _highlighter = highlighter; }
    /// <summary>Renders <see cref="Source"/> line by line, applying <see cref="Highlighter"/>'s spans.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var lines = Source.Split('\n');
        var state = default(SyntaxState);
        var spans = new List<HighlightSpan>();
        var highlighter = Highlighter;
        var baseStyle = (Theme ?? DotTui.Styling.Theme.Dark).Resolve(ThemeToken.Text);
        for (var i = 0; i < lines.Length && i < area.Height; i++)
        {
            var line = lines[i];
            spans.Clear();
            var writer = new HighlightSpanWriter(spans);
            state = highlighter.HighlightLine(line, state, writer);
            var y = area.Y + i;
            buffer.PutText(new Point(area.X, y), line, baseStyle);
            foreach (var span in spans)
            {
                var end = Math.Min(line.Length, span.Start + span.Length);
                for (var col = Math.Max(0, span.Start); col < end; col++)
                    if (col < area.Width) buffer.SetCell(area.X + col, y, new Cell(line[col].ToString(), 1, span.Style));
            }
        }
    }
}

/// <summary>Minimal <see cref="IBufferWriter{T}"/> adapter so <see cref="ISyntaxHighlighter"/>
/// implementations can write spans without depending on a pooled buffer; CodeView applies each returned
/// span directly to the CellBuffer.</summary>
internal sealed class HighlightSpanWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
{
    private HighlightSpan[] _scratch = new HighlightSpan[4];
    public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
    public Memory<HighlightSpan> GetMemory(int sizeHint = 0) { EnsureCapacity(sizeHint); return _scratch; }
    public Span<HighlightSpan> GetSpan(int sizeHint = 0) { EnsureCapacity(sizeHint); return _scratch; }
    private void EnsureCapacity(int sizeHint) { if (sizeHint > _scratch.Length) Array.Resize(ref _scratch, Math.Max(sizeHint, _scratch.Length * 2)); }
}

/// <summary>Renders a unified diff (as produced by <see cref="TextDiff.Compare"/> or <see cref="TextDiff.ParseUnifiedPatch"/>) with added/removed/context styling and intraline emphasis.</summary>
public sealed class DiffView : IWidget
{
    /// <summary>The hunks to render.</summary>
    public IReadOnlyList<DiffHunk> Hunks { get; }
    /// <summary>Whether to render old and new sides side by side rather than interleaved. Currently unused by <see cref="Render"/>; reserved for a future side-by-side layout.</summary>
    public bool SideBySide { get; init; }
    /// <summary>Creates a view over the given <paramref name="hunks"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="hunks"/> is <see langword="null"/>.</exception>
    public DiffView(IReadOnlyList<DiffHunk> hunks) => Hunks = hunks ?? throw new ArgumentNullException(nameof(hunks));
    /// <summary>Renders each hunk's header and lines, highlighting intraline change spans in bold.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var y = area.Y;
        foreach (var hunk in Hunks)
        {
            if (y >= area.Bottom) return;
            buffer.PutText(new Point(area.X, y++), $"@@ -{hunk.OldStart},{hunk.OldCount} +{hunk.NewStart},{hunk.NewCount} @@", new Style(Color.Rgb(100, 160, 220), Color.Default));
            foreach (var line in hunk.Lines)
            {
                if (y >= area.Bottom) return;
                var style = line.Kind switch
                {
                    '-' => new Style(Color.Rgb(220, 100, 100), Color.Default),
                    '+' => new Style(Color.Rgb(100, 200, 100), Color.Default),
                    _ => Style.Default,
                };
                buffer.PutText(new Point(area.X, y), $"{line.Kind} {line.Text}", style);
                if (line.Changes is { Count: > 0 })
                {
                    var bold = style with { Decorations = TextDecorations.Bold };
                    foreach (var span in line.Changes)
                    {
                        var start = area.X + 2 + span.Start;
                        var end = Math.Min(area.Right, start + span.Length);
                        for (var x = Math.Max(area.X, start); x < end; x++) buffer.SetCell(x, y, buffer[x, y] with { Style = bold });
                    }
                }
                y++;
                if (line.NoNewlineAtEnd && y < area.Bottom) buffer.PutText(new Point(area.X, y++), "\\ No newline at end of file", new Style(Color.Rgb(120, 120, 120), Color.Default));
            }
        }
    }
}
