# TextMate grammars

`DotTui.TextMate` highlights source with TextMate grammars (the `.tmLanguage.json` files that VS Code and many other editors ship). It is a separate package so applications that do not need it carry nothing extra, and it plugs into the same `ISyntaxHighlighter` contract as the hand-written lexers in [Documents and syntax highlighting](documents-and-syntax.md).

```csharp
using DotTui.TextMate;
using DotTui.Editing;

var grammar = TextMateGrammar.Load(File.ReadAllBytes("csharp.tmLanguage.json"));
var registry = new TextMateRegistry();
registry.Add(grammar);

ISyntaxHighlighter highlighter = new TextMateHighlighter(grammar, registry, app.Theme);
```

`TextMateRegistry` resolves `include`s that name another grammar, such as HTML embedding CSS. An `include` of a scope that is not registered is ignored rather than treated as an error.

## Bundled grammars

The package embeds the grammars listed below, kept under `data/textmate/` in the repository with a `manifest.json` (origin project, licence and SHA-256 for each file) and a `LICENSES.md` reproducing each upstream licence. Every file is an unmodified copy, taken by one of two rules:

1. From the Visual Studio Code `1.140.0` release (`extensions/*/syntaxes/`), when the grammar's upstream licence is MIT, Apache-2.0 or BSD. The manifest entry records `vscodeTag` and `upstreamPath`.
2. Otherwise, from the grammar's own upstream repository at a pinned commit, when that repository's licence at that commit is MIT, Apache-2.0 or BSD: grammars VS Code does not ship (Kotlin, Scala, Nix) and the C++ grammar, whose repository was GPL-3.0 at the commit VS Code pins and is MIT again at the commit shipped here. The manifest entry records `upstreamRepository` and `upstreamCommit` instead.

A grammar that fits neither rule is listed as skipped in the manifest and not shipped. Includes of a grammar that is not bundled (for example HTML embedded in Markdown, assembly embedded in C, or the C++ preprocessor-macro grammar) are ignored, so those embedded regions are left unstyled.

| Language | Scope | Origin project | Licence | Shipped from |
|---|---|---|---|---|
| C# (`csharp`) | `source.cs` | dotnet/csharp-tmLanguage | MIT | VS Code `1.140.0` |
| JavaScript (`javascript`) | `source.js` | microsoft/TypeScript-TmLanguage | MIT | VS Code `1.140.0` |
| TypeScript (`typescript`) | `source.ts` | microsoft/TypeScript-TmLanguage | MIT | VS Code `1.140.0` |
| JSON (`json`) | `source.json` | microsoft/vscode-JSON.tmLanguage | MIT | VS Code `1.140.0` |
| Python (`python`) | `source.python` | MagicStack/MagicPython | MIT | VS Code `1.140.0` |
| Rust (`rust`) | `source.rust` | dustypomerleau/rust-syntax | MIT | VS Code `1.140.0` |
| Go (`go`) | `source.go` | worlpaker/go-syntax | MIT | VS Code `1.140.0` |
| Shell script (`shellscript`) | `source.shell` | jeff-hykin/better-shell-syntax | MIT | VS Code `1.140.0` |
| PowerShell (`powershell`) | `source.powershell` | PowerShell/EditorSyntax | MIT | VS Code `1.140.0` |
| YAML (`yaml`) | `source.yaml` | RedCMD/YAML-Syntax-Highlighter | MIT | VS Code `1.140.0` |
| YAML 1.2 (`yaml-1.2`, dependency of `yaml`) | `source.yaml.1.2` | RedCMD/YAML-Syntax-Highlighter | MIT | VS Code `1.140.0` |
| Markdown (`markdown`) | `text.html.markdown` | microsoft/vscode-markdown-tm-grammar | MIT | VS Code `1.140.0` |
| CSS (`css`) | `source.css` | microsoft/vscode-css | MIT, derived from a TextMate bundle | VS Code `1.140.0` |
| XML (`xml`) | `text.xml` | atom/language-xml | MIT, derived from a TextMate bundle | VS Code `1.140.0` |
| SQL (`sql`) | `source.sql` | microsoft/vscode-mssql | MIT | VS Code `1.140.0` |
| C (`c`) | `source.c` | jeff-hykin/better-c-syntax | MIT | VS Code `1.140.0` |
| Java (`java`) | `source.java` | redhat-developer/vscode-java | MIT, derived from a TextMate bundle | VS Code `1.140.0` |
| Ruby (`ruby`) | `source.ruby` | Shopify/ruby-lsp | MIT | VS Code `1.140.0` |
| PHP (`php`) | `source.php` | KapitanOczywisty/language-php | MIT, derived from a TextMate bundle | VS Code `1.140.0` |
| Lua (`lua`) | `source.lua` | sumneko/lua.tmbundle | MIT | VS Code `1.140.0` |
| Swift (`swift`) | `source.swift` | jtbandes/swift-tmlanguage | MIT | VS Code `1.140.0` |
| Dart (`dart`) | `source.dart` | dart-lang/dart-syntax-highlight | BSD-3-Clause | VS Code `1.140.0` |
| C++ (`cpp`) | `source.cpp` | jeff-hykin/better-cpp-syntax | MIT | `2fe8b635aa` of the upstream repository |
| Kotlin (`kotlin`) | `source.kotlin` | fwcd/vscode-kotlin | MIT | `4a7c153875` of the upstream repository |
| Scala (`scala`) | `source.scala` | scala/vscode-scala-syntax | MIT | `e5def5b6c8` of the upstream repository |
| Nix (`nix`) | `source.nix` | nix-community/vscode-nix-ide | MIT | `065fcba880` of the upstream repository |

