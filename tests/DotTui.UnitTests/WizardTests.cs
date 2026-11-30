// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:wizard")]
public sealed class WizardTests
{
    private sealed class Fixture
    {
        public TextInput Name { get; } = new();
        public Button Pick { get; } = new("Pick");
        public CheckBox Agree { get; } = new() { Text = "I agree" };
        public List<string> Log { get; } = [];
        public Wizard Wizard { get; }

        public Fixture()
        {
            Wizard = new Wizard
            {
                Steps =
                [
                    new WizardStep("Account", Name, () => Name.Text.Length > 0),
                    new WizardStep("Plan", Pick),
                    new WizardStep("Confirm", Agree, () => Agree.IsChecked == true),
                ],
                Finish = new Command("finish", _ => { Log.Add("finish"); return ValueTask.CompletedTask; }),
                Cancel = new Command("cancel", _ => { Log.Add("cancel"); return ValueTask.CompletedTask; }),
            };
        }
    }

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

    private static string[] Rows(TestApplication app)
    {
        var frame = app.CaptureFrame();
        var rows = new string[frame.Size.Height];
        for (var y = 0; y < rows.Length; y++)
        {
            var text = new System.Text.StringBuilder();
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
            rows[y] = text.ToString();
        }
        return rows;
    }

    private static string Screen(TestApplication app) => string.Join('\n', Rows(app));

    private static Point Find(TestApplication app, string text)
    {
        var rows = Rows(app);
        for (var y = 0; y < rows.Length; y++)
        {
            var x = rows[y].IndexOf(text, StringComparison.Ordinal);
            if (x >= 0) return new Point(x, y);
        }
        throw new AssertFailedException($"'{text}' is not on screen:\n{string.Join('\n', rows)}");
    }

    private static async Task<(TestApplication App, Fixture Fixture)> OpenAsync()
    {
        var fixture = new Fixture();
        var app = new TestApplication(fixture.Wizard, new Size(60, 12));
        await SettleAsync(app);
        return (app, fixture);
    }

    /// <summary>Types a name and moves to the second step through the keyboard.</summary>
    private static async Task GoToPlanAsync(TestApplication app)
    {
        await PressAsync(app, Key.Tab);
        await TypeAsync(app, "bob");
        await PressAsync(app, Key.Tab);
        Assert.AreEqual("Next", ((Button)app.FocusedControl!).Text);
        await PressAsync(app, Key.Enter);
    }

