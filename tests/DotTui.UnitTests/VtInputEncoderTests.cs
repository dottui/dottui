// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal.Emulation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:embedded-process")]
public sealed class VtInputEncoderTests
{
    private static TerminalScreen ScreenWithModes(string childOutput = "")
    {
        var screen = new TerminalScreen(new Size(80, 24));
        screen.Feed(Encoding.ASCII.GetBytes(childOutput));
        return screen;
    }

    private static string? Encode(KeyEvent key, TerminalScreen? screen = null)
    {
        var bytes = VtInputEncoder.EncodeKey(key, screen ?? ScreenWithModes());
        return bytes is null ? null : Encoding.Latin1.GetString(bytes);
    }

    private static KeyEvent Chr(string text, KeyModifiers modifiers = KeyModifiers.None) => new(Key.Character, modifiers, Text: text);

    [TestMethod]
    public void TypedTextAndControlLettersFollowTerminalConventions()
    {
        Assert.AreEqual("a", Encode(Chr("a")));
        Assert.AreEqual("A", Encode(Chr("A", KeyModifiers.Shift)));
        Assert.AreEqual("\u00e9", Encoding.UTF8.GetString(VtInputEncoder.EncodeKey(Chr("\u00e9"), ScreenWithModes())!), "non-ASCII text is UTF-8");
        Assert.AreEqual("\u0003", Encode(Chr("c", KeyModifiers.Control)), "Ctrl+C is ETX so the line discipline raises SIGINT");
        Assert.AreEqual("\u0001", Encode(Chr("a", KeyModifiers.Control)));
        Assert.AreEqual("\u001a", Encode(Chr("z", KeyModifiers.Control)));
        Assert.AreEqual("\u0000", Encode(new KeyEvent(Key.Space, KeyModifiers.Control)), "Ctrl+Space is NUL");
        Assert.AreEqual("\u001d", Encode(new KeyEvent(Key.Unknown, KeyModifiers.Control, Text: "]")));
        Assert.AreEqual("\u001bx", Encode(Chr("x", KeyModifiers.Alt)), "Alt prefixes ESC");
        Assert.AreEqual("\u001b\u0001", Encode(Chr("a", KeyModifiers.Control | KeyModifiers.Alt)));
        Assert.AreEqual(" ", Encode(new KeyEvent(Key.Space)));
        Assert.IsNull(Encode(Chr("1", KeyModifiers.Control)), "Ctrl+digit has no classic encoding");
    }

    [TestMethod]
    public void EditingKeysUseTheirClassicCodes()
    {
        Assert.AreEqual("\r", Encode(new KeyEvent(Key.Enter)));
        Assert.AreEqual("\t", Encode(new KeyEvent(Key.Tab)));
        Assert.AreEqual("\u001b[Z", Encode(new KeyEvent(Key.Tab, KeyModifiers.Shift)));
        Assert.AreEqual("\u007f", Encode(new KeyEvent(Key.Backspace)));
        Assert.AreEqual("\b", Encode(new KeyEvent(Key.Backspace, KeyModifiers.Control)));
        Assert.AreEqual("\u001b", Encode(new KeyEvent(Key.Escape)));
        Assert.AreEqual("\u001b[2~", Encode(new KeyEvent(Key.Insert)));
        Assert.AreEqual("\u001b[3~", Encode(new KeyEvent(Key.Delete)));
        Assert.AreEqual("\u001b[5~", Encode(new KeyEvent(Key.PageUp)));
        Assert.AreEqual("\u001b[6~", Encode(new KeyEvent(Key.PageDown)));
        Assert.AreEqual("\u001b[H", Encode(new KeyEvent(Key.Home)));
        Assert.AreEqual("\u001b[F", Encode(new KeyEvent(Key.End)));
    }

