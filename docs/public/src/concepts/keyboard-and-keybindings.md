# Keyboard and keybindings

This chapter covers how key presses reach a dotTUI application: the terminal keyboard protocols the session negotiates, and (in the sections that follow it) how keys are named and bound to commands.

## Keyboard protocol

A terminal normally reports keys as legacy bytes: Enter and Shift+Enter are both `CR`, Ctrl+I is Tab, a lone Escape is a prefix that might start a sequence. The Kitty keyboard protocol replaces that with unambiguous `CSI u` reports, and a session asks for it when the terminal supports it. `TerminalOptions.KittyKeyboardFlags` chooses what to ask for:

| Flag | Value | Effect |
| --- | --- | --- |
| `DisambiguateEscapeCodes` | 1 | Keys with no unambiguous legacy encoding (Shift+Enter, Alt+Enter, Escape, Ctrl+letter combinations) arrive as `CSI u` |
| `ReportEventTypes` | 2 | Repeat and release events arrive, as `KeyEvent.Action` |
| `ReportAlternateKeys` | 4 | The shifted key and the key at the same physical position on a PC-101 layout arrive as `KeyEvent.KittyAlternateKey` and `KeyEvent.KittyBaseKey` |
| `ReportAllKeysAsEscapeCodes` | 8 | Every key, including plain text, Enter, Tab and Backspace, arrives as `CSI u` |
| `ReportAssociatedText` | 16 | The text a key produces arrives with it, as `KeyEvent.Text` (the protocol defines this flag only together with 8) |

