# Terminal sessions

[Immediate mode](../getting-started/immediate-mode.md) introduced `TerminalSession.OpenAsync` as the entry point for an explicit read/draw loop. This chapter covers what actually happens underneath that call: transport selection, raw-mode ownership, and how the session learns what the connected terminal actually supports.

## Opening and owning a session

```csharp
public static ValueTask<TerminalSession> OpenAsync(TerminalOptions options, CancellationToken cancellationToken = default);
public static ValueTask<TerminalSession> OpenAsync(ITerminalTransport transport, TerminalOptions options, CancellationToken cancellationToken = default);
```

The parameterless-transport overload calls `SystemTerminalTransport.Open(options)` to pick a real transport and delegates to the explicit-transport overload. Only one session over the system transport may be active per process: `OpenAsync` uses an `Interlocked.CompareExchange` on a process-wide owner flag, and a second concurrent open throws `TerminalOwnershipException` without touching any terminal state. A session over a test, stream or network transport takes no lease, so those may coexist. On success, `OpenAsync` calls `transport.EnterAsync(TerminalMode.Raw, ...)` to put the terminal into raw mode, then enables the session modes (below) and, if the transport reports `IsInteractive`, writes every query from `CapabilityNegotiator.BuildQueries()` before returning. Disposing the session (`await using`) calls `ExitAsync` then `DisposeAsync` on the transport and releases the ownership flag, so a failed or completed session never leaves the terminal owned.

`TerminalOptions` is a `sealed record` with these settings:

