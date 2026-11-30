<h1 class="wordmark">
  <img class="wordmark-for-light" alt="dotTUI" src="images/dottui-wordmark-for-light.svg" width="296" height="72">
  <img class="wordmark-for-dark" alt="dotTUI" src="images/dottui-wordmark-for-dark.svg" width="296" height="72">
</h1>

dotTUI is a from-scratch, dependency-free, cross-platform C# terminal UI framework. It offers both models of terminal UI on one shared rendering core: **immediate-mode drawing**, the model of [Ratatui](https://ratatui.rs/), and **retained-mode declarative components**, the model of [OpenTUI](https://github.com/sst/opentui). You do not have to choose between them. There is no feature-by-feature comparison with either project yet.

- **Dependency-free.** No third-party runtime NuGet packages. dotTUI is built entirely on the .NET base class library plus source-generated native interop to OS libraries (terminal I/O, audio output) and checked-in standards data (Unicode tables, CommonMark fixtures). It does not wrap Ratatui, OpenTUI, ncurses, Yoga, Skia or Tree-sitter.
- **Modern .NET.** Targets `net10.0` with C# `14.0`.
- **Cross-platform.** Written for Linux (glibc and musl), macOS and Windows, each on x64 and Arm64, under both the JIT and NativeAOT. What CI tests today is narrower. Every change runs the full suites under the JIT on Linux x64. Before a release, and on demand, a native lane runs the integration tests and a NativeAOT build on Linux (glibc and musl) and Windows, each on x64 and Arm64. The macOS lanes are not switched on yet, so macOS is untested in CI. The suite includes a smoke test under tmux and one over a loopback SSH session.
- **MIT licensed.** Use it in open or closed source, commercial or not (see `LICENSE`). Want help building with dotTUI? Email Mark Pitt at [mark@dottui.net](mailto:mark@dottui.net).

## What it looks like

The Gallery sample (`samples/DotTui.Gallery`), drawn into an in-memory terminal and saved with the framework's own
[SVG export](concepts/application-model.md). `mise run docs:screenshots` draws these again from the code.

![The Gallery's Charts page: a grouped bar chart and live metrics](images/gallery-charts.svg)

![A 100,000-row virtualised table](images/gallery-table-tree.svg)

![A text editor highlighted by a TextMate grammar](images/gallery-textmate.svg)

![Markdown rendered as it streams in](images/gallery-markdown.svg)

![The same counter in the immediate and retained styles](images/gallery-counter.svg)

## Packages

dotTUI ships as eight packages:

| Package | Namespace | Covers |
|---|---|---|
| `DotTui` | `DotTui` | Core: terminal sessions, rendering, layout, styling, the application model, widgets/controls, text editing, animation |
| `DotTui.Graphics` | `DotTui.Graphics` | Image codecs, terminal image protocols, software 3D |
| `DotTui.Documents` | `DotTui.Documents` | CommonMark parsing, syntax lexers, text diffing |
| `DotTui.Audio` (+ `DotTui.Audio.FFmpeg`) | `DotTui.Audio` | PCM mixer, native audio backends, optional compressed-codec adapter |
| `DotTui.Web` | `DotTui.Web` | WebSocket terminal transport and a minimal web server that serves an app to a browser terminal |
| `DotTui.TextMate` | `DotTui.TextMate` | TextMate grammar engine: `.tmLanguage.json` loading, Oniguruma translation and an `ISyntaxHighlighter` |
| `DotTui.Testing` | `DotTui.Testing` | In-memory terminal and application test doubles |

`DotTui` is the only package most applications need; the other seven are opt-in extensions pulled in only when you use images, documents/syntax highlighting, TextMate grammars, audio, browser serving, or want to unit-test your app.

## Where to start

- New to dotTUI? Start with [Installation](installation.md), then work through [Getting Started](getting-started/immediate-mode.md).
- Already know whether you want immediate-mode drawing or retained-mode components? Jump straight to [Core Concepts](concepts/rendering-model.md).
- Looking for a specific type or member? Use the [API Reference](api-reference.md).
