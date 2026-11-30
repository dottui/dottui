# Styling and text

dotTUI separates *what* a piece of text looks like from *how much room it takes up*. The first is `Color`/`Style` - plain data describing colours and decorations. The second is grapheme-cluster width - how many terminal columns a run of text actually occupies once combining marks, wide East Asian characters and emoji are accounted for. Both are defined once, in `CorePrimitives.cs`, and used identically by immediate-mode drawing, retained-mode controls and the text editor.

## Colour

```csharp
public enum ColorKind { Default, Indexed, Rgb }
public readonly record struct Color
{
    public ColorKind Kind { get; }
    public byte R { get; }
    public byte G { get; }
    public byte B { get; }
    public byte Index { get; }
    public static Color Default => new(ColorKind.Default, 0, 0, 0, 0);
    public static Color Indexed(byte index) => new(ColorKind.Indexed, 0, 0, 0, index);
    public static Color Rgb(byte r, byte g, byte b) => new(ColorKind.Rgb, r, g, b, 0);
}
```

`Color`'s constructor is private; you always go through a factory. The three base ones:

- `Color.Default` - the terminal's own default foreground/background, whatever the user has configured. No colour escape is emitted for it.
- `Color.Indexed(byte)` - one of the 256 ANSI palette entries.
- `Color.Rgb(byte, byte, byte)` - a 24-bit truecolor value.

