# DevTools

`ApplicationOptions.DevTools = true` turns on a developer inspector. It is off by default, and while it is off F11 and F12 reach the focused control like any other key.

```csharp
await using var app = new Application(new ApplicationOptions { DevTools = true });
```

- **F12** toggles the inspector panel. The key is consumed by the application before any control (so a focused `TerminalView` does not forward it to its child process); only `Application.PreviewInput` handlers see it first ([Previewing input](application-model.md#previewing-input)). The release is swallowed too, so a control never sees a lone F12 release when the Kitty protocol reports releases.
- **F11** toggles outlines around every control's bounds, including the content of open overlays, drawn with the theme's `Border` token. A control too small for a box is marked by underlining its cells instead.

The panel docks to the right edge of the terminal, 40 columns wide (the whole width when the terminal is narrower than 80 columns). It is drawn after the root and any overlays, never takes focus and is not hit-tested, so the pointer and keyboard keep working on the controls beneath it. It shows:

1. **Frame statistics**: the frame number, frames per second over the last 60 drawn frames, render and encode time, bytes written and cells changed, from `TerminalSession.LastFrameStatistics`.
2. **The hovered control**: its type name, `Bounds`, whether it is focused and `Focusable`, its `StylePatch` and its `Accessibility` role and name. The hovered control is also outlined with `Border` plus bold.
3. **The focus path** from the root to the focused control.
4. **The control tree**, indented, with `>` on the hovered control and `*` on the focused one. Controls hidden with `IsVisible = false` are marked, and each [overlay](application-model.md#overlays) is listed after the root.

The panel redraws when the application does: a still application shows the statistics of its last frame. `Application.IsDevToolsVisible` and `Application.AreDevToolsOutlinesVisible` report the two toggles.

## `FrameStatistics`

```csharp
public readonly record struct FrameStatistics(long FrameNumber, TimeSpan RenderTime, TimeSpan EncodeTime, int BytesWritten, int ChangedCells);
```

`TerminalSession.LastFrameStatistics` is filled in by every successful `Draw` and is all zero before the first one. `RenderTime` covers the frame renderer and image-layer preparation, `EncodeTime` the diff and the byte encoding, and `ChangedCells` is every cell for a full redraw. Read it on the dispatcher thread.
