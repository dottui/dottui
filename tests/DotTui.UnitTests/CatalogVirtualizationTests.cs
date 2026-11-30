// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:catalog-virtual")]
public sealed class CatalogVirtualizationTests
{
    /// <summary>Counts every <see cref="GetItem"/> call and records the exact index requested, so tests
    /// can prove not just how many rows were read but which ones.</summary>
    private sealed class CountingItemSource(int count) : IItemSource<string>
    {
        public int AccessCount;
        public readonly List<int> RequestedIndices = [];
        public int Count => count;
        public string GetItem(int index) { AccessCount++; RequestedIndices.Add(index); return $"row-{index}"; }
        public object GetKey(int index) => index;
        public event EventHandler? Invalidated { add { } remove { } }
    }

    private static Table<string> MakeTable(IItemSource<string> items) => new(items) { Columns = [new TableColumn<string>("Value", s => s, 20)] };

    [TestMethod]
    public void EmptySourceRendersNoRowsWithoutThrowing()
    {
        var buffer = new CellBuffer(new Size(20, 10));
        var table = MakeTable(new CountingItemSource(0));
        table.Render(new Rect(0, 0, 20, 10), ref buffer);
        Assert.IsTrue(buffer[0, 1].IsBlank, "with zero items, the first would-be data row must stay empty, not throw or paint stale content.");
    }

    [TestMethod]
    public void SingleItemSourceRendersExactlyOneRow()
    {
        var source = new CountingItemSource(1);
        var buffer = new CellBuffer(new Size(20, 10));
        MakeTable(source).Render(new Rect(0, 0, 20, 10), ref buffer);
        Assert.AreEqual(1, source.AccessCount);
    }

    [TestMethod]
    public void HundredThousandRowSourceOnlyReadsTheVisibleWindowPlusTwoRowOverscanNotEveryRow()
    {
        var source = new CountingItemSource(100_000);
        var buffer = new CellBuffer(new Size(20, 10)); // 9 visible data rows (row 0 is the header)
        MakeTable(source).Render(new Rect(0, 0, 20, 10), ref buffer);
        Assert.AreEqual(11, source.AccessCount, "9 visible rows plus a 2-row overscan below (there is nothing above row 0 to overscan into) = 11, not every one of 100,000 rows.");
    }

    [TestMethod]
    public void ScrollOffsetShiftsTheVisibleWindowPlusOverscanWithoutReadingEveryRow()
    {
        var source = new CountingItemSource(100_000);
        var buffer = new CellBuffer(new Size(20, 10));
        var table = MakeTable(source);
        table.ScrollOffset = 50_000;
        table.Render(new Rect(0, 0, 20, 10), ref buffer);
        Assert.AreEqual(13, source.AccessCount, "9 visible rows plus a 2-row overscan on both sides (49,998-50,010) = 13.");
    }

    [TestMethod]
    public void TableOverscanAtTheTopOfA100ItemSourceRequestsExactlyTheClampedRange()
    {
        var source = new CountingItemSource(100);
        var buffer = new CellBuffer(new Size(20, 10)); // 9 visible data rows
        MakeTable(source).Render(new Rect(0, 0, 20, 10), ref buffer);
        CollectionAssert.AreEqual(Enumerable.Range(0, 11).ToArray(), source.RequestedIndices, "ScrollOffset 0: overscan clamps to [max(0, 0-2), min(100, 0+9+2)) = [0, 11).");
    }

    [TestMethod]
    public void TableOverscanInTheMiddleOfA100ItemSourceRequestsExactlyScrollOffsetPlusMinusTwo()
    {
        var source = new CountingItemSource(100);
        var buffer = new CellBuffer(new Size(20, 10));
        var table = MakeTable(source);
        table.ScrollOffset = 50;
        table.Render(new Rect(0, 0, 20, 10), ref buffer);
        CollectionAssert.AreEqual(Enumerable.Range(48, 13).ToArray(), source.RequestedIndices, "ScrollOffset 50 of 100: [max(0, 48), min(100, 61)) = [48, 61).");
    }

