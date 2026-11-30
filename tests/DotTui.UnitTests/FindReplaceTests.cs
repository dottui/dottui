// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:find-replace")]
public sealed class FindReplaceTests
{
    private const string Sample = "\n\nthe cat sat\nCat and cat\nconcatenate cat\n";

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task<(TestApplication App, TextEditor Editor)> StartAsync(string text = Sample)
    {
        var editor = new TextEditor(new EditorState(new TextDocument(text)));
        var app = new TestApplication(editor, new Size(50, 10));
        app.Application.SetFocus(editor);
        await SettleAsync(app);
        return (app, editor);
    }

    private static async Task<FindReplaceBar> OpenAsync(TestApplication app, TextEditor editor, bool replace = false)
    {
        FindReplaceBar? bar = null;
        await app.Application.Dispatcher.InvokeAsync(() => { bar = editor.ShowFind(replace); return ValueTask.CompletedTask; });
        await SettleAsync(app);
        return bar!;
    }

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None, string? text = null)
    {
        app.SendKey(new KeyEvent(key, modifiers, Text: text));
        await SettleAsync(app);
    }

    private static string Text(TextEditor editor)
    {
        using var snapshot = editor.State.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    private static string Row(TestApplication app, int y)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString();
    }

    [TestMethod]
    public async Task CtrlFOpensTheBarAndTypingFindsEveryMatchCaseInsensitively()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        await PressAsync(app, Key.Character, KeyModifiers.Control, "f");
        app.TypeText("cat");
        await SettleAsync(app);

        var bar = await OpenAsync(app, editor);
        Assert.AreEqual(5, bar.Matches.Count, "cat, Cat, cat, concatenate, cat");
        Assert.AreEqual(0, bar.ActiveIndex);
        Assert.Contains("1 of 5", Row(app, 0));
        Assert.AreEqual(Text(editor).IndexOf("cat", StringComparison.Ordinal), editor.State.Selection!.Value.Range.Start.Offset, "the first match is selected");
    }

    [TestMethod]
    public async Task EnterAndF3GoForwardShiftGoesBackAndBothWrap()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        var bar = await OpenAsync(app, editor);
        app.TypeText("cat");
        await SettleAsync(app);

        await PressAsync(app, Key.Enter);
        Assert.AreEqual(1, bar.ActiveIndex);
        await PressAsync(app, Key.F3);
        Assert.AreEqual(2, bar.ActiveIndex);
        await PressAsync(app, Key.Enter, KeyModifiers.Shift);
        await PressAsync(app, Key.F3, KeyModifiers.Shift);
        Assert.AreEqual(0, bar.ActiveIndex);
        await PressAsync(app, Key.F3, KeyModifiers.Shift);
        Assert.AreEqual(4, bar.ActiveIndex, "going back from the first match wraps to the last");
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(0, bar.ActiveIndex, "going on from the last match wraps to the first");
    }

    [TestMethod]
    public async Task AltChordsToggleCaseWholeWordAndRegex()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        var bar = await OpenAsync(app, editor);
        app.TypeText("cat");
        await SettleAsync(app);
        Assert.AreEqual(5, bar.Matches.Count);

        await PressAsync(app, Key.Character, KeyModifiers.Alt, "c");
        Assert.IsTrue(bar.CaseSensitive);
        Assert.AreEqual(4, bar.Matches.Count, "'Cat' no longer matches");

        await PressAsync(app, Key.Character, KeyModifiers.Alt, "w");
        Assert.IsTrue(bar.WholeWord);
        Assert.AreEqual(3, bar.Matches.Count, "'concatenate' no longer matches");
        Assert.AreEqual("cat", bar.FindText, "Alt chords are never typed into the field");

        await PressAsync(app, Key.Character, KeyModifiers.Alt, "r");
        Assert.IsTrue(bar.UseRegex);
        bar.FindText = "c.t";
        Assert.AreEqual(3, bar.Matches.Count);
        bar.FindText = "c.t(";
        Assert.IsNotNull(bar.Error);
        Assert.StartsWith("Invalid pattern", bar.Error);
        Assert.AreEqual(0, bar.Matches.Count);
        await SettleAsync(app);
        Assert.Contains("Invalid pattern", string.Concat(Enumerable.Range(0, 10).Select(y => Row(app, y))), "the error is shown in the bar");
    }

    [TestMethod]
    public async Task MatchesAreMarkedAndTheActiveOneIsEmphasised()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        var bar = await OpenAsync(app, editor);
        app.TypeText("sat");
        await SettleAsync(app);
        Assert.AreEqual(1, bar.Matches.Count);
        await PressAsync(app, Key.Escape);
        var frame = app.CaptureFrame();
        Assert.AreEqual(Color.Default, frame[8, 2].Style.Background, "no mark remains after the bar is closed");

        bar = await OpenAsync(app, editor);
        app.TypeText("sat");
        await SettleAsync(app);
        frame = app.CaptureFrame();
        Assert.AreEqual(Color.Indexed(11), frame[8, 2].Style.Background, "the active match uses the SearchMatchActive token");
        Assert.AreEqual(Color.Default, frame[0, 2].Style.Background, "text outside the match is untouched");
    }

    [TestMethod]
    public async Task ReplaceCurrentReplacesOneMatchAndMovesOn()
    {
        var (app, editor) = await StartAsync("a cat\nb cat\nc cat\n");
        await using var _ = app;
        var bar = await OpenAsync(app, editor, replace: true);
        app.TypeText("cat");
        await PressAsync(app, Key.Tab);
        app.TypeText("dog");
        await SettleAsync(app);

        await PressAsync(app, Key.Enter);
        Assert.AreEqual("a dog\nb cat\nc cat\n", Text(editor));
        Assert.AreEqual(2, bar.Matches.Count);
        Assert.AreEqual(0, bar.ActiveIndex, "the next match is current");
    }

    [TestMethod]
    public async Task ReplaceAllIsOneUndoStep()
    {
        var (app, editor) = await StartAsync("cat, cat\ncat");
        await using var _ = app;
        var bar = await OpenAsync(app, editor, replace: true);
        app.TypeText("cat");
        await PressAsync(app, Key.Tab);
        app.TypeText("tiger");
        await SettleAsync(app);

        await PressAsync(app, Key.Character, KeyModifiers.Alt, "a");
        Assert.AreEqual("tiger, tiger\ntiger", Text(editor));
        Assert.AreEqual(0, bar.Matches.Count);

        editor.State.Apply(new Undo());
        Assert.AreEqual("cat, cat\ncat", Text(editor), "one undo restores every replacement");
        editor.State.Apply(new Redo());
        Assert.AreEqual("tiger, tiger\ntiger", Text(editor));
    }

    [TestMethod]
    public async Task ReadOnlyEditorsSearchButNeverReplace()
    {
        var editor = new TextEditor(new EditorState(new TextDocument("cat cat")) { ReadOnly = true });
        await using var app = new TestApplication(editor, new Size(50, 6));
        app.Application.SetFocus(editor);
        await SettleAsync(app);
        var bar = await OpenAsync(app, editor, replace: true);
        app.TypeText("cat");
        await SettleAsync(app);
        bar.ReplaceAll();
        Assert.AreEqual("cat cat", Text(editor));
        Assert.AreEqual(2, bar.Matches.Count);
    }

    [TestMethod]
    public async Task EscapeClosesTheBarAndFocusReturnsToTheEditor()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        await OpenAsync(app, editor);
        Assert.AreNotSame(editor, app.Application.FocusedControl);

        await PressAsync(app, Key.Escape);
        Assert.AreSame(editor, app.Application.FocusedControl);
        Assert.DoesNotContain("Find", Row(app, 0));
    }

    [TestMethod]
    public async Task EditingTheDocumentWhileTheBarIsOpenRefreshesTheMatches()
    {
        var (app, editor) = await StartAsync("cat\ncat\n");
        await using var _ = app;
        var bar = await OpenAsync(app, editor);
        app.TypeText("cat");
        await SettleAsync(app);
        Assert.AreEqual(2, bar.Matches.Count);

        editor.State.Apply(new SetCaret(new TextCaret(new TextPosition(0))));
        editor.State.Apply(new InsertText("cat "));
        app.Application.Invalidate();
        await SettleAsync(app);
        Assert.AreEqual(3, bar.Matches.Count);
    }

    [TestMethod]
    public async Task ASingleLineSelectionPrefillsTheSearch()
    {
        var (app, editor) = await StartAsync("hello world\nhello again\n");
        await using var _ = app;
        editor.State.Apply(new SetCaret(new TextCaret(new TextPosition(0))));
        editor.State.Apply(new SetCaret(new TextCaret(new TextPosition(5)), ExtendSelection: true));
        var bar = await OpenAsync(app, editor);
        Assert.AreEqual("hello", bar.FindText);
        Assert.AreEqual(2, bar.Matches.Count);
    }
}