The default is `DisambiguateEscapeCodes`; `None` never pushes anything. The session writes `CSI > flags u` with the first frame after the terminal answers the Kitty query, and `CSI < u` when it closes or suspends (see [Session modes](terminal-sessions.md#session-modes)).

```csharp
var options = new TerminalOptions
{
    KittyKeyboardFlags = KittyKeyboardFlags.DisambiguateEscapeCodes
        | KittyKeyboardFlags.ReportEventTypes
        | KittyKeyboardFlags.ReportAlternateKeys,
};
```

### What the parser decodes

`InputParser` decodes the whole `CSI code[:shifted[:base]] ; modifiers[:event] ; text u` form, whichever flags were pushed:

- **Event type.** The sub-field after the modifiers is `1` (press, the default), `2` (repeat) or `3` (release). It is read on `CSI u` and on the legacy functional forms (`CSI 1 ; mods:event A`, `CSI n ; mods:event ~`, F1 to F4), so an arrow-key release is a `Release`, never a second press.
- **Associated text.** The third field is colon-separated code points. It fills `KeyEvent.Text` for a character key (`shift+a` is `CSI 97 ; 2 ; 65 u`, so `Text` is `A`; `alt+a` can arrive as `CSI 0 ; ; 229 u`, so `Text` is `å`). A key without a text field keeps the text of its own code point. A text field with a control character, a surrogate or a malformed code point is ignored.
- **Alternate keys.** `KittyAlternateKey` is the shifted key and `KittyBaseKey` the base-layout key. `Text` is always the key's own character, never the base-layout key, so Ctrl+С on a Russian layout is a Cyrillic `Text` with `KittyBaseKey` `99`.
- **Keypad keys.** The private-use codes 57399 to 57416 are `Key.Character` with the ASCII text the key types: `0` to `9`, `.`, `/`, `*`, `-`, `+`, `=` and `,`. KP_Enter (57414) is `Key.Enter`; the keypad navigation keys 57417 to 57426 are `Left`, `Right`, `Up`, `Down`, `PageUp`, `PageDown`, `Home`, `End`, `Insert` and `Delete`. F13 to F24 (57376 to 57387) are `Key.F13` to `Key.F24`.
- **Keys with no `Key`.** KP_Begin (57427, `CSI [1;mods] E`), the media keys (57428 to 57440), the lone modifier keys (57441 to 57454), the lock, print-screen, pause and menu keys (57358 to 57363) and F25 to F35 are consumed: they produce no event and no `InputRejectedEvent`.

The code table is the one in the [Kitty keyboard protocol specification](https://sw.kovidgoyal.net/kitty/keyboard-protocol/#functional-key-definitions).

A bare Escape followed immediately by a sequence introducer (`ESC ESC [`, `ESC ESC O`, `ESC ESC ]`, `ESC ESC P`, `ESC ESC _`) is an Escape key press followed by that sequence. WezTerm reports an Escape press as a bare `ESC` and its release as `CSI 27 ; 1:3 u`; read as Alt+Escape, the rest of the sequence would be typed as text.

### Release events

Turning on `ReportEventTypes` must not change how an existing application behaves, and nearly every control was written for presses alone. So releases are opt-in per control: `Control.WantsKeyRelease` (`false` by default, settable only at construction). `Application` delivers a `KeyAction.Release` event along the focus chain, from the root to the focused control through `OnPreviewKey` and back through `OnKey`, to the controls that set it and to no others. No application fallback sees a release: Tab does not move focus, Shift+F10 does not open a context menu, Escape does not close an overlay and `Keymap` chords do not fire. Presses and repeats are unaffected.

```csharp
public sealed class HoldToTalk : Control
{
    public HoldToTalk() { Focusable = true; }
    protected override bool OnKey(KeyEvent e)
    {
        if (e.Key != Key.Space) return false;
        if (e.Action == KeyAction.Press) StartRecording();
        else if (e.Action == KeyAction.Release) StopRecording();
        return true;
    }
}
```

Declare it as `new HoldToTalk { WantsKeyRelease = true }`. A control that wants releases still sees repeats as repeats, so it can tell a held key from a fresh press. Release events only arrive when the terminal supports the Kitty protocol and `ReportEventTypes` was pushed. One C# detail applies to every control that handles keys outside the DotTui assembly: the base members (`OnKey`, `OnPreviewKey`, `OnMouse`, `OnPaste`) are `protected internal`, so the override is written `protected override`.

### The modifyOtherKeys fallback

xterm, tmux (with `extended-keys` on) and some Windows Terminal setups do not speak the Kitty protocol but can report modified keys with xterm's modifyOtherKeys: `CSI 27 ; mods ; code ~`. Set `TerminalOptions.ModifyOtherKeysFallback` to use it. The negotiator sends DA1 as its last query; when that reply arrives and the Kitty query has not been answered, `TerminalCapabilities.ModifyOtherKeys` is `Supported` and the session writes `CSI > 4 ; 2 m` with the next frame. It is switched off with `CSI > 4 ; 0 m` when the session suspends or closes, and requested again after a resume. A terminal that answers the Kitty query is never asked for modifyOtherKeys.

The parser decodes `CSI 27 ; mods ; code ~` into the same `KeyEvent` as `CSI code ; mods u`: `CSI 27 ; 2 ; 13 ~` is Shift+Enter, `CSI 27 ; 5 ; 99 ~` is Ctrl+C (`Key.Character`, `Text` `c`) and `CSI 27 ; 2 ; 69 ~` is Shift+E (`Text` `E`). The form has no event types, so every key is a press.

### The escape timeout

Without the Kitty protocol an Escape key press is a lone `ESC` byte, which is also the first byte of every other sequence and of Alt+key. The parser waits `TerminalOptions.EscapeTimeout` (35 ms by default) for a following byte before it delivers Escape. Raise it for a slow link, where a sequence's bytes can arrive further apart than that and would otherwise read as Escape followed by stray text; lower it for an Escape that feels instant on a local terminal. The wait uses `TerminalOptions.TimeProvider`, so a test with a `ManualTimeProvider` decides exactly when the Escape arrives. An incomplete multi-byte sequence (a CSI, OSC or DCS without its terminator) is a different, longer wait, 250 ms, and is reported as `InputRejectionReason.Timeout`.

### The exit drain

With `ReportEventTypes` on, the terminal reports every key release. When the application quits, the key that quit it is still going up: its release can be on the wire after the session has popped the Kitty flags, and the shell then reads it as text (`[113;1:3u`). On a slow link (SSH) that is common.

After it unwinds the modes, `TerminalSession.DisposeAsync` therefore reads and discards input, still in raw mode, until the terminal has been quiet for `ExitInputDrain.Idle` (50 ms) or `ExitInputDrain.Max` (1 s) has passed in total, and only then restores the terminal. By default it runs only when the session pushed `ReportEventTypes` (`ExitInputDrain.WhenReleaseEventsEnabled`), so an application that never asked for releases quits at once. Set `TerminalOptions.ExitInputDrain` to `ExitInputDrain.None` to never drain, or to `new ExitInputDrain(max, idle, onlyWhenReleaseEventsEnabled: false)` to drain always. Both durations are measured on `TerminalOptions.TimeProvider`, and the drain ends at once if the transport closes.

### Testing

`DotTui.Testing`'s `InputEncoder.EncodeKitty(KeyEvent)` writes a key the way a terminal with every flag pushed reports it, including the event type, alternate keys and the text field, so a test can drive the real parser with releases and alternate keys. `InputEncoder.EncodeModifyOtherKeys(KeyEvent)` writes the `CSI 27 ; mods ; code ~` form.

## Key IDs

A binding names a key with a string key id, the notation pi uses: `ctrl+shift+p`, `alt+enter`, `ctrl+]`, `f5`, `pageUp`. `KeyChord` is its parsed form, a `readonly record struct KeyChord(Key Key, KeyModifiers Modifiers, string? Character = null)`:

```csharp
KeyChord save = KeyChord.Parse("ctrl+s");        // Key.Character, Control, Character "s"
KeyChord newline = KeyChord.Parse("shift+enter"); // Key.Enter, Shift

if (KeyChord.TryParse(userText, out var chord, out var error)) { /* use chord */ } else { Console.WriteLine(error); }

save.ToString();                                  // "ctrl+s": the canonical id
save.ToDisplayString();                           // "Ctrl+S"
save.ToDisplayString(KeyDisplayStyle.Symbols);    // "⌃S"
save.Matches(keyEvent);                           // true when keyEvent is a press or repeat of Ctrl+S
save.ToKeyEvent();                                // a KeyEvent that save.Matches
```

### The grammar

An id is zero or more modifiers followed by one key, joined by `+`. Everything is case-insensitive.

- **Modifiers**: `ctrl`, `alt`, `shift`, `super`, in any order and each at most once (`hyper` and `meta` are accepted too, for the keys of that name). `ToString()` always writes them in the order `ctrl+alt+shift+super`, so `shift+ctrl+o` and `ctrl+shift+o` are the same chord and `KeyChord.Parse(chord.ToString())` returns an equal chord.
- **Named keys**: `escape` (alias `esc`), `enter` (alias `return`), `tab`, `space`, `backspace`, `delete`, `insert`, `home`, `end`, `pageUp`, `pageDown`, `up`, `down`, `left`, `right` and `f1` to `f24`. There is no `clear` key.
- **Character keys**: a letter, a digit or one of ``` ` - = [ ] \ ; ' , . / ! @ # $ % ^ & * ( ) _ + | ~ { } : < > ? ```. They parse to `Key.Character` with the lower-case character in `KeyChord.Character`. A `+` key is written `+` on its own or last (`ctrl++`).

`Parse` throws `FormatException` for anything else (an empty id, a trailing `+`, an unknown modifier or key name, a repeated modifier, a multi-character key such as `ab`); `TryParse` returns false with a message in `error`.

`ToDisplayString` is for hints and menus: `Ctrl+Shift+P` with `KeyDisplayStyle.Words`, macOS glyphs without separators (`⌃⇧P`, `⌥↩`, `⌘K`) with `KeyDisplayStyle.Symbols`.

### Matching

`Matches(KeyEvent)` follows pi's `matchesKey`:

- **Presses and repeats only.** A release never matches, so no binding fires twice. Controls that want releases opt in with `WantsKeyRelease` and read the event themselves.
- **Exact modifiers.** Shift, Alt, Control, Super, Hyper and Meta must be exactly the chord's. Caps Lock and Num Lock are ignored.
- **Text, case-insensitively.** A character chord matches the event's `Text`. A typed capital counts as Shift plus the letter, so `shift+p` matches `P` and `p` does not.
- **Shifted symbols.** With the Kitty `ReportAlternateKeys` flag, Shift+1 carries `!` as its alternate key; it matches both `shift+1` and `!`.
- **Other layouts.** When `KittyBaseKey` is present and the event's text is not itself a Latin letter, digit or known symbol, the base-layout key is compared too: Ctrl+С on a Russian layout (text `с`, base key `c`) matches `ctrl+c`. A recognised Latin key is authoritative, so Ctrl+K on Dvorak (text `k`, base key `v`) matches `ctrl+k` and never `ctrl+v`.
- **Legacy encodings.** A chord matches the events the parser makes of the legacy bytes pi accepts: the control bytes for `ctrl+space`, `ctrl+\`, `ctrl+]` and `ctrl+_` (also `ctrl+-`), `ESC` followed by a control byte for `ctrl+alt+letter` and `ctrl+alt+[`, `ESC DEL` for `alt+backspace`, and the Terminal.app spellings `ESC b`, `f`, `p`, `n` (and `ESC B`, `F`) for `alt+left`, `alt+right`, `alt+up` and `alt+down`. Keypad keys are the keys they type, and `space` matches both `Key.Space` and a typed space.

Three pi behaviours differ because the parser, not the matcher, owns them: raw `0x08` is always Backspace (it is never `ctrl+h`, and there is no Windows Terminal heuristic), `LF` is always Enter, and the rxvt `CSI a` and `CSI n $` / `^` spellings of shifted and Control arrows are rejected rather than decoded.

### Pressing a key id in tests

`TestApplication.Press(string id)` sends the key an id names through the real parser: `app.Press("ctrl+shift+p")`, `app.Press("alt+enter")`, `app.Press("f5")`. It is `SendKey(KeyChord.Parse(id).ToKeyEvent())`, so a test names keys with the same ids the bindings use. `Press` throws `FormatException` for an id that is not a key, and `NotSupportedException` for a key `InputEncoder` cannot write (F21 to F24).

## Keybinding registry

A component should not hard-code `ctrl+z`: the user may have rebound undo. `KeybindingRegistry` maps action ids to chords, the way pi's `KeybindingsManager` does. A component registers its actions and default keys, and the application layers the user's overrides on top:

```csharp
var keys = new KeybindingRegistry(
[
    new KeybindingDefinition("editor.undo", [KeyChord.Parse("ctrl+z")], "Undo"),
    new KeybindingDefinition("editor.deleteWordBackward", [KeyChord.Parse("ctrl+w"), KeyChord.Parse("alt+backspace")]),
    new KeybindingDefinition("editor.historyPrevious", []),
]);

keys.Define(new KeybindingDefinition("app.quit", [KeyChord.Parse("ctrl+q")]));   // later Define of an id replaces its defaults

keys.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>
{
    ["editor.undo"] = [KeyChord.Parse("ctrl+shift+z")],     // replaces every default of the id
    ["editor.deleteWordBackward"] = [],                     // an empty list disables it
});

protected override bool OnKey(KeyEvent e) => keys.Matches(e, "editor.undo") && Undo();
```

- `Matches(KeyEvent, id)` is true when any chord bound to `id` matches (see [Matching](#matching)); an unknown or disabled id never matches. `GetKeys(id)` lists the chords (duplicates removed, order kept) and `Resolved` is a snapshot of every defined id.
- `SetOverrides` replaces the whole override map, so a settings screen passes the full set each time. An override replaces all the defaults of its id; an id without one keeps its defaults. An override for an id nobody has defined yet is kept, and applies if that id is defined later.
- `Conflicts` lists each chord that two or more actions claim *in the overrides* (`KeybindingConflict.Chord` and `.Ids`, in the order the overrides list them). Defaults are never compared, so an override that reuses another action's default key is not a conflict and the other action keeps it, exactly as in pi. Show the list in a settings screen and let the user decide.
- `Changed` is raised after `Define` and after `SetOverrides`, once the registry has rebuilt, so a hint line can re-read `GetKeys` and `ToDisplayString()`. The constructor raises nothing.

The registry is not thread-safe; use it from the dispatcher like the rest of the retained tree.

`TextEditor` and `TextInput` are components that do this: their actions are the `editor.*` ids of `EditorKeybindings`, see [Key bindings](../text/text-editing.md#key-bindings) in the text editing chapter. The list controls do the same with `ListKeybindings` ([Lists and completion](../widgets/lists-and-completion.md#keys-and-mouse)).

To run a `Command` from a key, bind it in `Application.Keymap` (see [`Keymap`](application-model.md#keymap)); a binding takes the same key ids, so the registry's `GetKeys(id)` can feed it.
