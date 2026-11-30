// SPDX-License-Identifier: MIT

using System.Collections.Frozen;

namespace DotTui.Styling;

/// <summary>A named semantic style slot a <see cref="Theme"/> maps to a <see cref="StylePatch"/>. Controls ask for
/// a token ("selection", "error") rather than a hard-coded decoration or colour.</summary>
/// <param name="Name">The token's lower camel case name, e.g. <c>textMuted</c>.</param>
public readonly record struct ThemeToken(string Name)
{
    /// <summary>Ordinary body text.</summary>
    public static ThemeToken Text { get; } = new("text");
    /// <summary>De-emphasised text.</summary>
    public static ThemeToken TextMuted { get; } = new("textMuted");
    /// <summary>Emphasis colour for active tabs, chosen options and highlights.</summary>
    public static ThemeToken Accent { get; } = new("accent");
    /// <summary>Borders of unfocused panels.</summary>
    public static ThemeToken Border { get; } = new("border");
    /// <summary>Borders of panels that contain keyboard focus.</summary>
    public static ThemeToken BorderFocused { get; } = new("borderFocused");
    /// <summary>Titles and headings.</summary>
    public static ThemeToken Title { get; } = new("title");
    /// <summary>Selected items and selected text in the focused control.</summary>
    public static ThemeToken Selection { get; } = new("selection");
    /// <summary>Selected items and selected text in a control without focus.</summary>
    public static ThemeToken SelectionInactive { get; } = new("selectionInactive");
    /// <summary>The focus indicator, and the editor caret.</summary>
    public static ThemeToken Focus { get; } = new("focus");
    /// <summary>Disabled items.</summary>
    public static ThemeToken Disabled { get; } = new("disabled");
    /// <summary>Hyperlinks.</summary>
    public static ThemeToken Link { get; } = new("link");
    /// <summary>Errors.</summary>
    public static ThemeToken Error { get; } = new("error");
    /// <summary>Warnings.</summary>
    public static ThemeToken Warning { get; } = new("warning");
    /// <summary>Success messages.</summary>
    public static ThemeToken Success { get; } = new("success");
    /// <summary>Informational messages.</summary>
    public static ThemeToken Info { get; } = new("info");
    /// <summary>The background of title bars, status bars and code: a step away from the terminal background so
    /// chrome reads as a separate band. Only the background is set; text keeps its own token.</summary>
    public static ThemeToken SurfaceRaised { get; } = new("surfaceRaised");
    /// <summary>Floating overlays such as tooltips.</summary>
    public static ThemeToken Overlay { get; } = new("overlay");
    /// <summary>Find matches.</summary>
    public static ThemeToken SearchMatch { get; } = new("searchMatch");
    /// <summary>The current find match.</summary>
    public static ThemeToken SearchMatchActive { get; } = new("searchMatchActive");
    /// <summary>Text on an <see cref="Accent"/> fill, such as a badge or a toast glyph. Sets the foreground only. The built-ins
    /// pick values that read on any 16-colour palette; the dotTUI JSON theme files set exact values.</summary>
    public static ThemeToken OnAccent { get; } = new("onAccent");
    /// <summary>Text on a status fill (<see cref="Error"/>, <see cref="Warning"/>, <see cref="Success"/> or
    /// <see cref="Info"/> used as a background). Sets the foreground only. The built-ins pick values that read on any
    /// 16-colour palette; the dotTUI JSON theme files set exact values.</summary>
    public static ThemeToken OnStatus { get; } = new("onStatus");
    /// <summary>Text on a <see cref="SelectionInactive"/> fill. Sets the foreground only. The Dark and Light built-ins
    /// define an empty patch, so the text inherits and renders reversed like the fill; High contrast sets ANSI 0.</summary>
    public static ThemeToken OnSelectionInactive { get; } = new("onSelectionInactive");
    /// <summary>Comments in highlighted source.</summary>
    public static ThemeToken SyntaxComment { get; } = new("syntaxComment");
    /// <summary>Keywords in highlighted source.</summary>
    public static ThemeToken SyntaxKeyword { get; } = new("syntaxKeyword");
    /// <summary>String literals in highlighted source.</summary>
    public static ThemeToken SyntaxString { get; } = new("syntaxString");
    /// <summary>Numeric literals in highlighted source.</summary>
    public static ThemeToken SyntaxNumber { get; } = new("syntaxNumber");
    /// <summary>Constants in highlighted source.</summary>
    public static ThemeToken SyntaxConstant { get; } = new("syntaxConstant");
    /// <summary>Type names in highlighted source.</summary>
    public static ThemeToken SyntaxType { get; } = new("syntaxType");
    /// <summary>Function names in highlighted source.</summary>
    public static ThemeToken SyntaxFunction { get; } = new("syntaxFunction");
    /// <summary>Variables in highlighted source.</summary>
    public static ThemeToken SyntaxVariable { get; } = new("syntaxVariable");
    /// <summary>Operators in highlighted source.</summary>
    public static ThemeToken SyntaxOperator { get; } = new("syntaxOperator");
    /// <summary>Punctuation in highlighted source.</summary>
    public static ThemeToken SyntaxPunctuation { get; } = new("syntaxPunctuation");
    /// <summary>Markup tags in highlighted source.</summary>
    public static ThemeToken SyntaxTag { get; } = new("syntaxTag");
    /// <summary>Markup attributes in highlighted source.</summary>
    public static ThemeToken SyntaxAttribute { get; } = new("syntaxAttribute");
    /// <summary>Markdown headings (every level; level 1 adds bold and underline in the renderer).</summary>
    public static ThemeToken MarkdownHeading { get; } = new("markdownHeading");
    /// <summary>The text of Markdown links.</summary>
    public static ThemeToken MarkdownLink { get; } = new("markdownLink");
    /// <summary>The URL shown after a Markdown link's text when links are not rendered as hyperlinks.</summary>
    public static ThemeToken MarkdownLinkUrl { get; } = new("markdownLinkUrl");
    /// <summary>Inline code spans in Markdown.</summary>
    public static ThemeToken MarkdownCode { get; } = new("markdownCode");
    /// <summary>The body of fenced and indented code blocks in Markdown.</summary>
    public static ThemeToken MarkdownCodeBlock { get; } = new("markdownCodeBlock");
    /// <summary>The fence lines around Markdown code blocks.</summary>
    public static ThemeToken MarkdownCodeBlockBorder { get; } = new("markdownCodeBlockBorder");
    /// <summary>The text of Markdown block quotes.</summary>
    public static ThemeToken MarkdownQuote { get; } = new("markdownQuote");
    /// <summary>The bar drawn before each line of a Markdown block quote.</summary>
    public static ThemeToken MarkdownQuoteBorder { get; } = new("markdownQuoteBorder");
    /// <summary>Markdown thematic breaks (horizontal rules).</summary>
    public static ThemeToken MarkdownRule { get; } = new("markdownRule");
    /// <summary>List bullets and ordered-list numbers in Markdown.</summary>
    public static ThemeToken MarkdownListBullet { get; } = new("markdownListBullet");
    /// <summary>The track of a scrollbar: the cells the thumb slides over.</summary>
    public static ThemeToken ScrollbarTrack { get; } = new("scrollbarTrack");
    /// <summary>The thumb of a scrollbar: the part that shows where the viewport is.</summary>
    public static ThemeToken ScrollbarThumb { get; } = new("scrollbarThumb");

    internal static IReadOnlyList<ThemeToken> WellKnown { get; } =
    [
        Text, TextMuted, Accent, Border, BorderFocused, Title, Selection, SelectionInactive, Focus, Disabled, Link, Error, Warning, Success, Info,
        Overlay, SurfaceRaised, OnAccent, OnStatus, OnSelectionInactive, SearchMatch, SearchMatchActive, SyntaxComment, SyntaxKeyword, SyntaxString, SyntaxNumber, SyntaxConstant, SyntaxType,
        SyntaxFunction, SyntaxVariable, SyntaxOperator, SyntaxPunctuation, SyntaxTag, SyntaxAttribute,
        MarkdownHeading, MarkdownLink, MarkdownLinkUrl, MarkdownCode, MarkdownCodeBlock, MarkdownCodeBlockBorder, MarkdownQuote, MarkdownQuoteBorder, MarkdownRule,
        MarkdownListBullet, ScrollbarTrack, ScrollbarThumb,
    ];
}

