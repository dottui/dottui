// SPDX-License-Identifier: MIT

namespace DotTui.Widgets;

/// <summary>An immediate-mode widget that draws one line of plain text starting at the area's top-left cell.</summary>
public sealed class Text : IWidget
{
    /// <summary>The text drawn by <see cref="Render"/>.</summary>
    public string Value { get; }
    /// <summary>The style applied to every drawn cell.</summary>
    public Style Style { get; }
    /// <summary>Creates a text widget with the given value and style.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public Text(string value, Style style = default) { Value = value ?? throw new ArgumentNullException(nameof(value)); Style = style == default ? Style.Default : style; }
    /// <summary>Draws <see cref="Value"/> at <paramref name="area"/>'s top-left cell.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => buffer.PutText(new Point(area.X, area.Y), Value, Style);
}
/// <summary>An immediate-mode widget that draws each run of a <see cref="StyledText"/> on its own line, top to bottom, stopping at the area's bottom edge.</summary>
public sealed class Paragraph : IWidget
{
    /// <summary>The runs drawn by <see cref="Render"/>, one per line.</summary>
    public StyledText Content { get; }
    /// <summary>How overflowing text wraps. Defaults to <see cref="TextWrap.Word"/>.</summary>
    public TextWrap WrapMode { get; init; } = TextWrap.Word;
    /// <summary>The horizontal alignment applied to each rendered line.</summary>
    public TextAlignment Alignment { get; init; }
    /// <summary>Creates a paragraph from an existing set of styled runs.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is null.</exception>
    public Paragraph(StyledText content) => Content = content ?? throw new ArgumentNullException(nameof(content));
    /// <summary>Creates a single-run paragraph from plain text and a style.</summary>
    public Paragraph(string text, Style style = default) : this(new StyledText(text, style)) { }
    /// <summary>Draws each run of <see cref="Content"/> starting on a new line from <paramref name="area"/>'s top edge. A run wider than the area is wrapped per <see cref="WrapMode"/> (or clipped for <see cref="TextWrap.None"/>), and each resulting line is placed per <see cref="Alignment"/>. Stops once the bottom edge is reached.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.Width <= 0) return;
        var y = area.Y;
        foreach (var run in Content)
        {
            var lines = new TextLayout(run.Text).Wrap(area.Width, WrapMode);
            if (lines.Count == 0) { y++; continue; }
            foreach (var wrapped in lines)
            {
                if (y >= area.Bottom) return;
                var line = wrapped.TrimEnd();
                var layout = new TextLayout(line);
                if (layout.DisplayWidth > area.Width) line = layout.Wrap(area.Width, TextWrap.Grapheme)[0];
                var lineWidth = layout.Measure(line);
                var offset = Alignment switch { TextAlignment.Center => (area.Width - lineWidth) / 2, TextAlignment.End => area.Width - lineWidth, _ => 0 };
                buffer.PutText(new Point(area.X + Math.Max(0, offset), y++), line, run.Style);
            }
        }
    }
}
/// <summary>An immediate-mode widget that draws a rectangular border, an optional title in the top edge, and its own fill style.</summary>
public sealed class Block : IWidget
{
    /// <summary>The text drawn inside the top border, or null for no title.</summary>
    public StyledText? Title { get; init; }
    /// <summary>Which glyph set draws the border. Defaults to <see cref="BorderStyle.Plain"/>.</summary>
    public BorderStyle Border { get; init; } = BorderStyle.Plain;
    /// <summary>The style applied to the border and title.</summary>
    public Style Style { get; init; }
    /// <summary>Creates a block with the given style.</summary>
    public Block(Style style = default) => Style = style == default ? Style.Default : style;
    /// <summary>Draws the border, corners and <see cref="Title"/> for <paramref name="area"/> using <see cref="Border"/>'s glyph set; does nothing if the area is empty.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) { if (area.IsEmpty) return; var glyphs = Border switch { BorderStyle.Rounded => ("╭", "╮", "╰", "╯", "─", "│"), BorderStyle.Double => ("╔", "╗", "╚", "╝", "═", "║"), BorderStyle.Thick => ("┏", "┓", "┗", "┛", "━", "┃"), _ => ("┌", "┐", "└", "┘", "─", "│") }; for (var x = area.X + 1; x < area.Right - 1; x++) { buffer.PutText(new Point(x, area.Y), glyphs.Item5, Style); if (area.Height > 1) buffer.PutText(new Point(x, area.Bottom - 1), glyphs.Item5, Style); } for (var y = area.Y + 1; y < area.Bottom - 1; y++) { buffer.PutText(new Point(area.X, y), glyphs.Item6, Style); if (area.Width > 1) buffer.PutText(new Point(area.Right - 1, y), glyphs.Item6, Style); } buffer.PutText(new Point(area.X, area.Y), glyphs.Item1, Style); if (area.Width > 1) buffer.PutText(new Point(area.Right - 1, area.Y), glyphs.Item2, Style); if (area.Height > 1) { buffer.PutText(new Point(area.X, area.Bottom - 1), glyphs.Item3, Style); if (area.Width > 1) buffer.PutText(new Point(area.Right - 1, area.Bottom - 1), glyphs.Item4, Style); } if (Title is not null) buffer.PutText(new Point(area.X + 2, area.Y), Title.ToString(), Title.Count > 0 ? Title[0].Style : Style); }
}
/// <summary>The glyph set a <see cref="Block"/> border is drawn with.</summary>
public enum BorderStyle
{
    /// <summary>Single-line box-drawing characters with square corners.</summary>
    Plain,
    /// <summary>Single-line box-drawing characters with rounded corners.</summary>
    Rounded,
    /// <summary>Double-line box-drawing characters.</summary>
    Double,
    /// <summary>Heavy single-line box-drawing characters.</summary>
    Thick,
    /// <summary>Reserved for a caller-supplied glyph set; currently rendered identically to <see cref="Plain"/>.</summary>
    Custom
}
/// <summary>An immediate-mode widget that fills its area with a single horizontal or vertical rule.</summary>
public sealed class Separator : IWidget
{
    /// <summary>Whether the rule runs horizontally or vertically.</summary>
    public Axis Axis { get; init; }
    /// <summary>The style applied to the rule.</summary>
    public Style Style { get; init; }
    /// <summary>Creates a separator along the given axis and style.</summary>
    public Separator(Axis axis, Style style = default) { Axis = axis; Style = style == default ? Style.Default : style; }
    /// <summary>Fills <paramref name="area"/> with a "─" rule for <see cref="Axis.Horizontal"/>, or a "│" rule otherwise.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => buffer.Fill(area, new Cell(Axis == Axis.Horizontal ? "─" : "│", 1, Style));
}
/// <summary>An immediate-mode widget that renders a child widget inset by a fixed margin.</summary>
public sealed class Padding : IWidget
{
    /// <summary>The widget rendered inside the deflated area.</summary>
    public IWidget Child { get; }
    /// <summary>The inset subtracted from the area before rendering <see cref="Child"/>.</summary>
    public Insets Insets { get; }
    /// <summary>Creates a padding wrapper around <paramref name="child"/> with the given inset.</summary>
    public Padding(IWidget child, Insets insets) { Child = child; Insets = insets; }
    /// <summary>Renders <see cref="Child"/> into <paramref name="area"/> deflated by <see cref="Insets"/>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => Child.Render(area.Deflate(Insets), ref buffer);
}
/// <summary>An immediate-mode widget that resets its area to blank cells.</summary>
public sealed class Clear : IWidget
{
    /// <summary>Fills <paramref name="area"/> with empty cells.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => buffer.Fill(area, Cell.Empty());
}
/// <summary>An immediate-mode widget that fills its area with a single repeated cell.</summary>
public sealed class Fill : IWidget
{
    /// <summary>The cell repeated across the area. Defaults to an empty cell.</summary>
    public Cell Cell { get; init; } = Cell.Empty();
    /// <summary>Fills <paramref name="area"/> with <see cref="Cell"/>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => buffer.Fill(area, Cell);
}
/// <summary>An immediate-mode widget that draws a vertical list of formatted items, one per line, with an optional selected-row marker.</summary>
public class ListWidget<T> : IWidget
{
    /// <summary>The items drawn by <see cref="Render"/>, one per line.</summary>
    public IReadOnlyList<T> Items { get; }
    /// <summary>The index of the item marked as selected, or -1 for no selection.</summary>
    public int SelectedIndex { get; init; } = -1;
    /// <summary>Converts an item to its displayed text; defaults to calling <c>ToString()</c> on the item.</summary>
    public Func<T, string> Format { get; init; } = x => x?.ToString() ?? string.Empty;
    /// <summary>Creates a list widget over the given items.</summary>
    public ListWidget(IReadOnlyList<T> items) => Items = items;
    /// <summary>Draws each item in <see cref="Items"/> on its own line, prefixing the <see cref="SelectedIndex"/> row with "&gt; ", up to the area's height.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) { for (var i = 0; i < Items.Count && i < area.Height; i++) buffer.PutText(new Point(area.X, area.Y + i), (i == SelectedIndex ? "> " : "  ") + Format(Items[i])); }
}
/// <summary>An immediate-mode widget that draws a horizontal bar filled left to right in proportion to <see cref="Value"/>.</summary>
public sealed class ProgressBar : IWidget
{
    /// <summary>The fraction of the bar to fill, clamped to 0-1. Ignored when <see cref="Indeterminate"/> is true.</summary>
    public double Value { get; init; }
    /// <summary>Whether to draw a fixed half-filled bar instead of reflecting <see cref="Value"/>.</summary>
    public bool Indeterminate { get; init; }
    /// <summary>The style of the filled cells; null (the default) draws with <see cref="Style.Default"/>, so the cells inherit
    /// the text colour. The glyphs carry the meaning, which survives <c>NO_COLOR</c>. Pass
    /// <c>theme.Resolve(ThemeToken.Accent)</c> to follow the active theme.</summary>
    public Style? FilledStyle { get; init; }
    /// <summary>The style of the empty cells; null (the default) draws with <see cref="Style.Default"/>. Pass
    /// <c>theme.Resolve(ThemeToken.TextMuted)</c> to follow the active theme.</summary>
    public Style? EmptyStyle { get; init; }
    /// <summary>Draws the bar across the full width of <paramref name="area"/>'s first row: <see cref="FilledStyle"/> for
    /// the filled run, <see cref="EmptyStyle"/> for the rest.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) { var ratio = Indeterminate ? 0.5 : Math.Clamp(Value, 0, 1); var filled = (int)Math.Round(area.Width * ratio); for (var x = 0; x < area.Width; x++) buffer.PutText(new Point(area.X + x, area.Y), x < filled ? "█" : "░", (x < filled ? FilledStyle : EmptyStyle) ?? Style.Default); }
}
/// <summary>An immediate-mode widget that draws one frame of a spinner animation: the four ASCII glyphs <c>|</c> <c>/</c> <c>-</c> <c>\</c> unless <see cref="Frames"/> supplies others. For a spinner that animates itself, use <see cref="LoadingIndicator"/>.</summary>
public sealed class Spinner : IWidget
{
    private static readonly string[] DefaultFrames = ["|", "/", "-", "\\"];
    /// <summary>The animation frame to draw; cycles through <see cref="Frames"/> (or the four default glyphs).</summary>
    public int Frame { get; init; }
    /// <summary>The glyphs to cycle through, for example <see cref="SpinnerFrames.Braille"/>'s <see cref="SpinnerFrames.Frames"/>; null (the default) uses the four ASCII glyphs. An empty list draws nothing.</summary>
    public IReadOnlyList<string>? Frames { get; init; }
    /// <summary>Draws the glyph for <see cref="Frame"/> at <paramref name="area"/>'s top-left cell.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        var frames = Frames ?? DefaultFrames;
        if (frames.Count == 0) return;
        buffer.PutText(new Point(area.X, area.Y), frames[(int)(((uint)Frame) % (uint)frames.Count)]);
    }
}
/// <summary>An immediate-mode widget that draws a determinate progress bar; a thin wrapper over <see cref="ProgressBar"/>.</summary>
public class Gauge : IWidget
{
    /// <summary>The fraction of the gauge to fill, clamped to 0-1.</summary>
    public double Value { get; init; }
    /// <summary>Draws the gauge by delegating to a <see cref="ProgressBar"/> with the same <see cref="Value"/>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => new ProgressBar { Value = Value }.Render(area, ref buffer);
}
/// <summary>How a chart or <see cref="Sparkline"/> series treats a non-finite value.</summary>
public enum NonFiniteValueMode
{
    /// <summary>Skip the value, leaving a gap in the series.</summary>
    Gap,
    /// <summary>Treat the value as invalid.</summary>
    Reject
}
/// <summary>Shared non-finite-value handling for <see cref="NonFiniteValueMode"/>-aware series widgets
/// (<see cref="Sparkline"/>, <see cref="BarChart"/>, <see cref="Chart"/>).</summary>
internal static class ChartValueValidation
{
    /// <summary>When <paramref name="mode"/> is <see cref="NonFiniteValueMode.Reject"/>, throws
    /// <see cref="ArgumentException"/> naming the first non-finite value in <paramref name="values"/>.
    /// Does nothing for <see cref="NonFiniteValueMode.Gap"/> or an all-finite series.</summary>
    /// <param name="mode">The configured non-finite handling mode.</param>
    /// <param name="values">The series values to scan.</param>
    /// <param name="seriesLabel">A human-readable label for the series, used in the exception message.</param>
    /// <param name="paramName">The caller's own parameter/property name, used as the exception's <see cref="ArgumentException.ParamName"/>.</param>
    internal static void RejectNonFinite(NonFiniteValueMode mode, IReadOnlyList<double> values, string seriesLabel, string paramName)
    {
        if (mode != NonFiniteValueMode.Reject) return;
        for (var i = 0; i < values.Count; i++)
            if (!double.IsFinite(values[i]))
                throw new ArgumentException($"{seriesLabel} contains a non-finite value ({values[i]}) at index {i}; NonFiniteMode is Reject.", paramName);
    }
}
/// <summary>An immediate-mode widget that draws a single-row sparkline: one point per column, scaled between the series' minimum and maximum.</summary>
public class Sparkline : IWidget
{
    /// <summary>The series values, one per column, left to right.</summary>
    public IReadOnlyList<double> Values { get; init; } = [];
    /// <summary>How non-finite values in <see cref="Values"/> are treated.</summary>
    public NonFiniteValueMode NonFiniteMode { get; init; }
    /// <summary>Draws one point per finite value in <see cref="Values"/> at that value's own column,
    /// scaled to <paramref name="area"/>'s height between the series' minimum and maximum; a non-finite
    /// value's column is left blank rather than shifting later points leftward. Does nothing for an empty
    /// or all-non-finite series.</summary>
    /// <exception cref="ArgumentException"><see cref="NonFiniteMode"/> is <see cref="NonFiniteValueMode.Reject"/> and <see cref="Values"/> contains a non-finite value.</exception>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (Values.Count == 0) return;
        ChartValueValidation.RejectNonFinite(NonFiniteMode, Values, "Sparkline.Values", nameof(Values));
        var finite = Values.Where(double.IsFinite).ToArray();
        if (finite.Length == 0) return;
        var min = finite.Min();
        var max = finite.Max();
        if (min == max) { min--; max++; }
        for (var i = 0; i < Values.Count && i < area.Width; i++)
            if (double.IsFinite(Values[i]))
            {
                var y = area.Bottom - 1 - (int)Math.Round((Values[i] - min) / (max - min) * Math.Max(0, area.Height - 1));
                buffer.PutText(new Point(area.X + i, y), "•");
            }
    }
}
/// <summary>An immediate-mode widget that draws the most recent lines from a bounded ring buffer of log text.</summary>
public sealed class LogView : IWidget
{
    private readonly Queue<string> _lines = new();
    /// <summary>The maximum number of lines retained; older lines are discarded once exceeded.</summary>
    public int Capacity { get; init; } = 1000;
    /// <summary>Appends <paramref name="line"/>, discarding the oldest retained line once <see cref="Capacity"/> is exceeded.</summary>
    public void Add(string line) { _lines.Enqueue(line); while (_lines.Count > Capacity) _lines.Dequeue(); }
    /// <summary>Draws the most recent lines that fit in <paramref name="area"/>'s height, oldest first.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) { var lines = _lines.TakeLast(area.Height).ToArray(); for (var i = 0; i < lines.Length; i++) buffer.PutText(new Point(area.X, area.Y + i), lines[i]); }
}
/// <summary>An immediate-mode widget that draws a label bracketed like "[text]" at the area's top-left cell.</summary>
public sealed class ButtonWidget : IWidget
{
    private readonly string _text;
    /// <summary>Creates a button widget with the given label text.</summary>
    public ButtonWidget(string text) => _text = text;
    /// <summary>The style applied to the bracketed label; the default style unless set.</summary>
    public Style Style { get; init; } = Style.Default;
    /// <summary>Draws the bracketed label at <paramref name="area"/>'s top-left cell.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer) => buffer.PutText(new Point(area.X, area.Y), "[" + _text + "]", Style);
}
