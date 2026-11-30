# API Reference

The full member-by-member API reference is generated directly from the same `///` XML doc comments as the source in `src/` - the same comments that ship in each package's `.xml` file and surface in your IDE's IntelliSense. It is built separately (by DocFX) from the rest of this guide (built by mdBook) and deployed alongside it.

**[Browse the API reference →](api/index.html)**

| Package | Namespace | Covers |
|---|---|---|
| `DotTui` | `DotTui` | Core: terminal sessions, rendering, layout, styling, the application model, widgets/controls, text editing, animation |
| `DotTui.Graphics` | `DotTui.Graphics` | Image codecs, terminal image protocols, software 3D |
| `DotTui.Documents` | `DotTui.Documents` | CommonMark parsing, syntax lexers, text diffing |
| `DotTui.Audio` (+ `DotTui.Audio.FFmpeg`) | `DotTui.Audio` | PCM mixer, native audio backends, optional compressed-codec adapter |
| `DotTui.Web` | `DotTui.Web` | WebSocket terminal transport and a minimal web server that serves an app to a browser terminal |
| `DotTui.TextMate` | `DotTui.TextMate` | TextMate grammar engine: `.tmLanguage.json` loading, Oniguruma translation and an `ISyntaxHighlighter` |
| `DotTui.Testing` | `DotTui.Testing` | In-memory terminal and application test doubles |
