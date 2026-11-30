// SPDX-License-Identifier: MIT

using DotTui.Graphics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Codecs;

[TestClass]
public sealed class ImageDecodeOptionsTests
{
    [TestMethod]
    public void ParameterlessConstructionAppliesTheDocumentedLimitsNotZero()
    {
        var options = new ImageDecodeOptions();

        Assert.AreEqual(16_777_216, options.MaxDecodedPixels, "a zero pixel budget would reject every image.");
        Assert.AreEqual(134_217_728L, options.MaxLiveBytes);
    }
}
