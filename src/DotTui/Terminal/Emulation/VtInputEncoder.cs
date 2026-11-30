// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Terminal.Emulation;

/// <summary>Turns DotTui input events into the bytes a program running on a pseudo-terminal expects to read, following xterm's conventions and the modes the child itself has switched on (read through <see cref="TerminalScreen.IsDecModeEnabled"/>): application cursor keys (1), mouse tracking (1000, 1002, 1003) with SGR encoding (1006), and bracketed paste (2004). Every method is pure; nothing is written anywhere.</summary>
public static class VtInputEncoder
{
    private const byte Esc = 0x1b;

    /// <summary>Encodes typed text as UTF-8.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The UTF-8 bytes.</returns>
    public static byte[] EncodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Encoding.UTF8.GetBytes(text);
    }

    /// <summary>Encodes a pasted block of text, wrapped in <c>ESC [ 200 ~</c> and <c>ESC [ 201 ~</c> when the child has enabled bracketed paste (mode 2004), and sent as plain typed text otherwise. An embedded end-of-paste marker is removed so pasted text can never end the paste early.</summary>
    /// <param name="text">The pasted text.</param>
    /// <param name="screen">The child's screen, which tracks the child's modes.</param>
    /// <returns>The bytes to write to the child.</returns>
    public static byte[] EncodePaste(string text, TerminalScreen screen)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(screen);
        if (!screen.IsDecModeEnabled(2004)) return Encoding.UTF8.GetBytes(text);
        var body = Encoding.UTF8.GetBytes(text.Replace("\x1b[201~", string.Empty, StringComparison.Ordinal));
        var result = new byte[body.Length + 12];
        "\x1b[200~"u8.CopyTo(result);
        body.CopyTo(result, 6);
        "\x1b[201~"u8.CopyTo(result.AsSpan(6 + body.Length));
        return result;
    }

    /// <summary>Encodes a key press for the child. Key releases and keys with no terminal encoding produce null.</summary>
    /// <param name="key">The key event.</param>
    /// <param name="screen">The child's screen, which tracks the child's modes.</param>
    /// <returns>The bytes to write to the child, or null when the key has no encoding.</returns>
    public static byte[]? EncodeKey(KeyEvent key, TerminalScreen screen)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(screen);
        if (key.Action == KeyAction.Release) return null;

        var ctrl = key.Modifiers.HasFlag(KeyModifiers.Control);
        var alt = key.Modifiers.HasFlag(KeyModifiers.Alt);
        var shift = key.Modifiers.HasFlag(KeyModifiers.Shift);
        var modifier = ModifierParameter(key.Modifiers);
        var applicationCursor = screen.IsDecModeEnabled(1);

        switch (key.Key)
        {
            case Key.Character or Key.Unknown when !string.IsNullOrEmpty(key.Text):
                return EncodeCharacter(key.Text, ctrl, alt);
            case Key.Space:
                return EncodeCharacter(" ", ctrl, alt);
            case Key.Enter:
                return AltPrefixed(alt, [(byte)'\r']);
            case Key.Tab:
                return shift ? "\x1b[Z"u8.ToArray() : AltPrefixed(alt, [(byte)'\t']);
            case Key.Backspace:
                return AltPrefixed(alt, [ctrl ? (byte)0x08 : (byte)0x7f]);
            case Key.Escape:
                return AltPrefixed(alt, [Esc]);
            case Key.Up: return Cursor('A', modifier, applicationCursor);
            case Key.Down: return Cursor('B', modifier, applicationCursor);
            case Key.Right: return Cursor('C', modifier, applicationCursor);
            case Key.Left: return Cursor('D', modifier, applicationCursor);
            case Key.Home: return Cursor('H', modifier, applicationCursor);
            case Key.End: return Cursor('F', modifier, applicationCursor);
            case Key.Insert: return Tilde(2, modifier);
            case Key.Delete: return Tilde(3, modifier);
            case Key.PageUp: return Tilde(5, modifier);
            case Key.PageDown: return Tilde(6, modifier);
            case Key.F1: return FunctionLow('P', modifier);
            case Key.F2: return FunctionLow('Q', modifier);
            case Key.F3: return FunctionLow('R', modifier);
            case Key.F4: return FunctionLow('S', modifier);
            case Key.F5: return Tilde(15, modifier);
            case Key.F6: return Tilde(17, modifier);
            case Key.F7: return Tilde(18, modifier);
            case Key.F8: return Tilde(19, modifier);
            case Key.F9: return Tilde(20, modifier);
            case Key.F10: return Tilde(21, modifier);
            case Key.F11: return Tilde(23, modifier);
            case Key.F12: return Tilde(24, modifier);
            case Key.F13: return Tilde(25, modifier);
            case Key.F14: return Tilde(26, modifier);
            case Key.F15: return Tilde(28, modifier);
            case Key.F16: return Tilde(29, modifier);
            case Key.F17: return Tilde(31, modifier);
            case Key.F18: return Tilde(32, modifier);
            case Key.F19: return Tilde(33, modifier);
            case Key.F20: return Tilde(34, modifier);
            default: return null;
        }
    }

    /// <summary>Encodes a mouse event as an SGR report (<c>CSI &lt; button ; column ; row M</c>, or <c>m</c> for a release) at a position relative to the view, and only when the child asked for it: it must have enabled SGR encoding (1006) and a tracking mode (1000 for presses, releases and wheel; 1002 also for drags; 1003 also for plain movement). Otherwise the event is not forwarded and null is returned.</summary>
    /// <param name="mouse">The mouse event in application coordinates.</param>
    /// <param name="viewBounds">The bounds of the view showing the child, in the same coordinates.</param>
    /// <param name="screen">The child's screen, which tracks the child's modes.</param>
    /// <returns>The bytes to write to the child, or null when the child is not listening for this event.</returns>
    public static byte[]? EncodeMouse(MouseEvent mouse, Rect viewBounds, TerminalScreen screen)
    {
        ArgumentNullException.ThrowIfNull(mouse);
        ArgumentNullException.ThrowIfNull(screen);
        if (!screen.IsDecModeEnabled(1006)) return null;
        var anyMotion = screen.IsDecModeEnabled(1003);
        var dragMotion = anyMotion || screen.IsDecModeEnabled(1002);
        var anyTracking = dragMotion || screen.IsDecModeEnabled(1000);
        if (!anyTracking) return null;
        if (mouse.Action == MouseAction.Move && !anyMotion) return null;
        if (mouse.Action == MouseAction.Drag && !dragMotion) return null;
        if (!viewBounds.Contains(mouse.Position)) return null;

        int code;
        switch (mouse.Action)
        {
            case MouseAction.Wheel:
                code = mouse.WheelDelta > 0 ? 64 : 65;
                break;
            case MouseAction.Move:
                code = 3 + 32;
                break;
            default:
                code = mouse.Button switch
                {
                    MouseButton.Left => 0,
                    MouseButton.Middle => 1,
                    MouseButton.Right => 2,
                    MouseButton.Button4 => 128,
                    MouseButton.Button5 => 129,
                    _ => -1,
                };
                if (code < 0) return null;
                if (mouse.Action == MouseAction.Drag) code += 32;
                break;
        }
        if (mouse.Modifiers.HasFlag(KeyModifiers.Shift)) code += 4;
        if (mouse.Modifiers.HasFlag(KeyModifiers.Alt)) code += 8;
        if (mouse.Modifiers.HasFlag(KeyModifiers.Control)) code += 16;

        var column = mouse.Position.X - viewBounds.X + 1;
        var row = mouse.Position.Y - viewBounds.Y + 1;
        var final = mouse.Action == MouseAction.Release ? 'm' : 'M';
        return Encoding.ASCII.GetBytes($"\x1b[<{code};{column};{row}{final}");
    }

    // 1 + Shift(1) + Alt(2) + Ctrl(4) + Meta/Super(8), the xterm modifier parameter; 1 means "no modifier".
    private static int ModifierParameter(KeyModifiers modifiers)
    {
        var value = 0;
        if (modifiers.HasFlag(KeyModifiers.Shift)) value |= 1;
        if (modifiers.HasFlag(KeyModifiers.Alt)) value |= 2;
        if (modifiers.HasFlag(KeyModifiers.Control)) value |= 4;
        if ((modifiers & (KeyModifiers.Meta | KeyModifiers.Super)) != 0) value |= 8;
        return value + 1;
    }

    private static byte[] AltPrefixed(bool alt, byte[] bytes) => alt ? [Esc, .. bytes] : bytes;

    private static byte[]? EncodeCharacter(string text, bool ctrl, bool alt)
    {
        byte[] bytes;
        if (ctrl)
        {
            if (text.Length != 1) return null;
            var c = text[0];
            byte? control = c switch
            {
                >= 'a' and <= 'z' => (byte)(c - 'a' + 1),
                >= 'A' and <= 'Z' => (byte)(c - 'A' + 1),
                ' ' or '@' => 0x00,
                '[' => 0x1b,
                '\\' => 0x1c,
                ']' => 0x1d,
                '^' => 0x1e,
                '_' => 0x1f,
                '?' => 0x7f,
                _ => null,
            };
            if (control is null) return null;
            bytes = [control.Value];
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(text);
        }
        return AltPrefixed(alt, bytes);
    }

    // Arrows, Home and End: SS3 X when the child enabled application cursor keys and no modifier is held, otherwise CSI X or CSI 1 ; m X.
    private static byte[] Cursor(char final, int modifier, bool applicationCursor)
    {
        if (modifier > 1) return Encoding.ASCII.GetBytes($"\x1b[1;{modifier}{final}");
        return Encoding.ASCII.GetBytes(applicationCursor ? $"\x1bO{final}" : $"\x1b[{final}");
    }

    // F1-F4: SS3 P-S, or CSI 1 ; m P-S when modified.
    private static byte[] FunctionLow(char final, int modifier)
        => Encoding.ASCII.GetBytes(modifier > 1 ? $"\x1b[1;{modifier}{final}" : $"\x1bO{final}");

    // Insert, Delete, PageUp, PageDown, F5 and up: CSI n ~, or CSI n ; m ~ when modified.
    private static byte[] Tilde(int number, int modifier)
        => Encoding.ASCII.GetBytes(modifier > 1 ? $"\x1b[{number};{modifier}~" : $"\x1b[{number}~");
}
