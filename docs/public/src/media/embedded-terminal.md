# Embedded terminals

`DotTui.Terminal.Emulation.TerminalScreen` is a real VT/ANSI screen-state machine for embedding a child process's output inside your own application - think a terminal pane running `bash`, `htop`, or any other program that writes escape sequences. It parses a stream you feed it; it does not spawn or manage the child process itself. `DotTui.Terminal.Pty.PseudoTerminalProcess` (see [Spawning a child on a pseudo-terminal](#spawning-a-child-on-a-pseudo-terminal)) does that part.

## Feeding output

```csharp
public sealed class TerminalScreen
{
    public TerminalScreen(Size size, TerminalScreenOptions? options = null);
    public void Feed(ReadOnlySpan<byte> bytes);
    public void Resize(Size size);
    public IReadOnlyList<Cell> Capture();
}
```

`Feed` drives an incremental byte-at-a-time state machine (`Ground`/`Escape`/`Charset`/`Csi`/`Osc`/`Dcs`/`Apc`/`Pm`) that persists across arbitrary chunk boundaries - a CSI sequence split across two `Feed` calls parses correctly, mirroring the conventions `DotTui.Terminal.InputParser` uses for real keyboard/mouse input (OSC terminates on BEL or ST; DCS/APC/PM terminate on ST only). A persistent `Decoder` reassembles UTF-8 sequences split across calls, and a `TerminalLimits.MaxControlSequenceBytes` bound resets to ground on a runaway sequence rather than growing an unbounded buffer.

Unlike the input parser, `TerminalScreen` interprets terminal *output*: cursor motion, SGR styling, erase/scroll operations, alternate-screen switching, tab stops, and DEC special line-drawing characters. It maintains separate main and alternate cell buffers (`_mainCells`/`_altCells`), switching on private mode `47`/`1047`/`1049`, and a `SavedCursorState` for DECSC/DECRC (`ESC 7`/`ESC 8`).

## What it parses