    [TestMethod]
    public void ArrowsAndFunctionKeysEncodeModifiersAsXtermParameters()
    {
        Assert.AreEqual("\u001b[A", Encode(new KeyEvent(Key.Up)));
        Assert.AreEqual("\u001b[B", Encode(new KeyEvent(Key.Down)));
        Assert.AreEqual("\u001b[C", Encode(new KeyEvent(Key.Right)));
        Assert.AreEqual("\u001b[D", Encode(new KeyEvent(Key.Left)));
        Assert.AreEqual("\u001b[1;5A", Encode(new KeyEvent(Key.Up, KeyModifiers.Control)));
        Assert.AreEqual("\u001b[1;4D", Encode(new KeyEvent(Key.Left, KeyModifiers.Shift | KeyModifiers.Alt)));
        Assert.AreEqual("\u001b[3;5~", Encode(new KeyEvent(Key.Delete, KeyModifiers.Control)));

        Assert.AreEqual("\u001bOP", Encode(new KeyEvent(Key.F1)));
        Assert.AreEqual("\u001bOS", Encode(new KeyEvent(Key.F4)));
        Assert.AreEqual("\u001b[1;2P", Encode(new KeyEvent(Key.F1, KeyModifiers.Shift)));
        Assert.AreEqual("\u001b[15~", Encode(new KeyEvent(Key.F5)));
        Assert.AreEqual("\u001b[17~", Encode(new KeyEvent(Key.F6)));
        Assert.AreEqual("\u001b[18~", Encode(new KeyEvent(Key.F7)));
        Assert.AreEqual("\u001b[19~", Encode(new KeyEvent(Key.F8)));
        Assert.AreEqual("\u001b[20~", Encode(new KeyEvent(Key.F9)));
        Assert.AreEqual("\u001b[21~", Encode(new KeyEvent(Key.F10)));
        Assert.AreEqual("\u001b[23~", Encode(new KeyEvent(Key.F11)));
        Assert.AreEqual("\u001b[24~", Encode(new KeyEvent(Key.F12)));
        Assert.AreEqual("\u001b[15;5~", Encode(new KeyEvent(Key.F5, KeyModifiers.Control)));
    }

    [TestMethod]
    public void ReleasesAndUnmappedKeysProduceNothing()
    {
        Assert.IsNull(Encode(new KeyEvent(Key.Enter, Action: KeyAction.Release)));
        Assert.IsNull(Encode(new KeyEvent(Key.Unknown)));
        Assert.IsNull(Encode(new KeyEvent(Key.F24)));
    }

    [TestMethod]
    public void ApplicationCursorKeysSwitchUnmodifiedArrowsHomeAndEndToSs3()
    {
        var screen = ScreenWithModes();
        Assert.AreEqual("\u001b[A", Encode(new KeyEvent(Key.Up), screen));

        screen.Feed("\x1b[?1h"u8);
        Assert.AreEqual("\u001bOA", Encode(new KeyEvent(Key.Up), screen));
        Assert.AreEqual("\u001bOD", Encode(new KeyEvent(Key.Left), screen));
        Assert.AreEqual("\u001bOH", Encode(new KeyEvent(Key.Home), screen));
        Assert.AreEqual("\u001bOF", Encode(new KeyEvent(Key.End), screen));
        Assert.AreEqual("\u001b[1;5A", Encode(new KeyEvent(Key.Up, KeyModifiers.Control), screen), "modified keys stay CSI");
        Assert.AreEqual("\u001b[3~", Encode(new KeyEvent(Key.Delete), screen), "DECCKM only affects cursor keys");

        screen.Feed("\x1b[?1l"u8);
        Assert.AreEqual("\u001b[A", Encode(new KeyEvent(Key.Up), screen));
    }

    [TestMethod]
    public void PasteIsBracketedOnlyWhenTheChildEnabledMode2004()
    {
        var screen = ScreenWithModes();
        Assert.AreEqual("hello\nworld", Encoding.UTF8.GetString(VtInputEncoder.EncodePaste("hello\nworld", screen)));

        screen.Feed("\x1b[?2004h"u8);
        Assert.AreEqual("\u001b[200~hello\nworld\u001b[201~", Encoding.UTF8.GetString(VtInputEncoder.EncodePaste("hello\nworld", screen)));
        Assert.AreEqual("\u001b[200~ab\u001b[201~", Encoding.UTF8.GetString(VtInputEncoder.EncodePaste("a\u001b[201~b", screen)), "pasted text must not be able to end the paste early");

        screen.Feed("\x1b[?2004l"u8);
        Assert.AreEqual("x", Encoding.UTF8.GetString(VtInputEncoder.EncodePaste("x", screen)));
    }

    private static readonly Rect View = new(8, 3, 40, 10);

    private static string? Mouse(MouseEvent mouse, string childModes)
    {
        var bytes = VtInputEncoder.EncodeMouse(mouse, View, ScreenWithModes(childModes));
        return bytes is null ? null : Encoding.ASCII.GetString(bytes);
    }

