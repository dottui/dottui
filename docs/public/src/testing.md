# Testing your app

`DotTui.Testing` is a dependency-free package (no test-framework reference of its own) providing an in-memory terminal transport and a harness that drives a real `Application` end to end: focus, key/mouse dispatch, animation, layout, rendering and diffing all happen exactly as they would against a real terminal, just against a `TestTerminal` and a manual clock instead of an OS pty and wall-clock time. Add a `<ProjectReference>` (or `<PackageReference>`) to `DotTui.Testing` from your test project alongside whichever test framework you already use - nothing in this package assumes one.

## `TestTerminal`: an in-memory transport

`TestTerminal` implements `ITerminalTransport` with the same blocking, fragmentable byte-level `ReadAsync`/`WriteAsync` semantics as a real transport, so anything written against `ITerminalTransport` - including `TerminalSession`'s own periodic resize poll - behaves identically against it:

```csharp
var terminal = new TestTerminal(new Size(2, 1), new TerminalCapabilities());
await terminal.WriteAsync("ok"u8.ToArray());
var written = terminal.TakeOutput(); // an immutable copy of everything written so far

terminal.FailNextWrite(new IOException());
await terminal.WriteAsync("x"u8.ToArray()); // throws the injected IOException
```

- `FeedUtf8(ReadOnlySpan<byte> bytes)` queues raw bytes as if they had just arrived from the terminal. Nothing pre-builds a `TerminalEvent` for you - every fed byte flows through the real `InputParser`, so splitting one logical escape sequence across several `FeedUtf8` calls genuinely exercises the parser's fragmentation handling.
- `HasPendingInput` is `true` while bytes fed via `FeedUtf8` remain unread.
- `Resize(Size size)` changes what the next `GetSize()` call reports, simulating the terminal window changing size.
- `Close()` simulates the terminal disconnecting: once any already-queued bytes drain, the next read returns EOF, which surfaces as a `TerminalClosedEvent` to whatever owns the session - exactly as a real closed transport would.
- `TakeOutput()` drains and returns everything written to the transport since the last call, as an owned `ReadOnlyMemory<byte>` - never a reference into a live buffer.
- `FailNextWrite(Exception error)` makes the *next* `WriteAsync` call fail with `error`, to exercise your app's handling of a failed terminal write.

Most applications never construct a `TestTerminal` directly - `TestApplication` (below) owns one internally. Reach for it yourself only when you are testing something that talks to `ITerminalTransport` directly, below the level of a full retained-mode `Application`.

## `TestApplication`: the real pipeline, never a re-implementation

`TestApplication` owns a real `Application`, configured with a `TransportFactory` that hands it a `TestTerminal` and a `TimeProvider` backed by a manual clock (`ManualTimeProvider`), then calls the same `Application.RunAsync` your production code calls. Every input method feeds bytes or advances the clock; every observation reads back what that real run loop actually produced. As the type's own doc comment puts it, it drives "the exact same `RunAsync`/input-parsing/render/diff/dispatch pipeline production code uses - never a shortcut re-implementation." dotTUI's retained-UI layer holds itself to the same standard: dispatcher backpressure, callback ordering, lifecycle, focus, modal and cancellation scenarios all have to pass in `TestApplication` - there is no separate, simplified test-only code path to keep in sync.

Constructing one starts the real application against your control tree immediately:

```csharp
await using var app = new TestApplication(root, new Size(20, 3));
```

The constructor blocks until the loop's unconditional initial layout-and-draw pass has completed, so the methods below work right away without an extra pump. Two optional arguments follow the size: a `TerminalCapabilities` to report (a default set otherwise) and an `ApplicationOptions` for the theme, clipboard policy and so on. The transport and the clock are always the test's own, whatever the options say. `TestApplication.Application` exposes the running `Application` for state with no wire-level equivalent (`SetTheme`, for example), and `TakeOutput()` returns and clears every byte the application wrote since the last call (frames, mode changes and control sequences such as clipboard writes).

### Driving input

`SendKey`, `TypeText`, `Paste` and `Mouse` all go in through the same door real input does: they encode the given `KeyEvent`/text/`MouseEvent` back into wire bytes (CSI-u for keys, SGR for mouse events - see `InputEncoder`) and feed them to the internal `TestTerminal`, so the real `InputParser` decodes them just as it would decode bytes from an actual terminal, rather than the harness injecting pre-built event objects into the pipeline.

```csharp
app.SendKey(new KeyEvent(Key.Tab));    // move focus
await app.PumpUntilIdleAsync();
app.SendKey(new KeyEvent(Key.Enter));  // activate the focused control
await app.PumpUntilIdleAsync();
```

