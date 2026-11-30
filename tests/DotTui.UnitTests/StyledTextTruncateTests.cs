// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

// pi's truncateToWidth returns ANSI strings and brackets the ellipsis with resets; here the ellipsis is its own run in
// ellipsisStyle (Style.Default unless given), which is the same visual result: it never inherits the colour or link of the text it replaces.
[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextTruncateTests
{
    private static readonly TextWidthOptions Tab3 = new() { TabWidth = 3 };

    // ---- truncate-to-width.test.ts ---------------------------------------------------------------------------------------------

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > keeps output within width for very large unicode input
    [TestMethod]
    public void KeepsOutputWithinWidthForVeryLargeUnicodeInput()
    {
        var text = new StyledText(string.Concat(Enumerable.Repeat("🙂界", 100_000)));

        var truncated = text.Truncate(40, "…");

        Assert.IsLessThanOrEqualTo(40, truncated.DisplayWidth());
        Assert.IsTrue(truncated.ToString().EndsWith('…'));
        Assert.AreEqual(Plain, truncated[^1].Style);
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > preserves ANSI styling for kept text and resets before and after ellipsis
    [TestMethod]
    public void PreservesStylingForKeptTextAndKeepsTheEllipsisUnstyled()
    {
        var text = new StyledText(string.Concat(Enumerable.Repeat("hello ", 1000)), Red);

        var truncated = text.Truncate(20, "…");

        Assert.IsLessThanOrEqualTo(20, truncated.DisplayWidth());
        AssertRuns(truncated, ("hello hello hello h", Red), ("…", Plain));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > closes a BEL-terminated OSC 8 link when truncating its label
    [TestMethod]
    public void ClosesTheLinkBeforeTheEllipsisWhenTruncatingItsLabel()
    {
        var linked = Linked("https://example.com");
        var text = Text(("some-longer-label-here", linked));

        var truncated = text.Truncate(15);

        AssertRuns(truncated, ("some-longer-", linked), ("...", Plain));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > handles malformed ANSI escape prefixes without hanging
    [TestMethod]
    public void HandlesEscapeCharactersInTheTextWithoutHanging()
    {
        var text = new StyledText("abc\u001bnot-ansi " + string.Concat(Enumerable.Repeat("🙂", 1000)));

        var truncated = text.Truncate(20, "…");

        Assert.IsLessThanOrEqualTo(20, truncated.DisplayWidth());
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > clips wide ellipsis safely and brackets it with resets
    [TestMethod]
    public void ClipsAWideEllipsisSafely()
    {
        var text = new StyledText("abcdef");

        Assert.AreEqual(string.Empty, text.Truncate(1, "🙂").ToString());
        AssertRuns(text.Truncate(2, "🙂"), ("🙂", Plain));
        Assert.IsLessThanOrEqualTo(2, text.Truncate(2, "🙂").DisplayWidth());
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > returns the original text when it already fits even if ellipsis is too wide
    [TestMethod]
    public void ReturnsTheOriginalTextWhenItAlreadyFitsEvenIfTheEllipsisIsTooWide()
    {
        var a = new StyledText("a");
        var wide = new StyledText("界");

        Assert.AreSame(a, a.Truncate(2, "🙂"));
        Assert.AreSame(wide, wide.Truncate(2, "🙂"));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > pads truncated output to requested width
    [TestMethod]
    public void PadsTruncatedOutputToRequestedWidth()
    {
        var truncated = new StyledText("🙂界🙂界🙂界").Truncate(8, "…").PadRight(8, Plain);

        Assert.AreEqual(8, truncated.DisplayWidth());
        Assert.AreEqual("🙂界🙂… ", truncated.ToString());
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > adds a trailing reset when truncating without an ellipsis
    [TestMethod]
    public void TruncatesWithoutAnEllipsisAndKeepsTheStyleOfTheKeptText()
    {
        var truncated = new StyledText(string.Concat(Enumerable.Repeat("hello", 100)), Red).Truncate(10, string.Empty);

        AssertRuns(truncated, ("hellohello", Red));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > keeps a contiguous prefix instead of skipping a wide grapheme and resuming later
    [TestMethod]
    public void KeepsAContiguousPrefixInsteadOfSkippingAWideGraphemeAndResumingLater()
    {
        var truncated = new StyledText("🙂\t界 ").Truncate(7, "…", options: Tab3).PadRight(7, Plain, Tab3);

        Assert.AreEqual("🙂\t… ", truncated.ToString());
        Assert.AreEqual(7, truncated.DisplayWidth(Tab3));
    }

    // ---- behaviour the plan relies on --------------------------------------------------------------------------------------------

    [TestMethod]
    public void TextThatFitsExactlyIsReturnedUnchanged()
    {
        var text = new StyledText("exactly ten", Red);

        Assert.AreSame(text, text.Truncate(11));
        Assert.AreSame(text, text.Truncate(40));
    }

    [TestMethod]
    public void TheEllipsisWidthCountsTowardTheLimit()
    {
        var text = new StyledText("abcdefghij");

        AssertRuns(text.Truncate(8), ("abcde...", Plain));
        AssertRuns(text.Truncate(5, "…"), ("abcd…", Plain));
        Assert.AreEqual(8, text.Truncate(8).DisplayWidth());
    }

    [TestMethod]
    public void ZeroOrNegativeWidthReturnsEmptyText()
    {
        var text = new StyledText("abc");

        Assert.IsEmpty(text.Truncate(0));
        Assert.IsEmpty(text.Truncate(-3));
    }

    [TestMethod]
    public void EmptyTextFitsAnyPositiveWidth()
    {
        var text = new StyledText(string.Empty);

        Assert.AreSame(text, text.Truncate(5));
    }

    [TestMethod]
    public void TheEllipsisUsesTheGivenStyleAndNeverTheLinkOfTheTruncatedText()
    {
        var linked = Linked("https://example.com", Red);

        var truncated = Text(("a long linked label", linked)).Truncate(8, "~", Bold);

        AssertRuns(truncated, ("a long ", linked), ("~", Bold));
    }

    [TestMethod]
    public void DropsWholeRunsPastTheCutAndKeepsEarlierRunStyles()
    {
        var text = Text(("ab", Red), ("cd", Green), ("efgh", Magenta));

        AssertRuns(text.Truncate(5, "…"), ("ab", Red), ("cd", Green), ("…", Plain));
        AssertRuns(text.Truncate(3, "…"), ("ab", Red), ("…", Plain));
    }

    [TestMethod]
    public void NeverSplitsAWideCharacterAtTheCut()
    {
        var truncated = new StyledText("日本語日本語").Truncate(6, "…");

        Assert.AreEqual("日本…", truncated.ToString());
        Assert.AreEqual(5, truncated.DisplayWidth());
    }

    // ---- truncated-text.test.ts: pi's TruncatedText composes truncate and pad; the same pipeline is built here from the public members --------

    // pi renders one row: paddingX spaces, the first line truncated to the room left, then padding to the full width.
    private static StyledText Row(StyledText text, int width, int paddingX)
    {
        var firstLine = text.Wrap(int.MaxValue)[0];
        var available = Math.Max(0, width - (2 * paddingX));
        return StyledText.Concat(new StyledText(new string(' ', paddingX)), firstLine.Truncate(available)).PadRight(width, Plain);
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > pads output lines to exactly match width
    [TestMethod]
    public void PadsOutputLinesToExactlyMatchWidth() => Assert.AreEqual(50, Row(new StyledText("Hello world"), 50, 1).DisplayWidth());

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > truncates long text and pads to width
    [TestMethod]
    public void TruncatesLongTextAndPadsToWidth()
    {
        var row = Row(new StyledText("This is a very long piece of text that will definitely exceed the available width"), 30, 1);

        Assert.AreEqual(30, row.DisplayWidth());
        StringAssert.Contains(row.ToString(), "...");
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > preserves ANSI codes in output and pads correctly
    [TestMethod]
    public void PreservesStylesInOutputAndPadsCorrectly()
    {
        var row = Row(Text(("Hello", Red), (" ", Plain), ("world", Green)), 40, 1);

        Assert.AreEqual(40, row.DisplayWidth());
        Assert.IsTrue(row.Any(r => r.Style == Red) && row.Any(r => r.Style == Green));
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > truncates styled text and adds reset code before ellipsis
    [TestMethod]
    public void TruncatesStyledTextAndKeepsTheEllipsisOutsideTheStyle()
    {
        var row = Row(new StyledText("This is a very long red text that will be truncated", Red), 20, 1);

        Assert.AreEqual(20, row.DisplayWidth());
        var ellipsisRun = row.Single(r => r.Text.Contains("..."));
        Assert.AreEqual(Plain, ellipsisRun.Style);
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > handles text that fits exactly
    [TestMethod]
    public void HandlesTextThatFitsWithoutAnEllipsis()
    {
        var row = Row(new StyledText("Hello world"), 30, 1);

        Assert.AreEqual(30, row.DisplayWidth());
        Assert.IsFalse(row.ToString().Contains("..."));
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > handles empty text
    [TestMethod]
    public void HandlesEmptyText() => Assert.AreEqual(30, Row(new StyledText(string.Empty), 30, 1).DisplayWidth());

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > stops at newline and only shows first line
    [TestMethod]
    public void StopsAtNewlineAndOnlyShowsTheFirstLine()
    {
        var row = Row(new StyledText("First line\nSecond line\nThird line"), 40, 1);

        Assert.AreEqual(40, row.DisplayWidth());
        Assert.AreEqual("First line", row.ToString().Trim());
    }

    // pi: packages/tui/test/truncated-text.test.ts > TruncatedText component > truncates first line even with newlines in text
    [TestMethod]
    public void TruncatesTheFirstLineEvenWithNewlinesInTheText()
    {
        var row = Row(new StyledText("This is a very long first line that needs truncation\nSecond line"), 25, 1);

        Assert.AreEqual(25, row.DisplayWidth());
        StringAssert.Contains(row.ToString(), "...");
        Assert.IsFalse(row.ToString().Contains("Second line"));
    }
}
