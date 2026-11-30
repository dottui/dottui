// SPDX-License-Identifier: MIT

using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui.Gallery;

/// <summary>A semantic style: a <see cref="ThemeToken"/> plus decorations to add on top. It is resolved against the
/// active <see cref="DotTui.Styling.Theme"/> at paint time, so the whole gallery follows a theme switch live.</summary>
internal readonly record struct Tone(ThemeToken Token, TextDecorations Add = TextDecorations.None, Style? Literal = null)
{
    /// <summary>A tone that ignores the theme and always draws <paramref name="style"/>, for colours that are data (a picked colour).</summary>
    public static Tone Fixed(Style style) => new(ThemeToken.Text, TextDecorations.None, style);

    /// <summary>Tokens whose background is the point (selections, matches, overlays); every other tone draws on the terminal's own background.</summary>
    public static bool IsFill(ThemeToken token) =>
        token == ThemeToken.Selection || token == ThemeToken.SelectionInactive || token == ThemeToken.Overlay ||
        token == ThemeToken.SurfaceRaised || token == ThemeToken.SearchMatch || token == ThemeToken.SearchMatchActive;

    public Style Resolve(DotTui.Styling.Theme theme)
    {
        if (Literal is { } literal) return literal;
        var style = theme.Resolve(Token);
        // Chrome keeps the terminal's background: a theme's page background (high contrast sets one on its text token) would paint patches.
        if (!IsFill(Token)) style = style with { Background = Color.Default };
        return Add == TextDecorations.None ? style : style with { Decorations = style.Decorations | Add };
    }
}

/// <summary>One run of text drawn in a <see cref="Tone"/>.</summary>
internal readonly record struct RoleRun(string Text, Tone Tone);

/// <summary>Text made of <see cref="RoleRun"/>s. Like <see cref="StyledText"/>, but each run names a tone, not a fixed style.</summary>
internal sealed class RoleText : IEnumerable<RoleRun>
{
    private readonly RoleRun[] _runs;

    public RoleText(string text, Tone tone) => _runs = [new RoleRun(text, tone)];
    public RoleText(string text) => _runs = [new RoleRun(text, Theme.Plain)];
    public RoleText(IEnumerable<RoleRun> runs) => _runs = runs.ToArray();

    public IEnumerator<RoleRun> GetEnumerator() => ((IEnumerable<RoleRun>)_runs).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A control that resolves <see cref="Tone"/>s against the theme of the application it is mounted in
/// (<see cref="DotTui.Styling.Theme.Dark"/> while detached).</summary>
internal abstract class GalleryControl : Control
{
    protected Style ToneStyle(Tone tone)
    {
        var style = tone.Literal ?? ThemeStyle(tone.Token);
        if (tone.Literal is null && !Tone.IsFill(tone.Token)) style = style with { Background = Color.Default };
        return tone.Add == TextDecorations.None ? style : style with { Decorations = style.Decorations | tone.Add };
    }
}

/// <summary>The gallery's one visual system. Every colour used by the shell and the pages is a <see cref="Tone"/>:
/// a built-in <see cref="ThemeToken"/>, so the pages follow the active theme (Auto, Dark, Light, High contrast or a
/// theme loaded from JSON) and, through it, the terminal's own palette.
/// <list type="bullet">
/// <item>Backgrounds stay at the terminal default: library widgets paint default-background cells,
/// so a filled panel would look patchy, and it would fight light terminal themes.</item>
/// <item>Hierarchy comes from foreground colour and weight: accent + bold for titles and keys,
/// default for body text, muted for captions, the border token for borders and rules.</item>
/// <item>Spacing: one blank row between stacked sections, two columns of horizontal padding inside
/// a card, one column between side-by-side panels.</item>
/// <item>Borders: rounded everywhere; idle when unfocused, accent when the card contains focus.</item>
/// </list></summary>
internal static class Theme
{
    public static readonly Tone Plain = new(ThemeToken.Text);
    public static readonly Tone Accent = new(ThemeToken.Accent);
    public static readonly Tone Muted = new(ThemeToken.TextMuted);
    public static readonly Tone Subtle = new(ThemeToken.Border);
    public static readonly Tone Success = new(ThemeToken.Success);
    public static readonly Tone Warning = new(ThemeToken.Warning);
    public static readonly Tone Danger = new(ThemeToken.Error);
    /// <summary>Second hue (the syntax keyword colour) where a chart or canvas needs a colour next to <see cref="Accent"/>.</summary>
    public static readonly Tone Second = new(ThemeToken.SyntaxKeyword);

