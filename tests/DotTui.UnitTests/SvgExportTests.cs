// SPDX-License-Identifier: MIT

using System.Xml.Linq;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:svg-export")]
public sealed class SvgExportTests
{
    private static readonly SvgExportOptions Fixed = new() { Background = "#000000", Foreground = "#ffffff" };

    private static Cell C(string glyph, Style? style = null, int width = 1) => new(glyph, width, style ?? Style.Default);

    private static Cell Continuation(Style style) => new("", 0, style, true);

    [TestMethod]
    public void AFixedThreeByTwoFrameRendersTheExactSvg()
    {
        var bold = new Style(Color.Rgb(255, 0, 0), Color.Default, TextDecorations.Bold);
        var blue = new Style(Color.Default, Color.Indexed(4));
        var link = new Style(Color.Indexed(196), Color.Default, TextDecorations.Italic | TextDecorations.Underline, UnderlineStyle.Curly, "https://example.com/?a=1&b=2");
        Cell[] cells =
        [
            C("H", bold), C("i", bold), C("<"),
            C("あ", blue, 2), Continuation(blue), C("&", link),
        ];

        var svg = SvgExport.ToSvg(cells, new Size(3, 2), Fixed);

        const string expected = """
            <svg xmlns="http://www.w3.org/2000/svg" width="25.2" height="34" viewBox="0 0 25.2 34">
            <rect width="100%" height="100%" fill="#000000"/>
            <rect x="0" y="17" width="16.8" height="17" fill="#0000ee"/>
            <g font-family="ui-monospace, Menlo, Consolas, monospace" font-size="14">
            <text x="0" y="13.4" fill="#ff0000" font-weight="bold" textLength="16.8" lengthAdjust="spacing" xml:space="preserve">Hi</text>
            <text x="16.8" y="13.4" fill="#ffffff" xml:space="preserve">&lt;</text>
            <text x="0" y="30.4" fill="#ffffff" textLength="16.8" lengthAdjust="spacingAndGlyphs" xml:space="preserve">あ</text>
            <a href="https://example.com/?a=1&amp;b=2"><text x="16.8" y="30.4" fill="#ff0000" font-style="italic" text-decoration="underline" style="text-decoration-style:wavy" xml:space="preserve">&amp;</text></a>
            </g>
            </svg>

            """;
        Assert.AreEqual(expected.ReplaceLineEndings("\n"), svg);
    }

    [TestMethod]
    public void TheOutputIsWellFormedXmlEvenForHostileGlyphsAndLinks()
    {
        Cell[] cells = [C("\u0001"), C("\ud800"), C("\"", new Style(Color.Default, Color.Default, Link: "x\"><script>"))];

        var document = XDocument.Parse(SvgExport.ToSvg(cells, new Size(3, 1), new SvgExportOptions { Title = "a & <b>" }));

        Assert.AreEqual("a & <b>", document.Descendants().First(e => e.Name.LocalName == "title").Value);
        Assert.IsFalse(document.Descendants().Any(e => e.Name.LocalName == "script"));
    }

    [TestMethod]
    public void ReverseSwapsResolvedColoursAndHiddenCellsDrawNoText()
    {
        var reverse = new Style(Color.Indexed(2), Color.Default, TextDecorations.Reverse);
        var hidden = new Style(Color.Default, Color.Default, TextDecorations.Hidden);
        Cell[] cells = [C("r", reverse), C("h", hidden)];

        var svg = SvgExport.ToSvg(cells, new Size(2, 1), Fixed);

        StringAssert.Contains(svg, "<rect x=\"0\" y=\"0\" width=\"8.4\" height=\"17\" fill=\"#00cd00\"/>");
        StringAssert.Contains(svg, "fill=\"#000000\" xml:space=\"preserve\">r</text>");
        Assert.DoesNotContain(">h</text>", svg);
    }

    [TestMethod]
    public void IndexedColoursBeyondSixteenUseTheXtermCubeAndGreyRamp()
    {
        var cube = new Style(Color.Indexed(67), Color.Indexed(232));
        var grey = new Style(Color.Indexed(255), Color.Default);
        Cell[] cells = [C("a", cube), C("b", grey)];

        var svg = SvgExport.ToSvg(cells, new Size(2, 1), Fixed);

        StringAssert.Contains(svg, "fill=\"#5f87af\" xml:space=\"preserve\">a</text>");
        StringAssert.Contains(svg, "fill=\"#080808\"/>");
        StringAssert.Contains(svg, "fill=\"#eeeeee\" xml:space=\"preserve\">b</text>");
    }

    [TestMethod]
    public void DimUnderlineStrikeAndBlankRunsFollowTheirDecorations()
    {
        var dim = new Style(Color.Default, Color.Default, TextDecorations.Dim);
        var lined = new Style(Color.Default, Color.Default, TextDecorations.Underline | TextDecorations.Strike);
        Cell[] cells = [C("d", dim), C(" "), C(" ", lined)];

        var svg = SvgExport.ToSvg(cells, new Size(3, 1), Fixed);

        StringAssert.Contains(svg, "opacity=\"0.5\"");
        StringAssert.Contains(svg, "text-decoration=\"underline line-through\"");
        Assert.AreEqual(2, svg.Split("<text ").Length - 1, "a blank run without line decorations draws nothing");
    }

    [TestMethod]
    public void ARunSplitsWhereTheStyleChangesAndKeepsInteriorSpaces()
    {
        var red = new Style(Color.Indexed(1), Color.Default);
        Cell[] cells = [C("a"), C(" "), C("b"), C("c", red)];

        var svg = SvgExport.ToSvg(cells, new Size(4, 1), Fixed);

        StringAssert.Contains(svg, "textLength=\"25.2\" lengthAdjust=\"spacing\" xml:space=\"preserve\">a b</text>");
        StringAssert.Contains(svg, "x=\"25.2\"");
    }

    [TestMethod]
    public void AMismatchedCellCountOrPaletteIsRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => SvgExport.ToSvg(new Cell[3], new Size(2, 2)));
        Assert.ThrowsExactly<ArgumentException>(() => SvgExport.ToSvg(new Cell[1], new Size(1, 1), new SvgExportOptions { Palette16 = ["#000000"] }));
    }

    [TestMethod]
    public async Task ARunningApplicationExportsWhatItDrewAsSvg()
    {
        await using var app = new TestApplication(new Label("hi"), new Size(6, 2));
        await app.PumpUntilIdleAsync();

        var fromApplication = await app.Application.CaptureSvgAsync(Fixed);
        var fromSnapshot = app.CaptureFrame().ToSvg(Fixed);

        Assert.AreEqual(fromSnapshot, fromApplication);
        StringAssert.Contains(fromApplication, ">hi</text>");
        Assert.IsNotNull(XDocument.Parse(fromApplication).Root);
    }
}
