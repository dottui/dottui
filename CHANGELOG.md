# Changelog

All notable changes to dotTUI are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/). While the version is below 1.0 the API can still change
between minor releases.

## [Unreleased]

## [0.1.0-alpha.1] - 2026-11-28

The first public release. The packages are on nuget.org as pre-releases, and the API can still change before `1.0`.

### Added
- `DotTui`: the core. Terminal input and output, input parsing, layout, Unicode-correct styled text, immediate and retained rendering on one shared core, widgets, text editing and animation, spread over the `DotTui`, `DotTui.Widgets`, `DotTui.Editing`, `DotTui.Input`, `DotTui.Styling` and `DotTui.Terminal` namespaces.
- `DotTui.Graphics`: image decoding (PNG, JPEG, GIF, BMP, QOI), Kitty, Sixel, iTerm2 and cell-block image output, and a software 3D renderer (experimental, `DOTTUI002`).
- `DotTui.Documents`: CommonMark and GFM parsing, Markdown and code views, and text diffs.
- `DotTui.TextMate`: syntax highlighting from TextMate grammars, with bundled starter grammars.
- `DotTui.Audio`: PCM and WAV decoding, a real-time mixer and native audio output.
- `DotTui.Audio.FFmpeg`: decoding MP3, FLAC, Ogg and AAC through an `ffmpeg` you install (experimental, `DOTTUI003`).
- `DotTui.Web`: serving an application to a browser terminal over WebSocket (experimental, `DOTTUI001`). Requests must name an allowed host, and the access token travels as a WebSocket subprotocol entry, never in the URL.
- `DotTui.Testing`: a deterministic in-memory terminal, a manual clock and an application harness for testing dotTUI applications.
- A public API baseline (`PublicAPI.Shipped.txt` beside each package), checked on every build.
- Every package is NativeAOT compatible, carries Source Link and symbols, and is MIT licensed.

### Security
- Control characters in drawn text are never sent to the terminal, so displayed text such as a file name cannot carry an escape sequence through.
- An OBJ face with a great many corners is refused before triangulation, and decoded FFmpeg audio held in memory has a ceiling.

[Unreleased]: https://github.com/dottui/dottui/compare/v0.1.0-alpha.1...HEAD
[0.1.0-alpha.1]: https://github.com/dottui/dottui/releases/tag/v0.1.0-alpha.1
