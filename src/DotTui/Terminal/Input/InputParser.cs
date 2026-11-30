// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Terminal;

/// <summary>Streaming byte-oriented ANSI/VT input parser. Ground/Escape/Csi/Ss3/Osc/Dcs/Apc/Pm/Paste/
/// MouseX10 states are preserved across arbitrary chunk boundaries (<see cref="Parse"/> may be called
/// with any split of a logical sequence). UTF-8 decoding uses a persistent <see cref="Decoder"/> per
/// text/paste stream so multi-byte sequences split across calls are reassembled correctly, never decoded
/// one raw byte at a time. OSC terminates on BEL or ST (ESC \); DCS/APC/PM terminate on ST only.</summary>
public class InputParser
{
    private enum State { Ground, Escape, Csi, Ss3, Osc, Dcs, Apc, Pm, Paste, MouseX10 }

    private readonly Lock _sync = new();
    private State _state;
    private readonly List<byte> _sequence = [];
    private readonly List<byte> _mouseX10 = [];
    private readonly StringBuilder _paste = new();
    private long _pasteBytes;
    private readonly Decoder _textDecoder = Encoding.UTF8.GetDecoder();
    private readonly Decoder _pasteDecoder = Encoding.UTF8.GetDecoder();
    private ITimer? _timer;