    [TestMethod]
    public async Task TheHeaderShowsTheStepNumberAndTitle()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        Assert.Contains("Step 1 of 3: Account", Screen(app));
        fixture.Wizard.CurrentIndex = 2;
        await SettleAsync(app);
        Assert.Contains("Step 3 of 3: Confirm", Screen(app));
    }

    [TestMethod]
    public async Task NextIsDisabledUntilTheStepsGateAllowsAndThenAdvances()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await PressAsync(app, Key.Tab);
        Assert.AreSame(fixture.Name, app.FocusedControl);
        await PressAsync(app, Key.Tab);
        Assert.AreEqual("Cancel", ((Button)app.FocusedControl!).Text, "with an empty name Back and Next are disabled, so Tab skips them");

        var next = Find(app, "Next");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(next.X + 2, next.Y)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(next.X + 2, next.Y)));
        await SettleAsync(app);
        Assert.AreEqual(0, fixture.Wizard.CurrentIndex, "clicking a disabled Next does nothing");

        await PressAsync(app, Key.Tab);
        Assert.AreSame(fixture.Name, app.FocusedControl);
        await TypeAsync(app, "bob");
        await PressAsync(app, Key.Tab);
        Assert.AreEqual("Next", ((Button)app.FocusedControl!).Text);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(1, fixture.Wizard.CurrentIndex);
        Assert.Contains("Step 2 of 3: Plan", Screen(app));
    }

    [TestMethod]
    public async Task DisabledButtonsAreDrawnWithTheDisabledStyle()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        var theme = app.Application.Theme;
        var frame = app.CaptureFrame();
        var next = Find(app, "Next");
        Assert.AreEqual(theme.Resolve(ThemeToken.Disabled), frame[next.X + 2, next.Y].Style, "Next is disabled while the name is empty");
        var cancel = Find(app, "Cancel");
        Assert.AreEqual(theme.Resolve(ThemeToken.Text), frame[cancel.X + 2, cancel.Y].Style);

        await PressAsync(app, Key.Tab);
        await TypeAsync(app, "x");
        frame = app.CaptureFrame();
        Assert.AreEqual(theme.Resolve(ThemeToken.Text), frame[next.X + 2, next.Y].Style, "the gate opened, Next is enabled again");
        Assert.AreEqual("x", fixture.Name.Text);
    }

    [TestMethod]
    public async Task BackReturnsToTheEarlierStepAndKeepsItsContent()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await GoToPlanAsync(app);
        Assert.AreEqual(1, fixture.Wizard.CurrentIndex);

        var back = Find(app, "Back");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(back.X + 2, back.Y)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(back.X + 2, back.Y)));
        await SettleAsync(app);
        Assert.AreEqual(0, fixture.Wizard.CurrentIndex);
        Assert.AreEqual("bob", fixture.Name.Text);
        Assert.Contains("bob", Screen(app));
    }

    [TestMethod]
    public async Task FocusMovesIntoTheNewStepAndOnlyItsControlsAreReachable()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        await GoToPlanAsync(app);
        Assert.AreSame(fixture.Pick, app.FocusedControl, "focus follows the user into the new step");
        for (var i = 0; i < 8; i++)
        {
            await PressAsync(app, Key.Tab);
            Assert.AreNotSame(fixture.Name, app.FocusedControl, "a hidden step's controls never take focus");
        }
    }

    [TestMethod]
    public async Task FinishAppearsOnlyOnTheLastStepAndIsGatedLikeNext()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        Assert.DoesNotContain("Finish", Screen(app));
        fixture.Wizard.CurrentIndex = 2;
        await SettleAsync(app);
        var screen = Screen(app);
        Assert.Contains("Finish", screen);
        Assert.DoesNotContain("Next", screen);

        var finish = Find(app, "Finish");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(finish.X + 2, finish.Y)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(finish.X + 2, finish.Y)));
        await SettleAsync(app);
        CollectionAssert.AreEqual(Array.Empty<string>(), fixture.Log, "the last step has not agreed yet");

        await PressAsync(app, Key.Tab);
        Assert.AreSame(fixture.Agree, app.FocusedControl);
        await PressAsync(app, Key.Space);
        Assert.AreEqual(true, fixture.Agree.IsChecked);
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(finish.X + 2, finish.Y)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(finish.X + 2, finish.Y)));
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "finish" }, fixture.Log);
    }

    [TestMethod]
    public async Task CancelRunsItsCommandOnAnyStep()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        var cancel = Find(app, "Cancel");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(cancel.X + 2, cancel.Y)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(cancel.X + 2, cancel.Y)));
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "cancel" }, fixture.Log);
    }

    [TestMethod]
    public async Task FinishCanBeReachedWithTheKeyboard()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        fixture.Agree.IsChecked = true;
        await GoToPlanAsync(app);
        await PressAsync(app, Key.Tab); // Back
        await PressAsync(app, Key.Tab); // Next
        Assert.AreEqual("Next", ((Button)app.FocusedControl!).Text);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(2, fixture.Wizard.CurrentIndex);
        Assert.AreSame(fixture.Agree, app.FocusedControl, "focus follows the user to the new step's checkbox");
        await PressAsync(app, Key.Tab); // Back
        await PressAsync(app, Key.Tab); // Finish: Next is hidden on the last step
        Assert.AreEqual("Finish", ((Button)app.FocusedControl!).Text);
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { "finish" }, fixture.Log);
    }

    [TestMethod]
    public async Task AStepWithNothingToFocusPassesFocusToTheNextButton()
    {
        var wizard = new Wizard { Steps = [new WizardStep("One", new Label("a")), new WizardStep("Two", new Label("b"))] };
        await using var app = new TestApplication(wizard, new Size(40, 10));
        await SettleAsync(app);
        await PressAsync(app, Key.Tab); // Next (Back is disabled)
        Assert.AreEqual("Next", ((Button)app.FocusedControl!).Text);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(1, wizard.CurrentIndex);
        Assert.AreEqual("Finish", ((Button)app.FocusedControl!).Text);
    }

    [TestMethod]
    public async Task KeysArrivingFasterThanFramesSeeTheUpdatedGate()
    {
        var (app, fixture) = await OpenAsync();
        await using var _ = app;
        app.SendKey(new KeyEvent(Key.Tab));
        app.TypeText("bob");
        app.SendKey(new KeyEvent(Key.Tab));
        app.SendKey(new KeyEvent(Key.Enter));
        await SettleAsync(app);
        Assert.AreEqual(1, fixture.Wizard.CurrentIndex, "no frame was drawn between typing and Tab, yet Next was already reachable");
    }

    [TestMethod]
    public void AWizardNeedsAtLeastOneStepAndAValidIndex()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new Wizard { Steps = [] });
        var wizard = new Wizard { Steps = [new WizardStep("Only", new Label("x"))] };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => wizard.CurrentIndex = 1);
    }
}
