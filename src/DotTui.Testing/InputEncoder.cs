// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;

namespace DotTui.Testing;

/// <summary>Encodes <see cref="KeyEvent"/>/<see cref="MouseEvent"/> back into the exact wire bytes
/// <c>DotTui.Terminal.InputParser</c> decodes them from (CSI-u for keys, SGR mouse for pointer events),
/// so <see cref="TestApplication"/> exercises the real production parser end to end instead of injecting
/// pre-built event objects into the pipeline.</summary>
public static class InputEncoder
{
    /// <summary>Encodes a key press as the wire bytes <c>InputParser</c> would decode back into it
    /// (raw text/control bytes where possible, CSI-u otherwise).</summary>
    /// <param name="key">The key event to encode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="NotSupportedException">The key has no known wire encoding.</exception>
    public static byte[] Encode(KeyEvent key)
    {
        ArgumentNullException.ThrowIfNull(key);
        switch (key.Key)
        {
            case Key.Character when key.Modifiers == KeyModifiers.None && !string.IsNullOrEmpty(key.Text):
                return Encoding.UTF8.GetBytes(key.Text);
            case Key.Space when key.Modifiers == KeyModifiers.None:
                return " "u8.ToArray();
            case Key.Enter when key.Modifiers == KeyModifiers.None:
                return "\r"u8.ToArray();
            case Key.Tab when key.Modifiers == KeyModifiers.None:
                return "\t"u8.ToArray();
            case Key.Backspace when key.Modifiers == KeyModifiers.None:
                return [0x7f];
            case Key.Up: return CsiFinal('A', key.Modifiers);
            case Key.Down: return CsiFinal('B', key.Modifiers);
            case Key.Right: return CsiFinal('C', key.Modifiers);
            case Key.Left: return CsiFinal('D', key.Modifiers);
            case Key.Home: return CsiFinal('H', key.Modifiers);
            case Key.End: return CsiFinal('F', key.Modifiers);
            case Key.Insert: return CsiTilde(2, key.Modifiers);
            case Key.Delete: return CsiTilde(3, key.Modifiers);
            case Key.PageUp: return CsiTilde(5, key.Modifiers);
            case Key.PageDown: return CsiTilde(6, key.Modifiers);
            case Key.F1: return CsiFinal('P', key.Modifiers);
            case Key.F2: return CsiFinal('Q', key.Modifiers);
            case Key.F3: return CsiFinal('R', key.Modifiers);
            case Key.F4: return CsiFinal('S', key.Modifiers);
            case Key.F5: return CsiTilde(15, key.Modifiers);
            case Key.F6: return CsiTilde(17, key.Modifiers);
            case Key.F7: return CsiTilde(18, key.Modifiers);
            case Key.F8: return CsiTilde(19, key.Modifiers);
            case Key.F9: return CsiTilde(20, key.Modifiers);
            case Key.F10: return CsiTilde(21, key.Modifiers);
            case Key.F11: return CsiTilde(23, key.Modifiers);
            case Key.F12: return CsiTilde(24, key.Modifiers);
            case Key.F13: return CsiTilde(25, key.Modifiers);
            case Key.F14: return CsiTilde(26, key.Modifiers);
            case Key.F15: return CsiTilde(28, key.Modifiers);
            case Key.F16: return CsiTilde(29, key.Modifiers);
            case Key.F17: return CsiTilde(31, key.Modifiers);
            case Key.F18: return CsiTilde(32, key.Modifiers);
            case Key.F19: return CsiTilde(33, key.Modifiers);
            case Key.F20: return CsiTilde(34, key.Modifiers);
            default:
                // Escape, Enter/Tab/Backspace/Character with modifiers: CSI-u (ESC [ <codepoint> ; <mod> u),
                // which InputParser accepts unconditionally regardless of negotiated Kitty keyboard support.
                var code = key.Key switch
                {
                    Key.Escape => 27,
                    Key.Enter => 13,
                    Key.Tab => 9,
                    Key.Backspace => 127,
                    Key.Space => 32,
                    Key.Character when !string.IsNullOrEmpty(key.Text) => char.ConvertToUtf32(key.Text, 0),
                    _ => -1,
                };
                if (code < 0) throw new NotSupportedException($"TestApplication cannot encode key '{key.Key}' (Text='{key.Text}') to wire bytes.");
                var mod = ModifierCode(key.Modifiers);
                return Encoding.ASCII.GetBytes(mod > 1 ? $"\x1b[{code};{mod}u" : $"\x1b[{code}u");
        }
    }

