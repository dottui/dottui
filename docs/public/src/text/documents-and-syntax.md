# Documents and syntax highlighting

`DotTui.Documents` adds document-processing pieces on top of the core package: a CommonMark parser
with a renderer and views for it, a catalog of hand-written lexical syntax highlighters, and a
Myers-algorithm text differ. The parser, the lexers and the differ do not depend on each other, and
none of them uses a third-party package: no Markdig, no Tree-sitter, no external diff library. The
Markdown renderer sits on top of the parser and takes any highlighter through the
`ISyntaxHighlighterProvider` contract described [below](#syntax-highlighting-eleven-lexers-one-contract).

## The CommonMark parser

```csharp
public sealed record MarkdownDocument(IReadOnlyList<MarkdownBlock> Blocks, IReadOnlyDictionary<string, LinkReference> References)
{
    public IReadOnlyList<MarkdownSourceSpan> BlockSpans { get; init; }   // parallel to Blocks
    public static MarkdownDocument Parse(string input, MarkdownParseOptions? options = null);
}

public readonly record struct MarkdownSourceSpan(int Start, int Length) { public int End { get; } }

public sealed record MarkdownParseOptions
{
    public int MaxNestingDepth { get; init; } = 256;
    public int MaxInputBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxLinkTargetBytes { get; init; } = 8 * 1024;
    public bool Gfm { get; init; } = true;
    public bool StrictStrikethrough { get; init; } = false;
    public IReadOnlyList<IMarkdownInlineExtension>? InlineExtensions { get; init; } = null;
    public IReadOnlyList<IMarkdownBlockExtension>? BlockExtensions { get; init; } = null;
}

public sealed class MarkdownLimitException(string message) : InvalidOperationException(message);
```

`MarkdownDocument.Parse` is the entry point; it runs `CommonMarkParser.Parse` (`ArgumentNullException`
for a null `input`, `MarkdownLimitException` if `input.Length` exceeds `MaxInputBytes`) and returns
an immutable tree plus the document's resolved `[label]: destination "title"` link reference
definitions, keyed by case-folded, whitespace-collapsed label per CommonMark's link-label matching
rule. `MarkdownParseOptions.Gfm` (on by default) enables the GitHub-Flavored-Markdown extensions
described below; `MaxNestingDepth` and `MaxLinkTargetBytes` are the other two documented resource
limits.

### Pipeline: block parsing, then inline parsing

`CommonMarkParser` implements the block-level grammar directly: paragraphs, ATX and setext
headings, thematic breaks, block quotes, indented and fenced code blocks, tight/loose bullet and
ordered lists, and link reference definitions - plus the GFM table and task-list extensions when
`Gfm` is set. Blocks are immutable records:

```csharp
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record MarkdownCodeBlock(string? Info, string Code, bool Fenced) : MarkdownBlock;
public sealed record MarkdownList(MarkdownListKind Kind, char Marker, int Start, bool Tight,
    IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;
public sealed record MarkdownTable(IReadOnlyList<MarkdownTableAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Header,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;
```

Each block that can contain inline content (paragraphs, headings, list items, table cells) hands
its raw text to the internal `InlineParser`, which runs the CommonMark inline algorithm in three
passes over one fixed-size token array:

1. **Tokenize left to right.** Backslash escapes and entity/numeric character references are
   resolved during this first pass, ahead of every other construct, because CommonMark gives them
   priority. Code spans, autolinks, inert raw HTML and hard/soft line breaks are recognised here
   too, alongside delimiter runs (`*`, `_`, `~~`) and bracket (`[`, `]`, `!`) tokens.
2. **Resolve links and images via a bracket stack**, deactivating earlier link openers once a link
   is created - CommonMark's "a link may not contain another link" rule.
3. **Run the delimiter-stack algorithm** over the remaining emphasis/strong/strikethrough
   delimiter runs, pairing openers and closers per the spec's flanking rules.

Matched ranges are never physically removed from the token array (doing so would invalidate every
other stored index into it); instead a doubly linked list of `next`/`prev` indices tracks which
slots are still active, and resolving a construct unlinks its interior tokens while overwriting
one stable anchor slot with the resolved `MarkdownInline` node - `MarkdownEmphasis`,
`MarkdownStrong`, `MarkdownStrikethrough`, `MarkdownLink`, `MarkdownImage`, `MarkdownAutolink`,
`MarkdownCodeSpan`, `MarkdownRawHtml`, `MarkdownLineBreak`, or plain `MarkdownText`.

The parser targets CommonMark 0.31.2 conformance against the spec's own `spec.json` fixtures. One
gap is documented rather than hidden: deep mixed-tab-indentation edge cases (each leading-whitespace
run is tab-expanded independently at the point it's examined, rather than tracked as one running
document column) plus a few HTML-block-type and lazy-continuation corner cases.

### Source spans

`MarkdownDocument.BlockSpans` has one `MarkdownSourceSpan` per top-level block, in the same order
as `Blocks`. A span is a UTF-16 range of the string given to `Parse` (CRLF and CR endings are not
rewritten): it starts at the first line of the block and ends after the block's last non-blank
character, so it excludes the blank lines and trailing whitespace between blocks. Paragraphs that
hold only link reference definitions produce no block and so no span. Blocks nested inside quotes
and lists carry no spans, and a document you build by hand has an empty `BlockSpans`. Spans are
what a streaming consumer needs to decide where a growing document can safely be re-parsed from.

### Strict strikethrough

With `Gfm` on, the default parser delimits strikethrough with any pair of `~~` inside a run. Setting
`StrictStrikethrough = true` follows pi's `marked` configuration instead: only a run of exactly two
tildes delimits (`~gone~` and `~~~gone~~~` stay literal text), the opener must be followed and the
closer preceded by non-whitespace, and `a~~b~~c` still strikes through mid-word.

### Extension hooks

`InlineExtensions` and `BlockExtensions` let an application add constructs CommonMark does not
have (LaTeX maths, for example) without forking the parser:

```csharp
public interface IMarkdownInlineExtension
{
    char Trigger { get; }
    bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, out MarkdownCustomInline? node);
}
public interface IMarkdownBlockExtension
{
    bool TryParse(ReadOnlySpan<char> s, bool atEnd, out int consumed, out MarkdownCustomBlock? node);
}
public sealed record MarkdownCustomInline(string Kind, string Raw, string Text, bool Pending) : MarkdownInline;
public sealed record MarkdownCustomBlock(string Kind, string Raw, string Text, bool Pending) : MarkdownBlock;
```

An inline extension is offered a candidate whenever the inline tokenizer reaches its `Trigger`
character in running text, before any built-in construct that starts with the same character. A
backslash-escaped trigger and the text inside code spans are never offered. `s` starts at the
trigger and runs to the end of the enclosing block's inline text; `consumed` is how much of it the
node covers. A block extension is offered every line that could start a block, before the CommonMark
block starts (so it may interrupt a paragraph); lines indented four or more columns and lines inside
fenced code or HTML blocks are not offered. At the top level `s` runs from the line's first non-blank
character to the end of the input, so a block extension can consume several lines, and any text left
on the last consumed line is parsed as a fresh line. Inside block quotes and list items the extension
sees only the rest of the current line and must consume all of it, or the candidate is ignored.
Extensions are tried in registration order; the first to accept wins and a declined candidate is
parsed as ordinary CommonMark.

`atEnd` is `true` when `s` reaches the end of the whole input, which is how an extension recognises
an unterminated construct that may still be growing while a reply streams in. It may then return a
node with `Pending = true` covering the rest of the input. For an inline candidate `atEnd` is `false`
whenever the enclosing block is followed by more source, and always `false` inside table cells. A
renderer without a custom renderer shows `Text`; `MarkdownView.PlainText` includes the `Text` of a
custom inline.

## Rendering Markdown

`MarkdownBlockRenderer` lays a Markdown document out as styled lines at a given width. The lines are
plain `StyledText` values (themed runs with their hyperlinks), so any widget, or
`Application.WriteAboveAsync`, can draw them.

```csharp
var renderer = new MarkdownBlockRenderer(
    MarkdownStyles.FromTheme(app.Theme),
    layout: null,                              // MarkdownLayout: dotTUI's default look
    code: new TextMateHighlighterProvider(registry, app.Theme),   // optional ISyntaxHighlighterProvider
    options: null);                            // MarkdownRendererOptions

IReadOnlyList<StyledText> lines = renderer.Render("# Title\n\nSome **bold** text.", width: 60);
IReadOnlyList<StyledText> same  = renderer.Render(MarkdownDocument.Parse(markdown), 60);   // no cache, no transformers
```

`Render(string, width, isStreaming)` runs the transformers, parses, lays out, and keeps the result in
an LRU cache of 64 entries keyed by (source, width, streaming), so repainting an unchanged message is
a dictionary lookup. A renderer is immutable apart from that cache: a theme change means a new
renderer. Lines are never wider than `width`, except a single character wider than the width and the
lines a custom renderer returns. Blank input gives no lines.

### Styles

`MarkdownStyles` is one `StylePatch` per element: `Text`, `Heading`, `Heading1`, `Link`, `LinkUrl`,
`Code`, `CodeBlock`, `CodeBlockBorder`, `Quote`, `QuoteBorder`, `Rule`, `ListBullet`, `Bold`,
`Italic`, `Strikethrough`, `Underline`, `TableBorder`, `TableHeader` and `TaskMarker`.
`MarkdownStyles.FromTheme(theme)` reads them from the theme (see [Themes](../concepts/themes.md) for the
Markdown tokens). Patches are laid over the text they apply to: a foreground or background replaces,
a decoration adds, so `***both***` is bold and italic. Links are drawn in `Link` plus `Underline`;
headings in `Heading` plus bold (level 1: `Heading1`, which `FromTheme` makes bold and underlined);
block quotes in `Quote` plus italic.

`BaseStyle` (an `init` property, `Style.Default` unless set) sits under paragraphs, list items and
table cells, so a muted or italic base turns a message into "thinking" text; headings, quotes and
code keep only its background. `Tag` is an application value handed to the transformers.

### Layout

`MarkdownLayout` decides the shape. The default is dotTUI's own look, close to the plain layout
`MarkdownView` always had. `MarkdownLayout.Pi` reproduces pi's.

| Property | Default | `Pi` |
|---|---|---|
| `ShowCodeFences` (a ```` ```lang ```` line before and ```` ``` ```` after each code block) | `false` | `true` |
| `CodeBlockIndent` | two spaces | two spaces |
| `HeadingPrefixFromLevel` (`#` x level before the text, from this level) | 1 | 3 |
| `Bullets` (marker by nesting depth; null keeps the source marker) | null | `["- "]` |
| `PreserveOrderedListMarkers` (keep `1)`; counts up from the start number) | `true` | `false` |
| `NestedListIndent` (0 aligns under the parent item's text) | 0 | 4 |
| `QuotePrefix` | `"│ "` | `"│ "` |
| `RuleGlyph` / `RuleMaxWidth` | `"─"` / full width | `"─"` / 80 |
| `Links` | `Osc8` | `Osc8` |
| `BlankLineAfterBlocks` (also between loose list items) | `false` | `true` |
| `PreserveSoftLineBreaks` (a newline inside a paragraph stays a line break) | `false` | `true` |
| `PreserveBackslashEscapes` | `false` | `false` |
| `TableMinColumnWidth` / `TableRowDividers` | 3 / `false` | 1 / `true` |

With `BlankLineAfterBlocks`, exactly one blank line separates blocks: after headings, paragraphs
(not before a list), code blocks, quotes, rules and tables always, and after a list or an HTML
block only when the source had a blank line there.

`LinkDisplay.Osc8` puts the destination on the link text as an OSC 8 hyperlink and prints no URL;
`LinkDisplay.UrlAfterText` prints `text (url)` and attaches nothing, leaving the URL out when the text
already is it (an autolink, or a `mailto:` address). The renderer also links bare `http://` and
`https://` URLs and email addresses (GFM extended autolinks), which `MarkdownDocument.Parse` does not:
the CommonMark corpus treats them as text.

`PreserveBackslashEscapes` only works when the renderer parses the text itself (the `string`
overload): a parsed `MarkdownDocument` no longer has the backslashes.

### Code blocks

A fence's first info word goes to the `ISyntaxHighlighterProvider` (`TextMateHighlighterProvider`
resolves ids and aliases such as `c#`, `js`, `sh`); highlight styles are laid over `CodeBlock`, and
highlighter state carries across the block's lines. An unknown language, or no provider, shows the
code in `CodeBlock`. Code lines wrap like any other line. While a reply streams, a source that ends
in the first characters of a closing fence (``` `` ``` after an unclosed ```` ``` ````) is rendered as if the
fence line were not part of the code, so the block does not grow a stray line and shrink back.

### Tables

A table is drawn as a grid with box-drawing borders (`TableBorder`), a divider under the header
(`TableHeader`, bold) and, with `MarkdownLayout.TableRowDividers`, between body rows. Columns take
their natural width while the grid fits. When it does not, each column shrinks towards its longest
word (at most 30 columns), and when even that does not fit, towards `TableMinColumnWidth` in
proportion to how wide the words are; cells wrap inside their column (long words at grapheme
boundaries, a wide character is never split) and keep their inline styles, so a wrapped link does
not leak into the border beside it. Column alignment (`:---`, `:---:`, `---:`) is honoured, wide
East Asian text keeps the borders aligned, and a row with fewer cells than the header gets blank ones.

If the width cannot give every column its minimum, no grid is drawn: the table's source lines are
shown wrapped instead, taken from the text itself when the renderer parsed it (a top-level table),
otherwise rebuilt from the cells.

### Transformers and custom nodes

```csharp
public interface IMarkdownTransformer { string Transform(string markdown, MarkdownTransformContext context); }
public readonly record struct MarkdownTransformContext(int AvailableWidth, bool IsStreaming, object? Tag);
public delegate IReadOnlyList<StyledText>? MarkdownCustomRenderer(MarkdownNode node, int width, Style baseStyle);
public sealed record MarkdownRendererOptions
{
    public IReadOnlyList<IMarkdownTransformer>? Transformers { get; init; } = null;
    public MarkdownCustomRenderer? CustomRenderer { get; init; } = null;
    public MarkdownParseOptions? Parse { get; init; } = null;
}
```

Transformers rewrite the source before it is parsed, in order, with the width and streaming state of
the render; an exception they throw propagates. `MarkdownRendererOptions.Parse` carries the parse
limits and the inline and block extensions. A node an extension produced is drawn by the
`CustomRenderer`: for a block its lines are used as they are; for an inline node its runs are spliced
into the running text (return one line). Returning null, or having no custom renderer, shows the
node's `Text` in the surrounding style. A `Pending` node (an unterminated construct at the end of a
streamed reply) is never given to the renderer: its `Raw` source is shown until the construct closes.

### Streaming: `IncrementalMarkdownParser`

```csharp
public sealed class IncrementalMarkdownParser(MarkdownParseOptions? options = null)
{
    public string Source { get; }
    public MarkdownDocument Document { get; }      // parsed on demand
    public int ReparsedFromOffset { get; }
    public void Append(ReadOnlySpan<char> chunk);
    public void Complete();                        // one full parse
}
```

A chat reply arrives a few characters at a time, and parsing all of it again for every chunk costs
more as the reply grows. The incremental parser remembers where the last top-level block starts
(the `BlockSpans` above) and parses again only from there: blocks before it are reused, the rest
is parsed with the earlier link reference definitions already known, and the two are joined. The
start moves back to an earlier block while that block is a list or a block quote (either may take
in what follows), or when no blank line separates it from the next block. `ReparsedFromOffset` is
where the last parse started; the text is parsed when `Document` is read, so chunks that arrive
between two frames cost one parse.

A link reference definition changes how earlier blocks read (`[docs]` is a link only once
`[docs]: ...` exists), so when the definitions of the whole text differ from before, the parser
parses everything again. Apart from that the document is the one a one-shot parse would give,
verified at every chunk boundary of every CommonMark example, and `Complete()` makes it so
unconditionally. A fence still open at the end of the text is the last block, so it is parsed
again on each chunk until its closing fence arrives.

### `MarkdownView` and `StreamingMarkdownView`

The immediate-mode widgets draw through the renderer too. `MarkdownView` lays a parsed document out at
the drawing area's width (once per width, then reused between frames) in the Markdown styles of
`Theme.Dark` and the default layout; `StreamingMarkdownView` does the same for text added with
`Append`, parsed by an `IncrementalMarkdownParser`, and its `Document` is the one a one-shot parse of
the text so far would give. Both take a `Renderer` (`init`) to choose the styles, layout and code
highlighting, and `MarkdownView.PlainText(inlines)` flattens inline nodes to plain text (a custom
inline contributes its `Text`). A custom block in the document is drawn by the renderer's custom
renderer, or as its `Text`.

Headings and paragraphs wrap to the width instead of being clipped, tables are bordered grids, code is
highlighted when the renderer has a provider, and everything takes its colours from the theme. A quote
or list item with no room for its marker draws only what fits, and a quote narrower than its bar
draws nothing. Neither widget follows `Application.Theme`: build a `MarkdownBlockRenderer` from
`MarkdownStyles.FromTheme(app.Theme)` and pass it as `Renderer`, or use `MarkdownContent` below.

### `MarkdownContent`: Markdown in the retained tree

```csharp
public class MarkdownContent : Control
{
    public const int DefaultUnconstrainedWidth = 80;
    public string Markdown { get; set; }
    public void Append(string chunk);
    public bool IsStreaming { get; set; }
    public MarkdownBlockRenderer? Renderer { get; init; }      // null: built from the application's theme
    public MarkdownLayout? Layout { get; init; }               // for the default renderer
    public ISyntaxHighlighterProvider? CodeHighlighter { get; init; }
    public MarkdownRendererOptions? RendererOptions { get; init; }
}
```

`MarkdownContent` is the control to put a message in a `Column` or a scrolling parent (a chat transcript in a `ScrollView`, as in [Transcripts](../widgets/transcripts.md)). It measures at the
width it is offered (80 columns when there is no limit), draws in the application's theme and
repaints when `Markdown` or `Append` changes the text. The default renderer is built from
`Application.Theme` and rebuilt whenever the theme changes; pass `Renderer` to use your own.
The lines are kept for the last (text, width, renderer) and only the rows that intersect the frame's
area are drawn.

`Append` feeds an `IncrementalMarkdownParser`, so a reply that streams in is parsed from its last
block, not from the start. `IsStreaming = false` completes the text with one full parse; while it is
true the transformers are told so. A renderer with transformers renders the whole text on every change
instead, because a transformer may rewrite any of it. Text over a parse limit is shown as plain
wrapped text rather than throwing out of the layout pass.

The control is named `MarkdownContent` because `MarkdownText` is already the syntax-tree record
for a run of text.

## Syntax highlighting: eleven lexers, one contract

The contract lives in the core `DotTui` assembly (`Editing/SyntaxHighlighting.cs`, namespace
`DotTui.Editing`), so editors and viewers share it with any highlighter package. Every highlighter in
`DotTui.Documents` (the `Lexers` folder of the project) implements it:

```csharp
public readonly record struct HighlightSpan(int Start, int Length, Style Style);
public readonly record struct SyntaxState(int Token = 0, string? Payload = null, object? Data = null);
public interface ISyntaxHighlighter
{
    SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output);
}
public interface ISyntaxHighlighterProvider
{
    ISyntaxHighlighter? ForLanguage(string languageId);
}
```

`SyntaxState` is a value type compared by `Token`, `Payload` and `Data`. `Data` carries structured
state for engines that need more than an integer and a string (the TextMate engine stores its rule
stack there). Whatever object is stored in `Data` must implement value equality, because callers
that re-highlight incrementally stop as soon as a recomputed line-start state equals the cached
one.

`HighlightLine` is called once per line, in order. It writes zero or more `HighlightSpan`s into
the caller's `IBufferWriter<HighlightSpan>` and returns a `SyntaxState` that the caller must pass
back in as `previous` on the *next* line - this is how a highlighter threads state (an open block
comment, a still-open triple-quoted string, an in-progress heredoc) across a line boundary without
re-scanning the whole document. Every highlighter is documented as **never throwing**: malformed
or truncated input degrades to fewer spans for the offending fragment, never an exception. Each
lexer is hand-rolled and purely lexical - no compiler/parser AST, no semantic analysis.

`ISyntaxHighlighterProvider` maps a language id (a Markdown fence's first info word, say) to a
highlighter, so a renderer can highlight `kotlin` without referencing the package that carries the
grammar. It returns `null` for a language it does not know, and the caller draws plain text.
`TextMateHighlighterProvider` in `DotTui.TextMate` implements it over the bundled grammars (see [TextMate grammars](textmate-grammars.md)).

| Highlighter | Language | Multi-line state it tracks |
|---|---|---|
| `CSharpHighlighter` | C# 14 | Block comments, verbatim (`@"..."`) strings, and raw string literals (`"""..."""`, remembering the exact opening quote count), including interpolation holes with brace-depth tracking |
| `CssHighlighter` | CSS | Block comments (`/* ... */`), plus brace-nesting depth to disambiguate selector vs. property/value tokens |
| `JavaScriptHighlighter` | JavaScript/TypeScript, incl. JSX/TSX | A stack of frames for nested template-literal substitutions (`` `...${...}` ``) and block comments |
| `JsonHighlighter` | JSON (RFC 8259) | None - JSON has no legal multi-line token, so every line lexes independently |
| `MarkdownHighlighter` | Markdown source (lexical, independent of `CommonMarkParser`) | Fenced code blocks (backtick or tilde, tracking fence character and length) |
| `PythonHighlighter` | Python | Unterminated triple-quoted strings, including whether they're f-strings |
| `ShellHighlighter` | POSIX shell / bash | Heredocs (`<<EOF`, `<<-EOF`, `<<'EOF'`), including strip-tabs and quoted-delimiter (no-expansion) variants |
| `SqlHighlighter` | ANSI SQL plus common extensions | Block comments (`/* ... */`) |
| `TomlHighlighter` | TOML | Multi-line basic (`"""`) and literal (`'''`) strings |
| `XmlHtmlHighlighter` | XML/HTML | `<!-- -->` comments and `<![CDATA[ ]]>` sections (rendered as inert plain text) |
| `YamlHighlighter` | YAML | Block scalars (`\|`/`>`, with chomping and explicit indentation), tracking the block's established minimum indentation |

A minimal fallback, `BasicSyntaxHighlighter`, colours only `//`-prefixed line comments and is used
where no language-specific lexer applies.

### Themes

Every lexer and `BasicSyntaxHighlighter` takes an optional `Theme` in its constructor
(`new CSharpHighlighter(app.Theme)`, defaulting to `Theme.Dark`). Each lexer maps its token kinds to
the `ThemeToken.Syntax*` tokens (`SyntaxKeyword`, `SyntaxString`, `SyntaxComment`, and so on) and
resolves them once into per-instance styles, so a highlighter is cheap per line but fixed to the
theme it was built with: create a new one after `Application.SetTheme`. Where a language has more
token kinds than the theme has tokens (CSS selectors, YAML anchors, Markdown emphasis) the lexer
adds Bold, Italic or Underline on top of the nearest token so the kinds stay distinguishable on
terminals that only show 16 colours.

`CodeView` has a `Theme` property (default `Theme.Dark`) for its base text style and for the
default `BasicSyntaxHighlighter`; a highlighter you pass in keeps the theme it was built with:

```csharp
var theme = app.Theme;
frame.Render(new CodeView(source, new CSharpHighlighter(theme)) { Theme = theme }, area);
```

### Highlighting in `TextEditor` and `TextArea`

`TextArea` and `TextEditor` take any `ISyntaxHighlighter` through an `init` property:

```csharp
var editor = new TextEditor(state) { Highlighter = new CSharpHighlighter(app.Theme) };
```

Each visible line is lexed with the state carried in from the line above. `TextArea` caches those start states per document version: after an edit it finds the first line whose text differs from the cached text and re-lexes from there, and as soon as a recomputed start state equals the cached one (the edit's effect has converged, as after a line edit that opens and closes no multi-line construct) the remaining cached states are reused for as long as the lines are unchanged. So typing `/*` on the first line recolours every following line, while a one-character edit in a plain statement lexes a handful of lines, not the whole document. Lines above the viewport are lexed (once) only to know the state entering it. Highlight styles are painted first, then the selection and caret styles on top, so selected text keeps the selection style.

Any highlighter works, including `TextMateHighlighter` from the `DotTui.TextMate` package (see [TextMate grammars](textmate-grammars.md)); the Gallery's TextMate page shows a `TextEditor` for nine of the bundled grammars (C#, JSON, Python, JavaScript, Rust, Go, shell, YAML and SQL).

## Text diffing

```csharp
public static class TextDiff
{
    public static IReadOnlyList<DiffHunk> Compare(string oldText, string newText, DiffOptions? options = null);
    public static IReadOnlyList<DiffFile> ParseUnifiedPatch(string patchText);
}

public sealed record DiffOptions
{
    public int MaxWork { get; init; } = 10_000_000;
    public int ContextLines { get; init; } = 3;
}
public sealed record DiffLine(string Text, char Kind, IReadOnlyList<IntralineSpan>? Changes = null, bool NoNewlineAtEnd = false);
public readonly record struct IntralineSpan(int Start, int Length);
public sealed record DiffHunk(IReadOnlyList<DiffLine> Lines, bool IsCoarse = false,
    int OldStart = 0, int OldCount = 0, int NewStart = 0, int NewCount = 0);
public sealed record DiffFile(string? OldPath, string? NewPath, IReadOnlyList<DiffHunk> Hunks);
```

`TextDiff.Compare` runs a classic Myers (1986) shortest-edit-script search over the two texts'
lines, after trimming common prefix/suffix lines. `DiffOptions.MaxWork` bounds the search: once the
number of edit-graph diagonal probes exceeds it, the search aborts and reports one correct - but
unrefined - full-replace op for the remaining region rather than hanging on pathological input;
the resulting `DiffHunk.IsCoarse` flag marks any hunk produced this way, so a consumer can tell a
minimal edit script from a "gave up, but still correct" fallback.

For a paired replace block (a contiguous run of removed lines matched 1:1 against added lines),
`Compare` additionally runs a grapheme-level *intraline* diff between each paired line, populating
`DiffLine.Changes` with the `IntralineSpan` ranges that actually differ - this is what lets a
renderer highlight just the changed word inside an otherwise-unchanged line rather than the whole
line. `DiffHunk` groups the resulting ops with `DiffOptions.ContextLines` of unchanged context on
each side, using 1-based `OldStart`/`NewStart` and `OldCount`/`NewCount` in the same convention as
unified-diff hunk headers.

`TextDiff.ParseUnifiedPatch` parses unified-diff text (as produced by `diff -u` or `git diff`) into
`DiffFile` entries - one per `---`/`+++` file-header pair, each with its `DiffHunk`s. Parsing is
bounds-checked throughout: a malformed hunk header, or a hunk body that doesn't match its declared
line counts, raises `DiffParseException` naming the offending 1-based source line, rather than
returning a partially-applied or silently-truncated result.

Both `Compare`'s and `ParseUnifiedPatch`'s output share the same `DiffHunk`/`DiffLine` model, so one
renderer can draw either a computed or a parsed diff.

`DiffView` is that renderer, an `IWidget` over `IReadOnlyList<DiffHunk>`: each hunk gets an `@@ -OldStart,OldCount +NewStart,NewCount @@` header line, then its lines prefixed with `Kind` (`-` in red, `+` in green, context unstyled), the intraline `Changes` spans in bold and a `\ No newline at end of file` marker where `NoNewlineAtEnd` is set. It draws the unified layout only, with fixed colours rather than theme tokens, and clips to its area without scrolling.