    public static Tone Fg(Tone tone, TextDecorations decorations = TextDecorations.None) => tone with { Add = tone.Add | decorations };

    public static readonly Tone Title = new(ThemeToken.Accent);
    public static readonly Tone Strong = new(ThemeToken.Title);
    public static readonly Tone Caption = new(ThemeToken.TextMuted);
    public static readonly Tone Border = new(ThemeToken.Border);
    public static readonly Tone FocusBorder = new(ThemeToken.BorderFocused);
    public static readonly Tone Key = new(ThemeToken.Accent);
    public static readonly Tone KeyStrong = new(ThemeToken.Accent, TextDecorations.Bold);
    public static readonly Tone Overlay = new(ThemeToken.Overlay);
    public static readonly Tone Selected = new(ThemeToken.Accent, TextDecorations.Reverse);

    /// <summary>Builds a key-hint line such as "F1 help   Tab next": keys in <see cref="Key"/>, descriptions in <see cref="Caption"/>.</summary>
    public static RoleText Hints(params (string Key, string Description)[] hints)
    {
        var runs = new List<RoleRun>(hints.Length * 3);
        for (var i = 0; i < hints.Length; i++)
        {
            if (i > 0) runs.Add(new RoleRun("   ", Plain));
            runs.Add(new RoleRun(hints[i].Key, Key));
            runs.Add(new RoleRun(" " + hints[i].Description, Caption));
        }
        return new RoleText(runs);
    }

    /// <summary>True when <paramref name="focused"/> is <paramref name="control"/> or one of its descendants.</summary>
    public static bool ContainsFocus(Control control, Control? focused)
    {
        for (var c = focused; c is not null; c = c.Parent)
            if (ReferenceEquals(c, control)) return true;
        return false;
    }
}

/// <summary>Draws styled runs left to right on one row, clipped to a width (Paragraph puts each run on
/// its own line, so it cannot express inline emphasis).</summary>
internal static class RunPainter
{
    public static int Width(RoleText text)
    {
        var width = 0;
        foreach (var run in text) width += new TextLayout(run.Text).DisplayWidth;
        return width;
    }

    public static void Paint(Frame frame, Func<Tone, Style> resolve, int x, int y, int maxWidth, RoleText text)
    {
        var buffer = frame.Buffer;
        var used = 0;
        foreach (var run in text)
        {
            var layout = new TextLayout(run.Text);
            foreach (var cluster in DotTui.Unicode.GraphemeBreaker.Segment(run.Text))
            {
                var w = layout.Measure(cluster);
                if (used + w > maxWidth) return;
                buffer.PutText(new Point(x + used, y), cluster, resolve(run.Tone));
                used += w;
            }
        }
    }
}

/// <summary>A single-row label made of styled runs, optionally right-aligned.</summary>
internal sealed class RichLabel : GalleryControl
{
    public RoleText Text { get; set; } = new(string.Empty);
    public TextAlignment Alignment { get; init; } = TextAlignment.Start;

    public RichLabel() { }
    public RichLabel(RoleText text) => Text = text;
    public RichLabel(string text, Tone tone) => Text = new RoleText(text, tone);

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(RunPainter.Width(Text), 1);

