# Themes

A `Theme` maps semantic tokens to style patches, so a control asks for "selection" or "error" instead of hard-coding a decoration or a colour.

```csharp
public readonly record struct ThemeToken(string Name)    // lower camel case, e.g. "textMuted"
{
    // 46 well-known tokens as static properties:
    //   Text, TextMuted, Accent, Border, BorderFocused, Title, Selection, SelectionInactive, Focus, Disabled,
    //   Link, Error, Warning, Success, Info, Overlay, SurfaceRaised, OnAccent, OnStatus, OnSelectionInactive,
    //   SearchMatch, SearchMatchActive,
    //   Syntax* (Comment, Keyword, String, Number, Constant, Type, Function, Variable, Operator, Punctuation, Tag, Attribute),
    //   Markdown* (Heading, Link, LinkUrl, Code, CodeBlock, CodeBlockBorder, Quote, QuoteBorder, Rule, ListBullet),
    //   ScrollbarTrack, ScrollbarThumb
}
public enum ThemeKind { Dark, Light, HighContrast }
public sealed partial class Theme
{
    public Theme(string name, ThemeKind kind, IEnumerable<KeyValuePair<ThemeToken, StylePatch>> tokens);
    public string Name { get; }
    public ThemeKind Kind { get; }
    public IReadOnlyDictionary<ThemeToken, StylePatch> Tokens { get; }
    public Style Resolve(ThemeToken token, Style baseStyle = default);
    public StylePatch GetPatch(ThemeToken token);
    public static Theme Dark { get; }
    public static Theme Light { get; }
    public static Theme HighContrast { get; }
    public static Theme LoadJson(ReadOnlySpan<byte> utf8);
    public static Theme LoadJsonFile(string path);
}
```

`Resolve` layers a token over the theme's `Text` patch, so a theme's text colours and background carry through every token. A token the theme does not define resolves to `Text` alone; a theme with no `Text` returns `baseStyle`.

## Built-in themes

`Theme.Dark`, `Theme.Light` and `Theme.HighContrast` use ANSI palette colours 0-15 for every role except `SurfaceRaised` and the Markdown code backgrounds that repeat it, which use the 256-colour grey ramp (236 dark, 253 light, 0 high contrast). They otherwise follow the user's terminal palette and survive 16-colour output. Dark and Light keep the decoration semantics controls always had (selection and focus are reverse video, titles are bold) and add accent, border and muted colours. High contrast is white on black with a yellow selection, underline-plus-bold focus, and no dim text anywhere.

## Choosing a theme

```csharp
var app = new Application(new ApplicationOptions { Theme = Theme.Light });   // explicit
app.SetTheme(Theme.HighContrast);                                            // change at run time
app.SetTheme(null);                                                          // back to Auto
```

`ApplicationOptions.Theme` of `null` is Auto: `Theme.Light` when the terminal reports a light background (`TerminalCapabilities.Scheme`), otherwise `Theme.Dark`. The application re-resolves Auto whenever capabilities change, so a terminal that reports its colour scheme switches themes live. An explicit theme always wins over terminal hints. `Application.Theme` returns the theme in force.

An immediate-mode program has no `Application` to choose for it. Pick one from the session's capabilities and resolve tokens from it, as the [counter dashboard](../getting-started/immediate-mode.md#styling) does:

```csharp
var theme = session.Capabilities.Scheme == ColorScheme.Light ? Theme.Light : Theme.Dark;
var accent = theme.Resolve(ThemeToken.Accent);
```

The answer can arrive after open; a `CapabilitiesChangedEvent` from `ReadEventAsync` is the cue to resolve again.

## Loading a theme from JSON

`Theme.LoadJson(ReadOnlySpan<byte> utf8)` and `Theme.LoadJsonFile(path)` read a token file. It is a data format: there is no stylesheet syntax, selector matching or runtime compiler, and loading uses `Utf8JsonReader` (no reflection, AOT-safe).

```json
{
  "name": "Solarized dark",
  "kind": "dark",
  "base": "dark",
  "tokens": {
    "text": { "fg": "#93a1a1", "bg": "#002b36" },
    "accent": { "fg": 33, "bold": true, "underline": "curly" },
    "error": { "fg": "brightRed", "reverse": true }
  }
}
```