    [TestMethod]
    public void TableOverscanAtTheEndOfA100ItemSourceClampsToCount()
    {
        var source = new CountingItemSource(100);
        var buffer = new CellBuffer(new Size(20, 10));
        var table = MakeTable(source);
        table.ScrollOffset = 95; // only 5 items remain from index 95 to the end of a 100-item source
        table.Render(new Rect(0, 0, 20, 10), ref buffer);
        CollectionAssert.AreEqual(Enumerable.Range(93, 7).ToArray(), source.RequestedIndices, "ScrollOffset 95 of 100: [max(0, 93), min(100, 106)) = [93, 100), clamped below the unclamped 106.");
    }

    [TestMethod]
    public void SelectOverscanRequestsExactlyTheVisibleWindowPlusTwoTrailingRows()
    {
        var source = new CountingItemSource(100);
        var buffer = new CellBuffer(new Size(20, 5));
        new Select<string>(source).Render(new Rect(0, 0, 20, 5), ref buffer);
        CollectionAssert.AreEqual(Enumerable.Range(0, 7).ToArray(), source.RequestedIndices, "Select always starts at item 0 (no ScrollOffset), so overscan only pads 2 rows below the 5-row viewport: [0, 7).");
    }

    [TestMethod]
    public void MultiSelectOverscanRequestsExactlyTheVisibleWindowPlusTwoTrailingRows()
    {
        var source = new CountingItemSource(100);
        var buffer = new CellBuffer(new Size(20, 5));
        new MultiSelect<string>(source).Render(new Rect(0, 0, 20, 5), ref buffer);
        CollectionAssert.AreEqual(Enumerable.Range(0, 7).ToArray(), source.RequestedIndices, "MultiSelect always starts at item 0 (no ScrollOffset), so overscan only pads 2 rows below the 5-row viewport: [0, 7).");
    }

    [TestMethod]
    public void DisabledLabelStillRendersItsTextTruthfullyNotHidden()
    {
        var label = new Label("disabled item") { IsEnabled = false };
        Assert.AreEqual("disabled item", label.Text, "a disabled row's label content is never hidden - callers decide dimming via style, not by dropping content.");
    }
}

[TestClass]
[TestCategory("acceptance:catalog-virtual")]
public sealed class CommandPaletteFilteringTests
{
    private static Command MakeCommand(string displayName) => new(displayName, _ => ValueTask.CompletedTask, displayName);

    [TestMethod]
    public void FilteredCommandsExcludesACommandWhoseNameIsNotASubsequenceOfTheQuery()
    {
        var palette = new CommandPalette { Commands = [MakeCommand("Help"), MakeCommand("Hex")], Query = "xyz" };
        Assert.AreEqual(0, palette.FilteredCommands.Count, "no character of 'Help' matches 'x', and 'Hex' has no 'y', so neither is a subsequence match for 'xyz'.");
    }

    [TestMethod]
    public void FilteredCommandsWithAnEmptyQueryIsEveryCommandInOrder()
    {
        var commands = new[] { MakeCommand("Zulu"), MakeCommand("Alpha") };
        var palette = new CommandPalette { Commands = commands, Query = "" };
        CollectionAssert.AreEqual(commands, palette.FilteredCommands.ToArray());
    }

    [TestMethod]
    public void FilteredCommandsMatchesCaseInsensitivelyAndEveryWhitespaceSeparatedTokenMustMatch()
    {
        var palette = new CommandPalette
        {
            Commands = [MakeCommand("Git Status"), MakeCommand("Git Commit"), MakeCommand("Show Status")],
            Query = "GIT status",
        };
        CollectionAssert.AreEqual(new[] { "Git Status" }, palette.FilteredCommands.Select(c => c.DisplayName).ToArray());
    }