    protected override void RenderCore(Frame frame)
    {
        var width = RunPainter.Width(Text);
        var x = Alignment switch
        {
            TextAlignment.End => Bounds.Right - Math.Min(width, Bounds.Width),
            TextAlignment.Center => Bounds.X + Math.Max(0, (Bounds.Width - width) / 2),
            _ => Bounds.X,
        };
        RunPainter.Paint(frame, ToneStyle, x, Bounds.Y, Bounds.Right - x, Text);
    }
}

/// <summary>Muted, word-wrapped explanatory text. Measures its wrapped height against the offered width,
/// so it never clips mid-sentence the way a one-row <see cref="Label"/> does.</summary>
internal sealed class Caption : GalleryControl
{
    public string Text { get; set; }
    public Tone TextTone { get; set; } = Theme.Caption;

    public Caption(string text) => Text = text;

    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = (int)(available.MaxWidth ?? new TextLayout(Text).DisplayWidth);
        return new DesiredSize(width, Wrap(Text, width).Count);
    }

    protected override void RenderCore(Frame frame)
    {
        var lines = Wrap(Text, Bounds.Width);
        for (var i = 0; i < lines.Count && i < Bounds.Height; i++)
            frame.Render(new Text(lines[i], ToneStyle(TextTone)), new Rect(Bounds.X, Bounds.Y + i, Bounds.Width, 1));
    }

    internal static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        if (width <= 0) return lines;
        var measure = new TextLayout(string.Empty);
        foreach (var paragraph in text.Split('\n'))
        {
            var line = new System.Text.StringBuilder();
            var used = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var w = measure.Measure(word);
                if (used > 0 && used + 1 + w > width) { lines.Add(line.ToString()); line.Clear(); used = 0; }
                if (used > 0) { line.Append(' '); used++; }
                line.Append(word); used += w;
            }
            lines.Add(line.ToString());
        }
        return lines;
    }
}

/// <summary>Gives a text input a visible home: a "›" prompt (accent while the input has focus, subtle
/// otherwise) with the input placed after it. An empty, unfocused <see cref="TextInput"/> draws nothing
/// at all, so without this a form's fields are invisible until typed into.</summary>
internal sealed class InputWell : GalleryControl
{
    private const int PromptWidth = 2;
    private readonly Control _input;

    public InputWell(Control input) { _input = input; Add(input); }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? PromptWidth + 20, 1);

    protected override void ArrangeCore(Rect bounds) =>
        _input.Arrange(new Rect(bounds.X + PromptWidth, bounds.Y, Math.Max(0, bounds.Width - PromptWidth), Math.Min(1, bounds.Height)));

    protected override void RenderCore(Frame frame)
    {
        var focused = Application.FocusedControl == _input;
        frame.Render(new Text("›", ToneStyle(focused ? Theme.Key : Theme.Border)), new Rect(Bounds.X, Bounds.Y, 1, 1));
    }
}

/// <summary>A fixed number of blank rows (or columns, inside a <see cref="Row"/>).</summary>
internal sealed class Spacer : Control
{
    public Spacer(int size = 1) => LayoutStyle = new LayoutStyle { Height = size, Width = size };
}

/// <summary>A titled, rounded-border panel around one child, with two columns of inner padding. The
/// border turns accent-coloured while focus is anywhere inside it, so the user can always see which
/// panel their keys go to.</summary>
internal sealed class Card : GalleryControl
{
    private static readonly Insets Padding = new(1, 2, 1, 2);

    public string? Title { get; set; }

    public Card(string? title, Control content) { Title = title; Add(content); }

    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var inner = ChildSize.Measure(Children[0], available, Padding);
        return new DesiredSize(available.MaxWidth ?? inner.Width + Padding.Horizontal, inner.Height + Padding.Vertical);
    }

    protected override void ArrangeCore(Rect bounds) => Children[0].Arrange(bounds.Deflate(Padding));

    protected override void RenderCore(Frame frame)
    {
        var focused = Theme.ContainsFocus(this, Application.FocusedControl);
        frame.Render(new Block
        {
            Border = BorderStyle.Rounded,
            Style = ToneStyle(focused ? Theme.FocusBorder : Theme.Border),
            Title = Title is null ? null : new StyledText(" " + Title + " ", ToneStyle(focused ? Theme.Title : Theme.Strong)),
        }, Bounds);
    }
}