- `name` is required. `kind` and `base` take `dark`, `light` or `highContrast`.
- A colour is `"#rrggbb"`, `"default"`, an integer 0-255, or an ANSI name: `black red green yellow blue magenta cyan white` and the `bright` variants (`brightRed`).
- A token entry may set `fg`, `bg`, `bold`, `dim`, `italic`, `reverse`, `strike` and `underline` (`none single double curly dotted dashed`).
- Tokens start from `base` (default: the built-in matching `kind`; `kind` defaults to the base's kind, else `dark`). A token in the file replaces the base's entry. Unknown token names are accepted as custom tokens, resolved with `new ThemeToken("name")`.
- A malformed file throws `ThemeFormatException` with `Code` (`unknown-property`, `invalid-color`, `invalid-kind`, `invalid-json`) and the 1-based `LineNumber`.

The Gallery's Themes page loads `samples/DotTui.Gallery/themes/solarized-dark.json` this way.

The colour values above are the whole grammar of a theme file: `oklch(...)`, `okhsl(...)` and `#rgb` are not accepted there. `Color.Parse` reads those forms (see [Styling and text](styling-and-text.md#parsing-colours)) and is for code that builds a `Theme` or a `Style` itself, for example to derive an accent and its hover tint from the colours the terminal reports in `TerminalCapabilities.DefaultBackground` and `TerminalCapabilities.Palette` (see [Terminal sessions](terminal-sessions.md#palette-query)) with `Color.Mix` and `Color.ContrastRatio`.

## Syntax tokens

Highlighted source asks for twelve tokens: `SyntaxComment`, `SyntaxKeyword`, `SyntaxString`, `SyntaxNumber`, `SyntaxConstant`, `SyntaxType`, `SyntaxFunction`, `SyntaxVariable`, `SyntaxOperator`, `SyntaxPunctuation`, `SyntaxTag` and `SyntaxAttribute` (JSON names `syntaxComment` and so on). A lexer resolves them once, so build a highlighter from the current theme; see [Themes](../text/documents-and-syntax.md#themes) in the syntax highlighting chapter.

## In controls

Inside a `Control`, `ThemeStyle(ThemeToken.Selection)` resolves a token against the mounted application's theme (`Theme.Dark` when detached) and then applies the control's own `StylePatch`, so a per-control override always wins. `ThemePatch(token)` returns the raw patch for widgets that overlay a style onto existing cells, as the text editor does for its caret.

Immediate widgets take their styles as properties instead (for example `ButtonWidget.Style`, `TextArea.CaretStyle`); the retained control that wraps them passes the themed style in.

## Text on fills: the "on" tokens

`OnAccent`, `OnStatus` and `OnSelectionInactive` set only a foreground. Use them for text drawn on top of an `Accent`, a status (`Error`, `Warning`, `Success`, `Info`) or a `SelectionInactive` fill, such as badges and toast glyphs, so the label stays readable in every theme. The built-in values are:

| Token | Dark | Light | High contrast |
| --- | --- | --- | --- |
| `onAccent` (`OnAccent`) | ANSI 0 | ANSI 0 | ANSI 0 |
| `onStatus` (`OnStatus`) | ANSI 0 | ANSI 0 | ANSI 0 |
| `onSelectionInactive` (`OnSelectionInactive`) | inherit (empty patch) | inherit (empty patch) | ANSI 0 |

The built-ins pick values that read on any 16-colour palette; the dotTUI JSON theme files (`samples/DotTui.Gallery/themes/`) set exact values. In Dark and Light, `SelectionInactive` is reverse video with no explicit background, so `OnSelectionInactive` inherits and the text renders reversed like the fill.

In a JSON theme file they are written `onAccent`, `onStatus` and `onSelectionInactive`.

## Markdown tokens

The Markdown renderer asks the theme for ten tokens, so a theme can restyle rendered Markdown without touching the rest of the UI. Each built-in theme defines them as the patch of an existing token of the same theme, so the default look follows the theme's own accent, link and border colours:

| Token | JSON name | Styles | Default (same patch as) |
| --- | --- | --- | --- |
| `MarkdownHeading` | `markdownHeading` | Headings | `Accent` |
| `MarkdownLink` | `markdownLink` | Link text | `Link` |
| `MarkdownLinkUrl` | `markdownLinkUrl` | The URL shown after link text | `TextMuted` |
| `MarkdownCode` | `markdownCode` | Inline code spans | `SurfaceRaised` |
| `MarkdownCodeBlock` | `markdownCodeBlock` | Code block bodies | `SurfaceRaised` |
| `MarkdownCodeBlockBorder` | `markdownCodeBlockBorder` | Code fence lines | `Border` |
| `MarkdownQuote` | `markdownQuote` | Block quote text | `TextMuted` |
| `MarkdownQuoteBorder` | `markdownQuoteBorder` | The bar before quoted lines | `Border` |
| `MarkdownRule` | `markdownRule` | Thematic breaks | `Border` |
| `MarkdownListBullet` | `markdownListBullet` | List bullets and numbers | `Accent` |

A theme loaded from JSON takes any token it does not list from its `base`, so a file that changes `accent` but not `markdownHeading` keeps the base theme's heading colour. The Gallery's dotTUI theme files list all ten tokens with the file's own accent, link, muted and border values.

`MarkdownStyles.FromTheme(theme)` turns these into the renderer's styles ([Rendering Markdown](../text/documents-and-syntax.md#rendering-markdown)): `Text` styles ordinary text, `Border` the table borders and `Title` the table header cells; the level 1 heading style adds bold and underline to `markdownHeading`. A renderer is built from one theme, so build a new one (or use `MarkdownContent`, which does) after `Application.SetTheme`.

## Scrollbar tokens

Scrollbars ask the theme for two tokens, drawn by `Scrollbar` and by the bar a `ScrollView` draws itself (`░` for the track, `█` for the thumb). Each built-in theme defines them as the patch of an existing token of the same theme:

| Token | JSON name | Styles | Default (same patch as) |
| --- | --- | --- | --- |
| `ScrollbarTrack` | `scrollbarTrack` | The track the thumb slides over | `Border` |
| `ScrollbarThumb` | `scrollbarThumb` | The thumb | `Text` |

The Gallery's dotTUI theme files list both with the file's own border and text values.