    /// <summary>Encodes a key the way a terminal that has pushed every Kitty keyboard flag reports it: functional keys as
    /// <c>CSI 1 ; mods:event A</c> or <c>CSI n ; mods:event ~</c>, everything else as <c>CSI code:shifted:base ; mods:event ; text u</c>, where the
    /// code is the unshifted (lower-case) code point and the text field appears only when the text differs from it. Unlike
    /// <see cref="Encode(KeyEvent)"/> this carries <see cref="KeyEvent.Action"/>, <see cref="KeyEvent.KittyAlternateKey"/> and <see cref="KeyEvent.KittyBaseKey"/>.</summary>
    /// <param name="key">The key event to encode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="NotSupportedException">The key has no known wire encoding.</exception>
    public static byte[] EncodeKitty(KeyEvent key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var mod = ModifierCode(key.Modifiers);
        var eventType = key.Action switch { KeyAction.Repeat => 2, KeyAction.Release => 3, _ => 1 };
        var modField = eventType == 1 ? (mod > 1 ? mod.ToString() : "") : $"{mod}:{eventType}";

        if (KittyFunctional(key.Key) is { } functional)
        {
            var parameters = modField.Length > 0 ? ";" + modField : "";
            return Encoding.ASCII.GetBytes(functional.Final switch
            {
                'u' or '~' => $"\x1b[{functional.Number}{parameters}{functional.Final}",
                _ => modField.Length > 0 ? $"\x1b[1{parameters}{functional.Final}" : $"\x1b[{functional.Final}",
            });
        }

        var text = key.Key == Key.Character ? key.Text : null;
        var code = key.Key switch
        {
            Key.Escape => 27,
            Key.Enter => 13,
            Key.Tab => 9,
            Key.Backspace => 127,
            Key.Space => 32,
            Key.Character when !string.IsNullOrEmpty(key.Text) => Rune.ToLowerInvariant(Rune.GetRuneAt(key.Text, 0)).Value,
            _ => -1,
        };
        if (code < 0) throw new NotSupportedException($"EncodeKitty cannot encode key '{key.Key}' (Text='{key.Text}') to wire bytes.");

        var field = new StringBuilder("\x1b[").Append(code);
        if (key.KittyAlternateKey is not null || key.KittyBaseKey is not null)
        {
            field.Append(':').Append(key.KittyAlternateKey);
            if (key.KittyBaseKey is { } baseKey) field.Append(':').Append(baseKey);
        }
        var emitText = text is { Length: > 0 } && text != char.ConvertFromUtf32(code);
        if (modField.Length > 0 || emitText) field.Append(';').Append(modField);
        if (emitText)
        {
            field.Append(';');
            var first = true;
            foreach (var rune in text!.EnumerateRunes())
            {
                if (!first) field.Append(':');
                field.Append(rune.Value);
                first = false;
            }
        }
        return Encoding.ASCII.GetBytes(field.Append('u').ToString());
    }

    /// <summary>Encodes a key the way xterm reports it once modifyOtherKeys level 2 is on (<c>CSI &gt; 4 ; 2 m</c>): <c>CSI 27 ; mods ; code ~</c>,
    /// where the code is the code point of the key's text (Shift+E is 69, not 101), 13 for Enter, 9 for Tab, 27 for Escape, 127 for Backspace and 32 for Space.
    /// The format has no event types, alternate keys or functional keys, so a release or a key without a code point is rejected.</summary>
    /// <param name="key">The key press to encode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="NotSupportedException">The key is not a press of a key with a code point.</exception>
    public static byte[] EncodeModifyOtherKeys(KeyEvent key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var code = key.Action != KeyAction.Press ? -1 : key.Key switch
        {
            Key.Escape => 27,
            Key.Enter => 13,
            Key.Tab => 9,
            Key.Backspace => 127,
            Key.Space => 32,
            Key.Character when !string.IsNullOrEmpty(key.Text) => char.ConvertToUtf32(key.Text, 0),
            _ => -1,
        };
        if (code < 0) throw new NotSupportedException($"modifyOtherKeys cannot encode {key.Action} of key '{key.Key}' (Text='{key.Text}').");
        return Encoding.ASCII.GetBytes($"\x1b[27;{ModifierCode(key.Modifiers)};{code}~");
    }