`SendKey` encodes a press the way a plain terminal reports it. A key with `Action` `Repeat` or `Release` is encoded as a Kitty report (`InputEncoder.EncodeKitty`), the only protocol that carries them, so `app.SendKey(new KeyEvent(Key.Enter, KeyModifiers.None, KeyAction.Release))` reaches only the focused control's chain members with `WantsKeyRelease`.

`Press(string id)` sends the key a [key id](concepts/keyboard-and-keybindings.md#key-ids) names, so a test uses the same notation as the bindings: `app.Press("ctrl+shift+p")`, `app.Press("alt+enter")`, `app.Press("f5")` (see [Pressing a key id in tests](concepts/keyboard-and-keybindings.md#pressing-a-key-id-in-tests)). `Focus(bool isFocused)` feeds a terminal focus-in or focus-out report through the real parser.

`Resize(Size size)` updates what the transport reports; because the real session notices a resize on its own periodic (wall-clock, not manual-clock) poll, follow it with `PumpUntilIdleAsync` to let that poll land before asserting on the result.

`app.Application.SuspendProcessAsync()` never signals the test process: `TestApplication` swaps the process-group stop for a counter, `ProcessStopCount`, so a test asserts that the application asked to be stopped (and, through `TakeOutput()`, that it unwound and restored its terminal modes around the request) without stopping the test host. While an `Application.SuspendAsync` action runs the application reads no input and draws nothing, so do not `PumpUntilIdleAsync` while keys you sent are still waiting.

### The manual clock

`Advance(TimeSpan duration)` moves the harness's `ManualTimeProvider` forward and fires any timers now due - the mechanism animations, frame-due ticks and input timeouts all schedule against. `PendingDeadline` reports whether any timer is still scheduled and, if so, how much manual-clock time remains until it fires:

```csharp
await app.PumpUntilIdleAsync();
if (app.PendingDeadline.HasValue)
{
    app.Advance(app.PendingDeadline.Remaining);
    await app.PumpUntilIdleAsync();
}
```

`PendingDeadline.HasValue` being `false` means the application is genuinely idle - nothing further will happen without new input or another `Advance` call. `PumpUntilIdleAsync` deliberately never advances time itself: it drains everything reachable *without* a clock advance, so a test that never calls `Advance` cannot accidentally spin forever against a running animation.

### Pumping to idle

`PumpUntilIdleAsync` is the join point after every `Send*`/`Type*`/`Paste`/`Mouse`/`Resize` call. Feeding bytes unblocks the transport's read on a thread-pool continuation, which then has to flow through the session's own parse/event queue before a dispatcher-queued handler even exists to run - a multi-hop, cross-thread chain that a single `await Task.Yield()` cannot reliably drain. `PumpUntilIdleAsync` instead waits for several consecutive rounds that each observe no new loop activity and no unread fed input before it declares the loop settled, and throws `TimeoutException` if the application keeps producing work (for example, an animation whose clock keeps advancing on its own) instead of settling.

### Capturing results

```csharp
var frame = app.CaptureFrame();
var top = frame[0, 0]; // a Cell: glyph, width and style

var semantics = app.CaptureSemantics();
var root = semantics.Children[0];
```

`CaptureFrame()` returns a `FrameSnapshot` - an immutable, owned copy of exactly what the most recent real `Draw` call wrote to the terminal (indexable as `frame[x, y]`, with `Size` and an optional `Cursor` position), never a reference into the session's own pooled buffers. `CaptureSemantics()` returns a `SemanticSnapshot` built from the live control tree rather than from rendered pixels: one node for the root control and one for each of its direct children, each a `SemanticNode` (`Role`, `Name`, `Value`, `Enabled`, `Children`). `Role` is the control's type name and `Name` its `Key` (the type name when it has none); `Value` is a `Label`'s text, and a password `TextInput` reports the fixed redaction token `"••••"` whatever text the control holds, so a semantic-snapshot assertion can never leak a captured password. The snapshot does not read `Control.Accessibility`, so roles and names set there are not visible in it.

`FocusedControl` exposes the application's currently focused control directly, without needing to walk `CaptureSemantics()`'s tree to find it.

### Exporting a frame as SVG

```csharp
string svg = app.CaptureFrame().ToSvg();                       // in a test
string live = await application.CaptureSvgAsync();             // from a running Application
string custom = SvgExport.ToSvg(cells, new Size(80, 24), new SvgExportOptions { Background = "#fdf6e3", Foreground = "#586e75" });
```

`SvgExport.ToSvg` renders a frame as a standalone SVG document. It writes one `<rect>` per run of cells with a non-default background and one `<text xml:space="preserve">` per run of cells sharing a style; runs of wide glyphs are stretched across their columns with `textLength`, and every run of two or more columns carries a `textLength` too so the grid stays aligned whatever monospace font the viewer substitutes. Default colours come from `SvgExportOptions` (`Background`, `Foreground`), ANSI colours 0-15 from its `Palette16` (the xterm defaults unless you replace all sixteen entries), and indices 16-255 from the xterm 6x6x6 cube and grey ramp. Reverse swaps the resolved colours, bold/italic/underline/strike/overline map to the matching SVG attributes (underline styles other than single use `text-decoration-style`), dim becomes `opacity="0.5"`, hidden cells draw no text, and hyperlinks become `<a href>`. All text, titles and URLs are XML-escaped, and characters XML cannot carry are replaced with U+FFFD. `CellWidth`, `LineHeight`, `FontSize` and `FontFamily` set the geometry; `Title` adds an SVG `<title>`.

`TerminalSession.CaptureFront()` returns the same data as an owned `FrameCapture` (`Cells`, `Size`, `Cursor`), which `SvgExport.ToSvg(FrameCapture)` also accepts. `Application.CaptureSvgAsync` takes that capture on the dispatcher, so it is safe to call from any thread while the application runs. It exports the cells of the last frame the terminal received, not a fresh render.

### Disposing

`await app.DisposeAsync()` requests exit, waits (up to five seconds) for the real run loop to return, then disposes the underlying `Application`. Disposing is safe even if you never call it explicitly through `PumpUntilIdleAsync` first - it tears down whatever state the loop is in.

## Recording a session as asciinema

`RecordingTransport` wraps any `ITerminalTransport` and writes everything that crosses it to a stream as an [asciinema v2](https://docs.asciinema.org/manual/asciicast/v2/) `.cast` file. It lives in `DotTui` itself, so it works against the real terminal as well as `TestTerminal`; hand it to an application through `ApplicationOptions.TransportFactory`:

```csharp
await using var cast = File.Create("demo.cast");
var options = new ApplicationOptions
{
    TransportFactory = (terminalOptions, ct) =>
        new ValueTask<ITerminalTransport>(new RecordingTransport(SystemTerminalTransport.Open(terminalOptions), cast)),
};
await using var app = new Application(options);
await app.RunAsync(root);
```

The header line (`{"version":2,"width":W,"height":H,"timestamp":<unix>,"env":{"TERM":…}}`) is written when the session first enters the terminal. Then every successful `WriteAsync` becomes `[t,"o",data]`, and every change of the size reported by `GetSize` becomes `[t,"r","WxH"]`; `t` is seconds since the header, to the microsecond. Data is decoded as UTF-8 with replacement, and a multi-byte character split across two writes is joined rather than replaced. Every event is flushed as it is recorded, so a crashed run still leaves a playable file. Disposing the transport disposes the wrapped transport but never `output`; open and close that stream yourself.

`RecordingOptions` has three members. `RecordInput` (default `false`) also records input as `[t,"i",data]`; leave it off unless you need it, because the recording would then contain typed passwords. `TimeProvider` (default `TimeProvider.System`) supplies the timestamp and event times, so passing a `ManualTimeProvider` gives byte-for-byte reproducible casts in tests (its `GetUtcNow` is a fixed epoch plus the manual time elapsed). `Env` replaces the header's `env` object; by default it holds only `TERM` from the process environment (`xterm-256color` when unset). A failure of the output stream propagates as an exception from the transport call that triggered it.

Play a recording with `asciinema play demo.cast`, or convert it with any tool that reads v2 casts.

## A complete example

Putting the pieces together - build a control tree, drive a keypress through it, and capture both a frame and a semantic snapshot:

```csharp
var clicked = 0;
var button = new Button("Go", new Command("go", _ =>
{
    clicked++;
    return ValueTask.CompletedTask;
}));

await using var app = new TestApplication(new Column([button]), new Size(20, 3));

app.SendKey(new KeyEvent(Key.Tab));   // Tab focuses the (only) button
await app.PumpUntilIdleAsync();
app.SendKey(new KeyEvent(Key.Enter)); // Enter activates the focused button
await app.PumpUntilIdleAsync();

// clicked == 1: the command ran through real focus tracking and key dispatch.
var frame = app.CaptureFrame();
var semantics = app.CaptureSemantics();
```

Nothing here differs from what your button would do driven by a real terminal - `SendKey` produced real CSI-u bytes, the real `InputParser` decoded them, and the real `Application` moved focus and dispatched the activation. See [the application model](concepts/application-model.md) for `Command`/`Dispatcher` semantics, and [Retained-mode controls](widgets/retained-controls.md) for the full `Button`/`Column` catalog used above.
