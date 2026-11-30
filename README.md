<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/public/src/images/dottui-wordmark-for-dark.svg">
    <img alt="dotTUI" src="docs/public/src/images/dottui-wordmark-for-light.svg" width="296" height="72">
  </picture>
</h1>

A terminal UI framework for C#, built from scratch on .NET 10. It offers both models of
terminal UI: immediate mode, as in [Ratatui](https://ratatui.rs), and retained mode, as in
[OpenTUI](https://github.com/sst/opentui), and runs both on one shared core.

**Status: alpha, version `0.1.0-alpha.2`.** The packages are on nuget.org as pre-releases and the API
may still change. See [Installation](docs/public/src/installation.md).

<p align="center">
  <img alt="The Gallery sample's Charts page: a grouped bar chart and live metrics, drawn in terminal cells" src="docs/public/src/images/gallery-charts.svg" width="820">
</p>

These pictures are the [Gallery sample](samples/DotTui.Gallery) drawn into an in-memory terminal and saved by the
framework's own SVG export. `mise run docs:screenshots` draws them again from the code.

| | |
|---|---|
| <img alt="A 100,000-row virtualised table" src="docs/public/src/images/gallery-table-tree.svg" width="400"> | <img alt="A text editor highlighted by a TextMate grammar" src="docs/public/src/images/gallery-textmate.svg" width="400"> |
| <img alt="Markdown rendered as it streams in" src="docs/public/src/images/gallery-markdown.svg" width="400"> | <img alt="The same counter in the immediate and retained styles" src="docs/public/src/images/gallery-counter.svg" width="400"> |

## What's in it

| Area | Package | Covers |
|---|---|---|
| Core | `DotTui` | Terminal I/O, input parsing, layout, Unicode-correct styled text, immediate and retained rendering, widgets, text editing, animation |
| Graphics | `DotTui.Graphics` | PNG, JPEG, GIF, BMP and QOI decoding, Kitty/Sixel/iTerm2/cell-block image presenters, software 3D renderer |
| Documents | `DotTui.Documents` | CommonMark/GFM parsing, Markdown and code views, syntax highlighting, text diffs |
| Audio | `DotTui.Audio` | PCM/WAV decoding, real-time mixer, native output (PulseAudio, ALSA, WinMM, AudioQueue) |
| Audio (FFmpeg) | `DotTui.Audio.FFmpeg` | Optional adapter for MP3, FLAC, Ogg and AAC/M4A via an FFmpeg you install yourself |
| Web | `DotTui.Web` | Serves an app to a browser terminal (xterm.js) over WebSocket: transport plus a minimal built-in web server |
| TextMate | `DotTui.TextMate` | TextMate grammar engine for syntax highlighting: loads `.tmLanguage.json` grammars and plugs into `ISyntaxHighlighter` |
| Testing | `DotTui.Testing` | In-memory terminal, manual clock and application harness for testing your own apps |

The framework has no third-party runtime dependencies. It uses the BCL, source-generated OS
interop, and Unicode and CommonMark data checked into `data/`. The one outside tool is FFmpeg,
and only if you opt in to the adapter. Nothing bundles or downloads it. `DotTui.Web` serves a
copy of the MIT-licensed xterm.js browser terminal, checked in unmodified under `data/web/`, and
`DotTui.TextMate` embeds unmodified MIT-licensed TextMate grammars from Visual Studio Code,
checked in under `data/textmate/` with their licences.

Every package is marked AOT-compatible, so `PublishAot=true` works in your own app.

## Quick look

Retained mode, a small form with focus handling, a command and a binding
(shortened from [`samples/DotTui.Retained`](samples/DotTui.Retained/Program.cs)):

```csharp
using DotTui;
using DotTui.Widgets;

await using var app = new Application();

var name = new State<string>(string.Empty);
var greeting = new State<string>("Enter your name and press Submit.");

var submit = new Command("submit", async token =>
{
    var trimmed = name.Value.Trim();
    await Task.Delay(150, token);
    greeting.Value = trimmed.Length == 0
        ? "Please enter a name first."
        : $"Hello, {trimmed}!";
}, displayName: "Submit");

var quit = new Command("quit", token => { app.RequestExit(); return ValueTask.CompletedTask; }, displayName: "Quit");

var nameInput = new TextInput().BindTwoWay(TextInput.TextProperty, name);

var root = new Column().AddChildren(
    new Label("Name:"),
    nameInput,
    new Button("Submit", submit),
    new Button("Quit", quit),
    new Label().Bind(Label.TextProperty, greeting));

await app.Dispatcher.InvokeAsync(() =>
{
    app.SetFocus(nameInput);
    return ValueTask.CompletedTask;
});

return await app.RunAsync(root);
```

Immediate mode is an explicit read and redraw loop over `TerminalSession`, with no control
tree. See [`samples/DotTui.Immediate`](samples/DotTui.Immediate/Program.cs). The Gallery sample
([`samples/DotTui.Gallery`](samples/DotTui.Gallery)) is the best tour: layout, tables and trees,
forms, input widgets and pickers, dialogs, toasts, wizards, file dialogs, themes, a command
palette, clipboard, Markdown and TextMate-highlighted code, graphics, audio and an embedded
terminal, over twenty-seven pages.

## Requirements

- A current .NET 10 SDK (`global.json` accepts any 10.0 release), targeting `net10.0`. An SDK patch with a known
  vulnerability in its own packages fails the restore audit: update the SDK.
- [mise](https://mise.jdx.dev/) for tasks and the pinned `mdbook` and `ffmpeg` toolchain.

## Build and test

```sh
mise run restore     # NuGet restore
mise run build       # Release build of the full solution
mise run test        # unit then integration test suites
mise run coverage    # both suites with coverage, then the coverage-ratchet check
mise run format      # verify formatting (dotnet format --verify-no-changes)
mise run acceptance  # the release checklist: every row of eng/acceptance-manifest.json, judged from test evidence
```

Some integration tests need a real PTY and only run meaningfully in an interactive Linux
terminal. The real-FFmpeg tests need `ffmpeg`, which mise installs from conda-forge. There is no
build for linux-musl or win-arm64, so set `MISE_DISABLE_TOOLS=ffmpeg` there. Those tests then
report `unprovisioned` instead of failing.

### Reading the release checklist result

`mise run acceptance` checks each requirement in `eng/acceptance-manifest.json` against the test
results and reports it `passed`, `failed` or `unprovisioned`. `unprovisioned` means the evidence
could not be gathered on this machine: some rows need other operating systems, NativeAOT builds
or real audio and terminal devices, which only CI provides. So on one Linux machine the overall
result is `unprovisioned` even when everything that can run passes. A row is never counted as
passed without evidence.

## Repository layout

| Path | Contents |
|---|---|
| `src/` | The shipped packages above |
| `samples/` | `DotTui.Gallery`, `DotTui.Immediate`, `DotTui.Retained` |
| `tests/` | Unit and integration suites, test infrastructure, AOT test host, native PTY launcher |
| `tools/` | `DotTui.Verify` (acceptance, coverage and perf gates), `DotTui.UnicodeGen` (regenerates `data/unicode/`), `DotTui.Screenshots` (redraws the Gallery pictures) |
| `eng/` | Gate manifests and shared MSBuild props |
| `data/` | Checked-in Unicode tables and CommonMark fixtures |
| `docs/public/` | The mdBook guide and DocFX API reference |

## Documentation

```sh
mise run docs:build   # build the mdBook guide and DocFX API reference into artifacts/docs-site
mise run docs:serve   # serve the guide at http://localhost:3100 with live reload
```

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) first. It covers setup, the checks CI runs, code rules
and what signing off a commit means. Report vulnerabilities
privately, as described in [SECURITY.md](SECURITY.md). Everyone taking part is covered by the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Licence

MIT licensed: see [LICENSE](LICENSE). Use it in anything, open or closed source, commercial or not.

dotTUI includes and derives from third-party work, each under its own licence: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Hire me

dotTUI is built by Mark Pitt. If you want help building a terminal app with dotTUI, or other .NET
work, email [mark@dottui.net](mailto:mark@dottui.net).