/// <summary>Measures a wrapper's single child inside its insets. <see cref="Control.Measure"/> ignores a
/// child's explicit <see cref="LayoutStyle.Width"/>/<see cref="LayoutStyle.Height"/> (only the flex
/// containers apply those), so a wrapper must apply them itself or a fixed-height child measures as zero.</summary>
internal static class ChildSize
{
    public static DesiredSize Measure(Control child, MeasureConstraint available, Insets insets)
    {
        var measured = child.Measure(new MeasureConstraint(
            available.MaxWidth is { } w ? Math.Max(0, w - insets.Horizontal) : null,
            available.MaxHeight is { } h ? Math.Max(0, h - insets.Vertical) : null));
        return new DesiredSize(child.LayoutStyle.Width ?? measured.Width, child.LayoutStyle.Height ?? measured.Height);
    }
}

/// <summary>Static page metadata the shell uses for navigation, the page title and its subtitle.</summary>
internal sealed record GalleryPage(string Group, string Title, string Subtitle, Control Content);

/// <summary>Page navigator, grouped by area. Up/Down or Left/Right (or Home/End, or a click) select a
/// page; the selected row is highlighted in reverse accent while the sidebar has focus and in bold
/// accent otherwise. On a short terminal the list scrolls so the selected page is always visible; given a
/// single row by the narrow shell layout it draws as a compact "‹ Group · Page n/N ›" switcher instead.</summary>
internal sealed class Sidebar : GalleryControl
{
    /// <summary>Border plus one blank row above the first group heading.</summary>
    private static readonly Insets ContentInsets = new(2, 1, 1, 1);

    private readonly IReadOnlyList<GalleryPage> _pages;
    /// <summary>The list as rendered rows: a group heading, a page (by index), or a blank separator.</summary>
    private readonly List<(string? Heading, int Page)> _rows = [];
    private readonly int[] _pageRow;
    private int _active;
    private int _scroll;

