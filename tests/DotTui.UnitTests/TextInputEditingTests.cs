// SPDX-License-Identifier: MIT

using DotTui.Testing;
using DotTui.Widgets;
using DotTui.Editing;
using DotTui.Input;

namespace DotTui.UnitTests;

/// <summary>The single-line <see cref="TextInput"/> editing through <see cref="EditorState"/> and <see cref="EditorKeymap"/>: pi's <c>input.test.ts</c> "Kill ring" and "Undo" cases, the keys a one-line field
/// leaves alone, password fields, read-only fields and the way external changes to <see cref="TextInput.Text"/> are picked up. pi's Input binds Ctrl+A and Ctrl+E to the line edges; here Ctrl+A selects all
/// (unchanged), so the tests use Home and End, and undo is Ctrl+Z rather than pi's Ctrl+-.</summary>
[TestClass]
[TestCategory("acceptance:editor-kill-ring")]
[TestCategory("acceptance:editor-undo-coalescing")]
public sealed class TextInputEditingTests
{
    private static bool Press(TextInput input, string id) => input.OnKey(KeyChord.Parse(id).ToKeyEvent());

    private static void Type(TextInput input, string text)
    {
        foreach (var ch in text)
            input.OnKey(ch == ' ' ? new KeyEvent(Key.Space) : new KeyEvent(Key.Character, Text: ch.ToString()));
    }

    // pi's setValue keeps the cursor where it was, clipped to the text; the tests then move to the end themselves.
    private static void SetValue(TextInput input, string value)
    {
        input.Text = value;
        input.CursorPosition = Math.Min(input.CursorPosition, DotTui.Unicode.GraphemeBreaker.Segment(value).Count);
    }

    private static TextInput New(string? value = null)
    {
        var input = new TextInput();
        if (value is not null) SetValue(input, value);
        return input;
    }

    private static void End(TextInput input) => Press(input, "end");

    private static void Home(TextInput input) => Press(input, "home");

    private static void Right(TextInput input, int times)
    {
        for (var i = 0; i < times; i++) Press(input, "right");
    }

