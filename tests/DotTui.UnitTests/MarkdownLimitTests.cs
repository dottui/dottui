// SPDX-License-Identifier: MIT

using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:markdown-stream")]
public sealed class MarkdownLimitTests
{
    [TestMethod]
    public void InputLimitCountsUtf8BytesNotUtf16Units()
    {
        var options = new MarkdownParseOptions { MaxInputBytes = 300 };
        // '中' is 1 UTF-16 unit and 3 UTF-8 bytes: 100 of them are exactly 300 bytes, 101 are 303.
        Assert.IsNotNull(MarkdownDocument.Parse(new string('中', 100), options));
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse(new string('中', 101), options));
    }

    [TestMethod]
    public void AsciiInputAtTheLimitParsesAndOneByteOverThrows()
    {
        var options = new MarkdownParseOptions { MaxInputBytes = 100 };
        Assert.HasCount(1, MarkdownDocument.Parse(new string('a', 100), options).Blocks);
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse(new string('a', 101), options));
    }

    [TestMethod]
    public void LinkDestinationLimitCountsUtf8Bytes()
    {
        var options = new MarkdownParseOptions { MaxLinkTargetBytes = 90 };
        var atLimit = MarkdownDocument.Parse($"[link]({new string('目', 30)})", options);
        var link = (MarkdownLink)((MarkdownParagraph)atLimit.Blocks[0]).Inlines[0];
        Assert.AreEqual(new string('目', 30), link.Destination);
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse($"[link]({new string('目', 31)})", options));
    }

    [TestMethod]
    public void LinkTitleIsBoundedByTheSameByteLimit()
    {
        var options = new MarkdownParseOptions { MaxLinkTargetBytes = 90 };
        var atLimit = MarkdownDocument.Parse($"[link](/url \"{new string('目', 30)}\")", options);
        var link = (MarkdownLink)((MarkdownParagraph)atLimit.Blocks[0]).Inlines[0];
        Assert.AreEqual(new string('目', 30), link.Title);
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse($"[link](/url \"{new string('目', 31)}\")", options));
    }

    [TestMethod]
    public void NestingBeyondMaxNestingDepthThrows()
    {
        var options = new MarkdownParseOptions { MaxNestingDepth = 8 };
        Assert.IsInstanceOfType<MarkdownBlockQuote>(MarkdownDocument.Parse(string.Concat(Enumerable.Repeat("> ", 4)) + "text", options).Blocks[0]);
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse(string.Concat(Enumerable.Repeat("> ", 20)) + "text", options));
        Assert.ThrowsExactly<MarkdownLimitException>(() => MarkdownDocument.Parse(string.Concat(Enumerable.Repeat("> ", 300)) + "text"));
    }
}
