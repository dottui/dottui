// SPDX-License-Identifier: MIT

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:themes")]
public sealed class ThemeJsonTests
{
    private static Theme Load(string json) => Theme.LoadJson(Encoding.UTF8.GetBytes(json));

    private static ThemeFormatException Fails(string json) => Assert.ThrowsExactly<ThemeFormatException>(() => Load(json));

    [TestMethod]
    public void ASampleFileRoundTripsEveryColourFormAndDecoration()
    {
        var theme = Load("""
        {
          "name": "Sample",
          "kind": "light",
          "base": "dark",
          "tokens": {
            "textMuted": { "fg": "#102030", "bg": "default" },
            "accent": { "fg": 33, "bold": true, "italic": true, "underline": "curly" },
            "error": { "fg": "brightRed", "bg": "blue", "reverse": true, "strike": true, "dim": true },
            "custom.thing": { "fg": "Cyan" }
          }
        }
        """);

        Assert.AreEqual("Sample", theme.Name);
        Assert.AreEqual(ThemeKind.Light, theme.Kind);
        Assert.AreEqual(new StylePatch(Color.Rgb(0x10, 0x20, 0x30), Color.Default), theme.GetPatch(ThemeToken.TextMuted));
        var accent = theme.GetPatch(ThemeToken.Accent);
        Assert.AreEqual(Color.Indexed(33), accent.Foreground);
        Assert.AreEqual(TextDecorations.Bold | TextDecorations.Italic | TextDecorations.Underline, accent.Decorations);
        Assert.AreEqual(UnderlineStyle.Curly, accent.Underline);
        var error = theme.GetPatch(ThemeToken.Error);
        Assert.AreEqual(Color.Indexed(9), error.Foreground);
        Assert.AreEqual(Color.Indexed(4), error.Background);
        Assert.AreEqual(TextDecorations.Reverse | TextDecorations.Strike | TextDecorations.Dim, error.Decorations);
        Assert.AreEqual(Color.Indexed(6), theme.GetPatch(new ThemeToken("custom.thing")).Foreground);
        Assert.AreEqual(Theme.Dark.GetPatch(ThemeToken.Selection), theme.GetPatch(ThemeToken.Selection), "tokens the file omits come from the base");
    }

    [TestMethod]
    public void KindDefaultsToTheBaseAndBaseDefaultsToTheKind()
    {
        Assert.AreEqual(ThemeKind.HighContrast, Load("""{"name":"a","base":"highContrast"}""").Kind);
        var light = Load("""{"name":"a","kind":"light"}""");
        Assert.AreEqual(Theme.Light.GetPatch(ThemeToken.Error), light.GetPatch(ThemeToken.Error));
    }

    [TestMethod]
    public void EachErrorCodeReportsItsLine()
    {
        var unknownTop = Fails("{\n  \"name\": \"x\",\n  \"colour\": 1\n}");
        Assert.AreEqual(("unknown-property", 3L), (unknownTop.Code, unknownTop.LineNumber));

        var unknownStyle = Fails("{\n \"name\": \"x\",\n \"tokens\": {\n  \"text\": {\n   \"fg\": 1,\n   \"blink\": true\n  }\n }\n}");
        Assert.AreEqual(("unknown-property", 6L), (unknownStyle.Code, unknownStyle.LineNumber));

        var badColour = Fails("{\n \"name\": \"x\",\n \"tokens\": {\n  \"text\": { \"fg\": \"#12\" }\n }\n}");
        Assert.AreEqual(("invalid-color", 4L), (badColour.Code, badColour.LineNumber));
        Assert.AreEqual("invalid-color", Fails("""{"name":"x","tokens":{"text":{"fg":256}}}""").Code);
        Assert.AreEqual("invalid-color", Fails("""{"name":"x","tokens":{"text":{"bg":"mauve"}}}""").Code);

        var badKind = Fails("{\n \"name\": \"x\",\n \"kind\": \"sepia\"\n}");
        Assert.AreEqual(("invalid-kind", 3L), (badKind.Code, badKind.LineNumber));
        Assert.AreEqual("invalid-kind", Fails("""{"name":"x","base":"neon"}""").Code);

        var broken = Fails("{\n \"name\": \"x\",\n \"tokens\": [\n");
        Assert.AreEqual("invalid-json", broken.Code);
        Assert.AreEqual("invalid-json", Fails("""{"kind":"dark"}""").Code, "a name is required");
    }

    [TestMethod]
    public void LoadJsonFileReadsTheFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"theme-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{"name":"disk","kind":"dark"}""");
        try { Assert.AreEqual("disk", Theme.LoadJsonFile(path).Name); }
        finally { File.Delete(path); }
    }

    private static string GalleryThemePath(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Could not locate repo root (DotTui.slnx) from " + AppContext.BaseDirectory),
            "samples", "DotTui.Gallery", "themes", file);
    }

    // Hex values are the design system's tokens.json entries: accent, surface-raised and on-status per theme.
    [TestMethod]
    [DataRow("dottui-dark.json", ThemeKind.Dark, 0x4cc9e8, 0x19212a, 0x0b1117)]
    [DataRow("dottui-light.json", ThemeKind.Light, 0x006a85, 0xe9eef3, 0xffffff)]
    [DataRow("dottui-high-contrast.json", ThemeKind.HighContrast, 0x00e5ff, 0x000000, 0x000000)]
    public void ShippedDotTuiThemeFilesResolveTheDesignSystemTokens(string file, ThemeKind kind, int accent, int surfaceRaised, int onStatus)
    {
        var theme = Theme.LoadJsonFile(GalleryThemePath(file));

        Assert.AreEqual(kind, theme.Kind);
        Assert.AreEqual(Rgb(accent), theme.GetPatch(ThemeToken.Accent).Foreground);
        Assert.AreEqual(Rgb(surfaceRaised), theme.GetPatch(ThemeToken.SurfaceRaised).Background);
        Assert.AreEqual(Rgb(onStatus), theme.GetPatch(ThemeToken.OnStatus).Foreground);
    }

    [TestMethod]
    [DataRow("dottui-dark.json")]
    [DataRow("dottui-light.json")]
    [DataRow("dottui-high-contrast.json")]
    public void ShippedDotTuiThemeFilesMapMarkdownAndScrollbarTokensOntoTheirOwnValues(string file)
    {
        var theme = Theme.LoadJsonFile(GalleryThemePath(file));
        (ThemeToken Markdown, ThemeToken Source)[] map =
        [
            (ThemeToken.MarkdownHeading, ThemeToken.Accent), (ThemeToken.MarkdownLink, ThemeToken.Link), (ThemeToken.MarkdownLinkUrl, ThemeToken.TextMuted),
            (ThemeToken.MarkdownCode, ThemeToken.SurfaceRaised), (ThemeToken.MarkdownCodeBlock, ThemeToken.SurfaceRaised), (ThemeToken.MarkdownCodeBlockBorder, ThemeToken.Border),
            (ThemeToken.MarkdownQuote, ThemeToken.TextMuted), (ThemeToken.MarkdownQuoteBorder, ThemeToken.Border), (ThemeToken.MarkdownRule, ThemeToken.Border),
            (ThemeToken.MarkdownListBullet, ThemeToken.Accent),
            (ThemeToken.ScrollbarTrack, ThemeToken.Border), (ThemeToken.ScrollbarThumb, ThemeToken.Text),
        ];
        foreach (var (markdown, source) in map)
            Assert.AreEqual(theme.GetPatch(source), theme.GetPatch(markdown), $"{file} {markdown.Name}");
    }

    private static Color Rgb(int hex) => Color.Rgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
}