/// <summary>The broad family a <see cref="Theme"/> belongs to.</summary>
public enum ThemeKind
{
    /// <summary>For terminals with a dark background.</summary>
    Dark,
    /// <summary>For terminals with a light background.</summary>
    Light,
    /// <summary>Maximum-contrast colours, no dim text.</summary>
    HighContrast,
}

/// <summary>A set of semantic <see cref="ThemeToken"/>s, each mapped to a <see cref="StylePatch"/>. The built-in
/// themes use ANSI palette colours 0-15 for every role except <see cref="ThemeToken.SurfaceRaised"/> and the Markdown code
/// backgrounds that repeat it, which use the 256-colour grey ramp.</summary>
public sealed partial class Theme
{
    /// <summary>The theme's display name.</summary>
    public string Name { get; }
    /// <summary>The family the theme belongs to.</summary>
    public ThemeKind Kind { get; }
    /// <summary>Every token the theme defines.</summary>
    public IReadOnlyDictionary<ThemeToken, StylePatch> Tokens { get; }

    /// <summary>Creates a theme from a token map; the map is copied.</summary>
    /// <param name="name">The theme's display name.</param>
    /// <param name="kind">The family the theme belongs to.</param>
    /// <param name="tokens">The token styles.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="tokens"/> is null.</exception>
    public Theme(string name, ThemeKind kind, IEnumerable<KeyValuePair<ThemeToken, StylePatch>> tokens)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        ArgumentNullException.ThrowIfNull(tokens);
        Kind = kind;
        Tokens = tokens.ToFrozenDictionary();
    }

    /// <summary>Resolves <paramref name="token"/> over <paramref name="baseStyle"/>. Every other token is layered on top
    /// of <see cref="ThemeToken.Text"/> (so a theme's text colours and background carry through); an unknown token resolves
    /// to <see cref="ThemeToken.Text"/> alone, and when that is missing too, <paramref name="baseStyle"/> is returned.</summary>
    /// <param name="token">The token to resolve.</param>
    /// <param name="baseStyle">The style the token's patch is applied to; the default style when omitted.</param>
    /// <returns>The resolved style.</returns>
    public Style Resolve(ThemeToken token, Style baseStyle = default)
    {
        var style = baseStyle == default ? Style.Default : baseStyle;
        if (Tokens.TryGetValue(ThemeToken.Text, out var text)) style = text.Apply(style);
        if (token != ThemeToken.Text && Tokens.TryGetValue(token, out var patch)) style = patch.Apply(style);
        return style;
    }

    /// <summary>Returns the patch the theme defines for <paramref name="token"/>, or an empty patch when it defines none.</summary>
    /// <param name="token">The token to look up.</param>
    /// <returns>The token's patch, or <c>default</c>.</returns>
    public StylePatch GetPatch(ThemeToken token) => Tokens.TryGetValue(token, out var patch) ? patch : default;

    private static Color C(byte index) => Color.Indexed(index);
    private static StylePatch Fg(byte index, TextDecorations? decorations = null) => new(Foreground: C(index), Decorations: decorations);
    private static StylePatch Deco(TextDecorations decorations) => new(Decorations: decorations);

    private static Theme Build(string name, ThemeKind kind, params (ThemeToken Token, StylePatch Patch)[] tokens) =>
        new(name, kind, tokens.Select(t => KeyValuePair.Create(t.Token, t.Patch)));

    /// <summary>The default theme for dark terminals: decorations for selection and focus, bright palette colours for the rest.</summary>
    public static Theme Dark { get; } = Build("Dark", ThemeKind.Dark,
        (ThemeToken.Text, default),
        (ThemeToken.TextMuted, Fg(8)),
        (ThemeToken.Accent, Fg(14, TextDecorations.Bold)),
        (ThemeToken.Border, Fg(8)),
        (ThemeToken.BorderFocused, Fg(14)),
        (ThemeToken.Title, Deco(TextDecorations.Bold)),
        (ThemeToken.Selection, Deco(TextDecorations.Reverse)),
        (ThemeToken.SelectionInactive, Deco(TextDecorations.Reverse | TextDecorations.Dim)),
        (ThemeToken.Focus, Deco(TextDecorations.Reverse)),
        (ThemeToken.Disabled, Fg(8, TextDecorations.Dim)),
        (ThemeToken.Link, Fg(12, TextDecorations.Underline)),
        (ThemeToken.Error, Fg(9)),
        (ThemeToken.Warning, Fg(11)),
        (ThemeToken.Success, Fg(10)),
        (ThemeToken.Info, Fg(12)),
        (ThemeToken.Overlay, Deco(TextDecorations.Reverse)),
        (ThemeToken.SurfaceRaised, new StylePatch(Background: C(236))),
        (ThemeToken.OnAccent, Fg(0)),
        (ThemeToken.OnStatus, Fg(0)),
        (ThemeToken.OnSelectionInactive, default),
        (ThemeToken.SearchMatch, new StylePatch(Foreground: C(0), Background: C(3))),
        (ThemeToken.SearchMatchActive, new StylePatch(Foreground: C(0), Background: C(11), Decorations: TextDecorations.Bold)),
        (ThemeToken.SyntaxComment, Fg(8)),
        (ThemeToken.SyntaxKeyword, Fg(13)),
        (ThemeToken.SyntaxString, Fg(10)),
        (ThemeToken.SyntaxNumber, Fg(11)),
        (ThemeToken.SyntaxConstant, Fg(11)),
        (ThemeToken.SyntaxType, Fg(14)),
        (ThemeToken.SyntaxFunction, Fg(12)),
        (ThemeToken.SyntaxVariable, default),
        (ThemeToken.SyntaxOperator, default),
        (ThemeToken.SyntaxPunctuation, Fg(8)),
        (ThemeToken.SyntaxTag, Fg(12)),
        (ThemeToken.SyntaxAttribute, Fg(14)),
        (ThemeToken.MarkdownHeading, Fg(14, TextDecorations.Bold)),
        (ThemeToken.MarkdownLink, Fg(12, TextDecorations.Underline)),
        (ThemeToken.MarkdownLinkUrl, Fg(8)),
        (ThemeToken.MarkdownCode, new StylePatch(Background: C(236))),
        (ThemeToken.MarkdownCodeBlock, new StylePatch(Background: C(236))),
        (ThemeToken.MarkdownCodeBlockBorder, Fg(8)),
        (ThemeToken.MarkdownQuote, Fg(8)),
        (ThemeToken.MarkdownQuoteBorder, Fg(8)),
        (ThemeToken.MarkdownRule, Fg(8)),
        (ThemeToken.MarkdownListBullet, Fg(14, TextDecorations.Bold)),
        (ThemeToken.ScrollbarTrack, Fg(8)),
        (ThemeToken.ScrollbarThumb, default));

    /// <summary>The default theme for light terminals: the same decorations as <see cref="Dark"/>, with the normal-intensity palette colours.</summary>
    public static Theme Light { get; } = Build("Light", ThemeKind.Light,
        (ThemeToken.Text, default),
        (ThemeToken.TextMuted, Fg(8)),
        (ThemeToken.Accent, Fg(6, TextDecorations.Bold)),
        (ThemeToken.Border, Fg(8)),
        (ThemeToken.BorderFocused, Fg(6)),
        (ThemeToken.Title, Deco(TextDecorations.Bold)),
        (ThemeToken.Selection, Deco(TextDecorations.Reverse)),
        (ThemeToken.SelectionInactive, Deco(TextDecorations.Reverse | TextDecorations.Dim)),
        (ThemeToken.Focus, Deco(TextDecorations.Reverse)),
        (ThemeToken.Disabled, Fg(8, TextDecorations.Dim)),
        (ThemeToken.Link, Fg(4, TextDecorations.Underline)),
        (ThemeToken.Error, Fg(1)),
        (ThemeToken.Warning, Fg(3)),
        (ThemeToken.Success, Fg(2)),
        (ThemeToken.Info, Fg(4)),
        (ThemeToken.Overlay, Deco(TextDecorations.Reverse)),
        (ThemeToken.SurfaceRaised, new StylePatch(Background: C(253))),
        (ThemeToken.OnAccent, Fg(0)),
        (ThemeToken.OnStatus, Fg(0)),
        (ThemeToken.OnSelectionInactive, default),
        (ThemeToken.SearchMatch, new StylePatch(Foreground: C(0), Background: C(11))),
        (ThemeToken.SearchMatchActive, new StylePatch(Foreground: C(0), Background: C(3), Decorations: TextDecorations.Bold)),
        (ThemeToken.SyntaxComment, Fg(8)),
        (ThemeToken.SyntaxKeyword, Fg(5)),
        (ThemeToken.SyntaxString, Fg(2)),
        (ThemeToken.SyntaxNumber, Fg(3)),
        (ThemeToken.SyntaxConstant, Fg(3)),
        (ThemeToken.SyntaxType, Fg(6)),
        (ThemeToken.SyntaxFunction, Fg(4)),
        (ThemeToken.SyntaxVariable, default),
        (ThemeToken.SyntaxOperator, default),
        (ThemeToken.SyntaxPunctuation, Fg(8)),
        (ThemeToken.SyntaxTag, Fg(4)),
        (ThemeToken.SyntaxAttribute, Fg(6)),
        (ThemeToken.MarkdownHeading, Fg(6, TextDecorations.Bold)),
        (ThemeToken.MarkdownLink, Fg(4, TextDecorations.Underline)),
        (ThemeToken.MarkdownLinkUrl, Fg(8)),
        (ThemeToken.MarkdownCode, new StylePatch(Background: C(253))),
        (ThemeToken.MarkdownCodeBlock, new StylePatch(Background: C(253))),
        (ThemeToken.MarkdownCodeBlockBorder, Fg(8)),
        (ThemeToken.MarkdownQuote, Fg(8)),
        (ThemeToken.MarkdownQuoteBorder, Fg(8)),
        (ThemeToken.MarkdownRule, Fg(8)),
        (ThemeToken.MarkdownListBullet, Fg(6, TextDecorations.Bold)),
        (ThemeToken.ScrollbarTrack, Fg(8)),
        (ThemeToken.ScrollbarThumb, default));

    /// <summary>Maximum contrast: white on black, a yellow selection and underline-plus-bold focus, and no dim text anywhere.</summary>
    public static Theme HighContrast { get; } = Build("High contrast", ThemeKind.HighContrast,
        (ThemeToken.Text, new StylePatch(Foreground: C(15), Background: C(0))),
        (ThemeToken.TextMuted, Fg(7)),
        (ThemeToken.Accent, Fg(11, TextDecorations.Bold)),
        (ThemeToken.Border, Fg(15)),
        (ThemeToken.BorderFocused, Fg(11, TextDecorations.Bold)),
        (ThemeToken.Title, Fg(15, TextDecorations.Bold)),
        (ThemeToken.Selection, new StylePatch(Foreground: C(0), Background: C(11), Decorations: TextDecorations.Bold)),
        (ThemeToken.SelectionInactive, new StylePatch(Foreground: C(0), Background: C(7))),
        (ThemeToken.Focus, Deco(TextDecorations.Underline | TextDecorations.Bold)),
        (ThemeToken.Disabled, Fg(7)),
        (ThemeToken.Link, Fg(14, TextDecorations.Underline)),
        (ThemeToken.Error, Fg(9, TextDecorations.Bold)),
        (ThemeToken.Warning, Fg(11, TextDecorations.Bold)),
        (ThemeToken.Success, Fg(10, TextDecorations.Bold)),
        (ThemeToken.Info, Fg(14, TextDecorations.Bold)),
        (ThemeToken.Overlay, new StylePatch(Foreground: C(0), Background: C(15))),
        (ThemeToken.SurfaceRaised, new StylePatch(Background: C(0))),
        (ThemeToken.OnAccent, Fg(0)),
        (ThemeToken.OnStatus, Fg(0)),
        (ThemeToken.OnSelectionInactive, Fg(0)),
        (ThemeToken.SearchMatch, new StylePatch(Foreground: C(0), Background: C(14))),
        (ThemeToken.SearchMatchActive, new StylePatch(Foreground: C(0), Background: C(11), Decorations: TextDecorations.Bold)),
        (ThemeToken.SyntaxComment, Fg(7)),
        (ThemeToken.SyntaxKeyword, Fg(13, TextDecorations.Bold)),
        (ThemeToken.SyntaxString, Fg(10)),
        (ThemeToken.SyntaxNumber, Fg(11)),
        (ThemeToken.SyntaxConstant, Fg(11)),
        (ThemeToken.SyntaxType, Fg(14)),
        (ThemeToken.SyntaxFunction, Fg(12)),
        (ThemeToken.SyntaxVariable, default),
        (ThemeToken.SyntaxOperator, default),
        (ThemeToken.SyntaxPunctuation, Fg(7)),
        (ThemeToken.SyntaxTag, Fg(12)),
        (ThemeToken.SyntaxAttribute, Fg(14)),
        (ThemeToken.MarkdownHeading, Fg(11, TextDecorations.Bold)),
        (ThemeToken.MarkdownLink, Fg(14, TextDecorations.Underline)),
        (ThemeToken.MarkdownLinkUrl, Fg(7)),
        (ThemeToken.MarkdownCode, new StylePatch(Background: C(0))),
        (ThemeToken.MarkdownCodeBlock, new StylePatch(Background: C(0))),
        (ThemeToken.MarkdownCodeBlockBorder, Fg(15)),
        (ThemeToken.MarkdownQuote, Fg(7)),
        (ThemeToken.MarkdownQuoteBorder, Fg(15)),
        (ThemeToken.MarkdownRule, Fg(15)),
        (ThemeToken.MarkdownListBullet, Fg(11, TextDecorations.Bold)),
        (ThemeToken.ScrollbarTrack, Fg(15)),
        (ThemeToken.ScrollbarThumb, new StylePatch(Foreground: C(15), Background: C(0))));
}
