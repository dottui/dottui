// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Documents;
using DotTui.TextMate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:markdown-render")]
public sealed class MarkdownCodeHighlightTests
{
    private static readonly Theme s_theme = new("test", ThemeKind.Dark,
        new (ThemeToken Token, int Colour)[] { (ThemeToken.SyntaxKeyword, 2), (ThemeToken.SyntaxString, 3), (ThemeToken.SyntaxComment, 1) }
            .Select(t => KeyValuePair.Create(t.Token, new StylePatch(Foreground: Color.Indexed((byte)t.Colour)))));

    private static TextMateHighlighterProvider NewProvider(Theme? theme = null) => new(TextMateGrammars.CreateBuiltinRegistry(), theme ?? s_theme);

    private sealed class ListWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private readonly HighlightSpan[] _buffer = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_buffer[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _buffer;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _buffer;
    }

    private static List<(string Text, Color Colour)> Highlight(ISyntaxHighlighter highlighter, string line)
    {
        var spans = new List<HighlightSpan>();
        highlighter.HighlightLine(line, default, new ListWriter(spans));
        return [.. spans.Select(s => (line.Substring(s.Start, s.Length), s.Style.Foreground))];
    }

    [TestMethod]
    public void ResolvesEveryBundledLanguageIdCaseInsensitively()
    {
        var provider = NewProvider();
        foreach (var id in TextMateGrammars.BuiltinLanguageIds)
        {
            Assert.IsNotNull(provider.ForLanguage(id), id);
            Assert.IsNotNull(provider.ForLanguage(id.ToUpperInvariant()), id);
        }
    }

    [TestMethod]
    [DataRow("cs", "csharp")]
    [DataRow("c#", "csharp")]
    [DataRow("C#", "csharp")]
    [DataRow("js", "javascript")]
    [DataRow("ts", "typescript")]
    [DataRow("sh", "shellscript")]
    [DataRow("bash", "shellscript")]
    [DataRow("zsh", "shellscript")]
    [DataRow("ps1", "powershell")]
    [DataRow("yml", "yaml")]
    [DataRow("md", "markdown")]
    [DataRow("py", "python")]
    [DataRow("rs", "rust")]
    [DataRow("h", "c")]
    [DataRow("golang", "go")]
    [DataRow("c++", "cpp")]
    [DataRow("cc", "cpp")]
    [DataRow("hpp", "cpp")]
    [DataRow("kt", "kotlin")]
    [DataRow("kts", "kotlin")]
    [DataRow("rb", "ruby")]
    public void AnAliasResolvesToTheSameHighlighterAsItsLanguageId(string alias, string id)
    {
        var provider = NewProvider();
        var viaAlias = provider.ForLanguage(alias);
        Assert.IsNotNull(viaAlias, alias);
        Assert.AreSame(provider.ForLanguage(id), viaAlias);
    }

    [TestMethod]
    public void UnknownEmptyAndDependencyOnlyLanguagesAreNull()
    {
        var provider = NewProvider();
        Assert.IsNull(provider.ForLanguage("cobol"));
        Assert.IsNull(provider.ForLanguage(""));
        Assert.IsNull(provider.ForLanguage("   "));
        Assert.IsNull(provider.ForLanguage("yaml-1.2"), "dependency grammars are not language ids");
        Assert.IsNull(provider.ForLanguage("html"), "html is not bundled");
        foreach (var skipped in new[] { "groovy", "perl", "pl", "diff" })
            Assert.IsNull(provider.ForLanguage(skipped), $"{skipped} is recorded as skipped and not shipped");
    }

    [TestMethod]
    public void OnlyTheFirstWordOfAnInfoStringIsUsed()
    {
        var provider = NewProvider();
        Assert.AreSame(provider.ForLanguage("csharp"), provider.ForLanguage("cs title=\"Program.cs\""));
        Assert.AreSame(provider.ForLanguage("json"), provider.ForLanguage("  JSON\tlinenos"));
    }

    [TestMethod]
    public void HighlightersAreCachedPerLanguage()
    {
        var provider = NewProvider();
        Assert.AreSame(provider.ForLanguage("rust"), provider.ForLanguage("rs"));
        Assert.AreNotSame(provider.ForLanguage("rust"), provider.ForLanguage("go"));
    }

