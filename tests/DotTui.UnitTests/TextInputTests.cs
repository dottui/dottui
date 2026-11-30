// SPDX-License-Identifier: MIT

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TextInputTests
{
    private static bool Press(TextInput input, Key key, string? text = null, KeyModifiers modifiers = KeyModifiers.None)
        => input.OnKey(new KeyEvent(key, modifiers, KeyAction.Press, text));
    [TestMethod]
    public void CharacterKeysInsertAtCursorAndAdvanceIt()
    {
        var input = new TextInput();
        Press(input, Key.Character, "a");
        Press(input, Key.Character, "b");
        Press(input, Key.Character, "c");
        Assert.AreEqual("abc", input.Text);
        Assert.AreEqual(3, input.CursorPosition);
    }

    [TestMethod]
    public void LeftRightMoveCursorWithoutMutatingText()
    {
        var input = new TextInput { Text = "abc", CursorPosition = 3 };
        Press(input, Key.Left);
        Press(input, Key.Left);
        Assert.AreEqual(1, input.CursorPosition);
        Press(input, Key.Character, "X");
        Assert.AreEqual("aXbc", input.Text);
    }

    [TestMethod]
    public void BackspaceAndDeleteRemoveTheAdjacentGrapheme()
    {
        var input = new TextInput { Text = "abc", CursorPosition = 2 };
        Press(input, Key.Backspace);
        Assert.AreEqual("ac", input.Text);
        Assert.AreEqual(1, input.CursorPosition);

        input = new TextInput { Text = "abc", CursorPosition = 1 };
        Press(input, Key.Delete);
        Assert.AreEqual("ac", input.Text);
        Assert.AreEqual(1, input.CursorPosition);
    }

    [TestMethod]
    public void HomeAndEndJumpToBoundaries()
    {
        var input = new TextInput { Text = "hello", CursorPosition = 2 };
        Press(input, Key.End);
        Assert.AreEqual(5, input.CursorPosition);
        Press(input, Key.Home);
        Assert.AreEqual(0, input.CursorPosition);
    }

    [TestMethod]
    public void ReadOnlyBlocksMutationButAllowsCursorMovement()
    {
        var input = new TextInput { Text = "abc", ReadOnly = true, CursorPosition = 1 };
        Press(input, Key.Character, "X");
        Press(input, Key.Backspace);
        Press(input, Key.Delete);
        Assert.AreEqual("abc", input.Text);
        Press(input, Key.Right);
        Assert.AreEqual(2, input.CursorPosition);
    }

    [TestMethod]
    public void TabIsIgnoredUnlessAcceptsTabIsSet()
    {
        var blocked = new TextInput();
        Assert.IsFalse(Press(blocked, Key.Tab), "Tab must bubble to focus navigation unless AcceptsTab is set.");
        Assert.AreEqual(string.Empty, blocked.Text);

        var accepting = new TextInput { AcceptsTab = true };
        Assert.IsTrue(Press(accepting, Key.Tab));
        Assert.AreEqual("\t", accepting.Text);
    }

    [TestMethod]
    public void CursorNavigationAndDeletionAreGraphemeAwareNotUtf16CharAware()
    {
        // A family emoji ZWJ sequence is one grapheme cluster spanning multiple UTF-16 chars/surrogate
        // pairs; cursor movement and deletion must treat it as a single unit.
        var input = new TextInput { Text = "a\U0001F469\u200D\U0001F4BBb", CursorPosition = 0 };
        Press(input, Key.Right); // past 'a'
        Press(input, Key.Right); // past the whole ZWJ cluster in one step
        Assert.AreEqual(2, input.CursorPosition);
        Press(input, Key.Backspace);
        Assert.AreEqual("ab", input.Text);
    }
}
