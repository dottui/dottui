# Immediate mode: a counter dashboard

This walkthrough builds a tiny counter dashboard using only immediate-mode APIs: an explicit terminal session, an explicit read/redraw loop, and no retained `Control` tree. The complete source lives at `samples/DotTui.Immediate/Program.cs` - run it with:

```sh
dotnet run --project samples/DotTui.Immediate
```

## Opening a session

```csharp
await using var session = await TerminalSession.OpenAsync(new TerminalOptions());
```

`TerminalSession.OpenAsync` takes over the terminal (raw mode, alternate screen, capability negotiation) and hands back an `IAsyncDisposable` that restores it on disposal. `TerminalOptions` controls the viewport mode (fullscreen/inline/fixed), colour mode, and which optional features (mouse, bracketed paste, focus events) to request. What happens underneath that call is covered in [Terminal sessions](../concepts/terminal-sessions.md).

## The event loop

```csharp
var evt = await session.ReadEventAsync();
```

`ReadEventAsync` returns one `TerminalEvent` at a time. The sample switches on its concrete type:

- `KeyEvent { Action: KeyAction.Press, Key: Key.Escape }` - quits. `Action` is always `Press` unless the terminal speaks the Kitty keyboard protocol and the session asked for repeat and release events; see [Keyboard and keybindings](../concepts/keyboard-and-keybindings.md).
- `TextInputEvent` - printed characters. **A real terminal delivers printable characters (letters, digits, symbols) as a `TextInputEvent`, not a `KeyEvent`** - only non-printable/control keys (Escape, Enter, Tab, Backspace, arrows, function keys, ...) produce a `KeyEvent` directly. An application driving its own loop (as this one does) must handle both explicitly; `Application`'s retained runtime resynthesizes `TextInputEvent` into `KeyEvent(Key.Character)` for you (see [the application model](../concepts/application-model.md)), but a bare `TerminalSession` loop bypasses that.
- `ResizeEvent` - the terminal size changed; redraw.
- `TerminalClosedEvent` - the terminal went away (e.g. the controlling process exited); stop the loop.

```csharp
switch (evt)
{
    case KeyEvent { Action: KeyAction.Press, Key: Key.Escape }:
        running = false;
        break;
    case TextInputEvent text:
        foreach (var ch in text.Text)
        {
            if (!running) break;
            switch (ch)
            {
                case 'q': running = false; break;
                case '+': count++; Draw(); break;
                case 'r': count = 0; Draw(); break;
            }
        }
        break;
    case ResizeEvent:
        Draw();
        break;
    case TerminalClosedEvent:
        running = false;
        break;
}
```

## Drawing a frame

```csharp
session.Draw(frame =>
{
    var area = frame.Area;
    ...
    frame.Render(new Paragraph($"DotTui.Immediate dashboard — count: {count}", accent), header);
});
```

`session.Draw` hands your callback a `Frame` - a borrowed, `readonly ref struct` view valid only for the duration of the callback (see [the rendering model](../concepts/rendering-model.md) for why). `Frame.Area` is the drawable `Rect`; `frame.Render(IWidget, Rect)` renders a widget into a sub-region.

For finer control than a widget gives you, drop to the raw buffer:

```csharp
var buffer = frame.Buffer;
buffer.SetCell(body.X + x, body.Y, new Cell("█", 1, accent));
```

`Frame.Buffer` exposes the current `CellBuffer` - also a borrowed `ref struct` - so you can set individual cells (glyph, width, style) directly, which is exactly how the sample draws its progress bar without a dedicated widget.

## Styling

```csharp
var theme = session.Capabilities.Scheme == ColorScheme.Light ? Theme.Light : Theme.Dark;
var accent = theme.Resolve(ThemeToken.Accent);
var dim = theme.Resolve(ThemeToken.TextMuted);
```

The sample resolves its colours from theme tokens rather than hard-coding palette indices, so the dashboard follows the terminal's light or dark background. `Theme.Resolve` returns a `Style`; an immediate-mode program has no `Application` to pick the theme, so it chooses `Theme.Light` or `Theme.Dark` from `session.Capabilities.Scheme`, which is still `Unknown` (treated as dark here) until the terminal has answered the background-colour query. See [Themes](../concepts/themes.md). To style by hand instead, build a `Style` directly:

```csharp
var accent = new Style(Color.Rgb(80, 200, 120), Color.Default, TextDecorations.Bold);
```

`Color.Rgb(r, g, b)` constructs a truecolor foreground/background; `Color.Default` defers to the terminal's default. `Style` combines foreground, background, `TextDecorations` (bold, italic, underline, ...) and an optional hyperlink target. See [Styling and text](../concepts/styling-and-text.md) for the full model.

## Layout without a layout engine

The sample computes its header/body/footer `Rect`s by hand from `frame.Area` - immediate mode doesn't require the flex/grid layout engine described in [Layout](../concepts/layout.md); you can slice `Rect`s manually when the layout is this simple, or use `Layout.Split` for anything more elaborate.

## Running it

```sh
dotnet run --project samples/DotTui.Immediate
```

Press `+` to increment the counter, `r` to reset it, and `q` or `Esc` to quit.

## Where next

- [Retained mode: a declarative form](retained-mode.md) builds the same kind of program with `Application`, `Control`s and bindings instead of an explicit loop.
- [Rendering model](../concepts/rendering-model.md) explains the borrowed `Frame` and `CellBuffer` the draw callback receives.
- [Immediate-mode widgets](../widgets/immediate-widgets.md) lists the widgets `frame.Render` accepts.
- [Testing your app](../testing.md) drives a session without a real terminal.