    // ---- Kill ring ----

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+W saves deleted text to kill ring and Ctrl+Y yanks it
    [TestMethod]
    public void CtrlWSavesDeletedTextToKillRingAndCtrlYYanksIt()
    {
        var input = New("foo bar baz");
        End(input);
        Press(input, "ctrl+w");
        Assert.AreEqual("foo bar ", input.Text);

        Home(input);
        Press(input, "ctrl+y");
        Assert.AreEqual("bazfoo bar ", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+W preserves ASCII punctuation boundaries
    [TestMethod]
    public void CtrlWPreservesAsciiPunctuationBoundaries()
    {
        var input = New("foo.bar");
        End(input);
        Press(input, "ctrl+w");
        Assert.AreEqual("foo.", input.Text);

        SetValue(input, "foo:bar");
        End(input);
        Press(input, "ctrl+w");
        Assert.AreEqual("foo:", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+W handles Unicode word boundaries
    [TestMethod]
    public void CtrlWHandlesUnicodeWordBoundaries()
    {
        // 你好世界。你好，世界 segments as 你好|世界|。|你好|，|世界
        var input = New("你好世界。你好，世界");
        End(input);
        foreach (var expected in new[] { "你好世界。你好，", "你好世界。你好", "你好世界。", "你好世界", "你好", string.Empty })
        {
            Press(input, "ctrl+w");
            Assert.AreEqual(expected, input.Text);
        }
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+U saves deleted text to kill ring
    [TestMethod]
    public void CtrlUSavesDeletedTextToKillRing()
    {
        var input = New("hello world");
        Home(input);
        Right(input, 6);
        Press(input, "ctrl+u");
        Assert.AreEqual("world", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+K saves deleted text to kill ring
    [TestMethod]
    public void CtrlKSavesDeletedTextToKillRing()
    {
        var input = New("hello world");
        Home(input);
        Press(input, "ctrl+k");
        Assert.AreEqual(string.Empty, input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Ctrl+Y does nothing when kill ring is empty
    [TestMethod]
    public void CtrlYDoesNothingWhenKillRingIsEmpty()
    {
        var input = New("test");
        End(input);
        Press(input, "ctrl+y");
        Assert.AreEqual("test", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+Y cycles through kill ring after Ctrl+Y
    [TestMethod]
    public void AltYCyclesThroughKillRingAfterCtrlY()
    {
        var input = New("first");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "second");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "third");
        End(input);
        Press(input, "ctrl+w");
        Assert.AreEqual(string.Empty, input.Text);

        Press(input, "ctrl+y");
        Assert.AreEqual("third", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("second", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("first", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("third", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+Y does nothing if not preceded by yank
    [TestMethod]
    public void AltYDoesNothingIfNotPrecededByYank()
    {
        var input = New("test");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "other");
        End(input);

        Type(input, "x");
        Assert.AreEqual("otherx", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("otherx", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+Y does nothing if kill ring has one entry
    [TestMethod]
    public void AltYDoesNothingIfKillRingHasOneEntry()
    {
        var input = New("only");
        End(input);
        Press(input, "ctrl+w");
        Press(input, "ctrl+y");
        Assert.AreEqual("only", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("only", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > consecutive Ctrl+W accumulates into one kill ring entry
    [TestMethod]
    public void ConsecutiveCtrlWAccumulatesIntoOneKillRingEntry()
    {
        var input = New("one two three");
        End(input);
        Press(input, "ctrl+w");
        Press(input, "ctrl+w");
        Press(input, "ctrl+w");
        Assert.AreEqual(string.Empty, input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("one two three", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > non-delete actions break kill accumulation
    [TestMethod]
    public void NonDeleteActionsBreakKillAccumulation()
    {
        var input = New("foo bar baz");
        End(input);
        Press(input, "ctrl+w");
        Assert.AreEqual("foo bar ", input.Text);
        Type(input, "x");
        Assert.AreEqual("foo bar x", input.Text);
        Press(input, "ctrl+w");
        Assert.AreEqual("foo bar ", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("foo bar x", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("foo bar baz", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > non-yank actions break Alt+Y chain
    [TestMethod]
    public void NonYankActionsBreakAltYChain()
    {
        var input = New("first");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "second");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, string.Empty);

        Press(input, "ctrl+y");
        Assert.AreEqual("second", input.Text);
        Type(input, "x");
        Assert.AreEqual("secondx", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("secondx", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > kill ring rotation persists after cycling
    [TestMethod]
    public void KillRingRotationPersistsAfterCycling()
    {
        var input = New("first");
        foreach (var value in new[] { "first", "second", "third" })
        {
            SetValue(input, value);
            End(input);
            Press(input, "ctrl+w");
        }
        SetValue(input, string.Empty);

        Press(input, "ctrl+y");
        Press(input, "alt+y");
        Assert.AreEqual("second", input.Text);

        Type(input, "x");
        SetValue(input, string.Empty);
        Press(input, "ctrl+y");
        Assert.AreEqual("second", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > backward deletions prepend, forward deletions append during accumulation
    [TestMethod]
    public void ForwardDeletionsAppendDuringAccumulation()
    {
        var input = New("prefix|suffix");
        Home(input);
        Right(input, 6);
        Press(input, "ctrl+k");
        Assert.AreEqual("prefix", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("prefix|suffix", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+D deletes word forward and saves to kill ring
    [TestMethod]
    public void AltDDeletesWordForwardAndSavesToKillRing()
    {
        var input = New("hello world test");
        Home(input);
        Press(input, "alt+d");
        Assert.AreEqual(" world test", input.Text);
        Press(input, "alt+d");
        Assert.AreEqual(" test", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello world test", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+D preserves ASCII punctuation boundaries
    [TestMethod]
    public void AltDPreservesAsciiPunctuationBoundaries()
    {
        var input = New("foo.bar baz");
        Home(input);
        foreach (var expected in new[] { ".bar baz", "bar baz", " baz" })
        {
            Press(input, "alt+d");
            Assert.AreEqual(expected, input.Text);
        }
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > Alt+D handles Unicode word boundaries
    [TestMethod]
    public void AltDHandlesUnicodeWordBoundaries()
    {
        var input = New("你好世界。你好，世界");
        Home(input);
        foreach (var expected in new[] { "世界。你好，世界", "。你好，世界", "你好，世界", "，世界", "世界", string.Empty })
        {
            Press(input, "alt+d");
            Assert.AreEqual(expected, input.Text);
        }
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > handles yank in middle of text
    [TestMethod]
    public void HandlesYankInMiddleOfText()
    {
        var input = New("word");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "hello world");
        Home(input);
        Right(input, 6);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello wordworld", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Kill ring > handles yank-pop in middle of text
    [TestMethod]
    public void HandlesYankPopInMiddleOfText()
    {
        var input = New("FIRST");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "SECOND");
        End(input);
        Press(input, "ctrl+w");
        SetValue(input, "hello world");
        Home(input);
        Right(input, 6);

        Press(input, "ctrl+y");
        Assert.AreEqual("hello SECONDworld", input.Text);
        Press(input, "alt+y");
        Assert.AreEqual("hello FIRSTworld", input.Text);
    }

    [TestMethod]
    public void FieldsCanShareAKillRing()
    {
        var ring = new KillRing();
        var one = new TextInput { Text = "from one", KillRing = ring };
        var two = new TextInput { Text = string.Empty, KillRing = ring };
        End(one);
        Press(one, "ctrl+w");
        Press(two, "ctrl+y");
        Assert.AreEqual("one", two.Text);
        Assert.AreSame(ring, one.KillRing);
    }

    // ---- Undo ----

    // pi: packages/tui/test/input.test.ts > Input component > Undo > does nothing when undo stack is empty
    [TestMethod]
    public void UndoDoesNothingWhenUndoStackIsEmpty()
    {
        var input = New();
        Press(input, "ctrl+z");
        Assert.AreEqual(string.Empty, input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > coalesces consecutive word characters into one undo unit
    [TestMethod]
    public void CoalescesConsecutiveWordCharactersIntoOneUndoUnit()
    {
        var input = New();
        Type(input, "hello world");
        Assert.AreEqual("hello world", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual(string.Empty, input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes spaces one at a time
    [TestMethod]
    public void UndoesSpacesOneAtATime()
    {
        var input = New();
        Type(input, "hello  ");
        foreach (var expected in new[] { "hello ", "hello", string.Empty })
        {
            Press(input, "ctrl+z");
            Assert.AreEqual(expected, input.Text);
        }
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes backspace
    [TestMethod]
    public void UndoesBackspace()
    {
        var input = New();
        Type(input, "hello");
        Press(input, "backspace");
        Assert.AreEqual("hell", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes forward delete
    [TestMethod]
    public void UndoesForwardDelete()
    {
        var input = New();
        Type(input, "hello");
        Home(input);
        Press(input, "right");
        Press(input, "delete");
        Assert.AreEqual("hllo", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes Ctrl+W (delete word backward)
    [TestMethod]
    public void UndoesCtrlW()
    {
        var input = New();
        Type(input, "hello world");
        Press(input, "ctrl+w");
        Assert.AreEqual("hello ", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes Ctrl+K (delete to line end)
    [TestMethod]
    public void UndoesCtrlK()
    {
        var input = New();
        Type(input, "hello world");
        Home(input);
        Right(input, 6);
        Press(input, "ctrl+k");
        Assert.AreEqual("hello ", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes Ctrl+U (delete to line start)
    [TestMethod]
    public void UndoesCtrlU()
    {
        var input = New();
        Type(input, "hello world");
        Home(input);
        Right(input, 6);
        Press(input, "ctrl+u");
        Assert.AreEqual("world", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes yank
    [TestMethod]
    public void UndoesYank()
    {
        var input = New();
        Type(input, "hello ");
        Press(input, "ctrl+w");
        Press(input, "ctrl+y");
        Assert.AreEqual("hello ", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual(string.Empty, input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes paste atomically
    // differs from pi: the paste comes from the clipboard through Ctrl+V; a bracketed paste reaches the field as typed characters, one undo step a word.
    [TestMethod]
    public async Task UndoesPasteAtomically()
    {
        var input = new TextInput { Text = "hello world", CursorPosition = 5 };
        await using var app = new TestApplication(input, new Size(30, 1));
        app.Application.SetFocus(input);
        await app.PumpUntilIdleAsync();
        await app.Application.Clipboard.WriteTextAsync("beep boop");

        app.Press("ctrl+v");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("hellobeep boop world", input.Text);
        app.Press("ctrl+z");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > undoes Alt+D (delete word forward)
    [TestMethod]
    public void UndoesAltD()
    {
        var input = New("hello world");
        Home(input);
        Press(input, "alt+d");
        Assert.AreEqual(" world", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("hello world", input.Text);
    }

    // pi: packages/tui/test/input.test.ts > Input component > Undo > cursor movement starts new undo unit
    [TestMethod]
    public void CursorMovementStartsNewUndoUnit()
    {
        var input = New();
        Type(input, "abc");
        Home(input);
        End(input);
        Type(input, "de");
        Assert.AreEqual("abcde", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual("abc", input.Text);
        Press(input, "ctrl+z");
        Assert.AreEqual(string.Empty, input.Text);
    }

    [TestMethod]
    public void RedoReplaysWhatUndoRemoved()
    {
        var input = New();
        Type(input, "hello world");
        Press(input, "ctrl+z");
        Assert.AreEqual("hello", input.Text);
        Press(input, "ctrl+shift+z");
        Assert.AreEqual("hello world", input.Text);
        Assert.AreEqual(11, input.CursorPosition);
    }

    // ---- what a one-line field does with the shared editor keys ----

    [TestMethod]
    public void KeysThatMeanNothingInOneLineAreLeftUnhandled()
    {
        var input = New("abc");
        foreach (var id in new[] { "up", "down", "pageUp", "pageDown", "enter", "ctrl+f", "ctrl+h", "ctrl+j", "escape" })
            Assert.IsFalse(Press(input, id), id);
        Assert.AreEqual("abc", input.Text);
    }

    [TestMethod]
    public void WordMovesAndDocumentEdgesMoveTheCaret()
    {
        var input = New("foo bar baz");
        End(input);
        Press(input, "ctrl+left");
        Assert.AreEqual(8, input.CursorPosition);
        Press(input, "alt+left");
        Assert.AreEqual(4, input.CursorPosition);
        Press(input, "ctrl+right");
        Assert.AreEqual(7, input.CursorPosition);
        Press(input, "ctrl+home");
        Assert.AreEqual(0, input.CursorPosition);
        Press(input, "ctrl+end");
        Assert.AreEqual(11, input.CursorPosition);
        Press(input, "ctrl+shift+left");
        Assert.AreEqual((8, "baz"), (input.CursorPosition, input.SelectedText));
    }

    [TestMethod]
    public void LeftAndRightCollapseASelectionToItsEdges()
    {
        var input = New("abcdef");
        input.CursorPosition = 1;
        Press(input, "shift+right");
        Press(input, "shift+right");
        Press(input, "shift+right");
        Assert.AreEqual((4, "bcd"), (input.CursorPosition, input.SelectedText));
        Press(input, "left");
        Assert.AreEqual((1, string.Empty), (input.CursorPosition, input.SelectedText));
        Assert.IsNull(input.SelectionAnchor);

        Press(input, "shift+right");
        Press(input, "shift+right");
        Press(input, "right");
        Assert.AreEqual(3, input.CursorPosition);
    }

    [TestMethod]
    public void TypingOverASelectionAndKillingASelectionBothReplaceIt()
    {
        var input = New("hello world");
        input.CursorPosition = 0;
        for (var i = 0; i < 5; i++) Press(input, "shift+right");
        Press(input, "ctrl+w");
        Assert.AreEqual(" world", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello world", input.Text);
    }

    [TestMethod]
    public void PastedLineBreaksAndTypedNewlinesBecomeSpaces()
    {
        var input = New();
        input.OnKey(new KeyEvent(Key.Character, Text: "a\nb"));
        Assert.AreEqual("a b", input.Text);
        input.OnKey(new KeyEvent(Key.Character, Text: "\r"));
        Assert.AreEqual("a b ", input.Text);
    }

    [TestMethod]
    public async Task APasteFromTheClipboardReplacesLineBreaksWithSpaces()
    {
        var input = new TextInput();
        await using var app = new TestApplication(input, new Size(30, 1));
        app.Application.SetFocus(input);
        await app.PumpUntilIdleAsync();
        await app.Application.Clipboard.WriteTextAsync("one\r\ntwo\nthree");

        app.Press("ctrl+v");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("one two three", input.Text);
    }

    [TestMethod]
    public void TabInsertsOnlyWhenTheFieldAcceptsIt()
    {
        var plain = New("a");
        Assert.IsFalse(plain.OnKey(new KeyEvent(Key.Tab)));
        var accepting = new TextInput { AcceptsTab = true, Text = "a", CursorPosition = 1 };
        Assert.IsTrue(accepting.OnKey(new KeyEvent(Key.Tab)));
        Assert.AreEqual("a\t", accepting.Text);
    }

    // ---- password and read-only fields ----

    [TestMethod]
    public void APasswordFieldKillsAsPlainDeletesAndNeverYanks()
    {
        var ring = new KillRing();
        var input = new TextInput { Password = true, KillRing = ring, Text = "secret", CursorPosition = 6 };
        Press(input, "ctrl+w");
        Assert.AreEqual(string.Empty, input.Text);
        Assert.AreEqual(0, ring.Count, "nothing a password field deletes reaches a ring");

        ring.Add("other", prepend: false, accumulate: false);
        Assert.IsFalse(Press(input, "ctrl+y"));
        Assert.AreEqual(string.Empty, input.Text);
        Type(input, "x");
        Assert.AreEqual("x", input.Text);
    }

    [TestMethod]
    public void AReadOnlyFieldMovesButNeverEditsAndSwallowsEditKeys()
    {
        var input = new TextInput { ReadOnly = true, Text = "abc def", CursorPosition = 7 };
        foreach (var id in new[] { "ctrl+w", "ctrl+u", "ctrl+k", "alt+d", "ctrl+y", "ctrl+z", "backspace", "delete", "x" })
            Assert.IsTrue(Press(input, id), id);
        Assert.AreEqual("abc def", input.Text);
        Press(input, "ctrl+left");
        Assert.AreEqual(4, input.CursorPosition);
    }

    // ---- the properties stay the truth ----

    [TestMethod]
    public void AnExternalTextChangeIsTypedOverAndUndoStartsFromIt()
    {
        var input = New();
        Type(input, "abc");
        input.Text = "replaced";
        input.CursorPosition = 8;
        Press(input, "ctrl+z");
        Assert.AreEqual("replaced", input.Text, "the old history does not apply to text set from outside");
        Type(input, "!");
        Press(input, "ctrl+z");
        Assert.AreEqual("replaced", input.Text);
    }

    [TestMethod]
    public void ChangingTheCursorFromOutsideIsHonouredByTheNextEdit()
    {
        var input = New("hello world");
        End(input);
        Press(input, "ctrl+w");
        input.CursorPosition = 2;
        Press(input, "ctrl+k");
        Assert.AreEqual("he", input.Text);
        Press(input, "ctrl+y");
        Assert.AreEqual("hello ", input.Text, "the kill at the end did not accumulate into the one after a cursor change");
    }

    [TestMethod]
    public void SelectingFromOutsideThroughTheAnchorIsUsedByDeletes()
    {
        var input = New("hello world");
        input.SelectionAnchor = 6;
        input.CursorPosition = 11;
        Press(input, "backspace");
        Assert.AreEqual("hello ", input.Text);
        Assert.IsNull(input.SelectionAnchor);
        Assert.AreEqual(6, input.CursorPosition);
    }

    [TestMethod]
    public void TextChangedIsRaisedOncePerEditWithTheNewText()
    {
        var input = New();
        var seen = new List<string>();
        input.TextChanged += seen.Add;
        Type(input, "ab");
        Press(input, "ctrl+z");
        CollectionAssert.AreEqual(new[] { "a", "ab", string.Empty }, seen);
    }

    [TestMethod]
    public void ASharedRegistryRebindsTheKeys()
    {
        var registry = EditorKeybindings.CreateRegistry();
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.DeleteToLineEnd] = [KeyChord.Parse("ctrl+q")] });
        var input = new TextInput { Keymap = new EditorKeymap(registry), Text = "abc", CursorPosition = 1 };
        Assert.IsFalse(Press(input, "ctrl+k"));
        Press(input, "ctrl+q");
        Assert.AreEqual("a", input.Text);
    }
}
