// SPDX-License-Identifier: MIT

using DotTui.Terminal;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:text-input-selection")]
public sealed class TextInputSelectionTests
{
    private static bool Press(TextInput input, Key key, string? text = null, KeyModifiers modifiers = KeyModifiers.None)
        => input.OnKey(new KeyEvent(key, modifiers, KeyAction.Press, text));

    private static async Task<TestApplication> StartAsync(TextInput input, int width = 30)
    {
        var app = new TestApplication(input, new Size(width, 1));
        app.Application.SetFocus(input);
        await app.PumpUntilIdleAsync();
        return app;
    }

    private static async Task ClickAsync(TestApplication app, int x, MouseAction action = MouseAction.Press, int advanceMs = 100)
    {
        app.Advance(TimeSpan.FromMilliseconds(advanceMs));
        app.Mouse(new MouseEvent(action, MouseButton.Left, new Point(x, 0)));
        await app.PumpUntilIdleAsync();
    }

    [TestMethod]
    public void ShiftArrowsExtendTheSelectionAndTypingReplacesIt()
    {
        var input = new TextInput { Text = "hello", CursorPosition = 0 };
        for (var i = 0; i < 3; i++) Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Assert.AreEqual("hel", input.SelectedText);

        Press(input, Key.Character, "X");
        Assert.AreEqual("Xlo", input.Text);
        Assert.AreEqual(1, input.CursorPosition);
        Assert.AreEqual(string.Empty, input.SelectedText);
    }

    [TestMethod]
    public void ShiftHomeAndEndSelectToTheEnds()
    {
        var input = new TextInput { Text = "hello", CursorPosition = 2 };
        Press(input, Key.End, modifiers: KeyModifiers.Shift);
        Assert.AreEqual("llo", input.SelectedText);
        Press(input, Key.Home, modifiers: KeyModifiers.Shift);
        Assert.AreEqual("he", input.SelectedText, "the anchor stays where the selection began");
    }

    [TestMethod]
    public void PlainArrowsCollapseTheSelectionToItsEdges()
    {
        var input = new TextInput { Text = "hello", CursorPosition = 1 };
        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Left);
        Assert.AreEqual((1, string.Empty), (input.CursorPosition, input.SelectedText));

        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Right);
        Assert.AreEqual((3, string.Empty), (input.CursorPosition, input.SelectedText));
    }

    [TestMethod]
    public void BackspaceAndDeleteRemoveJustTheSelection()
    {
        var input = new TextInput { Text = "abcdef", CursorPosition = 1 };
        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Backspace);
        Assert.AreEqual(("adef", 1), (input.Text, input.CursorPosition));

        Press(input, Key.Right, modifiers: KeyModifiers.Shift);
        Press(input, Key.Delete);
        Assert.AreEqual(("aef", 1), (input.Text, input.CursorPosition));
    }

    [TestMethod]
    public void CtrlASelectsAllAndCtrlLettersNeverTypeText()
    {
        var input = new TextInput { Text = "abc" };
        Assert.IsTrue(Press(input, Key.Character, "a", KeyModifiers.Control));
        Assert.AreEqual("abc", input.SelectedText);
        Assert.IsFalse(Press(input, Key.Character, "q", KeyModifiers.Control));
        Assert.AreEqual("abc", input.Text);
    }

    [TestMethod]
    public async Task CopyCutAndPasteUseTheApplicationClipboard()
    {
        var input = new TextInput { Text = "hello world", CursorPosition = 0 };
        await using var app = await StartAsync(input);
        for (var i = 0; i < 5; i++) app.SendKey(new KeyEvent(Key.Right, KeyModifiers.Shift));
        await app.PumpUntilIdleAsync();

        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "c"));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("hello", (await app.Application.Clipboard.ReadTextAsync()).Text);
        Assert.AreEqual("hello world", input.Text);

        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "x"));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(" world", input.Text);
        Assert.AreEqual("hello", (await app.Application.Clipboard.ReadTextAsync()).Text);

        app.SendKey(new KeyEvent(Key.End));
        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "v"));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(" worldhello", input.Text);
    }

    [TestMethod]
    public async Task CtrlCWithoutASelectionIsLeftForTheApplication()
    {
        var input = new TextInput { Text = "abc" };
        await using var app = await StartAsync(input);
        Assert.IsFalse(Press(input, Key.Character, "c", KeyModifiers.Control));
        Assert.IsFalse((await app.Application.Clipboard.ReadTextAsync()).Text is not null);
    }

    [TestMethod]
    public async Task PasswordFieldsNeverCopyOrCut()
    {
        var input = new TextInput { Text = "secret", Password = true };
        await using var app = await StartAsync(input);
        Press(input, Key.Character, "a", KeyModifiers.Control);
        Assert.IsFalse(Press(input, Key.Character, "c", KeyModifiers.Control));
        Assert.IsFalse(Press(input, Key.Character, "x", KeyModifiers.Control));
        Assert.AreEqual("secret", input.Text);
        Assert.AreEqual(ClipboardStatus.Unavailable, (await app.Application.Clipboard.ReadTextAsync()).Status);
    }

    [TestMethod]
    public async Task MousePressDragDoubleAndTripleClickSelect()
    {
        var input = new TextInput { Text = "hello world" };
        await using var app = await StartAsync(input);

        await ClickAsync(app, 1);
        await ClickAsync(app, 4, MouseAction.Drag);
        Assert.AreEqual("ell", input.SelectedText);
        await ClickAsync(app, 4, MouseAction.Release);

        await ClickAsync(app, 8, advanceMs: 800);
        await ClickAsync(app, 8, MouseAction.Release);
        await ClickAsync(app, 8);
        Assert.AreEqual("world", input.SelectedText);
        await ClickAsync(app, 8, MouseAction.Release);
        await ClickAsync(app, 8);
        Assert.AreEqual("hello world", input.SelectedText);
    }

    [TestMethod]
    public async Task TheSelectionIsDrawnWithTheSelectionStyle()
    {
        var input = new TextInput { Text = "hello" };
        await using var app = await StartAsync(input);
        input.SelectionAnchor = 1;
        input.CursorPosition = 3;
        app.Application.Invalidate();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();

        var frame = app.CaptureFrame();
        Assert.IsFalse(frame[0, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(frame[1, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(frame[2, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsFalse(frame[3, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
    }
}
