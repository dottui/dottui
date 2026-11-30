// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

// pi's sliceByColumn returns an ANSI string, so its regression is about the order of SGR codes at the slice start. A StyledText slice has no
// codes to order: each kept character keeps exactly the style it had, and nothing before the slice start leaks into the result.
[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextSliceTests
{
    private static readonly TextWidthOptions Tab3 = new() { TabWidth = 3 };

    // pi: packages/tui/test/regression-slice-by-column-ansi-order.test.ts > sliceByColumn ANSI order regression > keeps a reset at the slice start after earlier style codes
    [TestMethod]
    public void KeepsTheDefaultStyleAtTheSliceStartAfterEarlierStyledText()
    {
        var line = Text(("foo", Green), (" bar", Plain));

        var slice = line.SliceColumns(3, 4);

        AssertRuns(slice, (" bar", Plain));
    }

    // pi: packages/tui/test/regression-slice-by-column-ansi-order.test.ts > sliceByColumn ANSI order regression > does not leak color into text after a highlighted token
    [TestMethod]
    public void DoesNotLeakColorIntoTextAfterAHighlightedToken()
    {
        var line = Text(("Another ", Plain), ("alpha", Magenta), (" line with ", Plain), ("beta", Magenta), (" later.", Plain));

        var after = line.SliceColumns(13, 100);

        AssertRuns(after, (" line with ", Plain), ("beta", Magenta), (" later.", Plain));
    }

    [TestMethod]
    public void ASliceStartingInsideAStyledRunKeepsThatStyle()
    {
        var line = Text(("abcdef", Red), ("ghi", Green));

        AssertRuns(line.SliceColumns(4, 4), ("ef", Red), ("gh", Green));
    }

    [TestMethod]
    public void StrictDropsAWideCharacterThatStraddlesTheStartEdge()
    {
        var line = new StyledText("a界b");

        Assert.AreEqual("b", line.SliceColumns(2, 2).ToString());
        Assert.AreEqual("b", line.SliceColumns(2, 2, strict: true).ToString());
    }

    [TestMethod]
    public void StrictDropsAWideCharacterThatStraddlesTheEndEdge()
    {
        var line = new StyledText("ab界");

        Assert.AreEqual("ab", line.SliceColumns(0, 3).ToString());
    }

    [TestMethod]
    public void NonStrictPadsTheVisibleHalfOfAStraddlingWideCharacterWithASpace()
    {
        var line = Text(("a", Plain), ("界", Bold), ("b", Plain));

        AssertRuns(line.SliceColumns(2, 2, strict: false), (" ", Bold), ("b", Plain));
        AssertRuns(line.SliceColumns(0, 2, strict: false), ("a", Plain), (" ", Bold));
        Assert.AreEqual(2, line.SliceColumns(2, 2, strict: false).DisplayWidth());
    }

    [TestMethod]
    public void AWideCharacterThatFitsExactlyIsKeptInBothModes()
    {
        var line = new StyledText("a界b");

        Assert.AreEqual("界", line.SliceColumns(1, 2).ToString());
        Assert.AreEqual("界", line.SliceColumns(1, 2, strict: false).ToString());
    }

    [TestMethod]
    public void ANonStrictSliceNarrowerThanOneWideCharacterIsASingleSpace()
    {
        var line = new StyledText("界界");

        Assert.AreEqual(" ", line.SliceColumns(1, 1, strict: false).ToString());
        Assert.AreEqual(string.Empty, line.SliceColumns(1, 1).ToString());
    }

    [TestMethod]
    public void SlicePastTheEndAndZeroWidthReturnEmptyText()
    {
        var line = new StyledText("abc");

        Assert.IsEmpty(line.SliceColumns(5, 3));
        Assert.IsEmpty(line.SliceColumns(1, 0));
        Assert.IsEmpty(line.SliceColumns(1, -2));
        Assert.AreEqual("bc", line.SliceColumns(1, 100).ToString());
    }

    [TestMethod]
    public void ANegativeStartCountsColumnsBeforeTheTextAsMissing()
    {
        Assert.AreEqual("ab", new StyledText("abcdef").SliceColumns(-2, 4).ToString());
    }

    [TestMethod]
    public void NeverSplitsACombiningSequence()
    {
        var line = new StyledText("ae\u0301b");

        Assert.AreEqual("e\u0301b", line.SliceColumns(1, 2).ToString());
    }

    // pi: packages/tui/test/tab-width.test.ts > tab width accounting > keeps slice helper widths consistent with visible width
    [TestMethod]
    public void KeepsSliceWidthsConsistentWithDisplayWidth()
    {
        var text = new StyledText("out 192M\t.pi/skill-tests/results-ha");

        var slice = text.SliceColumns(0, 10, strict: true, Tab3);

        Assert.AreEqual("out 192M", slice.ToString());
        Assert.AreEqual(8, slice.DisplayWidth(Tab3));
    }

    // pi: packages/tui/test/tab-width.test.ts > tab width accounting > keeps overlay segment widths consistent with visible width
    [TestMethod]
    public void KeepsATabThatFitsTheSlice()
    {
        var text = new StyledText("out 192M\t.pi/skill-tests/results-ha");

        var slice = text.SliceColumns(0, 11, strict: true, Tab3);

        Assert.AreEqual("out 192M\t", slice.ToString());
        Assert.AreEqual(11, slice.DisplayWidth(Tab3));
    }

    [TestMethod]
    public void SlicesAcrossRunBoundariesAndMergesNothingItShouldNot()
    {
        var line = Text(("ab", Red), ("cd", Red), ("ef", Green));

        AssertRuns(line.SliceColumns(1, 4), ("bcd", Red), ("e", Green));
    }
}
