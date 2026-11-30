// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:themes")]
public sealed class ProgressSliderStyleTests
{
    [TestMethod]
    public void ProgressBarDrawsFilledInAccentAndEmptyInTextMuted()
    {
        var buffer = new CellBuffer(new Size(4, 1));
        var accent = Theme.Dark.Resolve(ThemeToken.Accent);
        var muted = Theme.Dark.Resolve(ThemeToken.TextMuted);
        new ProgressBar { Value = 0.5, FilledStyle = accent, EmptyStyle = muted }.Render(new Rect(0, 0, 4, 1), ref buffer);

        Assert.AreEqual("█", buffer[0, 0].Glyph);
        Assert.AreEqual(accent, buffer[1, 0].Style);
        Assert.AreEqual("░", buffer[2, 0].Glyph);
        Assert.AreEqual(muted, buffer[3, 0].Style);
    }

    [TestMethod]
    public void ProgressBarWithoutStylesInheritsTheDefaultStyle()
    {
        var buffer = new CellBuffer(new Size(4, 1));
        new ProgressBar { Value = 0.5 }.Render(new Rect(0, 0, 4, 1), ref buffer);

        Assert.AreEqual("█", buffer[0, 0].Glyph);
        Assert.AreEqual(Style.Default, buffer[0, 0].Style);
        Assert.AreEqual("░", buffer[3, 0].Glyph);
        Assert.AreEqual(Style.Default, buffer[3, 0].Style);
    }

    [TestMethod]
    public async Task SliderDrawsFilledRunReversedThumbAndEmptyRemainder()
    {
        await using var app = new TestApplication(new Slider { Value = 0.5 }, new Size(5, 1));
        var frame = app.CaptureFrame();

        Assert.AreEqual("█", frame[0, 0].Glyph);
        Assert.AreEqual("█", frame[2, 0].Glyph);
        Assert.IsTrue(frame[2, 0].Style.Decorations.HasFlag(TextDecorations.Reverse), "the thumb is the reversed cell");
        Assert.IsFalse(frame[0, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.AreEqual("░", frame[3, 0].Glyph);
        Assert.AreEqual("░", frame[4, 0].Glyph);
        Assert.AreNotEqual("●", frame[2, 0].Glyph);
    }
}