    [TestMethod]
    public void MouseIsNeverForwardedUnlessTheChildEnabledTrackingWithSgrEncoding()
    {
        var press = new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(10, 5));

        Assert.IsNull(Mouse(press, ""), "no tracking mode");
        Assert.IsNull(Mouse(press, "\x1b[?1000h"), "tracking without SGR encoding cannot address large screens, so it is not forwarded");
        Assert.IsNull(Mouse(press, "\x1b[?1006h"), "SGR encoding alone does not request reports");
        Assert.AreEqual("\u001b[<0;3;3M", Mouse(press, "\x1b[?1000h\x1b[?1006h"), "positions are 1-based and relative to the view");
        Assert.IsNull(Mouse(press, "\x1b[?1000h\x1b[?1006h\x1b[?1000l"), "disabling the mode stops forwarding");
    }

    [TestMethod]
    public void MouseActionsAreGatedByTheTrackingLevelTheChildAskedFor()
    {
        const string Sgr = "\x1b[?1006h";
        var release = new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(10, 5));
        var drag = new MouseEvent(MouseAction.Drag, MouseButton.Left, new Point(11, 5));
        var move = new MouseEvent(MouseAction.Move, MouseButton.None, new Point(12, 6));

        Assert.AreEqual("\u001b[<0;3;3m", Mouse(release, "\x1b[?1000h" + Sgr), "a release ends with a lowercase m");
        Assert.IsNull(Mouse(drag, "\x1b[?1000h" + Sgr));
        Assert.AreEqual("\u001b[<32;4;3M", Mouse(drag, "\x1b[?1002h" + Sgr));
        Assert.IsNull(Mouse(move, "\x1b[?1002h" + Sgr));
        Assert.AreEqual("\u001b[<35;5;4M", Mouse(move, "\x1b[?1003h" + Sgr));
    }

    [TestMethod]
    public void MouseButtonsWheelAndModifiersUseSgrButtonCodes()
    {
        const string Modes = "\x1b[?1000h\x1b[?1006h";
        Assert.AreEqual("\u001b[<1;1;1M", Mouse(new MouseEvent(MouseAction.Press, MouseButton.Middle, new Point(8, 3)), Modes));
        Assert.AreEqual("\u001b[<2;1;1M", Mouse(new MouseEvent(MouseAction.Press, MouseButton.Right, new Point(8, 3)), Modes));
        Assert.AreEqual("\u001b[<64;2;2M", Mouse(new MouseEvent(MouseAction.Wheel, MouseButton.None, new Point(9, 4), WheelDelta: 1), Modes), "positive delta is wheel up");
        Assert.AreEqual("\u001b[<65;2;2M", Mouse(new MouseEvent(MouseAction.Wheel, MouseButton.None, new Point(9, 4), WheelDelta: -1), Modes));
        Assert.AreEqual("\u001b[<20;1;1M", Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(8, 3), KeyModifiers.Shift | KeyModifiers.Control), Modes));
        Assert.AreEqual("\u001b[<8;1;1M", Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(8, 3), KeyModifiers.Alt), Modes));
    }

    [TestMethod]
    public void MouseOutsideTheViewIsNotForwarded()
    {
        const string Modes = "\x1b[?1003h\x1b[?1006h";
        Assert.IsNull(Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(7, 3)), Modes));
        Assert.IsNull(Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(48, 3)), Modes));
        Assert.IsNull(Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(8, 13)), Modes));
        Assert.AreEqual("\u001b[<0;40;10M", Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(47, 12)), Modes));
    }

    [TestMethod]
    public void DecModesReportPowerOnDefaultsAndFollowTheChild()
    {
        var screen = ScreenWithModes();
        Assert.IsTrue(screen.IsDecModeEnabled(7), "autowrap is on at power-on");
        Assert.IsTrue(screen.IsDecModeEnabled(25), "the cursor is visible at power-on");
        Assert.IsFalse(screen.IsDecModeEnabled(1));
        Assert.IsFalse(screen.IsDecModeEnabled(2004));

        screen.Feed("\x1b[?1;2004h\x1b[?25l\x1b[?7l\x1b[?1049h"u8);
        Assert.IsTrue(screen.IsDecModeEnabled(1));
        Assert.IsTrue(screen.IsDecModeEnabled(2004));
        Assert.IsFalse(screen.IsDecModeEnabled(25));
        Assert.IsFalse(screen.IsDecModeEnabled(7));
        Assert.IsTrue(screen.IsDecModeEnabled(1049));
    }
}
