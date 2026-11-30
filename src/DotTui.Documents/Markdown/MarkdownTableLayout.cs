// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>Lays a table out in a given width with box-drawing borders and wrapped cells (pi's <c>renderTable</c>): columns keep their natural width while the table fits,
/// otherwise they shrink towards the longest word of each column, then towards a floor, and a table that cannot fit even then is not drawn as a grid.</summary>
internal static class MarkdownTableLayout
{
    private const int MaxUnbrokenWordWidth = 30;

    /// <summary>The column widths for <paramref name="cells"/> (the header row first) in <paramref name="width"/> columns, or null when the table does not fit.</summary>
    /// <param name="cells">Every row's cells, all rows <paramref name="columns"/> cells long.</param>
    /// <param name="columns">The number of columns.</param>
    /// <param name="width">The total width available, borders included.</param>
    /// <param name="minColumnWidth">The least a column is squeezed to; a column that is naturally narrower keeps its natural width.</param>
    public static int[]? ColumnWidths(IReadOnlyList<IReadOnlyList<StyledText>> cells, int columns, int width, int minColumnWidth)
    {
        var borderOverhead = 3 * columns + 1;
        var availableForCells = width - borderOverhead;
        var natural = new int[columns];
        var longestWord = new int[columns];
        foreach (var row in cells)
        {
            for (var c = 0; c < columns; c++)
            {
                natural[c] = Math.Max(natural[c], row[c].DisplayWidth());
                longestWord[c] = Math.Max(longestWord[c], LongestWord(row[c]));
            }
        }
        var floor = new int[columns];
        for (var c = 0; c < columns; c++)
        {
            natural[c] = Math.Max(1, natural[c]);
            longestWord[c] = Math.Max(1, longestWord[c]);
            floor[c] = Math.Min(Math.Max(1, minColumnWidth), natural[c]);
        }
        if (availableForCells < floor.Sum()) return null;

        var minWidths = (int[])longestWord.Clone();
        for (var c = 0; c < columns; c++) minWidths[c] = Math.Max(minWidths[c], floor[c]);
        if (minWidths.Sum() > availableForCells)
        {
            minWidths = (int[])floor.Clone();
            var remaining = availableForCells - minWidths.Sum();
            if (remaining > 0)
            {
                var totalWeight = 0;
                for (var c = 0; c < columns; c++) totalWeight += Math.Max(0, longestWord[c] - floor[c]);
                var allocated = 0;
                for (var c = 0; c < columns; c++)
                {
                    var weight = Math.Max(0, longestWord[c] - floor[c]);
                    var growth = totalWeight > 0 ? (int)Math.Floor((double)weight / totalWeight * remaining) : 0;
                    minWidths[c] += growth;
                    allocated += growth;
                }
                for (var c = 0; allocated < remaining && c < columns; c++, allocated++) minWidths[c]++;
            }
        }

        if (natural.Sum() + borderOverhead <= width)
        {
            var fits = new int[columns];
            for (var c = 0; c < columns; c++) fits[c] = Math.Max(natural[c], minWidths[c]);
            return fits;
        }

        var growPotential = 0;
        for (var c = 0; c < columns; c++) growPotential += Math.Max(0, natural[c] - minWidths[c]);
        var extraWidth = Math.Max(0, availableForCells - minWidths.Sum());
        var widths = new int[columns];
        for (var c = 0; c < columns; c++)
        {
            var delta = Math.Max(0, natural[c] - minWidths[c]);
            widths[c] = minWidths[c] + (growPotential > 0 ? (int)Math.Floor((double)delta / growPotential * extraWidth) : 0);
        }
        var left = availableForCells - widths.Sum();
        while (left > 0)
        {
            var grew = false;
            for (var c = 0; c < columns && left > 0; c++)
            {
                if (widths[c] >= natural[c]) continue;
                widths[c]++;
                left--;
                grew = true;
            }
            if (!grew) break;
        }
        return widths;
    }

