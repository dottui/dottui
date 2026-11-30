// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>Draws <see cref="StyledText"/> lines into a <see cref="CellBuffer"/>, clipped to a rectangle at whole-grapheme boundaries.</summary>
internal static class MarkdownLinePainter
{
    /// <summary>Draws the part of <paramref name="line"/> that falls in columns <paramref name="skipColumns"/> to <paramref name="skipColumns"/> + <paramref name="width"/> at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static void Paint(ref CellBuffer buffer, StyledText line, int x, int y, int skipColumns, int width)
    {
        if (width <= 0 || line.Count == 0) return;
        var visible = skipColumns <= 0 && line.DisplayWidth() <= width ? line : line.SliceColumns(Math.Max(0, skipColumns), width);
        foreach (var run in visible)
        {
            if (run.Text.Length == 0) continue;
            buffer.PutText(new Point(x, y), run.Text, run.Style);
            x += new StyledText(run.Text).DisplayWidth();
        }
    }

    /// <summary>Draws <paramref name="lines"/> from the top of <paramref name="area"/>, stopping at its bottom edge and clipping each line to its width.</summary>
    public static void Paint(ref CellBuffer buffer, IReadOnlyList<StyledText> lines, Rect area)
    {
        if (area.IsEmpty) return;
        for (var row = 0; row < lines.Count && row < area.Height; row++) Paint(ref buffer, lines[row], area.X, area.Y + row, 0, area.Width);
    }
}