Skipped grammars:

| Language | Origin project | Licence | Reason |
|---|---|---|---|
| HTML (`html`) | textmate/html.tmbundle | TextMate Bundle License | Not shipped: the licence is not MIT, Apache-2.0 or BSD. |
| Diff (`diff`) | textmate/diff.tmbundle | TextMate Bundle License | Not shipped: the licence is not MIT, Apache-2.0 or BSD. |
| Groovy (`groovy`) | textmate/groovy.tmbundle | TextMate Bundle License | Not shipped: the licence is not MIT, Apache-2.0 or BSD. |
| Perl (`perl`) | textmate/perl.tmbundle | TextMate Bundle License | Not shipped: the licence is not MIT, Apache-2.0 or BSD. |

`TextMateBundledGrammarTests` enforces both lists: every shipped file matches its recorded SHA-256, an allowed licence and one of the two provenance forms, every grammar loads with no diagnostics and styles a sample line, and the skipped ids are exactly the ones above.

```csharp
var registry = TextMateGrammars.CreateBuiltinRegistry();   // cheap: grammars load on first use

foreach (var id in TextMateGrammars.BuiltinLanguageIds)    // "csharp", "typescript", "shellscript", ...
    Console.WriteLine(id);

if (TextMateGrammars.TryGetGrammar(registry, "csharp", out var csharp))
    highlighter = new TextMateHighlighter(csharp!, registry, app.Theme);
```

Registering your own grammar with `registry.Add(...)` replaces a bundled one with the same scope name. The YAML entry also relies on the bundled YAML 1.2 grammar, which is registered but is not a language id of its own.

## Resolving a language id

`TextMateHighlighterProvider` implements `ISyntaxHighlighterProvider` over a registry, so code that only has a language name (a Markdown fence, a file extension mapping) can ask for a highlighter:

```csharp
var provider = new TextMateHighlighterProvider(TextMateGrammars.CreateBuiltinRegistry(), app.Theme);
ISyntaxHighlighter? kotlin = provider.ForLanguage("kt");    // null for a language with no bundled grammar
```

Matching is case-insensitive and uses only the first word of the string, so a raw fence info string such as `cs title="Program.cs"` works. Besides the ids in `TextMateGrammars.BuiltinLanguageIds` it knows these aliases: `c#` and `cs` (csharp); `js`, `mjs`, `cjs` (javascript); `ts` (typescript); `sh`, `bash`, `zsh`, `shell` (shellscript); `ps1`, `pwsh` (powershell); `yml` (yaml); `md` (markdown); `py` (python); `rs` (rust); `golang` (go); `h` (c); `c++`, `cc`, `cxx`, `hpp`, `hh`, `hxx`, `h++` (cpp); `kt`, `kts` (kotlin); `rb` (ruby); `pl` (perl, which is not bundled, so it returns null). Highlighters are created on first use and cached, and they keep the theme the provider was built with, so build a new provider after `Application.SetTheme`.

## What the engine implements

The tokenizer follows the standard TextMate algorithm:

- `match` rules, `begin`/`end` rules and `begin`/`while` rules, with `name` and `contentName` scopes.
- `captures`, `beginCaptures`, `endCaptures` and `whileCaptures`, including captures that carry their own `patterns` to re-tokenize the captured text.
- Back-references `\1` to `\9` in `end` and `while` patterns, substituted from the text the `begin` pattern matched.
- `applyEndPatternLast`.
- `include` of `$self`, `$base`, `#name` (including repositories nested inside rules), another grammar's scope name and `scope#name`.
- The earliest match wins and ties go to the rule listed first; the `end` pattern is listed first unless `applyEndPatternLast` is set.

