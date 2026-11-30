// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class SyntaxThemeTests
{
    private static List<HighlightSpan> Highlight(ISyntaxHighlighter highlighter, string line)
    {
        var spans = new List<HighlightSpan>();
        highlighter.HighlightLine(line, default, new ListWriter(spans));
        return spans;
    }

    private sealed class ListWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private readonly HighlightSpan[] _buffer = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_buffer[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _buffer;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _buffer;
    }

    [TestMethod]
    [TestCategory("acceptance:syntax-themes")]
    public void LexerResolvesItsKeywordColourFromTheSuppliedTheme()
    {
        const string line = "var x = 1;";
        var dark = Highlight(new CSharpHighlighter(), line).Single(s => s.Start == 0);
        var light = Highlight(new CSharpHighlighter(Theme.Light), line).Single(s => s.Start == 0);

        Assert.AreEqual(Theme.Dark.Resolve(ThemeToken.SyntaxKeyword).Foreground, dark.Style.Foreground);
        Assert.AreEqual(Theme.Light.Resolve(ThemeToken.SyntaxKeyword).Foreground, light.Style.Foreground);
        Assert.AreNotEqual(dark.Style.Foreground, light.Style.Foreground);
    }

    [TestMethod]
    [TestCategory("acceptance:syntax-themes")]
    public void LexersResolveStringsFromAnExplicitCustomTheme()
    {
        var green = Color.Rgb(1, 2, 3);
        var theme = new Theme("custom", ThemeKind.Dark,
        [
            KeyValuePair.Create(ThemeToken.SyntaxString, new StylePatch(Foreground: green)),
        ]);
        var span = Highlight(new JsonHighlighter(theme), "\"abc\"").Single();
        Assert.AreEqual(green, span.Style.Foreground);
    }

    [TestMethod]
    [TestCategory("acceptance:syntax-themes")]
    public void CodeViewThemeDrivesTheDefaultHighlighterAndBaseStyle()
    {
        var view = new CodeView("a // note") { Theme = Theme.HighContrast };
        var spans = Highlight(view.Highlighter, "a // note");
        Assert.AreEqual(Theme.HighContrast.Resolve(ThemeToken.SyntaxComment).Foreground, spans.Single().Style.Foreground);

        var defaulted = new CodeView("a // note");
        Assert.AreEqual(Theme.Dark, defaulted.Theme);
    }

    [TestMethod]
    [TestCategory("acceptance:syntax-themes")]
    public void SyntaxStateComparesItsDataByValue()
    {
        var a = new SyntaxState(1, "p", Tuple.Create(1, "x"));
        var b = new SyntaxState(1, "p", Tuple.Create(1, "x"));
        var c = new SyntaxState(1, "p", Tuple.Create(2, "x"));

        Assert.AreEqual(a, b);
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        Assert.AreNotEqual(a, c);
        Assert.AreNotEqual(a, new SyntaxState(1, "p"));
    }
}