    /// <summary>Grace period a lone ESC byte waits for a following <c>[</c>/<c>O</c>/etc. before it is
    /// delivered as a plain Escape key.</summary>
    public TimeSpan EscapeTimeout { get; init; } = TimeSpan.FromMilliseconds(35);
    /// <summary>Grace period a buffered multi-byte control sequence (CSI/OSC/DCS/APC/PM) waits for its
    /// terminator before it is discarded and surfaced as a timeout.</summary>
    public TimeSpan SequenceTimeout { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>The clock <see cref="EscapeTimeout"/>/<see cref="SequenceTimeout"/> are measured against.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Raised when a pending escape/control sequence's timer elapses without reaching a
    /// terminator (fragmentation-timeout contract). The caller is responsible for delivering the event
    /// to its own event pipeline; this class has no I/O awareness of its own.</summary>
    public event Action<TerminalEvent>? TimedOut;

    /// <summary>Raised when a capability-negotiation reply (DA1/DA2/DECRPM/Kitty keyboard flags/pixel
    /// geometry) is recognized. Consumed as a report, never injected into text or misrouted as a key.</summary>
    public event Action<CapabilityReply>? CapabilityReplyReceived;

    private void RaiseCapabilityReply(CapabilityReplyKind kind, string rawParams) => CapabilityReplyReceived?.Invoke(new CapabilityReply(kind, rawParams));

    private (int Width, int Height)? _pixelCell;
    /// <summary>The cell size in pixels while SGR-pixel mouse reporting (mode 1016) is enabled, or null for cell coordinates. When set, SGR mouse
    /// coordinates are read as pixels: <see cref="MouseEvent.Position"/> is the cell they fall in and <see cref="MouseEvent.PixelPosition"/> keeps the pixel.</summary>
    public (int Width, int Height)? PixelMouseCell { get { lock (_sync) return _pixelCell; } set { lock (_sync) _pixelCell = value; } }

    /// <summary>True while a partial escape/control/paste sequence is buffered awaiting more bytes.</summary>
    public bool HasPendingSequence { get { lock (_sync) return _state != State.Ground; } }

    /// <summary>Feeds <paramref name="bytes"/> through the parser's persistent state machine, returning
    /// every complete event they produced. Safe to call with any split of a logical sequence across calls.</summary>
    /// <returns>Zero or more events; empty when <paramref name="bytes"/> only extended a still-incomplete sequence.</returns>
    public IReadOnlyList<TerminalEvent> Parse(ReadOnlySpan<byte> bytes)
    {
        lock (_sync)
        {
            var events = new List<TerminalEvent>();
            var textRun = new List<byte>();
            void FlushTextRun()
            {
                if (textRun.Count == 0) return;
                FlushDecodedText(textRun, events);
                textRun.Clear();
            }

            for (var i = 0; i < bytes.Length; i++)
            {
                var b = bytes[i];

                if (_state == State.MouseX10) { i = HandleMouseX10Byte(b, i, events); continue; }
                if (_state == State.Paste) { i = HandlePasteByte(bytes, b, i, events); continue; }

                if (_state == State.Ground)
                {
                    if (b == 0x1b) { FlushTextRun(); _state = State.Escape; _sequence.Clear(); ArmTimer(); continue; }
                    if (b < 0x20 || b == 0x7f)
                    {
                        FlushTextRun();
                        events.Add(b switch
                        {
                            0x0d or 0x0a => new KeyEvent(Key.Enter),
                            0x09 => new KeyEvent(Key.Tab),
                            0x7f or 0x08 => new KeyEvent(Key.Backspace),
                            // Ctrl+letter: same shape the kitty CSI-u path decodes (lowercase letter + Control).
                            >= 0x01 and <= 0x1a => new KeyEvent(Key.Character, KeyModifiers.Control, Text: ((char)(b + 0x60)).ToString()),
                            _ => new KeyEvent(Key.Unknown, KeyModifiers.Control, Text: ((char)(b + 0x40)).ToString()),
                        });
                        continue;
                    }
                    textRun.Add(b);
                    continue;
                }

                // Escape/Csi/Ss3/Osc/Dcs/Apc/Pm: buffered control-sequence body.
                if (_state == State.Escape)
                {
                    // ESC ESC followed by a sequence introducer: the first ESC is an Escape key press, the second starts the sequence.
                    // WezTerm sends a bare ESC for the press and a full CSI-u for the release; read as Alt+ESC the sequence would be typed as text.
                    if (b == 0x1b && i + 1 < bytes.Length && bytes[i + 1] is (byte)'[' or (byte)']' or (byte)'O' or (byte)'P' or (byte)'_')
                    {
                        events.Add(new KeyEvent(Key.Escape));
                        ArmTimer();
                        continue;
                    }
                    _state = b switch
                    {
                        (byte)'[' => State.Csi,
                        (byte)'O' => State.Ss3,
                        (byte)']' => State.Osc,
                        (byte)'P' => State.Dcs,
                        (byte)'_' => State.Apc,
                        (byte)'^' => State.Pm,
                        _ => State.Ground,
                    };
                    if (_state == State.Ground)
                    {
                        DisarmTimer();
                        FlushTextRun();
                        events.Add(new KeyEvent(Key.Character, KeyModifiers.Alt, Text: DecodeSingle(b)));
                        continue;
                    }
                    ArmTimer();
                    continue;
                }

                _sequence.Add(b);
                // A clipboard reply (OSC 52) legitimately carries base64 text, so it may use the report limit.
                var limit = _state == State.Osc && _sequence.Count >= 3 && _sequence[0] == (byte)'5' && _sequence[1] == (byte)'2' && _sequence[2] == (byte)';' ? TerminalLimits.MaxReportBytes : TerminalLimits.MaxControlSequenceBytes;
                if (_sequence.Count > limit)
                {
                    events.Add(new InputRejectedEvent(InputRejectionReason.ControlSequenceTooLong));
                    ResetToGround();
                    continue;
                }

                var terminated = _state switch
                {
                    State.Csi or State.Ss3 => IsCsiFinal(b),
                    State.Osc => b == 0x07 || (b == 0x5c && _sequence.Count >= 2 && _sequence[^2] == 0x1b),
                    State.Dcs or State.Apc or State.Pm => b == 0x5c && _sequence.Count >= 2 && _sequence[^2] == 0x1b,
                    _ => false,
                };
                if (!terminated) { ArmTimer(); continue; }

                FlushTextRun();
                DisarmTimer();
                var finishedState = _state;
                var body = _sequence.ToArray();
                _state = State.Ground;
                _sequence.Clear();
                DispatchSequence(finishedState, body, events);
            }

            FlushTextRun();
            return events;
        }
    }

    private int HandleMouseX10Byte(byte b, int i, List<TerminalEvent> events)
    {
        _mouseX10.Add(b);
        if (_mouseX10.Count < 3) return i;
        var button = _mouseX10[0] - 32;
        var x = _mouseX10[1] - 32 - 1;
        var y = _mouseX10[2] - 32 - 1;
        _mouseX10.Clear();
        _state = State.Ground;
        events.Add(DecodeX10Mouse(button, x, y));
        return i;
    }

    private int HandlePasteByte(ReadOnlySpan<byte> bytes, byte b, int i, List<TerminalEvent> events)
    {
        if (b == 0x1b)
        {
            var remaining = bytes[i..];
            if (remaining.StartsWith("\x1b[201~"u8))
            {
                FlushDecodedPaste(events);
                _state = State.Ground;
                return i + 5;
            }
        }
        if (_pasteBytes >= TerminalLimits.MaxPasteBytes)
        {
            events.Add(new InputRejectedEvent(InputRejectionReason.PasteTooLong));
            while (i + 5 < bytes.Length && !bytes[(i + 1)..].StartsWith("\x1b[201~"u8)) i++;
            _paste.Clear();
            _pasteBytes = 0;
            _state = State.Ground;
            return i;
        }
        Span<char> chars = stackalloc char[2];
        var n = _pasteDecoder.GetChars([b], chars, flush: false);
        _paste.Append(chars[..n]);
        _pasteBytes++;
        return i;
    }

    private void FlushDecodedText(List<byte> raw, List<TerminalEvent> events)
    {
        var chars = new char[raw.Count];
        var n = _textDecoder.GetChars(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(raw), chars, flush: false);
        if (n > 0) events.Add(new TextInputEvent(new string(chars, 0, n)));
    }

    private void FlushDecodedPaste(List<TerminalEvent> events)
    {
        events.Add(new PasteEvent(_paste.ToString()));
        _paste.Clear();
        _pasteBytes = 0;
    }

    private string DecodeSingle(byte b)
    {
        Span<char> chars = stackalloc char[2];
        var n = _textDecoder.GetChars([b], chars, flush: false);
        return new string(chars[..n]);
    }

    private static bool IsCsiFinal(byte b) => b >= 0x40 && b <= 0x7e;

    private void ResetToGround()
    {
        DisarmTimer();
        _state = State.Ground;
        _sequence.Clear();
        _paste.Clear();
        _pasteBytes = 0;
        _mouseX10.Clear();
    }

    private void DispatchSequence(State finishedState, byte[] body, List<TerminalEvent> events)
    {
        if (finishedState == State.Csi && body.Length == 4 && body[0] == (byte)'2' && body[1] == (byte)'0' && body[2] == (byte)'0' && body[3] == (byte)'~')
        {
            _state = State.Paste;
            return;
        }

        var text = Encoding.ASCII.GetString(body);
        switch (finishedState)
        {
            case State.Csi: ParseCsi(text, events); return;
            case State.Ss3: ParseSs3(text, events); return;
            case State.Osc: ParseOsc(text, events); return;
            case State.Dcs: ParseDcs(text); return;
            case State.Apc or State.Pm: return; // consumed as a report, not injected into text
        }
    }

    private void ParseSs3(string body, List<TerminalEvent> events)
    {
        // ESC O <final>: F1-F4 and application-keypad keys.
        if (body.Length == 0) { events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol)); return; }
        var final = body[^1];
        var key = final switch
        {
            'P' => Key.F1,
            'Q' => Key.F2,
            'R' => Key.F3,
            'S' => Key.F4,
            'A' => Key.Up,
            'B' => Key.Down,
            'C' => Key.Right,
            'D' => Key.Left,
            'H' => Key.Home,
            'F' => Key.End,
            'M' => Key.Enter, // keypad Enter
            _ => Key.Unknown,
        };
        events.Add(key != Key.Unknown ? new KeyEvent(key) : new InputRejectedEvent(InputRejectionReason.UnknownProtocol));
    }

    private static string StripStringTerminator(string body)
    {
        if (body.EndsWith("\x1b\\", StringComparison.Ordinal)) return body[..^2];
        if (body.EndsWith('\a')) return body[..^1];
        return body;
    }

    private void ParseDcs(string body)
    {
        // XTVERSION reply: DCS > | text ST. Other DCS reports are consumed silently.
        var text = StripStringTerminator(body);
        if (text.StartsWith(">|", StringComparison.Ordinal)) RaiseCapabilityReply(CapabilityReplyKind.TerminalVersion, text[2..]);
    }

    private void ParseOsc(string body, List<TerminalEvent> events)
    {
        // OSC replies (title, color queries, hyperlink echoes, etc.) are consumed as reports.
        if (Encoding.ASCII.GetByteCount(body) > TerminalLimits.MaxReportBytes) { events.Add(new InputRejectedEvent(InputRejectionReason.ReportTooLong)); return; }
        var text = StripStringTerminator(body);
        // The colour value is validated by CapabilityNegotiator.OnReply, which accepts rgb:, rgba: and # forms.
        if (text.StartsWith("10;", StringComparison.Ordinal)) RaiseCapabilityReply(CapabilityReplyKind.DefaultForeground, text[3..]);
        else if (text.StartsWith("11;", StringComparison.Ordinal)) RaiseCapabilityReply(CapabilityReplyKind.DefaultBackground, text[3..]);
        else if (text.StartsWith("4;", StringComparison.Ordinal)) RaiseCapabilityReply(CapabilityReplyKind.PaletteColor, text[2..]);
        else if (text.StartsWith("52;", StringComparison.Ordinal)) RaiseCapabilityReply(CapabilityReplyKind.ClipboardContents, text[(text.LastIndexOf(';') + 1)..]);
    }

    private void ParseCsi(string body, List<TerminalEvent> events)
    {
        if (body.Length == 0) { events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol)); return; }
        var final = body[^1];

        // Focus in/out: CSI I / CSI O (no params).
        if (final == 'I' && body.Length == 1) { events.Add(new FocusEvent(true)); return; }
        if (final == 'O' && body.Length == 1) { events.Add(new FocusEvent(false)); return; }

        // Capability negotiation replies: DA1 "CSI ? ... c", DA2 "CSI > ... c", DECRPM
        // "CSI ? mode;value $y", Kitty keyboard flags "CSI ? flags u", pixel geometry "CSI 4;h;w t".
        if (final == 'c' && body.Length > 1 && body[0] == '?') { RaiseCapabilityReply(CapabilityReplyKind.PrimaryDeviceAttributes, body[1..^1]); return; }
        if (final == 'c' && body.Length > 1 && body[0] == '>') { RaiseCapabilityReply(CapabilityReplyKind.SecondaryDeviceAttributes, body[1..^1]); return; }
        if (final == 'y' && body.Length > 2 && body[0] == '?' && body[^2] == '$') { RaiseCapabilityReply(CapabilityReplyKind.DecReportMode, body[1..^2]); return; }
        if (final == 'u' && body.Length > 1 && body[0] == '?') { RaiseCapabilityReply(CapabilityReplyKind.KittyKeyboardFlags, body[1..^1]); return; }
        if (final == 't' && body.Length > 2 && body[0] == '6' && body[1] == ';') { RaiseCapabilityReply(CapabilityReplyKind.PixelGeometry, body[..^1]); return; }
        if (final == 'n' && body.Length > 4 && body.StartsWith("?997;", StringComparison.Ordinal)) { RaiseCapabilityReply(CapabilityReplyKind.ColorSchemeReport, body[5..^1]); return; }

        // SGR mouse: CSI < Cb ; Cx ; Cy M|m
        if (body[0] == '<' && (final == 'M' || final == 'm'))
        {
            var parts = body[1..^1].Split(';');
            if (parts.Length == 3 && int.TryParse(parts[0], out var cb) && int.TryParse(parts[1], out var cx) && int.TryParse(parts[2], out var cy))
            {
                if (_pixelCell is { Width: > 0, Height: > 0 } cell)
                    events.Add(DecodeSgrMouse(cb, (cx - 1) / cell.Width, (cy - 1) / cell.Height, final == 'M') with { PixelPosition = new Point(cx - 1, cy - 1) });
                else
                    events.Add(DecodeSgrMouse(cb, cx - 1, cy - 1, final == 'M'));
                return;
            }
            events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol));
            return;
        }

        // Legacy X10 mouse: CSI M then exactly 3 raw (non-decimal) bytes.
        if (final == 'M' && body.Length == 1)
        {
            _state = State.MouseX10;
            _mouseX10.Clear();
            return;
        }

        var isKittyEnhanced = body.Contains(':');
        var paramSection = body[..^1];
        // urxvt mouse: CSI Cb;Cx;Cy M with plain decimal params, no leading '<'.
        if (final == 'M' && !isKittyEnhanced)
        {
            var mp = paramSection.Split(';');
            if (mp.Length == 3 && int.TryParse(mp[0], out var ub) && int.TryParse(mp[1], out var ux) && int.TryParse(mp[2], out var uy))
            {
                events.Add(DecodeX10Mouse(ub - 32, ux - 1, uy - 1));
                return;
            }
        }

        var semiParts = paramSection.TrimStart('?').Split(';');
        var n = semiParts.Length > 0 && int.TryParse(semiParts[0].Split(':')[0], out var parsedN) ? parsedN : 1;

        // xterm modifier form / F1-F4 via CSI: "1;<mod>[:<event>]<final>".
        var modifiers = KeyModifiers.None;
        var action = KeyAction.Press;
        if (semiParts.Length >= 2) ParseModifierField(semiParts[1], out modifiers, out action);

        // CSI-u / Kitty keyboard protocol: final 'u'.
        if (final == 'u')
        {
            ParseCsiU(semiParts, events);
            return;
        }

        // xterm modifyOtherKeys: CSI 27 ; <mod> ; <code> ~ carries the same key as CSI <code> ; <mod> u.
        if (final == '~' && n == 27 && semiParts.Length == 3)
        {
            ParseModifyOtherKeys(semiParts, events);
            return;
        }

        // Kitty KP_Begin (the keypad 5 without NumLock): CSI [1;mod] E, or CSI 57427 ~. Consumed, not reported.
        if (final == 'E' || (final == '~' && n == KittyKeypadBegin)) return;

        var key = final switch
        {
            'A' => Key.Up,
            'B' => Key.Down,
            'C' => Key.Right,
            'D' => Key.Left,
            'H' => Key.Home,
            'F' => Key.End,
            'Z' => Key.Tab, // shift-tab (back-tab)
            '~' when n == 1 => Key.Home,
            '~' when n == 2 => Key.Insert,
            '~' when n == 3 => Key.Delete,
            '~' when n == 4 => Key.End,
            '~' when n == 5 => Key.PageUp,
            '~' when n == 6 => Key.PageDown,
            '~' when n == 11 => Key.F1,
            '~' when n == 12 => Key.F2,
            '~' when n == 13 => Key.F3,
            '~' when n == 14 => Key.F4,
            '~' when n == 15 => Key.F5,
            '~' when n == 17 => Key.F6,
            '~' when n == 18 => Key.F7,
            '~' when n == 19 => Key.F8,
            '~' when n == 20 => Key.F9,
            '~' when n == 21 => Key.F10,
            '~' when n == 23 => Key.F11,
            '~' when n == 24 => Key.F12,
            '~' when n == 25 => Key.F13,
            '~' when n == 26 => Key.F14,
            '~' when n == 28 => Key.F15,
            '~' when n == 29 => Key.F16,
            '~' when n == 31 => Key.F17,
            '~' when n == 32 => Key.F18,
            '~' when n == 33 => Key.F19,
            '~' when n == 34 => Key.F20,
            'P' => Key.F1,
            'Q' => Key.F2,
            'R' => Key.F3,
            'S' => Key.F4,
            _ => Key.Unknown,
        };
        if (final == 'Z') modifiers |= KeyModifiers.Shift;
        events.Add(key != Key.Unknown ? new KeyEvent(key, modifiers, action) : new InputRejectedEvent(InputRejectionReason.UnknownProtocol));
    }

    private const int KittyKeypadBegin = 57427;

    private static void ParseModifierField(string field, out KeyModifiers modifiers, out KeyAction action)
    {
        modifiers = KeyModifiers.None;
        action = KeyAction.Press;
        var parts = field.Split(':');
        if (int.TryParse(parts[0], out var modCode)) modifiers = DecodeXtermModifier(modCode);
        if (parts.Length > 1 && int.TryParse(parts[1], out var eventType))
            action = eventType switch { 2 => KeyAction.Repeat, 3 => KeyAction.Release, _ => KeyAction.Press };
    }

    // CSI 27 ; mod ; code ~
    private static void ParseModifyOtherKeys(string[] semiParts, List<TerminalEvent> events)
    {
        ParseModifierField(semiParts[1], out var modifiers, out var action);
        if (!int.TryParse(semiParts[2], out var code)) { events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol)); return; }
        AddCodepointKey(code, null, null, modifiers, action, null, events);
    }

    // CSI code[:shifted[:base]] ; mod[:event] ; text u
    private static void ParseCsiU(string[] semiParts, List<TerminalEvent> events)
    {
        var codeSection = semiParts[0].Split(':');
        if (!int.TryParse(codeSection[0], out var code)) { events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol)); return; }
        int? altKey = codeSection.Length > 1 && int.TryParse(codeSection[1], out var alt) ? alt : null;
        int? baseKey = codeSection.Length > 2 && int.TryParse(codeSection[2], out var bk) ? bk : null;

        var modifiers = KeyModifiers.None;
        var action = KeyAction.Press;
        if (semiParts.Length >= 2) ParseModifierField(semiParts[1], out modifiers, out action);
        var text = semiParts.Length >= 3 ? DecodeAssociatedText(semiParts[2]) : null;
        AddCodepointKey(code, altKey, baseKey, modifiers, action, text, events);
    }

    // The associated-text field: colon-separated code points. Null when absent, empty, or any code point is invalid or a control character.
    private static string? DecodeAssociatedText(string field)
    {
        if (field.Length == 0) return null;
        var text = new StringBuilder();
        foreach (var part in field.Split(':'))
        {
            if (!int.TryParse(part, out var codePoint) || !Rune.IsValid(codePoint) || Rune.IsControl(new Rune(codePoint))) return null;
            text.Append(char.ConvertFromUtf32(codePoint));
        }
        return text.ToString();
    }

    // Decodes a key's code point, a Kitty functional-key code or a legacy C0 key into the events the parser reports. Kitty's private-use
    // codes (57344-63743) that no Key represents (lock keys, media keys, lone modifiers, F25-F35, KP_Begin) are consumed without an event.
    private static void AddCodepointKey(int code, int? altKey, int? baseKey, KeyModifiers modifiers, KeyAction action, string? text, List<TerminalEvent> events)
    {
        var (key, keyText) = code switch
        {
            13 => (Key.Enter, (string?)null),
            9 => (Key.Tab, null),
            27 => (Key.Escape, null),
            127 or 8 => (Key.Backspace, null),
            57414 => (Key.Enter, null),
            >= 57399 and <= 57416 => (Key.Character, text ?? KeypadText(code)),
            >= 57417 and <= 57426 => (KeypadNavigation(code), null),
            >= 57376 and <= 57387 => (Key.F13 + (code - 57376), null),
            >= 57344 and <= 63743 => (Key.Unknown, null),
            0 when text is not null => (Key.Character, text),
            >= 32 and < 0x110000 when Rune.IsValid(code) => (Key.Character, text ?? char.ConvertFromUtf32(code)),
            _ => (Key.Unknown, null),
        };
        if (key == Key.Unknown)
        {
            if (code is >= 57344 and <= 63743) return;
            events.Add(new InputRejectedEvent(InputRejectionReason.UnknownProtocol));
            return;
        }
        events.Add(new KeyEvent(key, modifiers, action, keyText, altKey, baseKey));
    }

    // KP_0-KP_9, KP_DECIMAL, KP_DIVIDE, KP_MULTIPLY, KP_SUBTRACT, KP_ADD, KP_EQUAL, KP_SEPARATOR (KP_ENTER is handled as Enter).
    private static string? KeypadText(int code) => code switch
    {
        >= 57399 and <= 57408 => ((char)('0' + (code - 57399))).ToString(),
        57409 => ".",
        57410 => "/",
        57411 => "*",
        57412 => "-",
        57413 => "+",
        57415 => "=",
        57416 => ",",
        _ => null,
    };

    // KP_LEFT, KP_RIGHT, KP_UP, KP_DOWN, KP_PAGE_UP, KP_PAGE_DOWN, KP_HOME, KP_END, KP_INSERT, KP_DELETE.
    private static Key KeypadNavigation(int code) => code switch
    {
        57417 => Key.Left,
        57418 => Key.Right,
        57419 => Key.Up,
        57420 => Key.Down,
        57421 => Key.PageUp,
        57422 => Key.PageDown,
        57423 => Key.Home,
        57424 => Key.End,
        57425 => Key.Insert,
        _ => Key.Delete,
    };

    private static KeyModifiers DecodeXtermModifier(int modCode)
    {
        var bits = modCode - 1;
        if (bits < 0) return KeyModifiers.None;
        var result = KeyModifiers.None;
        if ((bits & 1) != 0) result |= KeyModifiers.Shift;
        if ((bits & 2) != 0) result |= KeyModifiers.Alt;
        if ((bits & 4) != 0) result |= KeyModifiers.Control;
        if ((bits & 8) != 0) result |= KeyModifiers.Super;
        if ((bits & 16) != 0) result |= KeyModifiers.Hyper;
        if ((bits & 32) != 0) result |= KeyModifiers.Meta;
        if ((bits & 64) != 0) result |= KeyModifiers.CapsLock;
        if ((bits & 128) != 0) result |= KeyModifiers.NumLock;
        return result;
    }

    private static MouseEvent DecodeSgrMouse(int cb, int x, int y, bool isPress)
    {
        var modifiers = KeyModifiers.None;
        if ((cb & 4) != 0) modifiers |= KeyModifiers.Shift;
        if ((cb & 8) != 0) modifiers |= KeyModifiers.Alt;
        if ((cb & 16) != 0) modifiers |= KeyModifiers.Control;
        var isWheel = (cb & 64) != 0;
        var isDrag = (cb & 32) != 0;
        var buttonBits = cb & 3;
        if (isWheel)
        {
            // Buttons 64 and 65 are vertical (up, down). 66 and 67 are horizontal (left, right): reported as a wheel event that moves nothing vertically.
            var delta = buttonBits switch { 0 => 1, 1 => -1, _ => 0 };
            return new MouseEvent(MouseAction.Wheel, MouseButton.None, new Point(x, y), modifiers, delta);
        }
        var button = buttonBits switch { 0 => MouseButton.Left, 1 => MouseButton.Middle, 2 => MouseButton.Right, _ => MouseButton.None };
        var action = isDrag
            ? buttonBits == 3 ? MouseAction.Move : MouseAction.Drag
            : isPress ? MouseAction.Press : MouseAction.Release;
        var reportedButton = action == MouseAction.Move ? MouseButton.None : button;
        return new MouseEvent(action, reportedButton, new Point(x, y), modifiers);
    }

    private static MouseEvent DecodeX10Mouse(int cb, int x, int y)
    {
        var modifiers = KeyModifiers.None;
        if ((cb & 4) != 0) modifiers |= KeyModifiers.Shift;
        if ((cb & 8) != 0) modifiers |= KeyModifiers.Alt;
        if ((cb & 16) != 0) modifiers |= KeyModifiers.Control;
        var isWheel = (cb & 64) != 0;
        var buttonBits = cb & 3;
        if (isWheel) return new MouseEvent(MouseAction.Wheel, MouseButton.None, new Point(x, y), modifiers, buttonBits switch { 0 => 1, 1 => -1, _ => 0 });
        var button = buttonBits switch { 0 => MouseButton.Left, 1 => MouseButton.Middle, 2 => MouseButton.Right, _ => MouseButton.None };
        var isMotion = (cb & 32) != 0;
        var action = isMotion
            ? buttonBits == 3 ? MouseAction.Move : MouseAction.Drag
            : buttonBits == 3 ? MouseAction.Release : MouseAction.Press;
        var reportedButton = action == MouseAction.Move ? MouseButton.None : button;
        return new MouseEvent(action, reportedButton, new Point(x, y), modifiers);
    }

    private void ArmTimer()
    {
        var timeout = _state == State.Escape ? EscapeTimeout : SequenceTimeout;
        _timer ??= TimeProvider.CreateTimer(OnTimerElapsed, null, timeout, Timeout.InfiniteTimeSpan);
        _timer.Change(timeout, Timeout.InfiniteTimeSpan);
    }

    private void DisarmTimer() => _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    private void OnTimerElapsed(object? state)
    {
        TerminalEvent? evt = null;
        lock (_sync)
        {
            if (_state == State.Escape) { evt = new KeyEvent(Key.Escape); ResetToGround(); }
            else if (_state is State.Csi or State.Ss3 or State.Osc or State.Dcs or State.Apc or State.Pm) { evt = new InputRejectedEvent(InputRejectionReason.Timeout); ResetToGround(); }
        }
        if (evt is not null) TimedOut?.Invoke(evt);
    }

    /// <summary>Legacy manual flush, retained for callers that poll instead of subscribing to
    /// <see cref="TimedOut"/>. Equivalent to letting the internal timer elapse right now.</summary>
    public void FlushTimeout(bool sequenceIncomplete, IList<TerminalEvent> destination)
    {
        lock (_sync)
        {
            if (_state == State.Escape) { destination.Add(new KeyEvent(Key.Escape)); ResetToGround(); }
            else if (sequenceIncomplete && _state != State.Ground) { destination.Add(new InputRejectedEvent(InputRejectionReason.Timeout)); ResetToGround(); }
        }
    }
}
