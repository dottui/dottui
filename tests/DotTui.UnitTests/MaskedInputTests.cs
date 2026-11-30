// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:masked-input")]
public sealed class MaskedInputTests
{
    private const string Phone = "(000) 000-0000";

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        app.SendKey(new KeyEvent(key, modifiers));
        await SettleAsync(app);
    }

    private static async Task TypeAsync(TestApplication app, string text)
    {
        app.TypeText(text);
        await SettleAsync(app);
    }

    private static string Row(TestApplication app, int y = 0)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString().TrimEnd();
    }

    private static async Task<(TestApplication App, MaskedInput Input)> StartAsync(string mask)
    {
        var input = new MaskedInput { Mask = mask };
        var app = new TestApplication(new Column([input, new Label("below")]), new Size(30, 6));
        app.SendKey(new KeyEvent(Key.Tab));
        await SettleAsync(app);
        return (app, input);
    }

    [TestMethod]
    public async Task EmptySlotsShowThePromptAndLiteralsAlwaysShow()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        Assert.AreEqual("(___) ___-____", input.Text);
        Assert.AreEqual(string.Empty, input.RawValue);
        Assert.IsFalse(input.IsComplete);
        Assert.AreEqual("(___) ___-____", Row(app));
    }

    [TestMethod]
    public async Task TypingFillsSlotsAndTheCursorSkipsLiterals()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        await TypeAsync(app, "555");
        Assert.AreEqual("(555) ___-____", input.Text);
        Assert.AreEqual(new Point(6, 0), app.CaptureFrame().Cursor, "the cursor jumps over \") \" to the next slot");

        await TypeAsync(app, "1234567");
        Assert.AreEqual("(555) 123-4567", input.Text);
        Assert.AreEqual("5551234567", input.RawValue);
        Assert.IsTrue(input.IsComplete);
        Assert.AreEqual("(555) 123-4567", Row(app));

        await TypeAsync(app, "9");
        Assert.AreEqual("(555) 123-4567", input.Text, "nothing is accepted past the last slot");
    }

    [TestMethod]
    public async Task KeysThatDoNotFitTheSlotAreIgnored()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        await TypeAsync(app, "x");
        await TypeAsync(app, "-");
        await TypeAsync(app, "7");

        Assert.AreEqual("7", input.RawValue);
        Assert.AreEqual(1, input.CursorPosition);
    }

    [TestMethod]
    public async Task LettersAndAlphanumericSlotsAcceptTheirKinds()
    {
        var (app, input) = await StartAsync("LL-AA");
        await using var _ = app;

        await TypeAsync(app, "a1b");
        Assert.AreEqual("ab-__", input.Text, "a digit does not fit a letter slot");
        await TypeAsync(app, "9z");
        Assert.AreEqual("ab-9z", input.Text);
        Assert.AreEqual("ab9z", input.RawValue);
    }

    [TestMethod]
    public async Task OptionalSlotsDoNotCountTowardsCompletion()
    {
        var (app, input) = await StartAsync("00-99 ?a");
        await using var _ = app;

        await TypeAsync(app, "12");
        Assert.AreEqual("12-__ __", input.Text);
        Assert.IsTrue(input.IsComplete, "only the required slots must be filled");

        await PressAsync(app, Key.Home);
        await PressAsync(app, Key.Delete);
        Assert.IsFalse(input.IsComplete);
        Assert.AreEqual("2", input.RawValue);
    }

    [TestMethod]
    public async Task BackslashMakesTheNextMaskCharacterALiteral()
    {
        var (app, input) = await StartAsync(@"\00");
        await using var _ = app;

        Assert.AreEqual("0_", input.Text);
        await TypeAsync(app, "7");
        Assert.AreEqual("07", input.Text);
        Assert.AreEqual("7", input.RawValue);
    }

    [TestMethod]
    public async Task BackspaceClearsThePreviousSlotAcrossLiterals()
    {
        var (app, input) = await StartAsync("00-00");
        await using var _ = app;
        await TypeAsync(app, "123");
        Assert.AreEqual("12-3_", input.Text);

        await PressAsync(app, Key.Backspace);
        Assert.AreEqual("12-__", input.Text);
        await PressAsync(app, Key.Backspace);
        Assert.AreEqual("1_-__", input.Text);
        Assert.AreEqual(1, input.CursorPosition);

        await PressAsync(app, Key.Backspace);
        await PressAsync(app, Key.Backspace);
        Assert.AreEqual("__-__", input.Text);
        Assert.AreEqual(0, input.CursorPosition);
    }

    [TestMethod]
    public async Task TypingOverwritesAndHomeEndMoveBetweenSlots()
    {
        var (app, input) = await StartAsync("0000");
        await using var _ = app;
        await TypeAsync(app, "12");

        await PressAsync(app, Key.Home);
        await TypeAsync(app, "9");
        Assert.AreEqual("92__", input.Text);

        await PressAsync(app, Key.End);
        Assert.AreEqual(2, input.CursorPosition, "End goes just after the last entered character");
        await PressAsync(app, Key.Left);
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Right);
        await TypeAsync(app, "4");
        Assert.AreEqual("92_4", input.Text);
    }

    [TestMethod]
    public async Task PasteFillsSlotsInOrderAndDiscardsWhatDoesNotFit()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        app.Paste("555-123-4567");
        await SettleAsync(app);
        Assert.AreEqual("(555) 123-4567", input.Text);

        input.RawValue = string.Empty;
        app.Paste("a5b5c5");
        await SettleAsync(app);
        Assert.AreEqual("(555) ___-____", input.Text);
    }

    [TestMethod]
    public async Task ClickingPutsTheCursorOnTheSlotOrTheNextOneAfterALiteral()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(4, 0)));
        await SettleAsync(app);
        Assert.AreEqual(3, input.CursorPosition, "column 4 is the \")\" literal, so the next slot is used");

        await TypeAsync(app, "7");
        Assert.AreEqual("(___) 7__-____", input.Text);
    }

    [TestMethod]
    public async Task RawValueAndPromptCharAreSettable()
    {
        var (app, input) = await StartAsync(Phone);
        await using var _ = app;

        input.RawValue = "5551234567";
        input.PromptChar = '.';
        Assert.AreEqual("(555) 123-4567", input.Text);
        Assert.IsTrue(input.IsComplete);

        input.RawValue = "55";
        Assert.AreEqual("(55.) ...-....", input.Text);
        Assert.IsFalse(input.IsComplete);
    }

    [TestMethod]
    public async Task RawValueChangedFiresOnlyWhenTheEnteredCharactersChange()
    {
        var (app, input) = await StartAsync("00-00");
        await using var _ = app;
        var raised = new List<string>();
        input.RawValueChanged += raised.Add;

        await TypeAsync(app, "1x2");
        await PressAsync(app, Key.Left);
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Backspace);

        CollectionAssert.AreEqual(new[] { "1", "12", "1" }, raised);
    }
}