    private static (int Number, char Final)? KittyFunctional(Key key) => key switch
    {
        Key.Up => (1, 'A'),
        Key.Down => (1, 'B'),
        Key.Right => (1, 'C'),
        Key.Left => (1, 'D'),
        Key.Home => (1, 'H'),
        Key.End => (1, 'F'),
        Key.F1 => (1, 'P'),
        Key.F2 => (1, 'Q'),
        Key.F3 => (13, '~'),
        Key.F4 => (1, 'S'),
        Key.Insert => (2, '~'),
        Key.Delete => (3, '~'),
        Key.PageUp => (5, '~'),
        Key.PageDown => (6, '~'),
        Key.F5 => (15, '~'),
        Key.F6 => (17, '~'),
        Key.F7 => (18, '~'),
        Key.F8 => (19, '~'),
        Key.F9 => (20, '~'),
        Key.F10 => (21, '~'),
        Key.F11 => (23, '~'),
        Key.F12 => (24, '~'),
        >= Key.F13 and <= Key.F24 => (57376 + (key - Key.F13), 'u'),
        _ => null,
    };

    /// <summary>Encodes a mouse event as SGR mouse-tracking wire bytes.</summary>
    /// <param name="mouse">The mouse event to encode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mouse"/> is null.</exception>
    public static byte[] Encode(MouseEvent mouse)
    {
        ArgumentNullException.ThrowIfNull(mouse);
        var cb = 0;
        if ((mouse.Modifiers & KeyModifiers.Shift) != 0) cb |= 4;
        if ((mouse.Modifiers & KeyModifiers.Alt) != 0) cb |= 8;
        if ((mouse.Modifiers & KeyModifiers.Control) != 0) cb |= 16;
        if (mouse.Action == MouseAction.Wheel) cb |= 64 | (mouse.WheelDelta < 0 ? 1 : 0);
        else if (mouse.Action == MouseAction.Move && mouse.Button == MouseButton.None) cb |= 32 | 3;
        else
        {
            if (mouse.Action == MouseAction.Drag) cb |= 32;
            cb |= mouse.Button switch { MouseButton.Left => 0, MouseButton.Middle => 1, MouseButton.Right => 2, _ => 3 };
        }
        var final = mouse.Action == MouseAction.Release ? 'm' : 'M';
        return Encoding.ASCII.GetBytes($"\x1b[<{cb};{mouse.Position.X + 1};{mouse.Position.Y + 1}{final}");
    }

    private static byte[] CsiFinal(char final, KeyModifiers modifiers)
    {
        var mod = ModifierCode(modifiers);
        return Encoding.ASCII.GetBytes(mod > 1 ? $"\x1b[1;{mod}{final}" : $"\x1b[{final}");
    }

    private static byte[] CsiTilde(int n, KeyModifiers modifiers)
    {
        var mod = ModifierCode(modifiers);
        return Encoding.ASCII.GetBytes(mod > 1 ? $"\x1b[{n};{mod}~" : $"\x1b[{n}~");
    }

    private static int ModifierCode(KeyModifiers modifiers)
    {
        var bits = 0;
        if ((modifiers & KeyModifiers.Shift) != 0) bits |= 1;
        if ((modifiers & KeyModifiers.Alt) != 0) bits |= 2;
        if ((modifiers & KeyModifiers.Control) != 0) bits |= 4;
        if ((modifiers & KeyModifiers.Super) != 0) bits |= 8;
        if ((modifiers & KeyModifiers.Hyper) != 0) bits |= 16;
        if ((modifiers & KeyModifiers.Meta) != 0) bits |= 32;
        if ((modifiers & KeyModifiers.CapsLock) != 0) bits |= 64;
        if ((modifiers & KeyModifiers.NumLock) != 0) bits |= 128;
        return bits + 1;
    }
}