The CSI dispatcher (`HandleCsi`) covers cursor movement (`A`–`F`, `G`, `` ` ``, `H`/`f`, `d`), erase (`J`/`K`/`X`), line/character insert-delete (`L`/`M`/`P`/`@`), scrolling (`S`/`T`, `r` for the scroll region), tab clearing (`g`), SGR (`m`), mode setting (`h`/`l`), and status/attribute queries (`n`, `c`). The OSC handler recognizes window-title sequences (`0`/`1`/`2`), hyperlinks (`8`), and clipboard requests (`52`). DCS/APC/PM payloads are parsed only far enough to find their terminator - their contents are read and discarded, never interpreted or forwarded to the host terminal.

Three events surface content the screen itself won't act on:

```csharp
public event Action<string>? BellRequested;
public event Action<string>? ClipboardRequested;
public event Action<string>? HyperlinkRequested;
```

A bell from the child becomes a local `BellRequested` event, not automatic audio playback; an OSC 52 clipboard write becomes `ClipboardRequested`, never applied to any real clipboard; an OSC 8 hyperlink target becomes `HyperlinkRequested`, never applied to `Style.Link` automatically. A consumer opts in to acting on any of these explicitly.

## Scrollback eviction

Scrolling the main buffer's top region up (`ScrollUp`, or a line feed off the bottom of the scroll region while `_scrollTop == 0`) captures the evicted rows into a bounded `Queue<Cell[]>`:

```csharp
public sealed record TerminalScreenOptions
{
    public int ScrollbackLines { get; init; } = 10_000;
    public long ScrollbackBytes { get; init; } = 16 * 1024 * 1024;
}
```

```csharp
private void AppendScrollback(Cell[] row)
{
    _scrollback.Enqueue(row);
    _scrollbackBytes += EstimateBytes(row);
    while ((_scrollback.Count > _options.ScrollbackLines || _scrollbackBytes > _options.ScrollbackBytes) && _scrollback.Count > 0)
        _scrollbackBytes -= EstimateBytes(_scrollback.Dequeue());
}
```

Eviction is capacity- and byte-bounded simultaneously, whichever limit is hit first (10,000 lines / 16 MiB by default). Only a whole-screen scroll-up (`top == 0`) on the *main* buffer ever feeds scrollback - restricted scroll regions, scroll-down, and the alternate screen buffer never do, matching how a real terminal's scrollback behaves. `ScrollbackLineCount` and the read-only `Scrollback` snapshot expose it to callers; `RIS` (`ESC c`), a full reset, and `ED` mode 3 (erase-scrollback) clear it.

## Isolation: DSR/DA replies never reach the real terminal

This is the load-bearing guarantee of the whole model. When the embedded child asks "where is the cursor?" (DSR, `CSI 6n`) or "what are you?" (DA, `CSI c`), `TerminalScreen` answers from its **own** virtual cursor position and identity - not the real controlling terminal's:

```csharp
private void HandleDsr(int code)
{
    if (code == 6) SendResponse($"\x1b[{_y + 1};{Math.Min(_x, Math.Max(0, Width - 1)) + 1}R");
    else if (code == 5) SendResponse("\x1b[0n");
}

private void HandleDa(bool isSecondary) => SendResponse(isSecondary ? "\x1b[>0;10;0c" : "\x1b[?1;2c");

private void SendResponse(string s) => OnResponse?.Invoke(Encoding.ASCII.GetBytes(s));
```

```csharp
/// <summary>Invoked with raw bytes that must be written back to the child process's own input stream
/// (DSR/DA replies). Never routed to the outer/real terminal - <see cref="TerminalStreamConnection"/>
/// wires this to the child stream.</summary>
public Action<ReadOnlyMemory<byte>>? OnResponse { get; set; }
```

`OnResponse` is the *only* channel a reply travels through, and `TerminalStreamConnection` wires it straight back to the child's own stream - never to the process's real controlling terminal:

```csharp
public TerminalStreamConnection(Stream stream, TerminalScreen screen, bool leaveOpen = false)
{
    _stream = stream; _screen = screen; _leaveOpen = leaveOpen;
    _screen.OnResponse = WriteResponseSync;
}
```

This is deliberate: the embedded terminal includes a DSR/DA responder that replies only to the child. A child process embedded inside your application cannot use escape-sequence queries to probe or interfere with the real terminal your application owns. Nothing the child writes can enable a mode, negotiate a capability, or read state on the outer terminal; every response it sees describes only the virtual screen you've given it.

## Connecting a stream

```csharp
public sealed class TerminalStreamConnection : IAsyncDisposable
{
    public TerminalStreamConnection(Stream stream, TerminalScreen screen, bool leaveOpen = false);
    public ValueTask<int> ReadAsync(CancellationToken token = default);
}
```

`ReadAsync` reads one chunk from the connected stream, feeding it to `Feed` on success or calling `Screen.Disconnect()` on end-of-stream (`IsDisconnected` then reports `true`, and `Capture()` continues to return the last rendered screen). You drive the read loop yourself - typically in a background task pumping `ReadAsync` until it reports disconnection or your own cancellation fires.

### Pipes versus pseudo-terminals

A child attached through a pseudo-terminal has the kernel's line discipline between it and you, and its default `onlcr` setting turns every `\n` the child writes into `\r\n`. A child started with `Process` and redirected standard output writes to a plain pipe, so a bare `\n` arrives unchanged. `TerminalScreen` treats a bare LF the way a real VT does (down one row, same column), so line-oriented output from a piped child stair-steps across the screen.

For a piped child, switch the screen into newline mode (LNM, ANSI mode 20) before feeding it. In this mode LF, VT and FF also return the cursor to column 0, which is the job `onlcr` would have done. `CSI 20 l` switches it off, and `RIS` (`ESC c`) resets it:

```csharp
var screen = new TerminalScreen(new Size(78, 20));
screen.Feed("\x1b[20h"u8); // child is on a pipe: no tty line discipline to translate \n
```

Leave LNM off for a child on a real pseudo-terminal. Its output already contains `\r\n`, and a full-screen program that writes a bare LF expects the column to be kept.

## Spawning a child on a pseudo-terminal

```csharp
public sealed record PtyStartInfo(string FileName, IReadOnlyList<string> Arguments, Size Size)
{
    public string? WorkingDirectory { get; init; }
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }
}