    [TestMethod]
    public void HighlightersTakeTheirStylesFromTheProvidersTheme()
    {
        var tokens = Highlight(NewProvider().ForLanguage("csharp")!, "var s = \"x\"; // note");
        CollectionAssert.Contains(tokens, ("var", Color.Indexed(2)));
        CollectionAssert.Contains(tokens, ("x", Color.Indexed(3)));

        var recoloured = new Theme("other", ThemeKind.Dark, [KeyValuePair.Create(ThemeToken.SyntaxKeyword, new StylePatch(Foreground: Color.Indexed(9)))]);
        CollectionAssert.Contains(Highlight(NewProvider(recoloured).ForLanguage("csharp")!, "var s = 1;"), ("var", Color.Indexed(9)));
    }

    [TestMethod]
    public void ConstructorAndLookupRejectNull()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new TextMateHighlighterProvider(null!, s_theme));
        Assert.ThrowsExactly<ArgumentNullException>(() => new TextMateHighlighterProvider(TextMateGrammars.CreateBuiltinRegistry(), null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => NewProvider().ForLanguage(null!));
    }

    // ---- Through the Markdown renderer -------------------------------------------------------------

    private static MarkdownBlockRenderer Renderer(ISyntaxHighlighterProvider? provider, MarkdownLayout? layout = null)
        => new(MarkdownStyles.FromTheme(Theme.Dark), layout ?? new MarkdownLayout(), provider);

    [TestMethod]
    public void AFencedBlockIsHighlightedThroughTheProvider()
    {
        var lines = Renderer(NewProvider()).Render("```csharp\nvar s = \"x\"; // note\n```", 80);

        var line = lines.Single();
        Assert.AreEqual("  var s = \"x\"; // note", line.ToString());
        Assert.AreEqual(Color.Indexed(2), line.First(r => r.Text == "var").Style.Foreground);
        Assert.AreEqual(Color.Indexed(1), line.First(r => r.Text.Contains("note", StringComparison.Ordinal)).Style.Foreground);
        Assert.IsTrue(line.Where(r => r.Text != "  ").All(r => r.Style.Background == MarkdownStyles.FromTheme(Theme.Dark).CodeBlock.Background),
            "highlight spans keep the code block background");
    }

    [TestMethod]
    public void AnUnknownLanguageAndAMissingProviderRenderPlainCodeBlockText()
    {
        var styles = MarkdownStyles.FromTheme(Theme.Dark);
        foreach (var renderer in new[] { Renderer(NewProvider()), Renderer(null) })
        {
            var lines = renderer.Render("```nosuchlanguage\nvar x = 1;\n```\n\n```csharp\nvar y = 2;\n```", 80);
            var first = lines[0].Single();
            Assert.AreEqual("  var x = 1;", first.Text);
            Assert.AreEqual(styles.CodeBlock.Background, first.Style.Background);
        }

        Assert.AreEqual(1, Renderer(null).Render("```csharp\nvar y = 2;\n```", 80).Single().Count, "no provider means one plain run");
    }

    [TestMethod]
    public void OnlyTheFirstWordOfTheInfoStringSelectsTheLanguageInTheRenderer()
    {
        var line = Renderer(NewProvider()).Render("```csharp title=\"a.cs\"\nvar y = 2;\n```", 80).Single();

        Assert.AreEqual(Color.Indexed(2), line.First(r => r.Text == "var").Style.Foreground);
    }

    [TestMethod]
    public void HighlightStateCarriesAcrossTheLinesOfABlockAndFencesShowTheLanguage()
    {
        var lines = Renderer(NewProvider(), MarkdownLayout.Pi).Render("```c#\n/* open\nstill comment */ int x;\n```", 80);

        CollectionAssert.AreEqual(new[] { "```c#", "  /* open", "  still comment */ int x;", "```" }, lines.Select(l => l.ToString()).ToArray());
        Assert.AreEqual(Color.Indexed(1), lines[2].First(r => r.Text.Contains("still comment", StringComparison.Ordinal)).Style.Foreground);
    }
}
