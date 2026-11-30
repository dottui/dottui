// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextComposeTests
{
    [TestMethod]
    public void PadRightAppendsSpacesInTheFillStyle()
    {
        var padded = Text(("abc", Red)).PadRight(6, OnBlue);

        AssertRuns(padded, ("abc", Red), ("   ", OnBlue));
        Assert.AreEqual(6, padded.DisplayWidth());
    }

    [TestMethod]
    public void PadRightMergesWithATrailingRunOfTheSameStyle()
    {
        AssertRuns(Text(("abc", OnBlue)).PadRight(5, OnBlue), ("abc  ", OnBlue));
    }

    [TestMethod]
    public void PadRightReturnsTheSameInstanceWhenAlreadyWideEnough()
    {
        var text = new StyledText("abcdef");

        Assert.AreSame(text, text.PadRight(6, OnBlue));
        Assert.AreSame(text, text.PadRight(2, OnBlue));
    }

    [TestMethod]
    public void PadRightCountsWideCharactersAndTabsByTheirWidth()
    {
        Assert.AreEqual("日本   ", new StyledText("日本").PadRight(7, Style.Default).ToString());
        Assert.AreEqual("\t ", new StyledText("\t").PadRight(4, Style.Default, new TextWidthOptions { TabWidth = 3 }).ToString());
    }

    [TestMethod]
    public void ConcatJoinsPartsAndMergesNeighbouringRunsOfTheSameStyle()
    {
        var joined = StyledText.Concat(Text(("a", Red), ("b", Green)), Text(("c", Green), ("d", Plain)), new StyledText("e"));

        AssertRuns(joined, ("a", Red), ("bc", Green), ("de", Plain));
    }

    [TestMethod]
    public void ConcatOfNothingIsEmptyAndRejectsNull()
    {
        Assert.IsEmpty(StyledText.Concat());
        Assert.ThrowsExactly<ArgumentNullException>(() => StyledText.Concat(new StyledText("a"), null!));
    }

    [TestMethod]
    public void WithBaseStyleFillsInWhatARunLeavesAtItsDefault()
    {
        var text = Text(("plain", Plain), ("red", Red), ("bold", Bold));

        var styled = text.WithBaseStyle(new StylePatch(Background: Color.Indexed(4), Foreground: Color.Indexed(7)));

        AssertRuns(
            styled,
            ("plain", new Style(Color.Indexed(7), Color.Indexed(4))),
            ("red", new Style(Color.Indexed(1), Color.Indexed(4))),
            ("bold", new Style(Color.Indexed(7), Color.Indexed(4), TextDecorations.Bold)));
    }

    [TestMethod]
    public void WithBaseStyleAddsDecorationsAndKeepsARunsOwnLink()
    {
        var linked = Linked("https://example.com");
        var text = Text(("a", Plain), ("b", linked));

        var styled = text.WithBaseStyle(new StylePatch(Decorations: TextDecorations.Italic, Link: "https://base.example"));

        var italic = new Style(Color.Default, Color.Default, TextDecorations.Italic);
        AssertRuns(styled, ("a", italic with { Link = "https://base.example" }), ("b", italic with { Link = "https://example.com" }));
    }

    [TestMethod]
    public void WithBaseStyleLeavesTheOriginalUntouched()
    {
        var text = Text(("a", Plain));

        _ = text.WithBaseStyle(new StylePatch(Background: Color.Indexed(4)));

        AssertRuns(text, ("a", Plain));
    }
}