The renderer's internal ANSI encoder first reduces every colour to the session's colour depth with `ColorQuantizer` (see [Colour depth](terminal-sessions.md#colour-depth)), then maps it onto SGR parameters: at full depth `Indexed` becomes `38;5;<index>`/`48;5;<index>` and `Rgb` becomes `38;2;<r>;<g>;<b>`/`48;2;<r>;<g>;<b>`, in 16-colour mode the palette entries use the `30-37`/`90-97` and `40-47`/`100-107` forms, and `Default` contributes no colour code at all - it's not "reset to black", it's "say nothing".

### Colour spaces

`Color` converts to and from the perceptual spaces pi's themes are written in. They are Bjorn Ottosson's, ported from pi's `oklab.ts` (MIT licence, notice in `ColorSpaces.cs`):

```csharp
public readonly record struct Oklab(double L, double A, double B);
public readonly record struct Oklch(double L, double C, double H);   // H in degrees, 0-360
public readonly record struct Okhsl(double H, double S, double L);   // S and L 0-1, relative to the sRGB gamut

// on Color
public Oklab ToOklab();   public static Color FromOklab(Oklab lab);
public Oklch ToOklch();   public static Color FromOklch(Oklch color);
public Okhsl ToOkhsl();   public static Color FromOkhsl(Okhsl color);
```

- **OKLCH** is lightness, chroma and hue. Equal lightness looks equally light across hues, which is what makes it good for deriving a palette. `FromOklch` *gamut-maps*: a colour outside sRGB keeps its lightness and hue and loses chroma by bisection until it fits, so `new Oklch(1, 0.3, 150)` is white and `new Oklch(0, 0.3, 150)` is black rather than a clipped, hue-shifted colour.
- **OKHSL** is hue, saturation and lightness where saturation is *relative to the gamut* at that hue and lightness, so every value is in range and `S = 1` is "as colourful as sRGB allows here". Lightness is OKHSL's own curve (it differs from `Oklab.L`). Greys have hue 0 and saturation 0.
- Out-of-range input throws `ArgumentOutOfRangeException`: `Oklch.L` and `Okhsl.S`/`L` must be 0-1, `Oklch.C` must not be negative, and every component must be finite. Hues wrap, so 400 and -320 are 40.
- Results are rounded to 8 bits, so a round trip through OKHSL can land one step away (`#0033cc` comes back as `#0134cb`, in pi too); Oklab and OKLCH round trips are exact.
- `Default` and `Indexed` colours have no RGB value (the terminal decides what they look like), so converting one throws `InvalidOperationException`. Use a `Color.Rgb` colour, or the terminal's reported `TerminalCapabilities.DefaultForeground` and `Palette`.

### Parsing colours

`Color.Parse` reads a colour written in code or in another tool's theme file, with pi's grammar:

```csharp
public static Color Parse(string text);                      // throws FormatException
public static bool TryParse(string? text, out Color color);

Color.Parse("#4f8eb3");                 // Rgb
Color.Parse("#abc");                    // #aabbcc
Color.Parse("oklch(62% 0.1 200)");      // lightness, chroma, hue in degrees; lightness may be 0.62 or 62%
Color.Parse("okhsl(250deg 60% 55%)");   // hue, saturation, lightness; each of the last two as a fraction or a percentage
Color.Parse("9");                       // Indexed(9)
Color.Parse("default");                 // Color.Default
```

Function names and `default` are case-insensitive, the numbers may carry a sign and an exponent, and whitespace around the arguments is free but required between them. Surrounding whitespace and named colours (`red`) are rejected. `oklch()` and `okhsl()` come back as `Rgb` colours, gamut-mapped exactly as `FromOklch` and `FromOkhsl` do, because `Color` has no OKLCH kind. A component out of range fails with the component named (`okhsl(250 160% 55%)` throws `FormatException: s must be between 0 and 1: 1.6`), and `TryParse` returns false. This is a grammar for code; the colour values `Theme.LoadJson` accepts are still the ones listed in [Themes](themes.md).

### Mixing and contrast

```csharp
public enum ColorSpace { Srgb, Oklch }
public static Color Mix(Color a, Color b, double t, ColorSpace space = ColorSpace.Oklch);
public double RelativeLuminance();
public static double ContrastRatio(Color a, Color b);

var hover = Color.Mix(background, accent, 0.15);                       // a tint that keeps the accent's hue
var readable = Color.ContrastRatio(text, background) >= 4.5;           // WCAG AA body text
```

`Mix` blends `a` into `b` as `t` goes from 0 to 1 (outside 0-1 throws `ArgumentOutOfRangeException`). In `Oklch` (the default) lightness, chroma and hue are interpolated, the hue along the shorter arc, so red to blue passes through purple and a mix with a grey does not swing round the hue wheel; the result is gamut-mapped. `Srgb` interpolates the channels directly, which is what a CSS `color-mix(in srgb)` does and is darker and muddier across hues. The result is an `Rgb` colour with channels rounded half-up.

`RelativeLuminance` is the WCAG 2 value (0 black, 1 white) and `ContrastRatio` the WCAG 2 ratio, 1 to 21 whichever way round the colours are given; 4.5 is the AA threshold for body text. `#777777` on white is 4.48 and fails, `#767676` is 4.54 and passes. As with the colour spaces, a `Default` or `Indexed` colour throws `InvalidOperationException`: resolve it to RGB first, for example from `TerminalCapabilities.DefaultBackground`.

## Style and StylePatch

```csharp
[Flags] public enum TextDecorations { None = 0, Bold = 1, Dim = 2, Italic = 4, Underline = 8, Reverse = 16, Hidden = 32, Strike = 64, Overline = 128 }
public enum UnderlineStyle { Single, Double, Curly, Dotted, Dashed }
public readonly record struct Style(Color Foreground, Color Background, TextDecorations Decorations = TextDecorations.None, UnderlineStyle Underline = UnderlineStyle.Single, string? Link = null)
{
    public static Style Default => new(Color.Default, Color.Default);
    public bool Bold => Decorations.HasFlag(TextDecorations.Bold);
    public Style WithForeground(Color value) => this with { Foreground = value };
    public Style WithBackground(Color value) => this with { Background = value };
}
```

`Style` combines a foreground and background `Color`, a `[Flags]` set of `TextDecorations` (bold, dim, italic, underline, reverse, hidden, strike, overline - combine with `|`), an `UnderlineStyle`, and an optional hyperlink target. `Style.Default` is both colours set to `Color.Default` with no decorations. `Bold` is a convenience read of the `Bold` flag; there's no equivalent shortcut for the other decorations, so check `Decorations.HasFlag(TextDecorations.Italic)` and so on directly. `WithForeground`/`WithBackground` are non-destructive `with`-expression wrappers for the two most commonly overridden fields.

`UnderlineStyle` only has an observable effect when `Decorations` includes `TextDecorations.Underline` - the encoder only reads it inside that branch:

```csharp
if (style.Decorations.HasFlag(TextDecorations.Underline))
    codes.Add("4:" + style.Underline switch { UnderlineStyle.Double => "2", UnderlineStyle.Curly => "3", UnderlineStyle.Dotted => "4", UnderlineStyle.Dashed => "5", _ => "1" });
```

`Link`, when non-null, is wrapped in an OSC 8 hyperlink escape (`\x1b]8;;<url>\x1b\\ ... \x1b]8;;\x1b\\`) around the styled run.

Because `Style` itself has no "leave this alone" state - every field is a concrete value - theming and overlay logic (a selection highlight, a disabled row, a hover state) needs a separate type that can express "don't touch this" as well as "clear it back out". That's `StylePatch`:

```csharp
public readonly record struct StylePatch(Color? Foreground = null, Color? Background = null, TextDecorations? Decorations = null, UnderlineStyle? Underline = null, string? Link = null, bool ClearLink = false)
{
    public Style Apply(Style source)
    {
        var result = source;
        if (Foreground.HasValue) result = result with { Foreground = Foreground.Value };
        if (Background.HasValue) result = result with { Background = Background.Value };
        if (Decorations.HasValue) result = result with { Decorations = Decorations.Value };
        if (Underline.HasValue) result = result with { Underline = Underline.Value };
        if (ClearLink) result = result with { Link = null };
        else if (Link is not null) result = result with { Link = Link };
        return result;
    }
}
```

Every field is nullable, so a field left `null` passes the source style's value through unchanged. `Link` needs its own tri-state: `null` already means "leave the existing link alone", so removing a link outright needs the explicit `ClearLink: true` rather than overloading `null` to mean two different things. `Decorations`, when set, replaces the whole flags value - it is not OR'd with whatever the source already had, so a patch that sets only `Dim` will also switch off any `Bold`/`Italic`/... the source style was carrying.

## TextRun and StyledText

```csharp
public readonly record struct TextRun(string Text, Style Style)
{
    public TextRun(string text) : this(text, Style.Default) { }
}
public sealed partial class StyledText : IReadOnlyList<TextRun>
{
    public StyledText(IEnumerable<TextRun> runs) => _runs = runs?.ToArray() ?? throw new ArgumentNullException(nameof(runs));
    public StyledText(string text, Style style = default) : this([new TextRun(text ?? throw new ArgumentNullException(nameof(text)), style == default ? Style.Default : style)]) { }
    public int Count => _runs.Length;
    public TextRun this[int index] => _runs[index];
    public override string ToString() => string.Concat(_runs.Select(r => r.Text));
}
```

A `TextRun` is a string paired with the `Style` it should be drawn in. `StyledText` is an immutable, ordered list of runs - either built from an explicit `IEnumerable<TextRun>`, or, for the common single-style case, from a plain `(string, Style)` pair via the shorthand constructor. `ToString()` concatenates the raw text of every run, discarding style - useful for logging or a plain-text fallback, not for rendering.

The [`Paragraph`](../widgets/immediate-widgets.md) widget is the main consumer. Each run starts on a new row; a run wider than the area wraps according to `Paragraph.WrapMode` (`TextWrap.Word` by default) and each resulting line is placed according to `Paragraph.Alignment`, stopping at the bottom edge of the area:

```csharp
foreach (var run in Content)
    foreach (var line in new TextLayout(run.Text).Wrap(area.Width, WrapMode))
        buffer.PutText(new Point(area.X + offset, y++), line, run.Style);   // offset from Alignment; stops at area.Bottom
```

So a `StyledText` with three runs is a block of at least three lines, each run uniformly styled, not three inline spans sharing one line (to keep several styles on one wrapped line, use `StyledText.Wrap` below). At the other extreme, a single-glyph `StyledText` is how the block-character image fallback presenter styles one cell at a time: `new StyledText(glyph, style)` (`DotTui.Graphics/Presenters/BlocksPresenter.cs`).

## Measuring text: width and grapheme clusters

The unit dotTUI measures, wraps and edits by is the **extended grapheme cluster** - a user-perceived character, which may be several UTF-16 `char`s (a base letter plus combining marks, or a multi-codepoint emoji sequence joined with ZWJ) - never a bare `char` or Unicode scalar. `TextWidthOptions` controls the ambiguous cases:

```csharp
public readonly record struct TextWidthOptions
{
    public bool AmbiguousAsWide { get; init; } = false;
    public bool EmojiAsWide { get; init; } = true;
    public int TabWidth { get; init; } = 4;
    public static TextWidthOptions Default { get; } = new();
}
```

The doc comment on `Default` calls out a real gotcha: a struct's property initialisers only apply when its constructor actually runs. `default(TextWidthOptions)` skips the constructor entirely and zero-initialises every field, which would silently mean `TabWidth = 0`. Always go through `TextWidthOptions.Default`, never `default(TextWidthOptions)`, when you want the intended defaults.

`ITextWidthProvider` is the single-method seam every width-aware consumer goes through:

```csharp
public interface ITextWidthProvider { int GetWidth(ReadOnlySpan<char> grapheme); }
```

`DefaultTextWidthProvider` is the built-in implementation:

```csharp
public sealed class DefaultTextWidthProvider : ITextWidthProvider
{
    public TextWidthOptions Options { get; }
    public DefaultTextWidthProvider(TextWidthOptions? options = null) => Options = options ?? TextWidthOptions.Default;
    public int GetWidth(ReadOnlySpan<char> grapheme)
    {
        if (grapheme.IsEmpty) return 0;
        var width = 0; var hasEmoji = false;
        foreach (var rune in grapheme.EnumerateRunes())
        {
            var v = rune.Value;
            var breakCategory = Unicode.UnicodeTables.ClassifyGraphemeBreak(v);
            if (breakCategory is Unicode.GraphemeBreakCategory.Extend or Unicode.GraphemeBreakCategory.ZWJ) continue;
            if (Unicode.UnicodeTables.IsExtendedPictographic(v)) hasEmoji = true;
            var w = Unicode.UnicodeTables.ClassifyWidth(v) switch
            {
                Unicode.EastAsianWidthCategory.Wide => 2,
                Unicode.EastAsianWidthCategory.Ambiguous => Options.AmbiguousAsWide ? 2 : 1,
                _ => 1,
            };
            width = Math.Max(width, w);
        }
        return Options.EmojiAsWide && hasEmoji ? 2 : width;
    }
}
```

It's called with one already-segmented grapheme cluster at a time (never a whole string): combining/ZWJ scalars inside the cluster contribute nothing to width, an emoji-presentation scalar anywhere in the cluster flags the whole cluster as emoji, and East Asian Width classification picks 1 or 2 columns per remaining scalar (ambiguous-width scalars follow `AmbiguousAsWide`), taking the maximum across the cluster and finally forcing width 2 if `EmojiAsWide` and the cluster was flagged emoji.

The place this actually runs is `CellBuffer.PutText`:

```csharp
public void PutText(Point origin, scoped ReadOnlySpan<char> text, Style style = default, ITextWidthProvider? widths = null)
{
    widths ??= new DefaultTextWidthProvider(); var x = origin.X; var y = origin.Y;
    foreach (var cluster in GraphemeSegmenter.Segment(text))
    {
        if (cluster == "\n") { y++; x = origin.X; continue; }
        if (cluster == "\r") continue;
        if (cluster == "\t") { x += 4 - Math.Abs(x % 4); continue; }
        var w = widths.GetWidth(cluster.AsSpan()); if (w == 0) { if (x > origin.X && InClip(x - 1, y)) { var prior = _cells[y * _width + x - 1]; _cells[y * _width + x - 1] = prior with { Glyph = prior.Glyph.TrimEnd() + cluster }; } continue; }
        if (x < 0) { x += w; continue; }
        if (x >= _width) { x += w; continue; }
        SetCell(x, y, new Cell(cluster, w, style == default ? _baseStyle : style)); x += w;
    }
}
```

It segments the text into grapheme clusters, handles `\n`/`\r`/tab-stop structurally, folds a genuinely zero-width cluster (an unattached combining mark) onto the previous cell's glyph rather than giving it a cell of its own, and otherwise writes one `Cell` per cluster whose `Width` is whatever `ITextWidthProvider` returned - 1 or 2, driving how many buffer columns a wide glyph's continuation cell occupies (see [the rendering model](rendering-model.md)). The same segment-then-measure pipeline also backs `TextLayout.Measure`/`Wrap` (word/grapheme wrapping, used by the [layout](layout.md) and [text editing](../text/text-editing.md) chapters) - one width policy, applied identically everywhere text is drawn, laid out or edited. A buffer reached through `Frame.Clipped` (see [Clipping](rendering-model.md#clipping-frameclipped-and-controlrenderchildren)) drops every write outside its clip, `PutText` and `PutTextLine` included.

For drawing into a widget rectangle rather than merely clipping to the backing buffer, use the
bounded line writer:

```csharp
public void PutTextLine(
    Rect area,
    scoped ReadOnlySpan<char> text,
    Style style = default,
    ITextWidthProvider? widths = null,
    int horizontalOffset = 0);
```

It draws only the first logical line at `area.Y`, clips whole graphemes to both `area` and buffer
bounds, and interprets `horizontalOffset` in display cells. Tabs advance to four-column stops from
the line's logical origin. A grapheme cut by either horizontal edge is omitted rather than split.

A worked example: under `TextWidthOptions.Default`, the string `"A界e\u0301👩‍💻"` measures 6 columns - `A` (narrow, 1) + `界` (East Asian wide, 2) + `e` with a combining acute accent (base scalar 1, the accent's `Extend` scalar contributes 0, still one grapheme cluster) + `👩‍💻` (a woman-technologist ZWJ emoji sequence, recognised as emoji-presentation, 2) = 6.

## Laying out styled text

`StyledText` carries its own layout members, so a component that renders `IReadOnlyList<StyledText>` per width (a transcript, a list row, a status line) never has to flatten text to a string and lose its styles:

```csharp
namespace DotTui;
public sealed partial class StyledText
{
    public int DisplayWidth(TextWidthOptions? options = null);
    public IReadOnlyList<StyledText> Wrap(int width, TextWrap mode = TextWrap.Word, TextWidthOptions? options = null);
    public StyledText Truncate(int width, string ellipsis = "...", Style? ellipsisStyle = null, TextWidthOptions? options = null);
    public StyledText SliceColumns(int start, int width, bool strict = true, TextWidthOptions? options = null);
    public StyledText PadRight(int width, Style fill, TextWidthOptions? options = null);
    public StyledText WithBaseStyle(StylePatch patch);
    public static StyledText Concat(params ReadOnlySpan<StyledText> parts);
}
```

Every member is immutable: it returns a new `StyledText` (or the same instance when there is nothing to change) and keeps each character's `Style`, including its `Link`, attached to that character. Adjacent runs with equal styles are merged in the results.

**Widths.** All measuring goes through the same `DefaultTextWidthProvider` as `CellBuffer.PutText` and `TextLayout`, so a width computed here matches what is drawn. Two details differ from those on purpose. A tab counts as exactly `TextWidthOptions.TabWidth` columns wherever it sits (pi counts it as 3, dotTUI's default stays 4), rather than advancing to the next tab stop, so a width never depends on where the text starts; tabs stay in the text and are not expanded. Control characters, including line breaks, take no columns. `DisplayWidth` is the width of the widest line when the text contains line breaks.

**`Wrap`** is a style-preserving port of pi's `wrapTextWithAnsi`, and unlike `TextLayout.Wrap` it does not collapse spaces:

- `TextWrap.Word` breaks at the last space that fits, keeps the indentation at the start of a source line, and drops the whitespace at a break, so a continuation line never starts with spaces. A word wider than the line is split at grapheme boundaries. Han, Hiragana, Katakana, Hangul and Bopomofo characters each count as a break opportunity, so CJK text wraps after any character.
- `TextWrap.Grapheme` breaks at any grapheme boundary and keeps every character, spaces included.
- `TextWrap.None` returns the text unchanged as the only line. A width of 0 returns no lines and a negative width throws.
- `\n`, `\r\n` and `\r` end a source line; each source line wraps on its own, an empty one yields an empty `StyledText`, and a source line that already fits is returned as it is (trailing spaces included).
- A grapheme cluster is never split. One wider than `width` stands alone on its line and overflows it rather than being cut or dropped.
- The style and hyperlink of the text at a break continue on the next line, because they belong to the characters, not to the line.

**`Truncate`** returns the text itself when it fits, otherwise the longest contiguous prefix that leaves room for `ellipsis`, then the ellipsis in `ellipsisStyle` (`Style.Default` when null, so it never inherits the colour or link of the text it replaces). An ellipsis as wide as the limit or wider replaces the whole text, clipped at a grapheme boundary. The text is treated as one line.

**`SliceColumns`** extracts display columns `[start, start + width)`. With `strict: true` (the default) a wide character that straddles either edge is dropped, so the slice can be narrower than `width`; with `strict: false` the visible half of it becomes a space in that character's style, so the slice is exactly `width` columns whenever the text reaches that far. Kept characters keep their own styles: nothing before `start` leaks into the slice.

**`PadRight`** appends spaces in `fill` up to a width, `WithBaseStyle` layers a `StylePatch` underneath every run (a run's own non-default colours, decorations and link win), and `Concat` joins parts.

```csharp
var link = new Style(Color.Default, Color.Default, TextDecorations.Underline, Link: "https://example.com");
var message = new StyledText([new TextRun("see ", Style.Default), new TextRun("https://example.com/a/long/path", link)]);

foreach (var line in message.Wrap(24))
    paragraphs.Add(line.PadRight(24, Style.Default));   // every continuation line is still underlined and linked
```

To assemble styled text piece by piece, use `StyledTextBuilder`:

```csharp
public sealed class StyledTextBuilder
{
    public StyledTextBuilder Append(string text, Style style = default);
    public StyledTextBuilder Append(StyledText text);
    public StyledText Build();
}
```

Appends return the builder, empty text is ignored, and neighbouring runs with equal styles (the `Link` included) are merged. `Build()` returns a snapshot, so the builder can keep growing afterwards.

## Parsing ANSI text

Tool output, logs and pi-style strings arrive with escape sequences embedded. `AnsiText` turns them into runs, or removes them:

```csharp
public static class AnsiText
{
    public static StyledText Parse(string text, Style baseStyle = default);
    public static IReadOnlyList<StyledText> ParseLines(string text, Style baseStyle = default);
    public static string Strip(string text);
}
```

`Parse` applies SGR and OSC 8 and drops the rest. `baseStyle` is the style the text starts in and the one `SGR 0` returns to; `39` and `49` return the foreground and background to the base's.

| Sequence | Result |
|---|---|
| `1`, `2`, `3`, `4`, `7`, `8`, `9`, `53` | bold, dim, italic, underline, reverse, hidden, strike, overline |
| `21`, `4:3` (`4:0` to `4:5`) | double underline, curly underline (and the other `UnderlineStyle`s) |
| `22`, `23`, `24`, `27`, `28`, `29`, `55` | clear the matching attributes (`22` clears bold and dim) |
| `30`-`37`, `90`-`97`, `40`-`47`, `100`-`107` | foreground and background palette colours 0-15 |
| `38;5;n`, `48;5;n`, `38;2;r;g;b`, `48;2;r;g;b` (also with colons) | palette 0-255 and true colour |
| `58;...` | read and ignored, since `Style` has no underline colour |
| `5`, `6`, `25` and unknown codes | ignored, since `Style` has no blink |
| `OSC 8 ; params ; url` with BEL or `ESC \` | sets `Style.Link`; an empty url closes it; the params are dropped |

A hyperlink is independent of SGR, so `SGR 0` does not close it. Any other well-formed sequence (cursor movement, erase, titles, OSC 133 prompt marks, DCS, APC, PM, SOS, two-character escapes) is removed. A sequence that is not complete (an unterminated CSI or OSC, a lone `ESC`, an `ESC` inside a string) is malformed: `Parse` keeps it as text but shows the escape character as `␛` (U+241B), so text parsed from an untrusted source can never put a live escape on the terminal it is drawn to.

`Parse` keeps line breaks inside the text. `ParseLines` splits at `\n`, `\r\n` and `\r`, and the style and link in force at the end of one line start the next, so a coloured block of output stays coloured line by line. `Strip` returns the visible text only: it removes the same well-formed sequences, leaves malformed ones exactly as they were, and returns its argument unchanged when it has no `ESC`.

```csharp
var output = await process.StandardOutput.ReadToEndAsync();   // "\x1b[31merror:\x1b[0m something broke\n..."
var lines = AnsiText.ParseLines(output);
foreach (var wrapped in lines.SelectMany(line => line.Wrap(width)))
    transcript.Add(wrapped);                                // styles and links survive the wrap
```

## Fuzzy matching

`Fuzzy` scores text against a query the way pi's `fuzzyMatch` and `fuzzyFilter` do, so lists order the same way:

```csharp
public readonly record struct FuzzyResult(bool IsMatch, double Score);
public static class Fuzzy
{
    public static FuzzyResult Match(string query, string text);
    public static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> items, string query, Func<T, string> text);
}
```

A text matches when every query character appears in it in order, case-insensitively; a lower score is a better match, and runs, word starts and early matches are rewarded. `Filter` splits the query at whitespace and `/`, requires every token to match, and returns the matching items best first, keeping the input order on ties. `CommandPalette`, `ComboBox<T>`, `SelectList<T>` (with `FilterMode.Fuzzy`) and `SettingsList` all rank with it. The scoring rules and examples are in [Lists and completion](../widgets/lists-and-completion.md#fuzzy-matching).

## Why the Unicode tables are pinned, not OS-provided

Every classification above - grapheme-break category, Indic conjunct break, East Asian width, emoji-presentation - comes from tables dotTUI ships itself, never from the host operating system's Unicode support (ICU on Linux/macOS, whatever `System.Globalization`/`StringInfo` resolves to on a given machine):

```csharp
// Unicode/UnicodeTables.cs
/// <summary>Binary-search readers over the pinned Unicode 17.0.0 range tables generated by
/// tools/DotTui.UnicodeGen and embedded from data/unicode/17.0.0/*.dat. This is the framework's sole
/// source of grapheme-break/width/emoji conformance: never OS ICU/StringInfo, so behavior does not shift
/// with the host's Unicode version.</summary>
internal static class UnicodeTables
```

`data/unicode/17.0.0/` vendors the official Unicode Character Database files this table set is generated from (`GraphemeBreakProperty.txt`, `EastAsianWidth.txt`, `emoji-data.txt`, `DerivedCoreProperties.txt` for `Indic_Conjunct_Break`, and `DerivedBidiClass.txt`, `BidiMirroring.txt` and `BidiBrackets.txt` for the bidirectional algorithm), together with the conformance test files (`GraphemeBreakTest.txt`, `BidiTest.txt`, `BidiCharacterTest.txt`), alongside `provenance.txt` and a SHA-256 `manifest.json` recording exactly what was pulled in. `tools/DotTui.UnicodeGen` compiles those into seven compact binary tables - `GraphemeBreakProperty.dat`, `EastAsianWidth.dat`, `ExtendedPictographic.dat`, `IndicConjunctBreak.dat`, `BidiClass.dat`, `BidiMirroring.dat` and `BidiBrackets.dat` - embedded as manifest resources in the `DotTui` assembly. At runtime, `UnicodeTables` loads each `.dat` once and answers `ClassifyGraphemeBreak`/`ClassifyWidth`/`IsExtendedPictographic` (and the Indic and bidi lookups) with a binary search over sorted `(Start, End, Code)` ranges:

```csharp
private static byte Lookup((uint Start, uint End, byte Code)[] table, int codepoint)
{
    if (codepoint < 0) return 0;
    var cp = (uint)codepoint;
    var lo = 0; var hi = table.Length - 1;
    while (lo <= hi)
    {
        var mid = (lo + hi) / 2;
        var (start, end, code) = table[mid];
        if (cp < start) hi = mid - 1;
        else if (cp > end) lo = mid + 1;
        else return code;
    }
    return 0;
}
```

No OS Unicode library is consulted anywhere in this path. That's the correctness guarantee: ICU (or its .NET-runtime equivalent) is versioned by the operating system and .NET installation, not by dotTUI - it genuinely differs between a glibc and a musl container, between one OS release and the next, or after an unattended OS update, even when the dotTUI binary itself hasn't changed. If grapheme-cluster boundaries or East Asian width classification were delegated to that layer, the same input text could segment or measure differently on two machines running an identical build of an application - silently changing word wrapping, cursor/backspace granularity, or a rendered frame's exact byte diff, purely because of which host it ran on. Pinning Unicode 17.0.0 as embedded, checked-in data makes the answer a property of the dotTUI assembly itself: reproducible across every supported OS/architecture/runtime combination, and stable over time. The BCL's `Rune` enumeration is still used to decode UTF-16 into scalar values - that part really is just decoding - but which grapheme-break class a scalar belongs to, and how many columns it renders as, is always dotTUI's own pinned answer.

`GraphemeBreaker.Segment`/`IsBoundary` implement UAX #29's default grapheme-cluster-boundary rules (GB1-GB13, GB999) entirely off these tables, including GB9c, Unicode 15's `Indic_Conjunct_Break` rule for Brahmic conjuncts, and are checked against the vendored `GraphemeBreakTest.txt`. The internal `GraphemeSegmenter` (in `CorePrimitives.cs`) is the one call site every consumer - `CellBuffer.PutText`, `TextLayout.Measure`/`Wrap` - goes through, so cluster boundaries can't drift between rendering, layout and editing.

## Putting it together

```csharp
var accent = new Style(Color.Rgb(80, 200, 120), Color.Default, TextDecorations.Bold);
var warning = new Style(
    Color.Rgb(230, 160, 40),
    Color.Default,
    TextDecorations.Bold | TextDecorations.Underline,
    UnderlineStyle.Curly);

var banner = new StyledText([
    new TextRun("Build succeeded", accent),
    new TextRun("3 warnings - see log for details", warning),
]);

frame.Render(new Paragraph(banner), area);
```

This renders two lines: a bold green "Build succeeded", then an amber line that is both bold and underlined with a curly underline. Layering a `StylePatch` on top - say, to grey a row out once it's no longer active - only needs to state what changes:

```csharp
var disabledOverlay = new StylePatch(Decorations: TextDecorations.Dim, ClearLink: true);
var disabledAccent = disabledOverlay.Apply(accent);
// disabledAccent: Foreground/Background/Underline unchanged from `accent`,
// Decorations replaced outright with Dim (Bold is gone, not OR'd in), Link cleared.
```

See [Immediate-mode widgets](../widgets/immediate-widgets.md) for the full catalog of `IWidget`s that consume `Style`/`StyledText`, and [Retained-mode controls](../widgets/retained-controls.md) for how the same types flow through the `Control` tree.

## Theme tokens for text on fills

When text sits on a filled background, resolve a foreground-only "on" token from the `Theme` rather than hard-coding a colour: `ThemeToken.OnAccent` for text on an accent fill, `ThemeToken.OnStatus` for text on an error, warning, success or info fill, and `ThemeToken.OnSelectionInactive` for text on an inactive selection. See [Themes](themes.md) for the built-in values: they read on any 16-colour palette, and the dotTUI JSON theme files set exact values.
