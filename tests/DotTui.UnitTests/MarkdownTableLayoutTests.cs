// SPDX-License-Identifier: MIT

using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

/// <summary>pi's <c>markdown.test.ts</c> "Tables" and "Combined features" cases through <see cref="MarkdownLayout.Pi"/>, and dotTUI's own table layout.</summary>
[TestClass]
[TestCategory("acceptance:markdown-tables")]
public sealed class MarkdownTableLayoutTests
{
    private static string[] PiLines(string markdown, int width = 80, MarkdownLayout? layout = null)
        => MarkdownBlockRendererTests.Plain(MarkdownBlockRendererTests.Pi(layout).Render(markdown, width));

    private static IReadOnlyList<StyledText> PiStyled(string markdown, int width) => MarkdownBlockRendererTests.Pi().Render(markdown, width);

    private static string[] DefaultLines(string markdown, int width = 80) => MarkdownBlockRendererTests.Plain(new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark)).Render(markdown, width));

    private static int Width(string line) => new StyledText(line).DisplayWidth();

    [TestMethod]
    public void ShouldRenderSimpleTable()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should render simple table
        CollectionAssert.AreEqual(
            new[]
            {
                "┌───────┬─────┐",
                "│ Name  │ Age │",
                "├───────┼─────┤",
                "│ Alice │ 30  │",
                "├───────┼─────┤",
                "│ Bob   │ 25  │",
                "└───────┴─────┘",
            },
            PiLines("| Name | Age |\n| --- | --- |\n| Alice | 30 |\n| Bob | 25 |"));
    }

    [TestMethod]
    public void ShouldRenderRowDividersBetweenDataRows()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should render row dividers between data rows
        var lines = PiLines("| Name | Age |\n| --- | --- |\n| Alice | 30 |\n| Bob | 25 |");

        Assert.AreEqual(2, lines.Count(l => l.Contains('┼')), "header divider and one row divider");
    }

    [TestMethod]
    public void TheDefaultLayoutDrawsOnlyTheHeaderDivider()
    {
        var lines = DefaultLines("| Name | Age |\n| --- | --- |\n| Alice | 30 |\n| Bob | 25 |");

        Assert.AreEqual(1, lines.Count(l => l.Contains('┼')));
        Assert.AreEqual(6, lines.Length);
    }

    [TestMethod]
    public void ShouldKeepColumnWidthAtLeastTheLongestWord()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should keep column width at least the longest word
        const string longest = "superlongword";
        var lines = PiLines($"| Column One | Column Two |\n| --- | --- |\n| {longest} short | otherword |\n| small | tiny |", 32);

        var data = lines.First(l => l.Contains(longest, StringComparison.Ordinal));
        var firstColumnWidth = data.Split('│')[1].Length - 2;
        Assert.IsGreaterThanOrEqualTo(longest.Length, firstColumnWidth);
        Assert.IsTrue(lines.All(l => Width(l) <= 32));
    }

    [TestMethod]
    public void ShouldRenderTableWithAlignment()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should render table with alignment
        // differs from pi: pi ignores the column alignment; dotTUI honours it.
        var lines = PiLines("| Left | Center | Right |\n| :--- | :---: | ---: |\n| A | B | C |\n| Long text | Middle | End |");

        Assert.Contains("│ Left      │ Center │ Right │", lines);
        Assert.Contains("│ A         │   B    │     C │", lines);
        Assert.Contains("│ Long text │ Middle │   End │", lines);
    }

    [TestMethod]
    public void ShouldHandleTablesWithVaryingColumnWidths()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should handle tables with varying column widths
        var lines = PiLines("| Short | Very long column header |\n| --- | --- |\n| A | This is a much longer cell content |\n| B | Short |");

        Assert.IsNotEmpty(lines);
        Assert.IsTrue(lines.Any(l => l.Contains("Very long column header", StringComparison.Ordinal)));
        Assert.IsTrue(lines.Any(l => l.Contains("This is a much longer cell content", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ShouldWrapTableCellsWhenTableExceedsAvailableWidth()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should wrap table cells when table exceeds available width
        var lines = PiLines("| Command | Description | Example |\n| --- | --- | --- |\n| npm install | Install all dependencies | npm install |\n| npm run build | Build the project | npm run build |", 50);

        Assert.IsTrue(lines.All(l => Width(l) <= 50));
        var text = string.Join(" ", lines);
        foreach (var expected in new[] { "Command", "Description", "npm install", "Install" }) Assert.Contains(expected, text);
    }

    [TestMethod]
    public void ShouldNotLeakWrappedLinkStylesIntoTableBordersOrPlainCells()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should not leak wrapped link styles into table borders or plain cells
        var source = "| Link | Plain |\n| --- | --- |\n| [**one two three four five six**](https://example.com) | normal text |";

        foreach (var display in new[] { LinkDisplay.Osc8, LinkDisplay.UrlAfterText })
        {
            var renderer = MarkdownBlockRendererTests.Pi(MarkdownLayout.Pi with { Links = display });
            var lines = renderer.Render(source, 24);
            var row = lines.First(l => l.ToString().Contains("one", StringComparison.Ordinal) && l.ToString().Contains("norm", StringComparison.Ordinal));

            var link = row.First(r => r.Text.Contains("one", StringComparison.Ordinal));
            Assert.AreNotEqual(Color.Default, link.Style.Foreground, "link text is coloured");
            Assert.IsTrue(link.Style.Decorations.HasFlag(TextDecorations.Bold));
            Assert.AreEqual(display == LinkDisplay.Osc8 ? "https://example.com" : null, link.Style.Link);
            foreach (var run in row.Where(r => r.Text.Contains('│') || r.Text.Contains("norm", StringComparison.Ordinal)))
            {
                Assert.IsNull(run.Style.Link, "the border and plain cell carry no link");
                Assert.IsFalse(run.Style.Decorations.HasFlag(TextDecorations.Underline));
            }
            var plain = row.First(r => r.Text.Contains("norm", StringComparison.Ordinal));
            Assert.IsFalse(plain.Style.Decorations.HasFlag(TextDecorations.Bold), "bold does not leak into the next cell");

            if (display == LinkDisplay.UrlAfterText)
            {
                var urlRow = lines.First(l => l.ToString().Contains("https", StringComparison.Ordinal));
                var url = urlRow.First(r => r.Text.Contains("https", StringComparison.Ordinal));
                Assert.AreEqual(Color.Indexed(8), url.Style.Foreground, "the URL is drawn in the muted LinkUrl style");
                Assert.IsTrue(urlRow.Where(r => r.Text.Contains('│')).All(r => r.Style.Foreground != Color.Indexed(8) || r.Style.Foreground == MarkdownStyles.FromTheme(Theme.Dark).TableBorder.Foreground));
            }
        }
    }

    [TestMethod]
    public void ShouldRestoreTheEnclosingStyleAfterAWrappedTableLink()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should restore the enclosing style after a wrapped table link
        var source = "> | Link | Plain |\n> | --- | --- |\n> | [one two three four five six](https://example.com) | normal text |";

        var lines = PiStyled(source, 28);

        var row = lines.First(l => l.ToString().Contains("one", StringComparison.Ordinal) && l.ToString().Contains("normal", StringComparison.Ordinal));
        var quoteColour = MarkdownStyles.FromTheme(Theme.Dark).Quote.Foreground;
        Assert.AreNotEqual(quoteColour, row.First(r => r.Text.Contains("one", StringComparison.Ordinal)).Style.Foreground);
        Assert.AreEqual(quoteColour, row.First(r => r.Text.Contains("normal", StringComparison.Ordinal)).Style.Foreground, "plain cell text keeps the quote colour");
        var final = lines.First(l => l.ToString().Contains("five six", StringComparison.Ordinal));
        Assert.AreNotEqual(quoteColour, final.First(r => r.Text.Contains("five six", StringComparison.Ordinal)).Style.Foreground);
        Assert.IsTrue(lines.All(l => l.ToString().StartsWith("│ ", StringComparison.Ordinal)), "every row of the table is inside the quote");
    }

    [TestMethod]
    public void ShouldWrapLongCellContentToMultipleLines()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should wrap long cell content to multiple lines
        var lines = PiLines("| Header |\n| --- |\n| This is a very long cell content that should wrap |", 25);

        var dataRows = lines.Where(l => l.StartsWith('│') && !l.Contains('─')).ToArray();
        Assert.IsGreaterThan(2, dataRows.Length);
        var text = string.Join(" ", lines);
        foreach (var expected in new[] { "very long", "cell content", "should wrap" }) Assert.Contains(expected, text);
    }

    [TestMethod]
    public void ShouldWrapLongUnbrokenTokensInsideTableCells()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should wrap long unbroken tokens inside table cells (not only at line start)
        const string url = "https://example.com/this/is/a/very/long/url/that/should/wrap";
        var lines = MarkdownBlockRendererTests.Plain(MarkdownBlockRendererTests.Pi(MarkdownLayout.Pi with { Links = LinkDisplay.UrlAfterText }).Render($"| Value |\n| --- |\n| prefix {url} |", 30));

        Assert.IsTrue(lines.All(l => Width(l) <= 30));
        var tableLines = lines.Where(l => l.StartsWith('│')).ToArray();
        Assert.IsNotEmpty(tableLines);
        Assert.IsTrue(tableLines.All(l => l.Count(c => c == '│') == 2), "two borders on every row of a one-column table");
        var extracted = new string(string.Concat(lines).Where(c => !"│├┤─ ".Contains(c)).ToArray());
        Assert.Contains("prefix", extracted);
        Assert.Contains(url, extracted);
    }

    [TestMethod]
    public void ShouldWrapStyledInlineCodeInsideTableCellsWithoutBreakingBorders()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should wrap styled inline code inside table cells without breaking borders
        var lines = PiStyled("| Code |\n| --- |\n| `averyveryveryverylongidentifier` |", 20);

        Assert.IsTrue(lines.SelectMany(l => l).Any(r => r.Style.Background == MarkdownStyles.FromTheme(Theme.Dark).Code.Background), "the code span keeps its style");
        var plain = MarkdownBlockRendererTests.Plain(lines);
        Assert.IsTrue(plain.All(l => Width(l) <= 20));
        Assert.IsTrue(plain.Where(l => l.StartsWith('│')).All(l => l.Count(c => c == '│') == 2));
    }

    [TestMethod]
    public void ShouldHandleExtremelyNarrowWidthGracefully()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should handle extremely narrow width gracefully
        var lines = PiLines("| A | B | C |\n| --- | --- | --- |\n| 1 | 2 | 3 |", 15);

        Assert.IsNotEmpty(lines);
        Assert.IsTrue(lines.All(l => Width(l) <= 15));
    }

    [TestMethod]
    public void ShouldRenderTableCorrectlyWhenItFitsNaturally()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should render table correctly when it fits naturally
        CollectionAssert.AreEqual(
            new[] { "┌───┬───┐", "│ A │ B │", "├───┼───┤", "│ 1 │ 2 │", "└───┴───┘" },
            PiLines("| A | B |\n| --- | --- |\n| 1 | 2 |"));
    }

    [TestMethod]
    public void ShouldNotAddATrailingBlankLineWhenTableIsTheLastRenderedBlock()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Tables > should not add a trailing blank line when table is the last rendered block
        Assert.AreNotEqual(string.Empty, PiLines("| Name |\n| --- |\n| Alice |")[^1]);
    }

    [TestMethod]
    public void ShouldRenderListsAndTablesTogether()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Combined features > should render lists and tables together
        var lines = PiLines("# Test Document\n\n- Item 1\n  - Nested item\n- Item 2\n\n| Col1 | Col2 |\n| --- | --- |\n| A | B |");

        Assert.Contains("Test Document", lines);
        Assert.Contains("- Item 1", lines);
        Assert.Contains("    - Nested item", lines);
        Assert.IsTrue(lines.Any(l => l.Contains("Col1", StringComparison.Ordinal) && l.Contains('│')));
        Assert.AreEqual("", lines[Array.IndexOf(lines, "- Item 2") + 1], "a blank line separates the list from the table");
    }

    // ---- dotTUI -------------------------------------------------------------------------------------

    [TestMethod]
    public void AColumnNeverShrinksBelowItsNaturalWidthWhenTheTableFits()
    {
        var lines = DefaultLines("| a | bb |\n|---|---|\n| ccc | d |", 40);

        CollectionAssert.AreEqual(new[] { "┌─────┬────┐", "│ a   │ bb │", "├─────┼────┤", "│ ccc │ d  │", "└─────┴────┘" }, lines);
    }

    [TestMethod]
    public void WideCellsKeepTheBordersAligned()
    {
        var lines = DefaultLines("| 名前 | 値 |\n|---|---|\n| 日本語のテキスト | x |", 40);

        Assert.IsTrue(lines.Select(Width).Distinct().Count() == 1, "every row is as wide as the borders: " + string.Join("|", lines.Select(Width)));
        Assert.Contains("│ 日本語のテキスト │ x  │", lines);
    }

    [TestMethod]
    public void WideTextWrapsInsideANarrowColumn()
    {
        var lines = DefaultLines("| 名前 |\n|---|\n| 日本語のテキスト |", 12);

        Assert.IsTrue(lines.All(l => Width(l) <= 12));
        Assert.IsTrue(lines.Select(Width).Distinct().Count() == 1);
        Assert.IsGreaterThan(5, lines.Length, "the text wrapped over several rows");
    }

    [TestMethod]
    public void ATableThatCannotFitIsShownAsItsSourceLines()
    {
        const string source = "| alpha | beta | gamma |\n| --- | --- | --- |\n| 1 | 2 | 3 |";

        Assert.AreEqual("┌───────┬──────┬───────┐", DefaultLines(source, 30)[0]);
        CollectionAssert.AreEqual(
            new[] { "| alpha | beta", "| gamma |", "| --- | --- |", "--- |", "| 1 | 2 | 3 |" },
            DefaultLines(source, 15),
            "the source lines, wrapped where they exceed the width");
    }

    [TestMethod]
    public void TheFallbackKeepsTheSourceTextOfATopLevelTable()
    {
        var lines = DefaultLines("|a|b|c|\n|:-|-:|:-:|\n|1|2|3|", 12);

        CollectionAssert.AreEqual(new[] { "|a|b|c|", "|:-|-:|:-:|", "|1|2|3|" }, lines);
    }

    [TestMethod]
    public void TheFallbackOfANestedTableIsRebuiltFromItsCells()
    {
        var lines = DefaultLines("> |a|b|c|\n> |:-|-:|:-:|\n> |1|2|3|", 12);

        CollectionAssert.AreEqual(new[] { "│ | a | b |", "│ c |", "│ | :-- |", "│ --: | :-:", "│ |", "│ | 1 | 2 |", "│ 3 |" }, lines);
    }

    [TestMethod]
    public void TableMinColumnWidthDecidesWhenToGiveUpOnTheGrid()
    {
        const string source = "| aaaa | bbbb |\n| --- | --- |\n| cccc | dddd |";
        var narrow = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark), new MarkdownLayout { TableMinColumnWidth = 1 });
        var wide = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(Theme.Dark), new MarkdownLayout { TableMinColumnWidth = 4 });

        // 7 columns of border and padding leave 4 for the cells at width 11.
        Assert.IsTrue(MarkdownBlockRendererTests.Plain(narrow.Render(source, 11)).All(l => l.Contains('│') || l.Contains('─')));
        Assert.IsFalse(MarkdownBlockRendererTests.Plain(wide.Render(source, 11)).Any(l => l.Contains('┌')));
    }

    [TestMethod]
    public void AnEmptyCellAndAShortRowArePaddedWithBlankCells()
    {
        var lines = DefaultLines("| a | b |\n|---|---|\n| | x |\n| y |", 40);

        CollectionAssert.AreEqual(new[] { "┌───┬───┐", "│ a │ b │", "├───┼───┤", "│   │ x │", "│ y │   │", "└───┴───┘" }, lines);
    }

    [TestMethod]
    public void TableCellsUseTheThemesStyles()
    {
        var styles = MarkdownStyles.FromTheme(Theme.Dark);
        var lines = new MarkdownBlockRenderer(styles).Render("| h |\n|---|\n| c |", 40);

        Assert.AreEqual(styles.TableBorder.Foreground, lines[0].First().Style.Foreground);
        Assert.IsTrue(lines[1].First(r => r.Text.Contains('h')).Style.Decorations.HasFlag(TextDecorations.Bold), "header cells are bold");
        Assert.IsFalse(lines[3].First(r => r.Text.Contains('c')).Style.Decorations.HasFlag(TextDecorations.Bold));
    }
}