    /// <summary>Draws the grid: <paramref name="cells"/>[0] is the header row.</summary>
    /// <param name="cells">Every row's cells, the header first.</param>
    /// <param name="alignments">The alignment of each column.</param>
    /// <param name="widths">The column widths from <see cref="ColumnWidths"/>.</param>
    /// <param name="rowDividers">Whether a divider is drawn between body rows.</param>
    /// <param name="border">The style of borders and dividers.</param>
    /// <param name="padding">The style of the spaces around and inside cells.</param>
    public static List<StyledText> Grid(IReadOnlyList<IReadOnlyList<StyledText>> cells, IReadOnlyList<MarkdownTableAlignment> alignments, int[] widths, bool rowDividers, Style border, Style padding)
    {
        var lines = new List<StyledText>();
        var bar = new StyledText("│", border);
        var space = new StyledText(" ", padding);
        StyledText Rule(string left, string cross, string right)
        {
            var builder = new StyledTextBuilder().Append(left + "─", border);
            for (var c = 0; c < widths.Length; c++)
                builder.Append(new string('─', widths[c]) + (c < widths.Length - 1 ? "─" + cross + "─" : "─" + right), border);
            return builder.Build();
        }

        var divider = Rule("├", "┼", "┤");
        lines.Add(Rule("┌", "┬", "┐"));
        for (var r = 0; r < cells.Count; r++)
        {
            var wrapped = new List<IReadOnlyList<StyledText>>(widths.Length);
            var height = 1;
            for (var c = 0; c < widths.Length; c++)
            {
                var cellLines = cells[r][c].Wrap(widths[c]);
                wrapped.Add(cellLines.Count == 0 ? [new StyledText(string.Empty)] : cellLines);
                height = Math.Max(height, wrapped[c].Count);
            }
            for (var line = 0; line < height; line++)
            {
                var builder = new StyledTextBuilder().Append(bar).Append(space);
                for (var c = 0; c < widths.Length; c++)
                {
                    var text = line < wrapped[c].Count ? wrapped[c][line] : new StyledText(string.Empty);
                    builder.Append(Aligned(text, widths[c], c < alignments.Count ? alignments[c] : MarkdownTableAlignment.None, padding));
                    builder.Append(space).Append(bar);
                    if (c < widths.Length - 1) builder.Append(space);
                }
                lines.Add(builder.Build());
            }
            if (r == 0 || (rowDividers && r < cells.Count - 1)) lines.Add(divider);
        }
        lines.Add(Rule("└", "┴", "┘"));
        return lines;
    }

    private static StyledText Aligned(StyledText text, int width, MarkdownTableAlignment alignment, Style padding)
    {
        if (text.DisplayWidth() > width) text = text.SliceColumns(0, width);
        var missing = Math.Max(0, width - text.DisplayWidth());
        var before = alignment switch { MarkdownTableAlignment.Right => missing, MarkdownTableAlignment.Center => missing / 2, _ => 0 };
        return StyledText.Concat(new StyledText(new string(' ', before), padding), text, new StyledText(new string(' ', missing - before), padding));
    }

    private static int LongestWord(StyledText text)
    {
        var longest = 0;
        foreach (var word in text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            longest = Math.Max(longest, new StyledText(word).DisplayWidth());
        return Math.Min(longest, MaxUnbrokenWordWidth);
    }

    /// <summary>The table as Markdown source lines, for the fallback when no grid fits.</summary>
    public static IEnumerable<string> SourceLines(MarkdownTable table)
    {
        static string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";
        yield return Row(table.Header.Select(MarkdownView.PlainText));
        yield return Row(table.Header.Select((_, i) => (i < table.Alignments.Count ? table.Alignments[i] : MarkdownTableAlignment.None) switch
        {
            MarkdownTableAlignment.Left => ":--",
            MarkdownTableAlignment.Center => ":-:",
            MarkdownTableAlignment.Right => "--:",
            _ => "---",
        }));
        foreach (var row in table.Rows) yield return Row(row.Select(MarkdownView.PlainText));
    }
}
