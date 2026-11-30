// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:text-editor-selection")]
public sealed class TextEditorSelectionTests
{
    private static async Task<(TestApplication App, TextEditor Editor)> StartAsync(string text, Size size, Control? root = null, TextEditor? editor = null)
    {
        editor ??= new TextEditor(new EditorState(new TextDocument(text)));
        var app = new TestApplication(root ?? editor, size);
        app.Application.SetFocus(editor);
        await app.PumpUntilIdleAsync();
        return (app, editor);
    }

    private static void Chord(TestApplication app, string letter) => app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: letter));

    private static async Task<string?> ClipboardAsync(TestApplication app) => (await app.Application.Clipboard.ReadTextAsync()).Text;

    private static async Task MouseAsync(TestApplication app, MouseAction action, int x, int y, int advanceMs = 100)
    {
        app.Advance(TimeSpan.FromMilliseconds(advanceMs));
        app.Mouse(new MouseEvent(action, MouseButton.Left, new Point(x, y)));
        await app.PumpUntilIdleAsync();
    }

    [TestMethod]
    public async Task SelectAllThenCopyPutsTheWholeDocumentOnTheClipboard()
    {
        var (app, _) = await StartAsync("hello\nworld", new Size(20, 3));
        await using var _ = app;
        Chord(app, "a");
        Chord(app, "c");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("hello\nworld", await ClipboardAsync(app));
    }

    [TestMethod]
    public async Task CopyWithNothingSelectedIsLeftForTheApplication()
    {
        var (app, editor) = await StartAsync("hello", new Size(20, 3));
        await using var _ = app;
        Assert.IsFalse(editor.OnKey(new KeyEvent(Key.Character, KeyModifiers.Control, KeyAction.Press, "c")));
        Assert.IsNull(await ClipboardAsync(app));
    }

    [TestMethod]
    public async Task CutRemovesTheSelectionAndPasteInsertsTheClipboard()
    {
        var (app, editor) = await StartAsync("hello world", new Size(20, 3));
        await using var _ = app;
        for (var i = 0; i < 5; i++) app.SendKey(new KeyEvent(Key.Right, KeyModifiers.Shift));
        Chord(app, "x");
        await app.PumpUntilIdleAsync();
        using (var snapshot = editor.State.Document.Snapshot()) Assert.AreEqual(" world", snapshot.GetLine(0).Text.ToString());
        Assert.AreEqual("hello", await ClipboardAsync(app));

        Chord(app, "v");
        await app.PumpUntilIdleAsync();
        using (var snapshot = editor.State.Document.Snapshot()) Assert.AreEqual("hello world", snapshot.GetLine(0).Text.ToString());
    }

    [TestMethod]
    public async Task ReadOnlyEditorsCopyButNeverCutOrPaste()
    {
        var editor = new TextEditor(new EditorState(new TextDocument("keep")) { ReadOnly = true });
        var (app, _) = await StartAsync("", new Size(20, 3), editor: editor);
        await using var _ = app;
        Chord(app, "a");
        Chord(app, "x");
        await app.PumpUntilIdleAsync();
        using (var snapshot = editor.State.Document.Snapshot()) Assert.AreEqual("keep", snapshot.GetLine(0).Text.ToString());
        Assert.AreEqual("keep", await ClipboardAsync(app));
    }

    [TestMethod]
    public async Task DraggingSelectsAcrossLinesAndTheSelectionIsPainted()
    {
        var (app, _) = await StartAsync("abc\ndef\nghi", new Size(20, 4));
        await using var _ = app;
        await MouseAsync(app, MouseAction.Press, 1, 0);
        await MouseAsync(app, MouseAction.Drag, 2, 2);
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
        var frame = app.CaptureFrame();
        Assert.IsFalse(frame[0, 0].Style.Decorations.HasFlag(TextDecorations.Reverse), "before the selection start");
        Assert.IsTrue(frame[1, 0].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(frame[0, 1].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(frame[1, 2].Style.Decorations.HasFlag(TextDecorations.Reverse));
        Assert.IsTrue(frame[2, 2].Style.Decorations.HasFlag(TextDecorations.Reverse), "the cell under the caret at the selection end is drawn with the caret style");
        await MouseAsync(app, MouseAction.Release, 2, 2);

        Chord(app, "c");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("bc\ndef\ngh", await ClipboardAsync(app));
    }

    [TestMethod]
    public async Task DoubleClickSelectsTheWordAndTripleClickTheLine()
    {
        var (app, _) = await StartAsync("foo bar\nnext", new Size(20, 3));
        await using var _ = app;
        await MouseAsync(app, MouseAction.Press, 5, 0, advanceMs: 800);
        await MouseAsync(app, MouseAction.Release, 5, 0);
        await MouseAsync(app, MouseAction.Press, 5, 0);
        Chord(app, "c");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("bar", await ClipboardAsync(app));

        await MouseAsync(app, MouseAction.Release, 5, 0);
        await MouseAsync(app, MouseAction.Press, 5, 0);
        Chord(app, "c");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("foo bar\n", await ClipboardAsync(app));
    }

    [TestMethod]
    public async Task DraggingBelowTheEditorExtendsOneLinePerEventAndScrolls()
    {
        var editor = new TextEditor(new EditorState(new TextDocument(string.Join('\n', Enumerable.Range(0, 10).Select(i => $"line{i}")))))
        {
            LayoutStyle = new LayoutStyle { Height = 3 },
        };
        var root = new Column([editor, new Label("footer")]);
        var (app, _) = await StartAsync("", new Size(20, 5), root, editor);
        await using var _ = app;

        await MouseAsync(app, MouseAction.Press, 0, 0);
        for (var i = 0; i < 4; i++) await MouseAsync(app, MouseAction.Drag, 0, 3);
        await MouseAsync(app, MouseAction.Release, 0, 3);
        Chord(app, "c");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("line0\nline1\nline2\nline3\n", await ClipboardAsync(app));
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("2", app.CaptureFrame()[4, 0].Glyph, "four downs put the caret on line4, so the 3-row view scrolled to show lines 2-4");
    }
}