    [TestMethod]
    public void FilteredCommandsOrdersByPiFuzzyScoreAscendingAndExcludesNonMatches()
    {
        var palette = new CommandPalette
        {
            Commands =
            [
                MakeCommand("Settings: General"),
                MakeCommand("Git Status"),
                MakeCommand("Go To Definition"), // no 's' anywhere in this name: not a subsequence match for "gs"
            ],
            Query = "gs",
        };

        var filtered = palette.FilteredCommands;

        Assert.AreEqual(2, filtered.Count, "'Go To Definition' has no 's', so it is excluded.");
        // pi scores: "git status" = g at 0 (-5 run, -10 boundary) + s at 4 (+6 gap, -10 boundary, +0.4) = -18.6;
        // "settings: general" = g at 6 (+0.6) + s at 7 (-5 run, +0.7) = -3.7. Lower is better.
        Assert.AreEqual("Git Status", filtered[0].DisplayName);
        Assert.AreEqual("Settings: General", filtered[1].DisplayName);
    }

    [TestMethod]
    public void FilteredCommandsRanksAMatchAtTheStartOfTheNameFirstThenAWordStartThenAMidWordMatch()
    {
        var palette = new CommandPalette
        {
            Commands =
            [
                MakeCommand("Zulu Alpha"),   // pi score: a at 5 after a space = -10 + 0.5 = -9.5
                MakeCommand("Yankee Alpha"), // pi score: a at 1, mid-word = +0.1
                MakeCommand("Alpha"),        // pi score: a at 0 = -5 (run) - 10 (boundary) = -15
            ],
            Query = "a",
        };

        var filtered = palette.FilteredCommands;

        Assert.AreEqual(3, filtered.Count);
        // Behaviour change from the previous integer scorer, which ranked "Zulu Alpha" ahead of "Alpha" (a tie broken by index):
        // pi's scoring rewards the match at the very start of the text.
        CollectionAssert.AreEqual(new[] { "Alpha", "Zulu Alpha", "Yankee Alpha" }, filtered.Select(c => c.DisplayName).ToArray());
    }

    [TestMethod]
    public void FilteredCommandsBreaksTiedScoresByOriginalIndex()
    {
        var palette = new CommandPalette
        {
            Commands = [MakeCommand("Xa"), MakeCommand("Ya"), MakeCommand("Za")], // each: a at 1, mid-word = +0.1
            Query = "a",
        };

        CollectionAssert.AreEqual(new[] { "Xa", "Ya", "Za" }, palette.FilteredCommands.Select(c => c.DisplayName).ToArray());
    }

    [TestMethod]
    public void TypingCmpOrdersTheCommandsAsPiFuzzyFilterDoes()
    {
        // Expected order recorded from pi's fuzzyFilter (packages/tui/src/fuzzy.ts at 147b502) over the same names and query.
        string[] names =
        [
            "Compact", "Copy Message", "Command Palette", "Settings: Theme", "Open Component Map",
            "Clear Messages", "Compare Files", "camp", "C:\\mp", "Toggle Compact Mode",
        ];
        var palette = new CommandPalette { Commands = names.Select(MakeCommand).ToArray(), Query = "cmp" };

        CollectionAssert.AreEqual(
            new[] { "Compact", "Compare Files", "camp", "C:\\mp", "Command Palette", "Open Component Map", "Toggle Compact Mode" },
            palette.FilteredCommands.Select(c => c.DisplayName).ToArray());
    }
}

[TestClass]
[TestCategory("acceptance:catalog-virtual")]
public sealed class ChartNonFiniteValueTests
{
    [TestMethod]
    public void SparklineRejectModeThrowsNamingValues()
    {
        var sparkline = new Sparkline { Values = [1, double.NaN, 3], NonFiniteMode = NonFiniteValueMode.Reject };
        var buffer = new CellBuffer(new Size(3, 5));
        ArgumentException? ex = null;
        try { sparkline.Render(new Rect(0, 0, 3, 5), ref buffer); }
        catch (ArgumentException caught) { ex = caught; }
        Assert.IsNotNull(ex);
        Assert.AreEqual(typeof(ArgumentException), ex!.GetType());
        Assert.AreEqual(nameof(Sparkline.Values), ex!.ParamName);
    }