    public Sidebar(IReadOnlyList<GalleryPage> pages)
    {
        _pages = pages;
        _pageRow = new int[pages.Count];
        Focusable = true;
        string? group = null;
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Group != group)
            {
                if (group is not null) _rows.Add((null, -1));
                group = pages[i].Group;
                _rows.Add((group, -1));
            }
            _pageRow[i] = _rows.Count;
            _rows.Add((null, i));
        }
    }

    public event Action<int>? ActiveIndexChanged;

    public void Select(int index)
    {
        index = Math.Clamp(index, 0, _pages.Count - 1);
        if (index == _active) return;
        _active = index;
        ActiveIndexChanged?.Invoke(index);
        Invalidate();
    }

    /// <summary>Given a single row (the narrow shell layout) the sidebar draws as a compact page switcher.</summary>
    private bool IsCompact => Bounds.Height < 3;

    /// <summary>Left edge of the compact switcher's text, for hit-testing its arrows.</summary>
    private int _compactStart;

    protected override void RenderCore(Frame frame)
    {
        var focused = Application.FocusedControl == this;
        if (IsCompact) { RenderCompact(frame, focused); return; }
        frame.Render(new Block
        {
            Border = BorderStyle.Rounded,
            Style = ToneStyle(focused ? Theme.FocusBorder : Theme.Border),
            Title = new StyledText(" Pages ", ToneStyle(focused ? Theme.Title : Theme.Strong)),
        }, Bounds);

        var inner = Bounds.Deflate(ContentInsets);
        if (inner.Height <= 0) return;
        ScrollActiveIntoView(inner.Height);
        for (var r = _scroll; r < _rows.Count && r - _scroll < inner.Height; r++)
        {
            var row = new Rect(inner.X, inner.Y + r - _scroll, inner.Width, 1);
            var (heading, page) = _rows[r];
            if (heading is not null)
                frame.Render(new Text(Fit(" " + heading.ToUpperInvariant(), row.Width), ToneStyle(Theme.Caption)), row);
            else if (page == _active)
                frame.Render(new Text(Fit((focused ? " " : "▌") + _pages[page].Title, row.Width).PadRight(row.Width), ToneStyle(focused ? Theme.Selected : Theme.Title)), row);
            else if (page >= 0)
                frame.Render(new Text(Fit(" " + _pages[page].Title, row.Width)), row);
        }
    }

    /// <summary>One right-aligned row: "‹ Group · Page  n/N ›", the page highlighted while focused.</summary>
    private void RenderCompact(Frame frame, bool focused)
    {
        var page = _pages[_active];
        var arrow = focused ? Theme.Key : Theme.Border;
        var text = new RoleText([
            new RoleRun("‹ ", arrow),
            new RoleRun(page.Group + " · ", Theme.Caption),
            new RoleRun($" {page.Title} ", focused ? Theme.Selected : Theme.Title),
            new RoleRun($" {_active + 1}/{_pages.Count}", Theme.Caption),
            new RoleRun(" ›", arrow),
        ]);
        var width = Math.Min(RunPainter.Width(text), Bounds.Width);
        _compactStart = Bounds.Right - width;
        RunPainter.Paint(frame, ToneStyle, _compactStart, Bounds.Y, width, text);
    }

    /// <summary>Keeps the selected row on screen, also revealing its group heading when it is the
    /// group's first page so scrolling back up never strands a page without its heading.</summary>
    private void ScrollActiveIntoView(int visibleRows)
    {
        var row = _pageRow[_active];
        var top = row > 0 && _rows[row - 1].Heading is not null ? row - 1 : row;
        if (top < _scroll) _scroll = top;
        else if (row >= _scroll + visibleRows) _scroll = row - visibleRows + 1;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _rows.Count - visibleRows));
    }

    /// <summary>Text does not clip to its area, so truncate here rather than spill into the border.</summary>
    private static string Fit(string text, int width) => text.Length <= width ? text : text[..Math.Max(0, width - 1)] + "…";

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        switch (e.Key)
        {
            case Key.Up or Key.Left: Select(_active - 1); return true;
            case Key.Down or Key.Right: Select(_active + 1); return true;
            case Key.Home: Select(0); return true;
            case Key.End: Select(_pages.Count - 1); return true;
            default: return false;
        }
    }

    protected override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Release || e.Button != MouseButton.Left) return false;
        if (IsCompact)
        {
            if (e.Position.X >= _compactStart && e.Position.X < _compactStart + 2) { Select(_active - 1); return true; }
            if (e.Position.X >= Bounds.Right - 2) { Select(_active + 1); return true; }
            return false;
        }
        var inner = Bounds.Deflate(ContentInsets);
        var r = e.Position.Y - inner.Y + _scroll;
        if (e.Position.Y < inner.Y || r >= _rows.Count || _rows[r].Page < 0) return false;
        Select(_rows[r].Page);
        return true;
    }
}

/// <summary>Shows only the active page. Inactive pages are made invisible rather than zero-sized, so
/// Tab traversal never lands on a control the user cannot see.</summary>
internal sealed class PageHost : Control
{
    public PageHost(IEnumerable<Control> pages)
    {
        foreach (var page in pages) Add(page);
        Show(0);
    }

    public void Show(int index)
    {
        for (var i = 0; i < Children.Count; i++) Children[i].IsVisible = i == index;
        Invalidate();
    }

    protected override void ArrangeCore(Rect bounds)
    {
        foreach (var page in Children) if (page.IsVisible) page.Arrange(bounds);
    }
}
