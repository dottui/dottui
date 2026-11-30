// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

// pi's wrapTextWithAnsi tests assert on ANSI strings; here the same inputs are built as styled runs, so "re-emit the SGR or OSC 8 code on
// the continuation line" becomes "the continuation line's runs carry the style and link". Reset and underline-off bookkeeping has no
// equivalent: a StyledText line never carries style it does not draw.
[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextWrapTests
{
    private const string Url = "https://example.com/very/long/path/that/will/wrap";

    // ---- underline styling --------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > underline styling > should not apply underline style before the styled text
    [TestMethod]
    public void ShouldNotApplyUnderlineStyleBeforeTheStyledText()
    {
        var text = Text(("read this thread ", Plain), (Url, Underlined));

        var wrapped = text.Wrap(40);

        AssertRuns(wrapped[0], ("read this thread", Plain));
        Assert.AreEqual(Underlined, wrapped[1][0].Style);
        StringAssert.Contains(wrapped[1].ToString(), "https://");
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > underline styling > should not have whitespace before underline reset code
    [TestMethod]
    public void ShouldNotHaveWhitespaceBeforeUnderlineReset()
    {
        var text = Text(("underlined text here ", Underlined), ("more", Plain));

        var wrapped = text.Wrap(18);

        Assert.IsFalse(wrapped[0].ToString().EndsWith(' '), $"'{wrapped[0]}' must not end with the underlined space");
        AssertRuns(wrapped[0], ("underlined text", Underlined));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > underline styling > should not bleed underline to padding - each line should end with reset for underline only
    [TestMethod]
    public void ShouldNotBleedUnderlineToPaddingEachLineShouldEndWithResetForUnderlineOnly()
    {
        var url = "https://example.com/very/long/path/that/will/definitely/wrap";
        var text = Text(("prefix ", Plain), (url, Underlined), (" suffix", Plain));

        var wrapped = text.Wrap(30);

        Assert.AreEqual(4, wrapped.Count);
        for (var i = 1; i < wrapped.Count - 1; i++)
        {
            Assert.IsTrue(wrapped[i].All(r => r.Style == Underlined), $"line {i} '{wrapped[i]}' is entirely underlined");
            Assert.AreEqual(Underlined, wrapped[i][^1].Style);
        }
        AssertRuns(wrapped[^1], ("suffix", Plain));
    }

    // ---- background colour preservation ---------------------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > background color preservation > should preserve background color across wrapped lines without full reset
    [TestMethod]
    public void ShouldPreserveBackgroundColorAcrossWrappedLinesWithoutFullReset()
    {
        var text = Text(("hello world this is blue background text", OnBlue));

        var wrapped = text.Wrap(15);

        CollectionAssert.AreEqual(new[] { "hello world", "this is blue", "background text" }, Strings(wrapped));
        foreach (var line in wrapped) AssertRuns(line, (line.ToString(), OnBlue));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > background color preservation > should reset underline but preserve background when wrapping underlined text inside background
    [TestMethod]
    public void ShouldResetUnderlineButPreserveBackgroundWhenWrappingUnderlinedTextInsideBackground()
    {
        var underlinedOnRed = OnRed with { Decorations = TextDecorations.Underline };
        var text = Text(("prefix ", OnRed), ("UNDERLINED_CONTENT_THAT_WRAPS", underlinedOnRed), (" suffix", OnRed));

        var wrapped = text.Wrap(20);

        CollectionAssert.AreEqual(new[] { "prefix", "UNDERLINED_CONTENT_T", "HAT_WRAPS suffix" }, Strings(wrapped));
        foreach (var line in wrapped)
            Assert.IsTrue(line.All(r => r.Style.Background == OnRed.Background), $"'{line}' keeps the background on every run");
        AssertRuns(wrapped[1], ("UNDERLINED_CONTENT_T", underlinedOnRed));
        AssertRuns(wrapped[2], ("HAT_WRAPS", underlinedOnRed), (" suffix", OnRed));
    }

    // ---- basic wrapping -----------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should handle LF, CRLF, and CR line endings
    [TestMethod]
    public void ShouldHandleLfCrlfAndCrLineEndings()
    {
        var wrapped = new StyledText("first\nsecond\r\nthird\rfourth").Wrap(80);

        CollectionAssert.AreEqual(new[] { "first", "second", "third", "fourth" }, Strings(wrapped));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should preserve ANSI state across CRLF and CR line endings
    [TestMethod]
    public void ShouldPreserveAnsiStateAcrossCrlfAndCrLineEndings()
    {
        var wrapped = new StyledText("first\r\nsecond\rthird", Red).Wrap(80);

        CollectionAssert.AreEqual(new[] { "first", "second", "third" }, Strings(wrapped));
        foreach (var line in wrapped) AssertRuns(line, (line.ToString(), Red));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should wrap plain text correctly
    [TestMethod]
    public void ShouldWrapPlainTextCorrectly()
    {
        var wrapped = new StyledText("hello world this is a test").Wrap(10);

        Assert.IsGreaterThan(1, wrapped.Count);
        foreach (var line in wrapped) Assert.IsLessThanOrEqualTo(10, line.DisplayWidth());
        CollectionAssert.AreEqual(new[] { "hello", "world this", "is a test" }, Strings(wrapped));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should break CJK runs at grapheme boundaries after Latin text
    [TestMethod]
    public void ShouldBreakCjkRunsAtGraphemeBoundariesAfterLatinText()
    {
        var wrapped = new StyledText("This is an example 中文汉字测试段落内容中文汉字测试段落内容.").Wrap(40);

        CollectionAssert.AreEqual(new[] { "This is an example 中文汉字测试段落内容", "中文汉字测试段落内容." }, Strings(wrapped));
        foreach (var line in wrapped) Assert.IsLessThanOrEqualTo(40, line.DisplayWidth());
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should preserve color codes when wrapping CJK runs
    [TestMethod]
    public void ShouldPreserveColorCodesWhenWrappingCjkRuns()
    {
        var wrapped = new StyledText("This is an example 中文汉字测试段落内容中文汉字测试段落内容.", Red).Wrap(40);

        Assert.AreEqual(2, wrapped.Count);
        AssertRuns(wrapped[0], ("This is an example 中文汉字测试段落内容", Red));
        AssertRuns(wrapped[1], ("中文汉字测试段落内容.", Red));
        foreach (var line in wrapped) Assert.IsLessThanOrEqualTo(40, line.DisplayWidth());
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should truncate trailing whitespace that exceeds width
    [TestMethod]
    public void ShouldTruncateTrailingWhitespaceThatExceedsWidth()
    {
        var wrapped = new StyledText("  ").Wrap(1);

        Assert.IsLessThanOrEqualTo(1, wrapped[0].DisplayWidth());
        Assert.AreEqual(string.Empty, wrapped[0].ToString());
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should preserve color codes across wraps
    [TestMethod]
    public void ShouldPreserveColorCodesAcrossWraps()
    {
        var wrapped = new StyledText("hello world this is red", Red).Wrap(10);

        CollectionAssert.AreEqual(new[] { "hello", "world this", "is red" }, Strings(wrapped));
        foreach (var line in wrapped)
        {
            Assert.IsTrue(line.All(r => r.Style == Red), $"'{line}' stays red");
            Assert.IsFalse(line.ToString().EndsWith(' '));
        }
    }

    // ---- OSC 8 hyperlinks (Style.Link) ----------------------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > re-emits OSC 8 open at the start of continuation lines
    [TestMethod]
    public void ReEmitsOsc8OpenAtTheStartOfContinuationLines()
    {
        var linked = Linked("https://example.com");

        var lines = Text(("0123456789", linked)).Wrap(6);

        CollectionAssert.AreEqual(new[] { "012345", "6789" }, Strings(lines));
        foreach (var line in lines) AssertRuns(line, (line.ToString(), linked));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > closes OSC 8 before each line break
    [TestMethod]
    public void ClosesOsc8BeforeEachLineBreak()
    {
        // A run's link is part of its style, so a line ends exactly where its last linked run ends: no run on a line extends the link past
        // the break, and the text after the link is not linked.
        var linked = Linked("https://example.com");

        var lines = Text(("0123456789", linked), (" tail", Plain)).Wrap(6);

        CollectionAssert.AreEqual(new[] { "012345", "6789", "tail" }, Strings(lines));
        AssertRuns(lines[1], ("6789", linked));
        AssertRuns(lines[2], ("tail", Plain));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > preserves BEL terminators when wrapping OAuth-style hyperlinks
    [TestMethod]
    public void PreservesTheLinkWhenWrappingOAuthStyleHyperlinks()
    {
        // differs from pi: the BEL or ST terminator is parse-time syntax (AnsiText), not part of a Style, so this asserts the link target.
        var url = "https://example.com/oauth/" + new string('a', 32);
        var linked = Linked(url);

        var lines = Text((url, linked)).Wrap(20);

        Assert.IsGreaterThan(1, lines.Count);
        foreach (var line in lines) Assert.IsTrue(line.All(r => r.Style.Link == url), $"'{line}' keeps the hyperlink");
        Assert.AreEqual(url, string.Concat(lines.Select(l => l.ToString())));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > does not emit OSC 8 sequences on lines that are outside the hyperlink
    [TestMethod]
    public void DoesNotLinkLinesOrRunsOutsideTheHyperlink()
    {
        var linked = Linked("https://example.com");

        var lines = Text(("before ", Plain), ("link", linked), (" after", Plain)).Wrap(80);

        Assert.AreEqual(1, lines.Count);
        AssertRuns(lines[0], ("before ", Plain), ("link", linked), (" after", Plain));
    }

    // ---- wrap semantics the plan relies on ------------------------------------------------------------------------------------

    [TestMethod]
    public void KeepsIndentationAtTheStartOfASourceLine()
    {
        var wrapped = new StyledText("    indented text that wraps around").Wrap(14);

        CollectionAssert.AreEqual(new[] { "    indented", "text that", "wraps around" }, Strings(wrapped));
    }

    [TestMethod]
    public void DropsTheSingleSpaceAtABreak()
    {
        var wrapped = new StyledText("aaaa bbbb").Wrap(5);

        CollectionAssert.AreEqual(new[] { "aaaa", "bbbb" }, Strings(wrapped));
    }

    [TestMethod]
    public void DropsAWholeRunOfSpacesAtABreak()
    {
        // pi: wrapSingleLine drops the whole whitespace token at a break, so the continuation line does not start with spaces.
        var wrapped = new StyledText("hello    world").Wrap(8);

        CollectionAssert.AreEqual(new[] { "hello", "world" }, Strings(wrapped));
    }

    [TestMethod]
    public void DoesNotCollapseSpacesInsideALine()
    {
        var wrapped = new StyledText("a  b   c").Wrap(20);

        CollectionAssert.AreEqual(new[] { "a  b   c" }, Strings(wrapped));
    }

    [TestMethod]
    public void MergesRunsOfEqualStyleWithinALineAndKeepsStyleBoundaries()
    {
        var text = Text(("abc ", Red), ("def ghi", Green));

        var wrapped = text.Wrap(7);

        Assert.AreEqual(2, wrapped.Count);
        AssertRuns(wrapped[0], ("abc ", Red), ("def", Green));
        AssertRuns(wrapped[1], ("ghi", Green));
    }

    [TestMethod]
    public void SplitsAnOverLongWordAtGraphemeBoundariesAndNeverSplitsAWideCharacter()
    {
        var wrapped = new StyledText("abc👍def").Wrap(4);

        CollectionAssert.AreEqual(new[] { "abc", "👍de", "f" }, Strings(wrapped));
    }

    [TestMethod]
    public void NeverSplitsACombiningSequenceWhenBreakingALongWord()
    {
        var wrapped = new StyledText("abe\u0301fgh").Wrap(3);

        CollectionAssert.AreEqual(new[] { "abe\u0301", "fgh" }, Strings(wrapped));
    }

    [TestMethod]
    public void AClusterWiderThanTheWidthStandsAloneRatherThanBeingSplitOrLost()
    {
        var wrapped = new StyledText("👍👍").Wrap(1);

        CollectionAssert.AreEqual(new[] { "👍", "👍" }, Strings(wrapped));
    }

    [TestMethod]
    public void WrapsTextWithAHardLimitOnWideCharacters()
    {
        var wrapped = new StyledText("日本語日本語").Wrap(5);

        CollectionAssert.AreEqual(new[] { "日本", "語日", "本語" }, Strings(wrapped));
    }

    [TestMethod]
    public void GraphemeModeBreaksAnywhereAndKeepsEveryCharacterAndStyle()
    {
        var wrapped = new StyledText("abc def", Red).Wrap(4, TextWrap.Grapheme);

        CollectionAssert.AreEqual(new[] { "abc ", "def" }, Strings(wrapped));
        foreach (var line in wrapped) AssertRuns(line, (line.ToString(), Red));
    }

    [TestMethod]
    public void GraphemeModeNeverSplitsAWideCharacter()
    {
        var wrapped = new StyledText("a日本b").Wrap(2, TextWrap.Grapheme);

        CollectionAssert.AreEqual(new[] { "a", "日", "本", "b" }, Strings(wrapped));
    }

    [TestMethod]
    public void NoneModeReturnsTheInputAsOneLine()
    {
        var text = new StyledText("hello world this is long\nand has two source lines");

        var wrapped = text.Wrap(5, TextWrap.None);

        Assert.HasCount(1, wrapped);
        Assert.AreSame(text, wrapped[0]);
    }

    [TestMethod]
    public void ZeroWidthReturnsNoLinesAndNegativeWidthThrows()
    {
        var text = new StyledText("abc");

        Assert.IsEmpty(text.Wrap(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Wrap(-1));
    }

    [TestMethod]
    public void EmptyTextIsOneEmptyLineAndATrailingNewlineAddsAnEmptyLine()
    {
        Assert.AreEqual(string.Empty, new StyledText(string.Empty).Wrap(10).Single().ToString());
        CollectionAssert.AreEqual(new[] { "a", string.Empty }, Strings(new StyledText("a\n").Wrap(10)));
        CollectionAssert.AreEqual(new[] { "a", string.Empty, "b" }, Strings(new StyledText("a\n\nb").Wrap(10)));
    }

    [TestMethod]
    public void ALineThatAlreadyFitsIsReturnedUnchangedIncludingTrailingSpaces()
    {
        var wrapped = new StyledText("fits   ").Wrap(10);

        CollectionAssert.AreEqual(new[] { "fits   " }, Strings(wrapped));
    }

    [TestMethod]
    public void WrapsEachSourceLineIndependentlyAndKeepsStyleAcrossTheBreak()
    {
        var text = Text(("one two three\nfour ", Red), ("five six", Green));

        var wrapped = text.Wrap(9);

        CollectionAssert.AreEqual(new[] { "one two", "three", "four five", "six" }, Strings(wrapped));
        AssertRuns(wrapped[0], ("one two", Red));
        AssertRuns(wrapped[2], ("four ", Red), ("five", Green));
        AssertRuns(wrapped[3], ("six", Green));
    }

    [TestMethod]
    public void CountsATabAsTabWidthColumnsWhenWrapping()
    {
        var text = new StyledText("ab\tcd ef");

        CollectionAssert.AreEqual(new[] { "ab\tcd", "ef" }, Strings(text.Wrap(7, TextWrap.Word, new TextWidthOptions { TabWidth = 3 })));
        CollectionAssert.AreEqual(new[] { "ab\tcd", "ef" }, Strings(text.Wrap(8, TextWrap.Word, new TextWidthOptions { TabWidth = 4 })));
        CollectionAssert.AreEqual(new[] { "ab\t", "cd ef" }, Strings(text.Wrap(5, TextWrap.Grapheme, new TextWidthOptions { TabWidth = 3 })));
    }

    [TestMethod]
    public void WrapDoesNotCollapseOrReorderTextAcrossManyLines()
    {
        var words = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"w{i}"));

        var wrapped = new StyledText(words).Wrap(37);

        Assert.IsTrue(wrapped.All(l => l.DisplayWidth() <= 37));
        Assert.AreEqual(words, string.Join(' ', wrapped.Select(l => l.ToString())));
    }
}
