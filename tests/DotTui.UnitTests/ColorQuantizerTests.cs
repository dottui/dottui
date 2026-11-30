// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class ColorQuantizerTests
{
    [TestMethod]
    public void DefaultStaysDefaultInEveryMode()
    {
        foreach (var mode in Enum.GetValues<ColorMode>())
            Assert.AreEqual(Color.Default, ColorQuantizer.Quantize(Color.Default, mode));
    }

    [TestMethod]
    public void NoneDropsEveryColour()
    {
        Assert.AreEqual(Color.Default, ColorQuantizer.Quantize(Color.Rgb(1, 2, 3), ColorMode.None));
        Assert.AreEqual(Color.Default, ColorQuantizer.Quantize(Color.Indexed(9), ColorMode.None));
    }

    [TestMethod]
    public void TrueColorIsUnchanged()
    {
        Assert.AreEqual(Color.Rgb(12, 34, 56), ColorQuantizer.Quantize(Color.Rgb(12, 34, 56), ColorMode.TrueColor));
    }

    [TestMethod]
    public void Ansi256MapsRgbToCubeOrGreyAndKeepsIndexed()
    {
        Assert.AreEqual(Color.Indexed(196), ColorQuantizer.Quantize(Color.Rgb(255, 0, 0), ColorMode.Ansi256));
        Assert.AreEqual(Color.Indexed(244), ColorQuantizer.Quantize(Color.Rgb(128, 128, 128), ColorMode.Ansi256));
        Assert.AreEqual(Color.Indexed(33), ColorQuantizer.Quantize(Color.Indexed(33), ColorMode.Ansi256));
    }

    [TestMethod]
    public void Ansi16MapsRgbAndHighIndexedToThePalette()
    {
        Assert.AreEqual(Color.Indexed(15), ColorQuantizer.Quantize(Color.Rgb(255, 255, 255), ColorMode.Ansi16));
        Assert.AreEqual(Color.Indexed(0), ColorQuantizer.Quantize(Color.Rgb(0, 0, 0), ColorMode.Ansi16));
        Assert.AreEqual(Color.Indexed(9), ColorQuantizer.Quantize(Color.Indexed(9), ColorMode.Ansi16), "indexed 0-15 is already a palette entry");
        // 196 is the xterm cube's pure red (255,0,0): the CGA palette's nearest entry is red (170,0,0), index 1.
        Assert.AreEqual(Color.Indexed(1), ColorQuantizer.Quantize(Color.Indexed(196), ColorMode.Ansi16));
        // 232 is the darkest grey ramp entry (8,8,8): nearest of the 16 is black.
        Assert.AreEqual(Color.Indexed(0), ColorQuantizer.Quantize(Color.Indexed(232), ColorMode.Ansi16));
    }
}
