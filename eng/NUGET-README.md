![dotTUI](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/dottui-wordmark.png)

A terminal UI framework for C#, built from scratch on .NET 10. It offers both models of
terminal UI: immediate mode, as in [Ratatui](https://ratatui.rs), and retained mode, as in
[OpenTUI](https://github.com/sst/opentui), and runs both on one shared core.

**Status: alpha, version `{{version}}`.** The packages are pre-releases and the API may still change.
See [Installation](https://github.com/dottui/dottui/blob/v{{version}}/docs/public/src/installation.md).

![The Gallery sample's Charts page: a grouped bar chart and live metrics, drawn in terminal cells](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/gallery-charts.png)

These pictures are the [Gallery sample](https://github.com/dottui/dottui/tree/v{{version}}/samples/DotTui.Gallery)
drawn into an in-memory terminal by the framework itself.

![A 100,000-row virtualised table](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/gallery-table-tree.png)

![A text editor highlighted by a TextMate grammar](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/gallery-textmate.png)

![Markdown rendered as it streams in](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/gallery-markdown.png)

![The same counter in the immediate and retained styles](https://raw.githubusercontent.com/dottui/dottui/v{{version}}/docs/public/src/images/nuget/gallery-counter.png)

## Installation

```sh
dotnet add package DotTui --prerelease
```

`DotTui` is the core. Add the other packages as you need them, all at the same version.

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

The framework has no third-party runtime dependencies, and every package is marked
AOT-compatible, so `PublishAot=true` works in your own app. It needs .NET 10 (`net10.0`).

## Quick look

Retained mode, a small form with focus handling, a command and a binding:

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

Immediate mode is an explicit read and redraw loop over `TerminalSession`, with no control tree.
The [samples](https://github.com/dottui/dottui/tree/v{{version}}/samples) show both, and the Gallery
sample tours the widgets over twenty-seven pages.

## Documentation and source

The guide, the samples and the source are on GitHub at
[github.com/dottui/dottui](https://github.com/dottui/dottui/tree/v{{version}}).

## Licence

MIT licensed. Use it in anything, open or closed source, commercial or not. dotTUI includes and
derives from third-party work, each under its own licence: see THIRD-PARTY-NOTICES.md in this package.

## Hire me

dotTUI is built by Mark Pitt. If you want help building a terminal app with dotTUI, or other .NET
work, email [mark@dottui.net](mailto:mark@dottui.net).
