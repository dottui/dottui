// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:big-text")]
public sealed class BigTextTests
{
    private sealed class Host(BigText text, int width, int height) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(20, 8);

        protected override void RenderCore(Frame frame) => frame.Render(text, new Rect(Bounds.X + 1, Bounds.Y + 1, width, height));
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static string[] Rows(TestApplication app, int top = 0, int height = 5)
    {
        var frame = app.CaptureFrame();
        var rows = new string[height];
        for (var y = 0; y < height; y++)
        {
            var text = new System.Text.StringBuilder();
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, top + y].Glyph);
            rows[y] = text.ToString().TrimEnd();
        }
        return rows;
    }

    private static async Task<(TestApplication App, BigTextView View)> StartViewAsync(string text)
    {
        var view = new BigTextView { Text = text };
        var app = new TestApplication(new Column([view]), new Size(40, 8));
        await SettleAsync(app);
        return (app, view);
    }

    [TestMethod]
    public async Task GlyphsAreFiveRowsOfBlocksWithOneColumnOfSpacing()
    {
        var (app, _) = await StartViewAsync("HI");
        await using var _ = app;

        CollectionAssert.AreEqual(
            new[]
            {
                "█   █ █████",
                "█   █   █",
                "█████   █",
                "█   █   █",
                "█   █ █████",
            },
            Rows(app));
    }

    [TestMethod]
    public async Task LowerCaseIsDrawnAsUpperCaseAndUnknownCharactersAsAQuestionMark()
    {
        var (upper, _) = await StartViewAsync("A?");
        await using var _u = upper;
        var (mixed, _) = await StartViewAsync("a~");
        await using var _m = mixed;

        CollectionAssert.AreEqual(Rows(upper), Rows(mixed));
        Assert.AreEqual(" ███   ███", Rows(upper)[0]);
    }

    [TestMethod]
    public async Task DigitsAndPunctuationAreDrawn()
    {
        var (app, _) = await StartViewAsync("4!.");
        await using var _ = app;

        CollectionAssert.AreEqual(
            new[]
            {
                "█   █   █",
                "█   █   █",
                "█████   █",
                "    █",
                "    █   █     █",
            },
            Rows(app),
            "a 4, an exclamation mark and a full stop");
    }

    [TestMethod]
    public void WidthIsFiveColumnsPerCharacterPlusSpacingBetweenThem()
    {
        Assert.AreEqual(0, BigText.MeasureWidth(null));
        Assert.AreEqual(0, BigText.MeasureWidth(string.Empty));
        Assert.AreEqual(5, BigText.MeasureWidth("A"));
        Assert.AreEqual(11, BigText.MeasureWidth("AB"));
        Assert.AreEqual(11, BigText.MeasureWidth("A\U0001F600"), "a character outside the BMP draws as one '?'");
        Assert.AreEqual(17, new BigText("A B").Width);
        Assert.AreEqual(0, default(BigText).Width);
    }

    [TestMethod]
    public async Task TextOutsideTheAreaIsClippedAndGapsLeaveTheBackgroundAlone()
    {
        var host = new Host(new BigText("HI", new Style(Color.Indexed(2), Color.Default)), 8, 3);
        var app = new TestApplication(new Column([host]), new Size(20, 8));
        await using var _ = app;
        await SettleAsync(app);
        var frame = app.CaptureFrame();

        Assert.AreEqual("█", frame[1, 1].Glyph);
        Assert.AreEqual(Color.Indexed(2), frame[1, 1].Style.Foreground, "block cells take the widget's style");
        Assert.AreEqual(" ", frame[2, 1].Glyph);
        Assert.AreEqual("█", frame[8, 1].Glyph, "the area's last column still shows the I");
        Assert.AreEqual(" ", frame[9, 1].Glyph, "the I would continue to column 11, but the area ends at column 8");
        Assert.AreEqual(" ", frame[1, 4].Glyph, "the area is three rows tall, so rows 4 and 5 stay empty");
    }

    [TestMethod]
    public async Task ChangingTheViewTextRedrawsAndUpdatesTheAccessibleName()
    {
        var (app, view) = await StartViewAsync("A");
        await using var _ = app;
        Assert.AreEqual(" ███", Rows(app)[0]);

        view.Text = "T";
        await SettleAsync(app);

        Assert.AreEqual("█████", Rows(app)[0]);
        Assert.AreEqual("T", view.Accessibility?.AccessibleName);
        Assert.AreEqual("heading", view.Accessibility?.Role);
    }

    [TestMethod]
    public void EverySupportedCharacterHasAFiveByFiveGlyph()
    {
        const string expected = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 .,:;!?-+/()'\"";
        CollectionAssert.AreEquivalent(expected.ToCharArray(), BigTextFont.Glyphs.Keys.ToArray());
        foreach (var (character, rows) in BigTextFont.Glyphs)
        {
            Assert.AreEqual(BigText.GlyphHeight, rows.Length, $"rows of '{character}'");
            foreach (var row in rows)
            {
                Assert.AreEqual(BigText.GlyphWidth, row.Length, $"width of a row of '{character}'");
                Assert.IsTrue(row.All(c => c is ' ' or '#'), $"cells of '{character}'");
            }
        }
    }
}