public sealed class PseudoTerminalProcess : IAsyncDisposable
{
    public static PseudoTerminalProcess Start(PtyStartInfo info);
    public Stream Stream { get; }
    public int ProcessId { get; }
    public void Resize(Size size);
    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);
    public void Kill();
}
```

`PseudoTerminalProcess.Start` runs the program with a real pseudo-terminal as its stdin, stdout, stderr and controlling terminal, so it behaves as it would in a terminal emulator: `isatty` is true, line editing and job control work, Ctrl+C written to `Stream` becomes `SIGINT` for the foreground job, and `Resize` delivers `SIGWINCH` with the new size. `Stream` reads the child's output as raw VT bytes and writes keyboard input to it. Reads report end of stream once the child and everything it started has closed the terminal.

- `Arguments` excludes the program name. A bare `FileName` is searched on the parent's `PATH`.
- The child inherits the parent's environment. `TERM` is set to `xterm-256color` because the parent's `TERM` describes the parent's terminal; put `TERM` in `Environment` to choose another value. A null value in `Environment` removes the variable.
- `WaitForExitAsync` returns the exit code, or 128 plus the signal number when the child died from a signal.
- `Kill` sends `SIGHUP` to the child's whole process group. `DisposeAsync` does the same, waits up to two seconds, then sends `SIGKILL`, so a child that ignores hang-up is still removed, and then closes the terminal.

On Linux and macOS the child is created with `posix_spawnp` and `POSIX_SPAWN_SETSID`; the runtime never calls `fork`. The child starts with default signal dispositions and an empty signal mask. Setting `WorkingDirectory` needs `posix_spawn_file_actions_addchdir_np` (glibc 2.29 or later, macOS 10.15 or later, recent musl); `Start` throws `PlatformNotSupportedException` when the C library lacks it, or lacks `POSIX_SPAWN_SETSID`.

On Windows the child runs on a ConPTY pseudo-console (Windows 10 version 1809 or later; `Start` throws `PlatformNotSupportedException` before that). `Arguments` are joined into one command line with the standard argv quoting rules, so each element reaches the child as a single argument. `Kill` calls `TerminateProcess` and the exit code is the process's own. Disposal follows the sequence ConPTY needs to avoid its documented close-time hang: close the input pipe, call `ClosePseudoConsole` on a background thread while the output pipe is drained to end of file, then close the output pipe and, if the child is still running after two seconds, terminate it. ConPTY itself prefixes a child's output with a few VT initialisation sequences and may rewrite its output; feed it to a `TerminalScreen` rather than treating it as raw program output.

Pair the stream with a screen to display the child:

```csharp
await using var process = PseudoTerminalProcess.Start(new PtyStartInfo("/bin/sh", [], new Size(80, 24)));
var screen = new TerminalScreen(new Size(80, 24));
await using var connection = new TerminalStreamConnection(process.Stream, screen, leaveOpen: true);
while (await connection.ReadAsync() > 0) { /* screen now holds the latest output */ }
```

## EmbeddedProcess: a child and its screen together

```csharp
public sealed class EmbeddedProcess : IAsyncDisposable
{
    public static EmbeddedProcess Start(PtyStartInfo info, TerminalScreenOptions? screenOptions = null);
    public TerminalScreen Screen { get; }
    public PseudoTerminalProcess Process { get; }
    public Task<int> Completion { get; }
    public event Action? OutputReceived;
    public ValueTask WriteInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default);
    public void Resize(Size size);
}
```

`EmbeddedProcess.Start` runs the program on a pseudo-terminal and starts reading its output into `Screen` immediately, so nothing is lost before a view is attached. `WriteInputAsync` queues bytes for the child and writes them in call order. `Completion` yields the exit code once the child has exited and its last output has been applied to the screen. `Resize` resizes the screen and the child's terminal together. `DisposeAsync` stops the child exactly as `PseudoTerminalProcess.DisposeAsync` does.

```csharp
await using var shell = EmbeddedProcess.Start(new PtyStartInfo("/bin/sh", [], new Size(80, 24)));
await shell.WriteInputAsync("echo ok\r"u8.ToArray());
// shell.Screen soon shows a row containing "ok"
```

## Rendering it

```csharp
public sealed class TerminalView : Control
{
    public TerminalScreen Screen { get; }
    public TerminalView(TerminalScreen screen);
    public TerminalView(EmbeddedProcess process);
}
```

`TerminalView` is a retained `Control` wrapper: its `RenderCore` calls `Screen.Capture()` and blits the resulting cells into its own `Bounds` one-for-one, clipped to whichever of the view's bounds or the screen's own size is smaller. Compose it into a control tree like any other control - see [the application model](../concepts/application-model.md) for how `Control.RenderCore` fits into the retained render pipeline.

The `TerminalScreen` constructor gives a display-only view. The `EmbeddedProcess` constructor gives an interactive one (the view does not own the process; dispose it yourself):

- It is focusable, and a mouse press focuses it.
- When arranged, it resizes the child's terminal and screen to its bounds, so the child redraws for the space it has. Give it `LayoutStyle { FlexGrow = 1 }` inside a `Column` or `Row`, or it is measured at zero size.
- It repaints whenever the child produces output, and shows the child's cursor (while focused and visible).
- While focused it forwards keys, pastes and mouse events to the child, encoded by `VtInputEncoder` for the child's current modes (below). It consumes every key, including Tab, Escape and Ctrl+C, because the child owns them. To leave the terminal, claim a chord with `OnPreviewKey` on an ancestor: preview runs from the root down, before the view sees the key. The Gallery's terminal page does this with Ctrl+].
- A paste reaches the view as one block (through `Control.OnPaste`) rather than as individual key presses, so the bracketed-paste markers can be added around it.

## Input encoding

```csharp
public static class VtInputEncoder
{
    public static byte[] EncodeText(string text);
    public static byte[] EncodePaste(string text, TerminalScreen screen);
    public static byte[]? EncodeKey(KeyEvent key, TerminalScreen screen);
    public static byte[]? EncodeMouse(MouseEvent mouse, Rect viewBounds, TerminalScreen screen);
}
```

`VtInputEncoder` is pure: it returns the bytes and writes nothing. The screen argument supplies the child's modes through `TerminalScreen.IsDecModeEnabled(int mode)`, which reports `CSI ? n h` / `l` state (with the power-on defaults: autowrap and cursor visibility on, everything else off).

| Input | Bytes |
| --- | --- |
| Printable text | UTF-8 |
| Enter, Tab, Escape | `CR`, `HT`, `ESC` |
| Shift+Tab | `CSI Z` |
| Backspace, Ctrl+Backspace | `DEL` (0x7f), `BS` (0x08) |
| Ctrl+A .. Ctrl+Z | 0x01 .. 0x1a (so Ctrl+C is `ETX` and the child's line discipline raises `SIGINT`) |
| Ctrl+Space, Ctrl+`[` `\` `]` `^` `_` | 0x00, 0x1b, 0x1c, 0x1d, 0x1e, 0x1f |
| Alt+key | `ESC` followed by the key's bytes |
| Up, Down, Right, Left | `CSI A` .. `CSI D`, or `SS3 A` .. `SS3 D` when the child set application cursor keys (mode 1) |
| Home, End | `CSI H`, `CSI F`, or `SS3 H`, `SS3 F` in application cursor mode |
| Insert, Delete, PageUp, PageDown | `CSI 2~`, `CSI 3~`, `CSI 5~`, `CSI 6~` |
| F1 .. F4 | `SS3 P` .. `SS3 S` |
| F5 .. F12 | `CSI 15~` `17~` `18~` `19~` `20~` `21~` `23~` `24~` |
| F13 .. F20 | `CSI 25~` `26~` `28~` `29~` `31~` `32~` `33~` `34~` |
| Modified arrows, Home, End, F1 .. F4 | `CSI 1 ; m X` |
| Modified Insert, Delete, PageUp, PageDown, F5 and up | `CSI n ; m ~` |
| Paste | the text, wrapped in `CSI 200~` ... `CSI 201~` when the child enabled bracketed paste (mode 2004); an embedded `CSI 201~` is removed |
| Mouse | SGR report `CSI < b ; column ; row M` (`m` for a release) with 1-based cell coordinates relative to the view |

`m` is 1 plus Shift (1), Alt (2), Control (4) and Meta or Super (8). Key releases and keys with no terminal encoding (for example Ctrl+digit, F21 and up) produce no bytes.

Mouse events are forwarded only when the child asked for them: it must have enabled SGR encoding (1006) and a tracking mode. Mode 1000 reports presses, releases and the wheel; 1002 adds drags; 1003 adds plain movement. Without 1006 nothing is forwarded, because the legacy encoding cannot address wide screens. In that case the event is left to the host application, so a click still focuses the view. The button code is 0, 1, 2 for left, middle, right, plus 32 for drags, 4 for Shift, 8 for Alt and 16 for Control; the wheel is 64 (up) and 65 (down); plain movement is 35.

## Limits

- **Controlling terminal on macOS.** The child is a session leader (`POSIX_SPAWN_SETSID`) that opens the slave device as its standard input. Linux makes that device the child's controlling terminal, which is what makes Ctrl+C and job control work. This has not been verified on macOS, where the open may leave the child without a controlling terminal (`tty` prints `not a tty`, Ctrl+C does not interrupt). If you see that, send `SIGINT` to the foreground process group yourself.
- **musl.** `POSIX_SPAWN_SETSID` needs a recent musl; `Start` throws `PlatformNotSupportedException` when the C library rejects the flag.
- **Windows.** ConPTY reformats a child's output (it repaints the screen and may insert its own sequences), so always interpret it with a `TerminalScreen`. The ConPTY backend is exercised only by the Windows lanes of the native workflow, not by the Linux development environment.
- **DevTools claims F11 and F12.** With `ApplicationOptions.DevTools` on, the application consumes F11 and F12 before the focused view sees them (see [DevTools](../concepts/devtools.md)), so the child never receives those two keys. With it off, they are forwarded like any other key.
