# Installation

dotTUI is in alpha. The current version is `0.1.0-alpha.2`, and until `1.0` the API can change between minor versions.

## Prerequisites

- A current .NET 10 SDK.
- Target framework `net10.0` in your own project.

## From nuget.org

The packages are pre-release, so name the version or ask for pre-releases:

```sh
dotnet new console -n MyTui
cd MyTui
dotnet add package DotTui --prerelease
```

or in the project file:

```xml
<ItemGroup>
  <PackageReference Include="DotTui" Version="0.1.0-alpha.2" />
</ItemGroup>
```

`DotTui` is the core and has no dependencies beyond .NET. Add the others as you need them, all at the same version:

| Package | What it adds |
|---|---|
| `DotTui` | The core: terminal input and output, layout, styled text, immediate and retained rendering, widgets, text editing and animation. |
| `DotTui.Graphics` | Image decoding (PNG, JPEG, GIF, BMP, QOI), Kitty, Sixel, iTerm2 and cell-block image output, and a software 3D renderer (experimental). |
| `DotTui.Documents` | CommonMark and GFM parsing, Markdown and code views, and text diffs. |
| `DotTui.TextMate` | Syntax highlighting from bundled TextMate grammars. |
| `DotTui.Audio` | PCM and WAV decoding, a mixer and native audio output. |
| `DotTui.Audio.FFmpeg` | Decoding MP3, FLAC, Ogg and AAC through an `ffmpeg` you install (experimental). |
| `DotTui.Web` | Serving an application to a browser terminal (experimental). |
| `DotTui.Testing` | An in-memory terminal, a manual clock and an application harness for testing your own application. |

Each package carries `LICENSE` and `THIRD-PARTY-NOTICES.md`.

## From source

Clone the repository and build it. A fresh clone needs only the .NET 10 SDK:

```sh
git clone https://github.com/dottui/dottui.git
cd dottui
dotnet restore DotTui.slnx
dotnet build DotTui.slnx -c Release
dotnet run --project samples/DotTui.Immediate
```

`global.json` accepts any .NET 10 SDK from `10.0.100` up. Restore runs NuGet's vulnerability audit with warnings as errors, so an SDK patch whose own packages have a known vulnerability fails the restore: update the SDK.

Then use it from your own project in one of two ways.

**A project reference**, when your project sits beside the checkout:

```xml
<ItemGroup>
  <ProjectReference Include="../dottui/src/DotTui/DotTui.csproj" />
</ItemGroup>
```

Add further `<ProjectReference>` entries for the other packages as needed: each is a project of the same name under `src/`.

**Packages you build yourself:**

```sh
dotnet pack DotTui.slnx -c Release
```

This writes the `.nupkg` and `.snupkg` files to `artifacts/packages/Release`. Add that directory as a package source in your own project's `NuGet.config`, then reference `DotTui` at version `0.1.0-alpha.2` as above.

## NativeAOT

Every dotTUI package sets `IsAotCompatible=true`. Publish with `PublishAot=true` in your application project to produce a self-contained native executable; dotTUI does not use reflection-based APIs that would require trimming/AOT warnings suppression.

## Namespaces

The core `DotTui` package spreads its types over six namespaces. Most programs need the first two.

| Namespace | What is in it |
|---|---|
| `DotTui` | The application model (`Application`, `Control`, `Component`, `Dispatcher`, `State<T>`, `Command`), the primitives (`Size`, `Rect`, `Color`, `Style`, `StyledText`, `Frame`), keys and events, `TerminalSession`, layout and animation. |
| `DotTui.Widgets` | Every widget and retained control, from `Label`, `Button`, `Row` and `Column` to `Table`, `Tabs` and the dialogs. |
| `DotTui.Editing` | Text documents, the editor, search, completion and syntax highlighting contracts. |
| `DotTui.Input` | `KeyChord`, `Keymap` and the keybinding registry. |
| `DotTui.Styling` | `Theme`, `ThemeToken`, the Ok colour spaces and `ColorQuantizer`. |
| `DotTui.Terminal` | Transports (`ITerminalTransport`, `StreamTerminalTransport`), recording, frame capture and SVG export, the embedded terminal and the PTY types. |

The widget named `Calendar` shares its name with `System.Globalization.Calendar`: a file that imports both namespaces has to qualify it as `DotTui.Widgets.Calendar`.

## Experimental packages

Three parts of the framework are less settled than the rest and are marked with `[Experimental]`. Their API may change, or go, without the notice the rest of the framework gets. Using one is a compile error that names its diagnostic id, until you opt in.

| Part | Diagnostic id |
|---|---|
| `DotTui.Web` (the whole package) | `DOTTUI001` |
| `DotTui.Graphics.ThreeD` (the namespace; the rest of `DotTui.Graphics` is not experimental) | `DOTTUI002` |
| `DotTui.Audio.FFmpeg` (the whole package) | `DOTTUI003` |

Opt in for a whole project:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);DOTTUI001</NoWarn>
</PropertyGroup>
```

or for one file, with `#pragma warning disable DOTTUI001` at the top.

## Next steps

- [Immediate mode: a counter dashboard](getting-started/immediate-mode.md)
- [Retained mode: a declarative form](getting-started/retained-mode.md)