| Property | Default | Controls |
|---|---|---|
| `OutputMode` | `Auto` | `Interactive` requires a real interactive terminal (throws `TerminalUnavailableException("NotInteractive", ...)` otherwise); `Plain` forces the non-interactive stream transport; `Auto` picks `Plain` when either handle is redirected or `TERM=dumb` |
| `ViewportMode` | `Fullscreen` | `Fullscreen`, `Inline`, or `Fixed` |
| `InlineHeight` | `10` | Row budget when `ViewportMode` is `Inline` |
| `FixedArea` | `new(0, 0, 80, 24)` | Region used when `ViewportMode` is `Fixed` |
| `ColorMode` | `Auto` | `None`, `Ansi16`, `Ansi256`, `TrueColor`, or negotiated |
| `EnableMouse` / `EnableBracketedPaste` / `EnableFocusEvents` | `true` | Whether to request the corresponding optional terminal feature |
| `EnablePixelMouse` | `false` | Ask for SGR-pixel mouse coordinates (DEC mode 1016). Used only when `EnableMouse` is on, the terminal reports support and the cell pixel size is known; otherwise the session stays in cell mode. `MouseEvent.PixelPosition` then carries the pixel position |
| `KittyKeyboardFlags` | `DisambiguateEscapeCodes` | The Kitty keyboard protocol flags pushed with `CSI > flags u` once the terminal reports support; `None` never pushes. With `ReportEventTypes`, releases reach only the controls that set `WantsKeyRelease`. See [Keyboard protocol](keyboard-and-keybindings.md#keyboard-protocol) |
| `ModifyOtherKeysFallback` | `false` | Ask for xterm's modifyOtherKeys (`CSI > 4 ; 2 m`) when the terminal answered the device-attributes query without speaking the Kitty protocol, so Shift+Enter and Ctrl+- work in tmux and xterm |
| `EscapeTimeout` | `35 ms` | How long a lone `ESC` byte waits for the rest of a sequence before it is delivered as the Escape key. The session hands it to its input parser; a longer wait keeps Alt+key and fragmented sequences together over a slow link, a shorter one makes Escape feel immediate |
| `ExitInputDrain` | `ExitInputDrain.WhenReleaseEventsEnabled` | Whether disposal reads and discards in-flight input after the modes are unwound: `Max` 1 s, `Idle` 50 ms, only when the session pushed `ReportEventTypes`. `ExitInputDrain.None` never drains. See [the exit drain](keyboard-and-keybindings.md#the-exit-drain) |
| `TimeProvider` | `TimeProvider.System` | Clock used by the session's input parser (see below); `Application` passes its own selected clock here so negotiation, input-ambiguity timeouts and animation share one clock |
| `PlainSize` | `new(80, 24)` | Fallback size for the non-interactive `StreamTerminalTransport` |

Once open, `session.Size` reflects the transport's current `TerminalSize`, and `session.Capabilities` exposes the negotiated `TerminalCapabilities` (below). `ReadEventAsync` permits exactly one outstanding consumer - a concurrent second call throws `InvalidOperationException`. Internally it polls the transport for live size changes every 100ms (`ResizePollInterval`), feeds read bytes through the input parser, and surfaces whatever `TerminalEvent` falls out, including the `CapabilitiesChangedEvent` raised when a queued capability reply resolves after negotiation has already handed back an initial `TerminalCapabilities`.

## `ITerminalTransport`

```csharp
public interface ITerminalTransport : IAsyncDisposable
{
    bool IsInteractive { get; }
    TerminalSize GetSize();
    ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default);
    ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default);
    ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default);
    ValueTask ExitAsync(CancellationToken cancellationToken = default);
}
```

`TerminalSession` never talks to the OS directly - every read, write, size query and mode transition goes through this interface, which is why `DotTui.Testing`'s `TestTerminal` (see [Testing your app](../testing.md)) can stand in for a real terminal without any conditional test-only code in the session itself.

Three transports ship in `DotTui` itself:

- **`StreamTerminalTransport`** wraps an arbitrary `Stream` plus an explicit size (or size callback), for non-interactive output (redirected stdout, log capture) or caller-supplied connected byte streams. Its constructors take `leaveOpen` (whether disposing the transport also disposes the stream, `false` by default) and `isInteractive` (`true` by default; the plain-mode transport passes `false`). `EnterAsync`/`ExitAsync` are no-ops; a non-readable stream's `ReadAsync` blocks until canceled rather than throwing, so `TerminalSession`'s periodic resize poll can still cancel it cleanly instead of mistaking "cannot read" for "terminal closed".
- **`SystemTerminalTransport`** is what `TerminalSession.OpenAsync(TerminalOptions, ...)` actually opens. Its static `Open(TerminalOptions)` decides, from `OutputMode` and `Console.IsOutputRedirected`/`Console.IsInputRedirected`, whether to hand back a plain `StreamTerminalTransport` over `Console.OpenStandardOutput()` or one of the three native transports below, selected by `RuntimeInformation.IsOSPlatform`.
- **`RecordingTransport`** decorates any other transport and writes the session as an asciinema `.cast` stream; see [Recording a session as asciinema](../testing.md#recording-a-session-as-asciinema).

## The three native transports

The three per-platform transports (`WindowsTerminalTransport`, `LinuxTerminalTransport` and `DarwinTerminalTransport`) are internal: you reach them through `SystemTerminalTransport.Open`, never by name. All implement `ITerminalTransport` directly against OS APIs - no managed `Stream`/`Console` wrapper sits in between, so raw mode is real and restoration is guaranteed on every exit path.

**Linux and Darwin are structurally identical**, differing only in native constants and one syscall family:

- Both use direct libc P/Invoke: `tcgetattr`/`tcsetattr` to snapshot and apply raw mode, `ioctl(TIOCGWINSZ)` for size, `poll` to multiplex stdin against two self-pipes (a cancellation "wake" pipe and a signal pipe), and `read`/`write` on fd 0/1 directly.
- `ApplyRawMode` clears `IXON`/`ICRNL`/`BRKINT`/`INPCK`/`ISTRIP`/`IGNBRK` on the input flags, `OPOST` on the output flags, forces 8-bit characters, clears `ECHO`/`ICANON`/`IEXTEN`/`ISIG` on the local flags, and sets `VMIN=1`/`VTIME=0` - canonical raw mode with `ISIG` disabled, so Ctrl-C arrives as an input key rather than a signal to the process.
- Both install signal handlers for `SIGTERM`, `SIGHUP`, `SIGTSTP` and `SIGCONT` via an `UnmanagedCallersOnly` handler that does nothing but write one byte to a self-pipe (async-signal-safe: no managed allocation, no exceptions). The actual handling runs on the `poll` loop thread: `SIGTERM`/`SIGHUP` restore the terminal mode and signal orderly shutdown (`ReadAsync` returns 0); `SIGTSTP` restores the mode, raises `SIGSTOP` on itself (uncatchable - the process actually stops until `SIGCONT`), then reapplies raw mode on resume; `SIGCONT` alone just reapplies raw mode and keeps reading.
- The only real difference is pipe creation: Linux uses `pipe2` with `O_CLOEXEC` in one call; Darwin has no `pipe2`, so it calls `pipe()` then `fcntl(F_SETFD, FD_CLOEXEC)` on each end separately. Signal numbers also differ by platform (e.g. `SIGSTOP` is `19` on Linux, `17` on Darwin) via each transport's own `LinuxNative`/`DarwinNative` constants.

**`WindowsTerminalTransport`** is unrelated in mechanism: it opens dedicated `CONIN$`/`CONOUT$` handles via `CreateFileW`, snapshots both console modes and both code pages, switches the process to UTF-8 (`SetConsoleCP`/`SetConsoleOutputCP(65001)`), and enables `ENABLE_VIRTUAL_TERMINAL_INPUT` on input plus `ENABLE_VIRTUAL_TERMINAL_PROCESSING`/`ENABLE_PROCESSED_OUTPUT` on output while clearing `ENABLE_LINE_INPUT`/`ENABLE_ECHO_INPUT`/`ENABLE_PROCESSED_INPUT`/`ENABLE_QUICK_EDIT_MODE`. A console that doesn't support VT processing fails fast with `TerminalUnavailableException("VtModeUnavailable", ...)` rather than silently degrading. Reads run on a dedicated thread reading the owned `CONIN$` duplicate, because `Console.OpenStandardInput()`'s cooperative cancellation does not reliably interrupt a blocking console read; cancellation instead uses `CancelIoEx` against that thread's pending read. `GetSize()` reads `GetConsoleScreenBufferInfo`'s window rectangle rather than the full buffer size.

All three restore every mode/handle/code page they changed, in reverse order, on `ExitAsync`/`DisposeAsync` - this is the same per-process ownership lease `TerminalSession.OpenAsync` enforces at a higher level via `TerminalOwnershipException`.

A transport that cannot take the terminal throws `TerminalUnavailableException`, whose `Reason` names why: `NotInteractive` (an explicit `OutputMode.Interactive` with redirected handles), `NoTty` and `RawModeFailed` (POSIX), `NoConsole`, `Utf8CodePageFailed` and `VtModeUnavailable` (Windows).

## Session modes

When the transport is interactive, `TerminalSession.OpenAsync` enables these modes in this order, and `DisposeAsync` (and `SuspendAsync`) unwinds exactly the ones it enabled, strictly in reverse:

| Order | Enable | Disable | When |
| --- | --- | --- | --- |
| 1 | `CSI ? 1049 h` + `CSI 2 J` | `CSI ? 1049 l` | `ViewportMode.Fullscreen` only |
| 2 | `CSI ? 25 l` (hide cursor) | `CSI ? 25 h` | always |
| 3 | `CSI ? 7 l` (no auto-wrap) | `CSI ? 7 h` | always |
| 4 | `CSI ? 1006 h`, `CSI ? 1003 h` | `CSI ? 1003 l`, `CSI ? 1006 l` | `EnableMouse` |
| 5 | `CSI ? 1004 h` | `CSI ? 1004 l` | `EnableFocusEvents` |
| 6 | `CSI ? 2004 h` | `CSI ? 2004 l` | `EnableBracketedPaste` |
| 7 | `CSI > flags u` (Kitty keyboard push; `flags` is `TerminalOptions.KittyKeyboardFlags`, 1 by default) | `CSI < u` | once `KittyKeyboard` is `Supported` and the flags are not `None`; sent at the start of the next frame, never mid-frame |
| 8 | `CSI > 4 ; 2 m` (xterm modifyOtherKeys, level 2) | `CSI > 4 ; 0 m`, before Kitty's `CSI < u` | only with `ModifyOtherKeysFallback`, `ModifyOtherKeys` `Supported` and `KittyKeyboard` not `Supported`; sent at the start of the next frame. If the Kitty protocol turns out to be supported later, the frame that pushes Kitty writes `CSI > 4 ; 0 m` first, so only one of the two is ever on |
| 9 | `CSI ? 2027 h` (grapheme-cluster widths) | `CSI ? 2027 l` | once `GraphemeClustering` is `Supported`; sent at the start of the next frame |
| 10 | `CSI ? 2031 h` (colour-scheme change reports) | `CSI ? 2031 l` | once `ThemeReports` is `Supported`; each `CSI ? 997 ; 1\|2 n` report updates `Scheme` (so `Application` re-resolves its Auto theme live) and the session asks for the default background again with OSC 11 at the start of the next frame |
| 11 | `CSI ? 1016 h` (SGR-pixel mouse) | `CSI ? 1016 l` | only with `TerminalOptions.EnablePixelMouse` and `EnableMouse`, `PixelMouse` `Supported` and a known cell pixel size; otherwise the session stays in cell mode. Reports are divided by the cell size: `MouseEvent.Position` is the cell and `MouseEvent.PixelPosition` the pixel |

Each `Draw` is one write. When `SynchronizedOutput` is `Supported` and the frame writes anything, the write is wrapped in `CSI ? 2026 h` ... `CSI ? 2026 l`; if the write fails the session makes a best-effort attempt to send `CSI ? 2026 l` so the terminal is never left mid-transaction. The cursor stays hidden unless the frame called `Frame.SetCursor`; the session emits `CSI ? 25 h`/`l` only when visibility changes. The parser decodes everything the Kitty flags can ask for (event types, alternate keys, associated text, keypad keys), so any `KittyKeyboardFlags` combination is safe to push.

Only a session over `SystemTerminalTransport` takes the process-wide ownership lease; sessions over test, stream or network transports may coexist.

**Disposal order.** `DisposeAsync` tears down the presenters, unwinds the session modes (the Kitty pop is among them), then runs the exit drain, and only then restores the transport (raw mode off). The drain keeps the terminal in raw mode while it reads, so stray release reports are discarded by the session instead of being echoed or delivered to the shell. It uses `TerminalOptions.TimeProvider` for both `Idle` and `Max`.

**Suspend order.** `SuspendAsync(action)` (and `Application.SuspendAsync`, which wraps it) unwinds the session modes exactly as disposal does, strictly in reverse (the Kitty or modifyOtherKeys pop included), then leaves raw mode and runs `action` with the terminal in the state the shell expects. It does not run the exit drain and keeps the transport. Afterwards, even when `action` throws or is canceled, it re-enters raw mode, re-enables the modes it had enabled, re-arms the deferred ones (Kitty, modifyOtherKeys, grapheme clustering, theme reports, SGR-pixel mouse) for the next frame, and forces the next `Draw` to repaint every cell. If both the action and the restore fail, the two exceptions arrive together in an `AggregateException`. A caller that owns an event loop must stop calling `ReadEventAsync` for the duration, which `Application.SuspendAsync` does; the stop-the-process variant, `Application.SuspendProcessAsync`, runs `kill(0, SIGSTOP)` as the action (see [The application model](application-model.md#suspending)).

## Colour depth

`session.EffectiveColorMode` is the depth frames are encoded at, and the session's internal ANSI encoder reduces every colour through `ColorQuantizer.Quantize` first. The first matching rule wins:

1. An explicit `TerminalOptions.ColorMode` other than `Auto`.
2. A non-empty `NO_COLOR`: `None` (decorations are kept, no colour codes are written).
3. Negotiated `TrueColor == Supported`.
4. `COLORTERM` of `truecolor` or `24bit`.
5. An identified terminal that is known to support true colour (Kitty, WezTerm, Ghostty, iTerm2, Windows Terminal, foot, Alacritty, VS Code, xterm.js).
6. Windows.
7. `TERM` containing `256color`: `Ansi256`.
8. Otherwise `Ansi16`, emitted as `30-37`/`90-97` and `40-47`/`100-107`.

The mode is recomputed on every capability change (for example when XTVERSION identifies the terminal), and a change forces a full repaint. An explicit `ColorMode.TrueColor` still emits `38;2` under `NO_COLOR`.

## Window title, notifications and progress

- **Title.** `session.SetTitle(string?)` (and `Application.Title`) sets the window title with `OSC 2`. The first call saves the terminal's title (`CSI 22 ; 0 t`); disposal restores it (`CSI 23 ; 0 t`) before any mode is unwound. Control characters are removed, the title is capped at 256 UTF-16 units, and `null` sets an empty title. Nothing is written on a plain transport.
- **Notifications.** `session.Notify(title, body)` (and `Application.NotifyAsync`) uses the identified terminal's protocol: kitty `OSC 99`, foot, Ghostty and WezTerm `OSC 777` (`;` in the fields becomes `,`), iTerm2, Windows Terminal and ConEmu `OSC 9`. It returns `false` and sends nothing for any other terminal.
- **Progress.** `session.SetProgress(TerminalProgressState, percent)` (and `Application.SetProgressAsync`) sends `OSC 9 ; 4 ; state ; percent` on Windows Terminal, ConEmu, Ghostty, WezTerm and iTerm2, clamps the percentage to 0-100, and clears itself on disposal. It returns `false` elsewhere.

## Palette query

`session.QueryPalette()` asks the terminal for its sixteen ANSI colours with `OSC 4 ; N ; ?` for N = 0 to 15, in a single write (`ESC ] 4 ; 0 ; ? ESC \` through `ESC ] 4 ; 15 ; ? ESC \`). It is not part of the open-time probe, so a session that never calls it never sends it. Nothing is written on a plain transport; it throws `ObjectDisposedException` after disposal and `InvalidOperationException` from inside `Draw`.

Each reply (`OSC 4 ; N ; colour`, with the colour forms listed under [Capability negotiation](#capability-negotiation)) fills one entry of `TerminalCapabilities.Palette` and raises a `CapabilitiesChangedEvent`, exactly as a late OSC 10/11 reply does, so replies that arrive after open, after a long pause or in several reads are all applied and none reaches the application as input:

```csharp
session.QueryPalette();
while (session.Capabilities.Palette is not { } palette || palette.Any(c => c is null))
    await session.ReadEventAsync(ct);           // every reply arrives as a CapabilitiesChangedEvent
```

`Palette` is `null` until the first reply; after that it always has 16 entries, with `null` for each index that has not answered (a terminal that does not support OSC 4 never changes it). Every reply produces a new list, so one you already hold never changes. There is no timeout and no sentinel query: a caller that wants a fallback palette starts its own timer (pi waits 100 ms) and keeps using the event afterwards. Replies for indexes above 15 are ignored. Use the colours with `Color.ToOklch`, `Color.Mix` and `Color.ContrastRatio` (see [Styling and text](styling-and-text.md#colour-spaces)) to derive a theme from the user's own terminal colours.

## Clipboard

`Application.Clipboard` is an `IClipboard`. By default it is a `TerminalClipboard`: a local copy that is also written to the host terminal's clipboard with OSC 52 (`ESC ] 52 ; c ; <base64> ESC \`).

- **Write:** the text is stored locally first. Over 1 MiB of UTF-8 it returns `ClipboardStatus.TooLarge` and sends nothing. Apple Terminal, the Linux console and plain (non-interactive) output never receive the sequence.
- **Read:** by default a read returns the local copy (`Unavailable` when nothing was copied). With `ApplicationOptions.AllowClipboardRead = true` it sends `ESC ] 52 ; c ; ? ESC \` and waits up to one second for the terminal's reply (`Timeout` otherwise). A reply that arrives when no read is outstanding is discarded, and startup probes never query the clipboard. Replies are bounded by the 64 KiB report limit, so very large host clipboards read as nothing.
- Pass `ApplicationOptions.Clipboard` to replace it entirely, for example with a `LocalClipboard`.

## Inline viewport

`TerminalOptions { ViewportMode = ViewportMode.Inline, InlineHeight = n }` keeps the shell's scrollback and owns only a region of `h = min(InlineHeight, terminalHeight)` rows at the cursor. `session.Size` is `(width, h)`, and the alternate screen is never entered.

- **Open:** `\r`, then `\n` x (h-1), then `CSI h-1 A` (omitted when h is 1), so the region exists and the cursor is parked on its top row.
- **Draw:** cells are addressed relative to the region with `\r`, `CSI n A`/`B` for the row delta and `CSI n C` for the column. There is no cursor-position report and no absolute `CUP`. The frame ends at the cursor passed to `Frame.SetCursor`, or the region origin; a frame that changes nothing writes nothing.
- **Resize:** the session returns to the region top, erases with `CSI J`, reserves the region again and repaints in full.
- **Dispose:** the cursor moves to the line below the region, so the final frame stays in scrollback and the shell prompt follows it.
- **`WriteAbove`:** `session.WriteAbove(StyledText)` (and `await app.WriteAboveAsync(text)`, which also redraws immediately) inserts lines into the scrollback above the region. In one write (synchronised-output wrapped when supported) it returns to the region top, erases with `CSI J`, enables auto-wrap, writes the runs (quantized to the session's colour depth, `\n` as CR LF, control characters other than tab and newline dropped), ends with CR LF, disables auto-wrap again and reserves the region once more. The next frame is a full redraw. It throws `InvalidOperationException` when called inside `Draw` or on a non-inline session. On a plain (non-interactive) transport it writes the text and a newline with no escape sequences.

Pixel layers (Kitty, Sixel, iTerm2) address the screen absolutely, so they are not supported in an inline viewport; use the block presenter.

## `TerminalCapabilities` and `CapabilityState`

```csharp
public enum CapabilityState { Unknown, Supported, Unsupported }
public sealed record TerminalCapabilities(
    CapabilityState TrueColor = CapabilityState.Unknown,
    CapabilityState KittyKeyboard = CapabilityState.Unknown,
    CapabilityState KittyGraphics = CapabilityState.Unknown,
    CapabilityState Sixel = CapabilityState.Unknown,
    CapabilityState Iterm2Images = CapabilityState.Unknown,
    CapabilityState Mouse = CapabilityState.Unknown,
    CapabilityState BracketedPaste = CapabilityState.Unknown,
    CapabilityState Focus = CapabilityState.Unknown,
    int CellPixelWidth = 0,
    int CellPixelHeight = 0,
    CapabilityState SynchronizedOutput = CapabilityState.Unknown,   // DECRQM 2026
    CapabilityState GraphemeClustering = CapabilityState.Unknown,   // DECRQM 2027
    CapabilityState ThemeReports = CapabilityState.Unknown,         // DECRQM 2031
    CapabilityState PixelMouse = CapabilityState.Unknown,           // DECRQM 1016
    TerminalKind Terminal = TerminalKind.Unknown,                   // XTVERSION, else environment hint
    string? TerminalVersion = null,
    Color? DefaultForeground = null,                                // OSC 10 reply
    Color? DefaultBackground = null,                                // OSC 11 reply
    ColorScheme Scheme = ColorScheme.Unknown,                       // from OSC 11 luminance or a 997 report
    CapabilityState ModifyOtherKeys = CapabilityState.Unknown,      // inferred from the DA1 sentinel (below)
    IReadOnlyList<Color?>? Palette = null);                         // OSC 4 replies, after QueryPalette()
```

Every optional feature is a three-state fact, never a boolean: `Unknown` (not yet resolved), `Supported`, or `Unsupported`. Code that branches on a capability should treat `Unknown` conservatively (as if unsupported) rather than assuming support - this is exactly what image-protocol negotiation does (see [Images](../media/images.md)).

`Terminal` is a `TerminalKind`: `Unknown`, `Kitty`, `WezTerm`, `Ghostty`, `ITerm2`, `WindowsTerminal`, `ConEmu`, `Foot`, `Alacritty`, `VsCode`, `AppleTerminal`, `Xterm`, `Tmux`, `LinuxConsole` or `XtermJs`. It starts as a guess from the environment (`KITTY_WINDOW_ID`, `WT_SESSION`, `ConEmuANSI`, `TERM_PROGRAM`, `TERM`) and is replaced by the XTVERSION answer when one arrives.

## Capability negotiation

Negotiation is owned by `Terminal.CapabilityNegotiator`, one instance per `TerminalSession`. `OpenAsync` writes its queries as soon as the transport reports `IsInteractive`:

```csharp
public static IReadOnlyList<byte[]> BuildQueries() =>
[
    "\x1b[>c"u8.ToArray(),          // DA2: secondary device attributes
    "\x1b[?2026$p"u8.ToArray(),     // DECRQM: synchronized-output mode (2026)
    "\x1b[?u"u8.ToArray(),          // Kitty keyboard protocol flags query
    "\x1b[16t"u8.ToArray(),         // cell size in pixels (not 14t, which reports the whole text area)
    "\x1b[?2027$p"u8.ToArray(),     // DECRQM: grapheme clustering
    "\x1b[?2031$p"u8.ToArray(),     // DECRQM: colour-scheme reports
    "\x1b[?1016$p"u8.ToArray(),     // DECRQM: SGR-pixel mouse
    "\x1b[?2004$p"u8.ToArray(),     // DECRQM: bracketed paste
    "\x1b[>0q"u8.ToArray(),         // XTVERSION
    "\x1b]10;?\x1b\\"u8.ToArray(),  // default foreground
    "\x1b]11;?\x1b\\"u8.ToArray(),  // default background
    "\x1b[c"u8.ToArray(),           // DA1: primary device attributes, last: the sentinel
];
```

A DECRQM reply value of 1 or 2 resolves the matching capability to `Supported`; 0 or 4 resolves it to `Unsupported`. The XTVERSION reply (`DCS > | name(version) ST`) identifies the terminal and overrides the environment hint (`KITTY_WINDOW_ID`, `WT_SESSION`, `ConEmuANSI`, `TERM_PROGRAM`, `TERM`). OSC 10/11 replies set the default colours; the background's relative luminance below 0.5 gives `ColorScheme.Dark`, otherwise `Light`. A colour value is `rgb:R/G/B` or `rgba:R/G/B/A` (1-4 hex digits per channel, scaled to 8 bits, alpha ignored), or `#rrggbb` or `#rrrrggggbbbb`; BEL and `ESC \` both end the reply, and a value that is none of these changes nothing. A `CSI ? 997 ; 1|2 n` report sets `Scheme` directly.

Every query is bounded and self-terminating, and none of them probe or grant clipboard access. The session's `Terminal.InputParser` recognizes replies to these queries as they arrive interleaved with ordinary key/paste bytes and raises `CapabilityReplyReceived` with a `CapabilityReply(CapabilityReplyKind Kind, string RawParams)` - a reply is consumed as a report, never injected into text or misrouted as a keypress. `CapabilityNegotiator.OnReply` correlates each reply by kind: a DA2 reply of any shape only proves the terminal answers device-attribute queries at all (no portable feature bits are decoded from it); a Kitty keyboard-flags reply sets `KittyKeyboard = Supported`; a pixel-geometry reply sets `CellPixelWidth`/`CellPixelHeight` when the reported dimensions parse as positive integers.

DA1 is the last query, and a terminal answers queries in the order it receives them, so its reply is the "no more replies are coming" sentinel. When it arrives and the Kitty keyboard query has not been answered, `KittyKeyboard` resolves to `Unsupported` and `ModifyOtherKeys` to `Supported`; when the Kitty query was answered, `ModifyOtherKeys` is `Unsupported`. A reply to the Kitty query of zero flags still means the protocol is supported. `ModifyOtherKeys` is an inference, not a probe: it says the terminal has not shown it speaks the Kitty protocol, so xterm's `CSI > 4 ; 2 m` is the only richer keyboard mode left to ask for (see [Keyboard protocol](keyboard-and-keybindings.md#keyboard-protocol)).

The pixel-geometry query is `CSI 16 t`, whose reply `CSI 6 ; height ; width t` is the size of one cell. Only that reply form sets the cell size. `CSI 14 t` (reply `CSI 4 ; …`) reports the whole text area in pixels, and treating it as a cell size makes every pixel layer window-sized per cell. A terminal that does not answer `CSI 16 t` leaves both fields at `0` (unknown), and image consumers fall back to their default cell size.

`NegotiationComplete` becomes true once replies of at least three distinct kinds have arrived. `Complete()` settles what is still open: a Kitty keyboard state that is still `Unknown` becomes `Unsupported`, and every other capability is left as the replies found it, so `Unknown` still means "not answered". The session calls `Complete()` after every reply it accepts and enqueues a `CapabilitiesChangedEvent` carrying the result, so `ReadEventAsync` reports each step (including replies that arrive long after open, such as OSC 4 palette entries), and the caller can re-check `session.Capabilities` at any point without waiting for an event.

`CapabilityNegotiator.Resolve` is the general precedence rule negotiated capabilities are meant to be read through:

```csharp
public static CapabilityState Resolve(CapabilityState explicitChoice, CapabilityState negotiated, CapabilityState hint, CapabilityState baseline = CapabilityState.Unsupported) =>
    explicitChoice != CapabilityState.Unknown ? explicitChoice : negotiated != CapabilityState.Unknown ? negotiated : hint != CapabilityState.Unknown ? hint : baseline;
```

That is: an explicit caller override always wins, then a resolved negotiation answer, then a conservative environment/terminal hint (`TERM`, `COLORTERM`, `TERM_PROGRAM`, `TMUX`), then a baseline default. Negotiation never silently overrides an explicit valid option.