Not supported: injection grammars (`injections`, `injectionSelector`) and `firstLineMatch`/`fileTypes` detection. They are ignored.

## State between lines

`HighlightLine` returns a `SyntaxState` whose `Data` holds the stack of open rules. The stack is immutable and has structural equality, so two states are equal exactly when the following lines would highlight the same. An editor can therefore re-highlight from an edited line and stop as soon as a line's start state equals the cached one. Passing the default state starts at the top level of the grammar.

## Mapping scopes to theme tokens

Every scope applied to a span is looked up by its longest dotted prefix, starting from the innermost scope and moving outwards until one maps:

| Scope prefix | Theme token |
|---|---|
| `comment` | `SyntaxComment` |
| `keyword.operator` | `SyntaxOperator` |
| `keyword`, `storage` | `SyntaxKeyword` |
| `string` | `SyntaxString` |
| `constant.numeric` | `SyntaxNumber` |
| `constant` | `SyntaxConstant` |
| `entity.name.type`, `support.type`, `support.class`, `entity.name.class` | `SyntaxType` |
| `entity.name.function`, `support.function` | `SyntaxFunction` |
| `variable` | `SyntaxVariable` |
| `punctuation` | `SyntaxPunctuation` |
| `entity.name.tag` | `SyntaxTag` |
| `entity.other.attribute-name` | `SyntaxAttribute` |

Text with no mapped scope is not given a span, so it keeps the base text style. Because the innermost scope wins, the delimiter characters of a string or comment (scoped `punctuation.definition...`) take the punctuation style while the text between them takes the string or comment style. The styles are resolved once, when the `TextMateHighlighter` is constructed, so build a new one after `Application.SetTheme`.

## Oniguruma translation

TextMate grammars are written for the Oniguruma regular-expression engine; dotTUI uses .NET's. Each pattern is translated when the grammar loads:

| Oniguruma | .NET |
|---|---|
| `\h`, `\H` | `[0-9A-Fa-f]`, `[^0-9A-Fa-f]` |
| possessive `*+`, `++`, `?+` | atomic group `(?>...)` |
| `{n,m}` with n greater than m | possessive `{m,n}` as an atomic group |
| `{n,m}+` | `(?:...{n,m})+` (Oniguruma's default syntax repeats the interval; it is not possessive) |
| `{,n}` | `{0,n}` |
| POSIX brackets such as `[[:alpha:]]` | Unicode classes (`\p{L}` and friends) |
| `\x{1F600}` | a `\u` escape, or a surrogate pair |
| `\p{Alpha}`, `\p{Digit}`, scripts such as `\p{Han}` | the closest .NET category or range |
| `(?m)` | `(?s)` (in Oniguruma `m` means dot matches newline) |
| `\R`, `\X`, `\N`, `\O` | equivalent groups |
| named groups, `\k<name>` | plain groups and numbered back-references: Oniguruma as TextMate hosts embed it numbers named and plain groups together from left to right |
| subexpression calls `\g<name>`, `\g<1>`, `\g<-1>`, `\g<+1>` | the called group's pattern inlined as a non-capturing group (a relative call counts capture groups from the call site: `-1` is the nearest group opened before it, possibly one still open around it; `+1` the next one opened after it); a recursive call is unrolled twice, so balanced nesting works to about three levels |
| absence operator `(?~X)` | `(?:(?!X)[\s\S])*` |
| free-spacing `(?x)` | whitespace and `#` comments are dropped while translating |
| classes with code points above U+FFFF | an alternation of surrogate-pair ranges, and for a negated class the complement ranges |
| nested classes `[a[^b]]`, intersections `[a-z&&[^aeiou]]` | alternations and lookaheads over single characters |
| `\x{41 42}` | the code points in sequence (a set inside a class) |
| conditionals `(?(1)a\|b)`, `(?(<name>)a\|b)` | `(?(N)a\|b)` with the group's number |
| `\A`, `\G` | kept; see below |

`^` and `$` are line anchors, as in Oniguruma: `^` matches at the start of the line and not after the line's trailing newline. `\A` only matches on the first line of the document (a `previous` state of `default`) and `\G` only at the position the previous match ended, as in vscode-textmate; elsewhere they are replaced by a construct that never matches.

A pattern that cannot be translated or compiled (for example `\K`, a conditional whose condition is an expression, an undefined group call, or an unknown `\p{...}` property) disables its rule and is reported in `TextMateGrammar.Diagnostics`; loading and highlighting continue without it.

## Limits

Every regular expression has a 50 ms match timeout. If one expires the rest of that line is left unstyled and the rule stack at that point is carried forward; highlighting never throws. Tokenization also stops safely when a grammar would otherwise loop without consuming input.
