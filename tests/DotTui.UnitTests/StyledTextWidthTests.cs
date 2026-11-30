// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

// pi measures ANSI strings with its own width table (string-width plus terminal exceptions). StyledText measures with dotTUI's pinned
// Unicode 17 tables through DefaultTextWidthProvider, so a few clusters differ from pi on purpose; each is a test below that carries the
// pi name, asserts dotTUI's width and says why in a "differs from pi" comment.
[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextWidthTests
{
    private static readonly TextWidthOptions Tab3 = new() { TabWidth = 3 };

    private static int Width(string text) => new StyledText(text).DisplayWidth();

    // ---- visible-width.test.ts ---------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > measures styled ASCII without counting escape sequences
    [TestMethod]
    public void MeasuresStyledAsciiWithoutCountingStyleOrLink()
    {
        Assert.AreEqual(11, Text(("hello", Red), (" world", Plain)).DisplayWidth());
        Assert.AreEqual(4, Text(("link", Linked("https://example.com"))).DisplayWidth());
    }

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > counts tabs as three columns in styled text
    [TestMethod]
    public void CountsTabsAsTabWidthColumnsInStyledText()
    {
        Assert.AreEqual(5, Text(("a\tb", Bold)).DisplayWidth(Tab3));
        Assert.AreEqual(6, Text(("a\tb", Bold)).DisplayWidth());
        Assert.AreEqual(6, Text(("a\tb", Bold)).DisplayWidth(new TextWidthOptions { TabWidth = 4 }));
        Assert.AreEqual(2, Text(("a\tb", Bold)).DisplayWidth(new TextWidthOptions { TabWidth = 0 }));
    }

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > measures styled non-ASCII text
    [TestMethod]
    public void MeasuresStyledNonAsciiText()
    {
        Assert.AreEqual(7, Text(("日本", Red), (" ok", Plain)).DisplayWidth());
        Assert.AreEqual(2, Text(("─→", Red)).DisplayWidth());
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > visibleWidth > counts tabs inline and skips ANSI inline
    [TestMethod]
    public void CountsTabsInlineNextToWideCharacters() => Assert.AreEqual(5, Text(("\t", Plain), ("界", Red)).DisplayWidth(Tab3));

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > treats unterminated escape sequences as zero-width control characters
    [TestMethod]
    public void TreatsAControlCharacterAsZeroWidth()
    {
        Assert.AreEqual(3, Width("\u001b[31"), "ESC takes no column; the three characters after it are text");
        Assert.AreEqual(1, Width("a\u001b"));
        Assert.AreEqual(2, Width("a\u0007b"));
    }

    // ---- truncate-to-width.test.ts > visibleWidth -------------------------------------------------------------------------------

    // pi: packages/tui/test/truncate-to-width.test.ts > visibleWidth > keeps ordinary combining marks zero-width
    [TestMethod]
    public void KeepsOrdinaryCombiningMarksZeroWidth()
    {
        Assert.AreEqual(1, Width("e\u0301"));
        Assert.AreEqual(5, Width("čřžůú"));
        Assert.AreEqual(1, Width("שָׁ"));
        Assert.AreEqual(1, Width("بّ"));
        Assert.AreEqual(1, Width("རྐ"));
        Assert.AreEqual(1, Width("ᜠ᜴"));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > visibleWidth > keeps CJK and Japanese width accounting unchanged
    [TestMethod]
    public void KeepsCjkAndJapaneseWidthAccountingUnchanged()
    {
        Assert.AreEqual(4, Width("网络"));
        Assert.AreEqual(12, Width("ネットワーク"));
        Assert.AreEqual(2, Width("が"));
        Assert.AreEqual(2, Width("か\u3099"));
    }

    // ---- regression-regional-indicator-width.test.ts -----------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should treat isolated regional indicators as width 2
    [TestMethod]
    public void ShouldTreatIsolatedRegionalIndicatorsAsWidthTwo()
    {
        // differs from pi: dotTUI's pinned Unicode 17 East Asian Width data classes regional indicators Neutral (1 column) and gives no
        // emoji-presentation width to a flag pair, so a lone indicator and a pair are both 1 column where pi reports 2.
        Assert.AreEqual(1, Width("🇨"));
        Assert.AreEqual(1, Width("🇨🇳"));
    }

    // pi: packages/tui/test/regression-regional-indicator-width.test.ts > regional indicator width regression > treats partial flag grapheme as full-width to avoid streaming render drift
    [TestMethod]
    public void TreatsPartialFlagGraphemeAsFullWidthToAvoidStreamingRenderDrift()
    {
        // differs from pi: see ShouldTreatIsolatedRegionalIndicatorsAsWidthTwo. The width is still the one CellBuffer.PutText draws with,
        // which is what keeps a differential render from drifting.
        Assert.AreEqual(1, Width("🇨"));
        Assert.AreEqual(9, Width("      - 🇨"));
    }

    // pi: packages/tui/test/regression-regional-indicator-width.test.ts > regional indicator width regression > wraps intermediate partial-flag list line before overflow
    [TestMethod]
    public void WrapsIntermediatePartialFlagListLineBeforeOverflow()
    {
        // differs from pi: with the indicator one column wide the line is 9 columns and fits width 9; at width 8 it wraps before the flag.
        var text = new StyledText("      - 🇨");

        Assert.HasCount(1, text.Wrap(9));
        var wrapped = text.Wrap(8);
        Assert.HasCount(2, wrapped);
        Assert.AreEqual(7, wrapped[0].DisplayWidth());
        Assert.AreEqual(1, wrapped[1].DisplayWidth());
    }

    // pi: packages/tui/test/regression-regional-indicator-width.test.ts > regional indicator width regression > treats all regional-indicator singleton graphemes as width 2
    [TestMethod]
    public void TreatsAllRegionalIndicatorSingletonGraphemesAsWidthTwo()
    {
        // differs from pi: every singleton U+1F1E6..U+1F1FF is 1 column in dotTUI.
        for (var cp = 0x1F1E6; cp <= 0x1F1FF; cp++)
            Assert.AreEqual(1, Width(char.ConvertFromUtf32(cp)), $"U+{cp:X}");
    }

    // pi: packages/tui/test/regression-regional-indicator-width.test.ts > regional indicator width regression > keeps full flag pairs at width 2
    [TestMethod]
    public void KeepsFullFlagPairsAtWidthTwo()
    {
        // differs from pi: a flag pair is one grapheme cluster of two Neutral code points, 1 column in dotTUI.
        foreach (var flag in new[] { "🇯🇵", "🇺🇸", "🇬🇧", "🇨🇳", "🇩🇪", "🇫🇷" })
            Assert.AreEqual(1, Width(flag), $"Expected {flag} to be width 1");
    }

    // pi: packages/tui/test/regression-regional-indicator-width.test.ts > regional indicator width regression > keeps common streaming emoji intermediates at stable width
    [TestMethod]
    public void KeepsCommonStreamingEmojiIntermediatesAtStableWidth()
    {
        foreach (var sample in new[] { "👍", "👍🏻", "✅", "⚡", "⚡️", "👨", "👨‍💻", "🏳️‍🌈" })
            Assert.AreEqual(2, Width(sample), $"Expected {sample} to be width 2");
    }

    // ---- behaviour of the width options and of multi-line text --------------------------------------------------------------------

    [TestMethod]
    public void AmbiguousWidthCharactersFollowTheOption()
    {
        Assert.AreEqual(1, new StyledText("─").DisplayWidth());
        Assert.AreEqual(2, new StyledText("─").DisplayWidth(new TextWidthOptions { AmbiguousAsWide = true }));
    }

    [TestMethod]
    public void EmojiWidthFollowsTheOption()
    {
        Assert.AreEqual(2, new StyledText("❤").DisplayWidth());
        Assert.AreEqual(1, new StyledText("❤").DisplayWidth(new TextWidthOptions { EmojiAsWide = false, TabWidth = 4 }));
    }

    [TestMethod]
    public void MultiLineTextIsAsWideAsItsWidestLine()
    {
        Assert.AreEqual(5, Width("ab\r\nhello\rx\nyz"));
        Assert.AreEqual(0, Width(string.Empty));
        Assert.AreEqual(0, new StyledText(Array.Empty<TextRun>()).DisplayWidth());
    }

    [TestMethod]
    public void WidthSumsAcrossRunsWithoutDoubleCountingAClusterSplitOverARunBoundary()
    {
        // A combining mark in its own run joins the base letter's cluster only within one run: runs are segmented separately, so the mark
        // stays a zero-width cluster of its own and the width is still 1.
        Assert.AreEqual(1, Text(("e", Red), ("\u0301", Green)).DisplayWidth());
    }

    [TestMethod]
    public void WidthOfAVeryLongRunMatchesTheSumOfItsParts()
    {
        var unit = "a界e\u0301👍";
        var text = new StyledText(string.Concat(Enumerable.Repeat(unit, 5000)));

        Assert.AreEqual(5000 * Width(unit), text.DisplayWidth());
        Assert.AreEqual(5000 * 6, text.DisplayWidth());
    }
}