    [TestMethod]
    public void BarChartGapModeSkipsOnlyTheNonFiniteBarAndKeepsOtherSeriesAtTheirOwnSlot()
    {
        var chart = new BarChart
        {
            Series = [new ChartSeries("A", [double.NaN, 2]), new ChartSeries("B", [4, 6])],
            NonFiniteMode = NonFiniteValueMode.Gap,
        };
        var buffer = new CellBuffer(new Size(20, 10));
        chart.Render(new Rect(0, 0, 20, 10), ref buffer);

        // Series A's first bar (point 0, series 0) is skipped: its column (plotArea.X = 4) never receives a bar.
        for (var y = 0; y < 8; y++) Assert.IsFalse(buffer[4, y].Glyph == "█", $"column 4 (Series A's skipped first bar) must have no bar cell at row {y}.");
        // Series B's first bar (point 0, series 1) still draws in its own slot (column 8), unaffected by A's gap.
        Assert.AreEqual("█", buffer[8, 7].Glyph, "Series B's first bar still draws at its own slot; a NaN in Series A does not shift or suppress it.");
    }

    [TestMethod]
    public void BarChartRejectModeThrowsNamingTheOffendingSeries()
    {
        var chart = new BarChart
        {
            Series = [new ChartSeries("A", [1, 2]), new ChartSeries("B", [4, double.PositiveInfinity])],
            NonFiniteMode = NonFiniteValueMode.Reject,
        };
        var buffer = new CellBuffer(new Size(20, 10));
        ArgumentException? ex = null;
        try { chart.Render(new Rect(0, 0, 20, 10), ref buffer); }
        catch (ArgumentException caught) { ex = caught; }
        Assert.IsNotNull(ex);
        Assert.AreEqual(typeof(ArgumentException), ex!.GetType());
        StringAssert.Contains(ex.Message, "Series 'B'");
        Assert.AreEqual(nameof(BarChart.Series), ex.ParamName);
    }

    [TestMethod]
    public void BarChartDefaultNonFiniteModeIsGap()
    {
        Assert.AreEqual(NonFiniteValueMode.Gap, new BarChart().NonFiniteMode);
    }

    [TestMethod]
    public void ChartGapModeBreaksTheLineAtTheGapAndKeepsLaterPointsAtTheirOwnXPosition()
    {
        var chart = new Chart { Series = [new ChartSeries("A", [1, double.NaN, 3])], NonFiniteMode = NonFiniteValueMode.Gap };
        var buffer = new CellBuffer(new Size(20, 10));
        chart.Render(new Rect(0, 0, 20, 10), ref buffer);

        // Column 5 (the NaN's own x position, plotArea.X = 4 + index 1) receives no point and no line
        // segment: the gap breaks the line rather than connecting index 0 straight to index 2.
        for (var y = 0; y < 8; y++) Assert.IsFalse(buffer[5, y].Glyph == "•", $"column 5 (the NaN's own position) must carry no point or line segment at row {y}.");
        // The point for value 3 (index 2) still lands at its own column (6 = plotArea.X + 2), not shifted
        // left into column 5 by the gap.
        Assert.AreEqual("•", buffer[6, 0].Glyph, "value 3 (the series maximum) plots at its own x position, column 6, row 0 (the top).");
    }

    [TestMethod]
    public void ChartRejectModeThrowsNamingTheOffendingSeries()
    {
        var chart = new Chart { Series = [new ChartSeries("Readings", [1, double.NegativeInfinity, 3])], NonFiniteMode = NonFiniteValueMode.Reject };
        var buffer = new CellBuffer(new Size(20, 10));
        ArgumentException? ex = null;
        try { chart.Render(new Rect(0, 0, 20, 10), ref buffer); }
        catch (ArgumentException caught) { ex = caught; }
        Assert.IsNotNull(ex);
        Assert.AreEqual(typeof(ArgumentException), ex!.GetType());
        StringAssert.Contains(ex.Message, "Series 'Readings'");
        Assert.AreEqual(nameof(Chart.Series), ex.ParamName);
    }

    [TestMethod]
    public void ChartDefaultNonFiniteModeIsGap()
    {
        Assert.AreEqual(NonFiniteValueMode.Gap, new Chart().NonFiniteMode);
    }
}
