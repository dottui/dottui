// SPDX-License-Identifier: MIT

using DotTui.Testing;
using DotTui.Editing;
using DotTui.Input;

namespace DotTui.UnitTests;

/// <summary>How a <see cref="TextEditor"/> reads its keys: the default <c>editor.*</c> chords, Shift extending a movement, registry overrides and disabled actions taking effect, printable text,
/// Kitty CSI-u and modifyOtherKeys sequences reaching commands, and pi's word and kill key behaviours driven through legacy escape sequences.</summary>
[TestClass]
[TestCategory("acceptance:editor-keymap")]
public sealed class EditorKeymapTests
{
    private static EditorKeymap DefaultKeymap() => new(EditorKeybindings.CreateRegistry());

    private static KeyEvent Key(string id) => KeyChord.Parse(id).ToKeyEvent();

    private static EditorCommand? Map(EditorKeymap keymap, string id, int pageSize = 7) => keymap.Map(Key(id), new EditorState(new TextDocument()), pageSize);

    private static async Task<(TestApplication App, TextEditor Editor)> StartAsync(string text = "", EditorKeymap? keymap = null, UndoCoalescing coalescing = UndoCoalescing.Timed)
    {
        var state = new EditorState(new TextDocument(text)) { Coalescing = coalescing };
        state.Apply(new Move(MoveDirection.DocumentEnd));
        var editor = keymap is null ? new TextEditor(state) : new TextEditor(state) { Keymap = keymap };
        var app = new TestApplication(editor, new Size(40, 6));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(DotTui.Key.Tab));
        await app.PumpUntilIdleAsync();
        return (app, editor);
    }

    private static async Task SendAsync(TestApplication app, string raw)
    {
        app.TypeText(raw);
        await app.PumpUntilIdleAsync();
    }

    private static string TextOf(TextEditor editor) => editor.State.Document.GetText();

    private static (int Line, int Col) Cursor(TextEditor editor)
    {
        var text = TextOf(editor);
        var offset = editor.State.Caret.Position.Offset;
        var previousBreak = offset == 0 ? -1 : text.LastIndexOf('\n', offset - 1);
        return (text.AsSpan(0, offset).Count('\n'), offset - (previousBreak + 1));
    }

    // ---- the default map ----

    [TestMethod]
    public void EveryDefaultChordMapsToItsCommand()
    {
        var keymap = DefaultKeymap();
        (string Key, EditorCommand? Expected)[] table =
        [
            ("left", new Move(MoveDirection.Left)),
            ("right", new Move(MoveDirection.Right)),
            ("up", new Move(MoveDirection.Up)),
            ("down", new Move(MoveDirection.Down)),
            ("ctrl+left", new Move(MoveDirection.WordLeft)),
            ("alt+left", new Move(MoveDirection.WordLeft)),
            ("ctrl+right", new Move(MoveDirection.WordRight)),
            ("alt+right", new Move(MoveDirection.WordRight)),
            ("home", new Move(MoveDirection.Home)),
            ("end", new Move(MoveDirection.End)),
            ("pageUp", new Move(MoveDirection.PageUp, PageSize: 7)),
            ("pageDown", new Move(MoveDirection.PageDown, PageSize: 7)),
            ("ctrl+home", new Move(MoveDirection.DocumentStart)),
            ("ctrl+end", new Move(MoveDirection.DocumentEnd)),
            ("backspace", new Delete(DeleteDirection.Backward)),
            ("delete", new Delete(DeleteDirection.Forward)),
            ("ctrl+backspace", new Kill(DeleteDirection.WordBackward)),
            ("alt+backspace", new Kill(DeleteDirection.WordBackward)),
            ("ctrl+w", new Kill(DeleteDirection.WordBackward)),
            ("ctrl+delete", new Kill(DeleteDirection.WordForward)),
            ("alt+d", new Kill(DeleteDirection.WordForward)),
            ("ctrl+u", new Kill(DeleteDirection.ToLineStart)),
            ("ctrl+k", new Kill(DeleteDirection.ToLineEnd)),
            ("ctrl+y", new Yank()),
            ("alt+y", new YankPop()),
            ("ctrl+z", new Undo()),
            ("ctrl+shift+z", new Redo()),
            ("ctrl+a", new SelectAll()),
            ("enter", new InsertText("\n")),
            ("ctrl+c", null),
            ("ctrl+x", null),
            ("ctrl+v", null),
            ("ctrl+f", null),
            ("ctrl+h", null),
            ("escape", null),
            ("tab", null),
        ];
        foreach (var (key, expected) in table) Assert.AreEqual(expected, Map(keymap, key), key);
    }

    [TestMethod]
    public void TheCopyCutPasteFindAndReplaceActionsAreFoundByActionFor()
    {
        var keymap = DefaultKeymap();
        Assert.AreEqual(EditorKeybindings.Copy, keymap.ActionFor(Key("ctrl+c"), out _));
        Assert.AreEqual(EditorKeybindings.Cut, keymap.ActionFor(Key("ctrl+x"), out _));
        Assert.AreEqual(EditorKeybindings.Paste, keymap.ActionFor(Key("ctrl+v"), out _));
        Assert.AreEqual(EditorKeybindings.Find, keymap.ActionFor(Key("ctrl+f"), out _));
        Assert.AreEqual(EditorKeybindings.Replace, keymap.ActionFor(Key("ctrl+h"), out _));
        Assert.IsNull(keymap.ActionFor(Key("ctrl+j"), out _));
    }

    [TestMethod]
    public void ShiftOnAMovementExtendsTheSelection()
    {
        var keymap = DefaultKeymap();
        Assert.AreEqual(new Move(MoveDirection.Left, ExtendSelection: true), Map(keymap, "shift+left"));
        Assert.AreEqual(new Move(MoveDirection.Down, ExtendSelection: true), Map(keymap, "shift+down"));
        Assert.AreEqual(new Move(MoveDirection.WordRight, ExtendSelection: true), Map(keymap, "ctrl+shift+right"));
        Assert.AreEqual(new Move(MoveDirection.Home, ExtendSelection: true), Map(keymap, "shift+home"));
        Assert.AreEqual(new Move(MoveDirection.PageDown, ExtendSelection: true, PageSize: 7), Map(keymap, "shift+pageDown"));
        Assert.AreEqual(new Move(MoveDirection.DocumentEnd, ExtendSelection: true), Map(keymap, "ctrl+shift+end"));
    }

    [TestMethod]
    public void ShiftIsIgnoredByEnterBackspaceAndDeleteButNotByOtherActions()
    {
        var keymap = DefaultKeymap();
        Assert.AreEqual(new InsertText("\n"), Map(keymap, "shift+enter"));
        Assert.AreEqual(new Delete(DeleteDirection.Backward), Map(keymap, "shift+backspace"));
        Assert.AreEqual(new Delete(DeleteDirection.Forward), Map(keymap, "shift+delete"));
        Assert.IsNull(Map(keymap, "ctrl+shift+k"), "Shift does not turn Ctrl+K into a line kill");
        Assert.AreEqual(new Redo(), Map(keymap, "ctrl+shift+z"));
    }

    [TestMethod]
    public void AnExactMatchWinsOverTheShiftlessReading()
    {
        var registry = EditorKeybindings.CreateRegistry();
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>
        {
            [EditorKeybindings.NewLine] = [KeyChord.Parse("shift+enter")],
            [EditorKeybindings.DeleteToLineEnd] = [KeyChord.Parse("shift+left")],
        });
        var keymap = new EditorKeymap(registry);
        Assert.AreEqual(new InsertText("\n"), Map(keymap, "shift+enter"));
        Assert.IsNull(Map(keymap, "enter"), "plain Enter is no longer a line break");
        Assert.AreEqual(new Kill(DeleteDirection.ToLineEnd), Map(keymap, "shift+left"));
    }

    [TestMethod]
    public void PrintableKeysInsertTextAndModifiedOnesDoNot()
    {
        var keymap = DefaultKeymap();
        Assert.AreEqual(new InsertText("a"), Map(keymap, "a"));
        Assert.AreEqual(new InsertText(" "), Map(keymap, "space"));
        Assert.AreEqual(new InsertText("A"), keymap.Map(new KeyEvent(DotTui.Key.Character, KeyModifiers.Shift, Text: "A"), new EditorState(new TextDocument()), 1));
        Assert.IsNull(Map(keymap, "ctrl+j"));
        Assert.IsNull(Map(keymap, "alt+x"));
        Assert.IsNull(Map(keymap, "super+c"));
    }

    [TestMethod]
    public void ReleasesMapToNothing()
    {
        var keymap = DefaultKeymap();
        Assert.IsNull(keymap.Map(new KeyEvent(DotTui.Key.Left, Action: KeyAction.Release), new EditorState(new TextDocument()), 1));
        Assert.IsNull(keymap.Map(new KeyEvent(DotTui.Key.Character, Action: KeyAction.Release, Text: "a"), new EditorState(new TextDocument()), 1));
    }

    [TestMethod]
    public void ThePageSizeIsAtLeastOne()
    {
        Assert.AreEqual(new Move(MoveDirection.PageDown, PageSize: 1), Map(DefaultKeymap(), "pageDown", pageSize: 0));
    }

    [TestMethod]
    public void DefineRegistersEveryIdWithItsDefaultsAndLeavesOverridesAlone()
    {
        var registry = new KeybindingRegistry([]);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.Undo] = [KeyChord.Parse("ctrl+/")] });
        EditorKeybindings.Define(registry);

        Assert.AreEqual(29, registry.Resolved.Count(pair => pair.Key.StartsWith("editor.", StringComparison.Ordinal)));
        CollectionAssert.AreEqual(new[] { KeyChord.Parse("ctrl+/") }, registry.GetKeys(EditorKeybindings.Undo).ToArray());
        CollectionAssert.AreEqual(new[] { KeyChord.Parse("ctrl+k") }, registry.GetKeys(EditorKeybindings.DeleteToLineEnd).ToArray());
        Assert.AreEqual(0, registry.Conflicts.Count, "the defaults share chords freely and are never reported");
    }

    // ---- overrides and disabled actions ----

    [TestMethod]
    public async Task ARegistryOverrideChangesWhatTheEditorDoes()
    {
        var registry = EditorKeybindings.CreateRegistry();
        var (app, editor) = await StartAsync("abc", new EditorKeymap(registry));
        await using var _ = app;

        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.CursorLeft] = [KeyChord.Parse("ctrl+b")] });
        app.Press("left");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(3, editor.State.Caret.Position.Offset, "Left no longer moves left");
        app.Press("ctrl+b");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(2, editor.State.Caret.Position.Offset);
    }

    [TestMethod]
    public async Task ADisabledActionDoesNothingAndItsKeyIsNotConsumed()
    {
        var registry = EditorKeybindings.CreateRegistry();
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.DeleteCharBackward] = [] });
        var (app, editor) = await StartAsync("abc", new EditorKeymap(registry));
        await using var _ = app;

        app.Press("backspace");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("abc", TextOf(editor));
        Assert.IsFalse(editor.OnKey(new KeyEvent(DotTui.Key.Backspace)), "an unbound key is left for the application");
    }

    [TestMethod]
    public async Task TwoEditorsShareOneRegistry()
    {
        var registry = EditorKeybindings.CreateRegistry();
        var (first, one) = await StartAsync("one", new EditorKeymap(registry));
        var (second, two) = await StartAsync("two", new EditorKeymap(registry));
        await using var _1 = first;
        await using var _2 = second;

        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.DeleteToLineStart] = [KeyChord.Parse("ctrl+b")] });
        first.Press("ctrl+b");
        second.Press("ctrl+b");
        await first.PumpUntilIdleAsync();
        await second.PumpUntilIdleAsync();
        Assert.AreEqual(string.Empty, TextOf(one));
        Assert.AreEqual(string.Empty, TextOf(two));
    }

    // ---- driving a TextEditor ----

    [TestMethod]
    public async Task CtrlKAndCtrlYRoundTripTextThroughTheKillRing()
    {
        var (app, editor) = await StartAsync("hello world");
        await using var _ = app;

        editor.State.Apply(new SetCaret(new TextCaret(new TextPosition(5))));
        app.Press("ctrl+k");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("hello", TextOf(editor));
        app.Press("home");
        app.Press("ctrl+y");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(" worldhello", TextOf(editor));
    }

    [TestMethod]
    public async Task CtrlZAndCtrlShiftZUndoAndRedo()
    {
        var (app, editor) = await StartAsync("abc");
        await using var _ = app;

        app.TypeText("d");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("abcd", TextOf(editor));
        app.Press("ctrl+z");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("abc", TextOf(editor));
        app.Press("ctrl+shift+z");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("abcd", TextOf(editor));
    }

    [TestMethod]
    public async Task ShiftArrowsSelectAndCtrlAAndEnterStillWork()
    {
        var (app, editor) = await StartAsync("abc");
        await using var _ = app;

        app.Press("shift+left");
        app.Press("shift+left");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(TextRange.FromOffsets(1, 3), editor.State.Selection?.Range);
        app.Press("ctrl+a");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(TextRange.FromOffsets(0, 3), editor.State.Selection?.Range);
        app.Press("enter");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("\n", TextOf(editor));
    }

    [TestMethod]
    public async Task OnlyMovesRepeatAndReleasesAreIgnored()
    {
        var (app, editor) = await StartAsync("abc");
        await using var _ = app;

        Assert.IsTrue(editor.OnKey(new KeyEvent(DotTui.Key.Left, Action: KeyAction.Repeat)));
        Assert.AreEqual(2, editor.State.Caret.Position.Offset);
        Assert.IsFalse(editor.OnKey(new KeyEvent(DotTui.Key.Backspace, Action: KeyAction.Repeat)));
        Assert.IsFalse(editor.OnKey(new KeyEvent(DotTui.Key.Character, Action: KeyAction.Repeat, Text: "x")));
        Assert.IsFalse(editor.OnKey(new KeyEvent(DotTui.Key.Left, Action: KeyAction.Release)));
        Assert.AreEqual("abc", TextOf(editor));
    }

    // ---- Kitty CSI-u handling ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Kitty CSI-u handling > ignores printable CSI-u sequences with unsupported modifiers
    [TestMethod]
    public async Task IgnoresPrintableCsiUSequencesWithUnsupportedModifiers()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        await SendAsync(app, "\x1b[99;9u");
        Assert.AreEqual(string.Empty, TextOf(editor));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kitty CSI-u handling > inserts shifted CSI-u letters as text
    [TestMethod]
    public async Task InsertsShiftedCsiULettersAsText()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        await SendAsync(app, "\x1b[69;2u");
        Assert.AreEqual("E", TextOf(editor));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Kitty CSI-u handling > inserts shifted xterm modifyOtherKeys letters as text
    [TestMethod]
    public async Task InsertsShiftedModifyOtherKeysLettersAsText()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;
        await SendAsync(app, "\x1b[27;2;69~");
        Assert.AreEqual("E", TextOf(editor));
    }

    [TestMethod]
    public async Task ABaseLayoutKeyReachesTheCommandOfItsLatinTwin()
    {
        var (app, editor) = await StartAsync("abc");
        await using var _ = app;

        await SendAsync(app, "\x1b[1092::97;5u"); // Ctrl+ф on a Russian layout, whose base key is a: select all
        Assert.AreEqual(TextRange.FromOffsets(0, 3), editor.State.Selection?.Range);
    }

    [TestMethod]
    public async Task CsiUArrowsWithModifiersExtendTheSelectionByWord()
    {
        var (app, editor) = await StartAsync("foo bar");
        await using var _ = app;

        await SendAsync(app, "\x1b[1;6D"); // Ctrl+Shift+Left
        Assert.AreEqual(TextRange.FromOffsets(4, 7), editor.State.Selection?.Range);
    }

    // ---- word and kill keys through legacy sequences ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > deletes words correctly with Ctrl+W and Alt+Backspace
    [TestMethod]
    public async Task DeletesWordsCorrectlyWithCtrlWAndAltBackspace()
    {
        var (app, editor) = await StartAsync();
        await using var _ = app;

        async Task Check(string text, string expected, string keys = "\x17")
        {
            editor.State.Apply(new SelectAll());
            editor.State.Apply(new InsertText(text, InsertKind.Paste));
            editor.State.Apply(new Move(MoveDirection.DocumentEnd));
            await SendAsync(app, keys);
            Assert.AreEqual(expected, TextOf(editor), text);
        }

        await Check("foo bar baz", "foo bar ");
        await Check("foo bar   ", "foo ");
        await Check("foo bar...", "foo bar");
        await Check("foo.bar", "foo.");
        await Check("foo:bar", "foo:");
        await Check("line one\nline two", "line one\nline ");
        await Check("line one\n", "line one");
        await Check("foo 😀😀 bar", "foo 😀😀 ");
        await SendAsync(app, "\x17");
        Assert.AreEqual("foo ", TextOf(editor));
        await Check("foo bar", "foo ", "\x1b\x7f"); // Alt+Backspace (legacy)
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > navigates words correctly with Ctrl+Left/Right
    [TestMethod]
    public async Task NavigatesWordsCorrectlyWithCtrlLeftAndRight()
    {
        var (app, editor) = await StartAsync("foo bar... baz");
        await using var _ = app;

        foreach (var expected in new[] { 11, 7, 4 })
        {
            await SendAsync(app, "\x1b[1;5D");
            Assert.AreEqual((0, expected), Cursor(editor));
        }
        foreach (var expected in new[] { 7, 10, 14 })
        {
            await SendAsync(app, "\x1b[1;5C");
            Assert.AreEqual((0, expected), Cursor(editor));
        }
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Unicode text editing behavior > stops at fullwidth Chinese punctuation (issue #4972)
    [TestMethod]
    public async Task StopsAtFullwidthChinesePunctuation()
    {
        var (app, editor) = await StartAsync("你好，世界");
        await using var _ = app;

        foreach (var expected in new[] { 3, 2, 0 })
        {
            await SendAsync(app, "\x1b[1;5D");
            Assert.AreEqual((0, expected), Cursor(editor));
        }
        foreach (var expected in new[] { 2, 3, 5 })
        {
            await SendAsync(app, "\x1b[1;5C");
            Assert.AreEqual((0, expected), Cursor(editor));
        }
    }

    [TestMethod]
    public async Task ATextEditorWithWrapMovesByRowsWhenKeysArePressed()
    {
        var state = new EditorState(new TextDocument("one two three four five six seven eight nine ten"));
        var editor = new TextEditor(state) { Wrap = TextWrapMode.Word };
        await using var app = new TestApplication(editor, new Size(15, 5));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(DotTui.Key.Tab));
        state.Apply(new Move(MoveDirection.DocumentEnd));
        app.Application.Invalidate();
        await app.PumpUntilIdleAsync();

        app.Press("up");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(36, state.Caret.Position.Offset);
    }
}
