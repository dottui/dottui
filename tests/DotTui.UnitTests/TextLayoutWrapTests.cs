// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TextLayoutWrapTests
{
    [TestMethod]
    public void WordModeBreaksAtSpacesAndDropsTheBreakingSpace()
    {
        CollectionAssert.AreEqual(new[] { "alpha beta", "gamma" }, new TextLayout("alpha beta gamma").Wrap(10, TextWrap.Word).ToArray());
    }

    [TestMethod]
    public void WordModeSplitsAWordThatIsWiderThanTheLineAtGraphemeBoundaries()
    {
        CollectionAssert.AreEqual(new[] { "ab", "cdef", "gh" }, new TextLayout("ab cdefgh").Wrap(4, TextWrap.Word).ToArray());
    }

    [TestMethod]
    public void WordModeLeavesALineThatFitsUntouchedIncludingItsSpacing()
    {
        CollectionAssert.AreEqual(new[] { "  a  b" }, new TextLayout("  a  b").Wrap(10, TextWrap.Word).ToArray());
    }

    [TestMethod]
    public void NoneModeNeverWrapsButStillHonoursHardLineBreaks()
    {
        CollectionAssert.AreEqual(new[] { "alpha beta gamma", "x" }, new TextLayout("alpha beta gamma\nx").Wrap(5, TextWrap.None).ToArray());
    }

    [TestMethod]
    public void GraphemeModeStillBreaksAnywhere()
    {
        CollectionAssert.AreEqual(new[] { "alpha", " beta" }, new TextLayout("alpha beta").Wrap(5, TextWrap.Grapheme).ToArray());
    }
}
