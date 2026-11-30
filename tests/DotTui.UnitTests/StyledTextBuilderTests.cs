// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:styled-text-layout")]
public sealed class StyledTextBuilderTests
{
    [TestMethod]
    public void BuildsRunsInAppendOrder()
    {
        var text = new StyledTextBuilder().Append("a", Red).Append("b", Green).Append("c", Plain).Build();

        AssertRuns(text, ("a", Red), ("b", Green), ("c", Plain));
    }

    [TestMethod]
    public void MergesAdjacentRunsOfEqualStyle()
    {
        var text = new StyledTextBuilder().Append("ab", Red).Append("cd", Red).Append("e", Green).Append("f", Green).Build();

        AssertRuns(text, ("abcd", Red), ("ef", Green));
    }

    [TestMethod]
    public void DoesNotMergeRunsThatDifferOnlyInTheirLink()
    {
        var text = new StyledTextBuilder().Append("a", Plain).Append("b", Linked("https://example.com")).Append("c", Linked("https://example.org")).Build();

        Assert.AreEqual(3, text.Count);
    }

    [TestMethod]
    public void IgnoresEmptyText()
    {
        var text = new StyledTextBuilder().Append(string.Empty, Red).Append("a", Green).Append(string.Empty, Red).Build();

        AssertRuns(text, ("a", Green));
    }

    [TestMethod]
    public void AppendsStyledTextRunByRunAndMergesAcrossTheSeam()
    {
        var tail = Text(("cd", Red), ("e", Green));

        var text = new StyledTextBuilder().Append("ab", Red).Append(tail).Build();

        AssertRuns(text, ("abcd", Red), ("e", Green));
    }

    [TestMethod]
    public void AnOmittedStyleIsTheDefaultStyle()
    {
        var text = new StyledTextBuilder().Append("a").Append("b", Style.Default).Build();

        AssertRuns(text, ("ab", Plain));
    }

    [TestMethod]
    public void AnEmptyBuilderBuildsEmptyText()
    {
        var text = new StyledTextBuilder().Build();

        Assert.IsEmpty(text);
        Assert.AreEqual(string.Empty, text.ToString());
    }

    [TestMethod]
    public void BuildReturnsASnapshotThatLaterAppendsDoNotChange()
    {
        var builder = new StyledTextBuilder().Append("ab", Red);
        var first = builder.Build();

        builder.Append("cd", Red).Append("e", Green);
        var second = builder.Build();

        AssertRuns(first, ("ab", Red));
        AssertRuns(second, ("abcd", Red), ("e", Green));
    }

    [TestMethod]
    public void RejectsNullArguments()
    {
        var builder = new StyledTextBuilder();

        Assert.ThrowsExactly<ArgumentNullException>(() => builder.Append((string)null!, Red));
        Assert.ThrowsExactly<ArgumentNullException>(() => builder.Append((StyledText)null!));
    }
}
