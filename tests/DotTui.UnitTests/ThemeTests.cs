// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:themes")]
public sealed class ThemeTests
{
    private static Field ErrorField()
    {
        var field = new Field { Input = new TextInput(), Validator = _ => new ValidationMessage("bad", "bad", ValidationSeverity.Error) };
        field.Validate();
        return field;
    }

    private static Color MessageColour(TestApplication app)
    {
        var frame = app.CaptureFrame();
        for (var y = 0; y < frame.Size.Height; y++)
            for (var x = 0; x < frame.Size.Width; x++)
                if (frame[x, y].Glyph == "b") return frame[x, y].Style.Foreground;
        throw new AssertFailedException("message text not found");
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    [TestMethod]
    public async Task AFieldErrorRendersTheThemesErrorColourAndSetThemeRestylesIt()
    {
        await using var app = new TestApplication(ErrorField(), new Size(20, 3));
        Assert.AreEqual(Color.Indexed(9), MessageColour(app));

        app.Application.SetTheme(Theme.Light);
        await SettleAsync(app);
        Assert.AreEqual(Color.Indexed(1), MessageColour(app));
    }

    [TestMethod]
    public async Task AutoFollowsTheReportedSchemeButAnExplicitThemeDoesNot()
    {
        await using var auto = new TestApplication(ErrorField(), new Size(20, 3));
        auto.TypeText("\x1b[?997;2n");
        await SettleAsync(auto);
        Assert.AreSame(Theme.Light, auto.Application.Theme);
        Assert.AreEqual(Color.Indexed(1), MessageColour(auto));
        auto.TypeText("\x1b[?997;1n");
        await SettleAsync(auto);
        Assert.AreSame(Theme.Dark, auto.Application.Theme);

        await using var explicitDark = new TestApplication(ErrorField(), new Size(20, 3), options: new ApplicationOptions { Theme = Theme.Dark });
        explicitDark.TypeText("\x1b[?997;2n");
        await SettleAsync(explicitDark);
        Assert.AreSame(Theme.Dark, explicitDark.Application.Theme);
        Assert.AreEqual(Color.Indexed(9), MessageColour(explicitDark));

        explicitDark.Application.SetTheme(null);
        await SettleAsync(explicitDark);
        Assert.AreSame(Theme.Light, explicitDark.Application.Theme, "null restores automatic selection from the reported scheme");
    }

    [TestMethod]
    public async Task APerControlStylePatchOverridesTheToken()
    {
        var field = ErrorField();
        field.StylePatch = new StylePatch(Foreground: Color.Rgb(1, 2, 3));
        await using var app = new TestApplication(field, new Size(20, 3));
        Assert.AreEqual(Color.Rgb(1, 2, 3), MessageColour(app));
    }

    [TestMethod]
    public void ResolveLayersTokensOverTextAndFallsBackToTextForUnknownTokens()
    {
        Assert.AreEqual(Color.Indexed(15), Theme.HighContrast.Resolve(ThemeToken.TextMuted with { Name = "nope" }).Foreground);
        var error = Theme.HighContrast.Resolve(ThemeToken.Error);
        Assert.AreEqual(Color.Indexed(9), error.Foreground);
        Assert.AreEqual(Color.Indexed(0), error.Background, "the theme's Text background carries through every token");
        var bare = new Theme("bare", ThemeKind.Dark, []);
        var basis = Style.Default with { Foreground = Color.Indexed(5) };
        Assert.AreEqual(basis, bare.Resolve(ThemeToken.Error, basis));
    }

    [TestMethod]
    public void BuiltInThemesDefineEveryWellKnownTokenWithAnsiColoursOnlyAndHighContrastNeverDims()
    {
        foreach (var theme in new[] { Theme.Dark, Theme.Light, Theme.HighContrast })
        {
            foreach (var token in ThemeToken.WellKnown)
            {
                Assert.IsTrue(theme.Tokens.TryGetValue(token, out var patch), $"{theme.Name} lacks {token.Name}");
                foreach (var colour in new[] { patch.Foreground, patch.Background })
                    if (colour is { } c) Assert.AreEqual(ColorKind.Indexed, c.Kind);
                if (theme.Kind == ThemeKind.HighContrast && patch.Decorations is { } d) Assert.IsFalse(d.HasFlag(TextDecorations.Dim), $"{token.Name} dims");
            }
        }
    }

    [TestMethod]
    public void SurfaceRaisedSetsOnlyABackgroundThatSeparatesChromeFromTheTerminal()
    {
        Assert.AreEqual(Color.Indexed(236), Theme.Dark.GetPatch(ThemeToken.SurfaceRaised).Background);
        Assert.AreEqual(Color.Indexed(253), Theme.Light.GetPatch(ThemeToken.SurfaceRaised).Background);
        Assert.AreEqual(Color.Indexed(0), Theme.HighContrast.GetPatch(ThemeToken.SurfaceRaised).Background);
        foreach (var theme in new[] { Theme.Dark, Theme.Light, Theme.HighContrast })
            Assert.IsNull(theme.GetPatch(ThemeToken.SurfaceRaised).Foreground, $"{theme.Name} must leave the foreground to the text token");
    }

    [TestMethod]
    public void OnTokensSetOnlyAForegroundAndReadOnAnySixteenColourPalette()
    {
        (Theme Theme, byte? Accent, byte? Status, byte? Inactive)[] expected =
        [
            (Theme.Dark, 0, 0, null),
            (Theme.Light, 0, 0, null),
            (Theme.HighContrast, 0, 0, 0),
        ];
        foreach (var (theme, accent, status, inactive) in expected)
        {
            foreach (var (token, index) in new[] { (ThemeToken.OnAccent, accent), (ThemeToken.OnStatus, status), (ThemeToken.OnSelectionInactive, inactive) })
            {
                var patch = theme.GetPatch(token);
                Assert.AreEqual(index is { } i ? Color.Indexed(i) : (Color?)null, patch.Foreground, $"{theme.Name} {token.Name}");
                Assert.IsNull(patch.Background, $"{theme.Name} {token.Name} must not set a background");
            }
        }
        Assert.AreEqual("onAccent", ThemeToken.OnAccent.Name);
        Assert.AreEqual("onStatus", ThemeToken.OnStatus.Name);
        Assert.AreEqual("onSelectionInactive", ThemeToken.OnSelectionInactive.Name);
    }

    private static (ThemeToken Markdown, ThemeToken Source, string Name)[] MarkdownTokenMap =>
    [
        (ThemeToken.MarkdownHeading, ThemeToken.Accent, "markdownHeading"),
        (ThemeToken.MarkdownLink, ThemeToken.Link, "markdownLink"),
        (ThemeToken.MarkdownLinkUrl, ThemeToken.TextMuted, "markdownLinkUrl"),
        (ThemeToken.MarkdownCode, ThemeToken.SurfaceRaised, "markdownCode"),
        (ThemeToken.MarkdownCodeBlock, ThemeToken.SurfaceRaised, "markdownCodeBlock"),
        (ThemeToken.MarkdownCodeBlockBorder, ThemeToken.Border, "markdownCodeBlockBorder"),
        (ThemeToken.MarkdownQuote, ThemeToken.TextMuted, "markdownQuote"),
        (ThemeToken.MarkdownQuoteBorder, ThemeToken.Border, "markdownQuoteBorder"),
        (ThemeToken.MarkdownRule, ThemeToken.Border, "markdownRule"),
        (ThemeToken.MarkdownListBullet, ThemeToken.Accent, "markdownListBullet"),
    ];

    [TestMethod]
    public void MarkdownTokensAreWellKnownAndEachBuiltInGivesThemThePatchOfTheTokenTheyDefaultTo()
    {
        foreach (var (markdown, source, name) in MarkdownTokenMap)
        {
            Assert.AreEqual(name, markdown.Name);
            CollectionAssert.Contains(ThemeToken.WellKnown.ToArray(), markdown);
            foreach (var theme in new[] { Theme.Dark, Theme.Light, Theme.HighContrast })
                Assert.AreEqual(theme.GetPatch(source), theme.GetPatch(markdown), $"{theme.Name} {name}");
        }
    }

    [TestMethod]
    public void ScrollbarTokensAreWellKnownAndEachBuiltInGivesThemTheirSourcePatch()
    {
        Assert.AreEqual("scrollbarTrack", ThemeToken.ScrollbarTrack.Name);
        Assert.AreEqual("scrollbarThumb", ThemeToken.ScrollbarThumb.Name);
        CollectionAssert.Contains(ThemeToken.WellKnown.ToArray(), ThemeToken.ScrollbarTrack);
        CollectionAssert.Contains(ThemeToken.WellKnown.ToArray(), ThemeToken.ScrollbarThumb);
        foreach (var theme in new[] { Theme.Dark, Theme.Light, Theme.HighContrast })
        {
            Assert.AreEqual(theme.GetPatch(ThemeToken.Border), theme.GetPatch(ThemeToken.ScrollbarTrack), $"{theme.Name} scrollbarTrack is the border patch");
            Assert.AreEqual(theme.GetPatch(ThemeToken.Text), theme.GetPatch(ThemeToken.ScrollbarThumb), $"{theme.Name} scrollbarThumb is the text patch");
        }
    }

    [TestMethod]
    public void AJsonThemeCanOverrideTheScrollbarTokens()
    {
        var json = """{"name":"t","base":"dark","tokens":{"scrollbarThumb":{"fg":"#102030"}}}"""u8.ToArray();
        var theme = Theme.LoadJson(json);
        Assert.AreEqual(Color.Rgb(0x10, 0x20, 0x30), theme.GetPatch(ThemeToken.ScrollbarThumb).Foreground);
        Assert.AreEqual(Theme.Dark.GetPatch(ThemeToken.Border), theme.GetPatch(ThemeToken.ScrollbarTrack), "unlisted tokens come from the base theme");
    }

    [TestMethod]
    public void JsonOverridesOfMarkdownTokensWinAndUnlistedOnesComeFromTheBaseTheme()
    {
        var json = """{"name":"t","base":"dark","tokens":{"surfaceRaised":{"bg":"#101010"},"markdownCode":{"bg":"#202020"}}}"""u8.ToArray();
        var theme = Theme.LoadJson(json);
        Assert.AreEqual(Color.Rgb(0x20, 0x20, 0x20), theme.GetPatch(ThemeToken.MarkdownCode).Background);
        Assert.AreEqual(Color.Indexed(236), theme.GetPatch(ThemeToken.MarkdownCodeBlock).Background, "unlisted tokens come from the base theme");
    }
}
