// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;
using DotTui.Input;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:loading-indicator")]
public sealed class LoadingIndicatorTests
{
    private static async Task StepAsync(TestApplication app, int milliseconds)
    {
        app.Advance(TimeSpan.FromMilliseconds(milliseconds));
        await app.PumpUntilIdleAsync();
    }

    private static string Row(TestApplication app, int y = 0)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString().TrimEnd();
    }

    private static async Task<TestApplication> StartAsync(LoadingIndicator indicator, ApplicationOptions? options = null)
    {
        var app = new TestApplication(new Column([indicator]), new Size(24, 3), options: options);
        await app.PumpUntilIdleAsync();
        return app;
    }

    private static ValueTask OnDispatcherAsync(TestApplication app, Action action) => app.Application.Dispatcher.PostAsync(action);

    // ---- Frame sets ----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheBuiltInFrameSetsAreBrailleAtEightyMillisecondsAndAscii()
    {
        CollectionAssert.AreEqual(new[] { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" }, SpinnerFrames.Braille.Frames.ToArray());
        Assert.AreEqual(TimeSpan.FromMilliseconds(80), SpinnerFrames.Braille.Interval);
        CollectionAssert.AreEqual(new[] { "|", "/", "-", "\\" }, SpinnerFrames.Ascii.Frames.ToArray());
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), SpinnerFrames.Ascii.Interval);
        Assert.AreSame(SpinnerFrames.Braille, new LoadingIndicator().Frames);
    }

    // ---- Frame animation on the manual clock -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ItDrawsTheFirstFrameThenTheMessageOnMount()
    {
        await using var app = await StartAsync(new LoadingIndicator { Message = new StyledText("Loading") });
        Assert.AreEqual("⠋ Loading", Row(app));
    }

    [TestMethod]
    public async Task TheGlyphChangesExactlyAtTheInterval()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        await using var app = await StartAsync(indicator);

        await StepAsync(app, 79);
        Assert.AreEqual("⠋ Loading", Row(app), "just short of one interval");
        Assert.AreEqual(0, indicator.FrameIndex);

        await using var second = await StartAsync(new LoadingIndicator { Message = new StyledText("Loading") });
        await StepAsync(second, 80);
        Assert.AreEqual("⠙ Loading", Row(second), "exactly one interval");
    }

    [TestMethod]
    public async Task TheGlyphAdvancesOneFramePerIntervalOfTheApplicationClock()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        await using var app = await StartAsync(indicator);

        await StepAsync(app, 96);
        Assert.AreEqual("⠙ Loading", Row(app));
        await StepAsync(app, 64);
        Assert.AreEqual("⠹ Loading", Row(app), "160 ms in");
        Assert.AreEqual(2, indicator.FrameIndex);
    }

    [TestMethod]
    public async Task TheGlyphWrapsBackToTheFirstFrameAfterOneCycle()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        await using var app = await StartAsync(indicator);

        await StepAsync(app, 720);
        Assert.AreEqual("⠏ Loading", Row(app), "the last of ten frames");
        await StepAsync(app, 80);
        Assert.AreEqual("⠋ Loading", Row(app), "one full cycle later");
        await StepAsync(app, 160);
        Assert.AreEqual("⠹ Loading", Row(app));
    }

    [TestMethod]
    public async Task AnAsciiFrameSetUsesItsOwnInterval()
    {
        await using var app = await StartAsync(new LoadingIndicator { Frames = SpinnerFrames.Ascii, Message = new StyledText("Wait") });
        Assert.AreEqual("| Wait", Row(app));
        await StepAsync(app, 99);
        Assert.AreEqual("| Wait", Row(app));
        await StepAsync(app, 101);
        Assert.AreEqual("- Wait", Row(app), "200 ms in");
        await StepAsync(app, 100);
        Assert.AreEqual("\\ Wait", Row(app));
    }

    [TestMethod]
    public async Task ChangingFramesWhileAttachedRestartsFromTheFirstGlyph()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        await using var app = await StartAsync(indicator);
        await StepAsync(app, 240);
        Assert.AreEqual("⠸ Loading", Row(app));

        await OnDispatcherAsync(app, () => indicator.Frames = new SpinnerFrames(["a", "b", "c"], TimeSpan.FromMilliseconds(50)));
        await StepAsync(app, 20);
        Assert.AreEqual("a Loading", Row(app));
        await StepAsync(app, 50);
        Assert.AreEqual("b Loading", Row(app), "70 ms after the restart");
        await StepAsync(app, 100);
        Assert.AreEqual("a Loading", Row(app), "three frames of 50 ms: 170 ms is 20 ms into the second cycle");
    }

    [TestMethod]
    public async Task DetachingCancelsTheAnimationAndReattachingRestartsIt()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        var column = new Column([indicator]);
        await using var app = new TestApplication(column, new Size(24, 3));
        await app.PumpUntilIdleAsync();
        await StepAsync(app, 160);
        Assert.AreEqual(AnimationState.Running, indicator.ClockState);
        Assert.AreEqual(2, indicator.FrameIndex);

        await OnDispatcherAsync(app, () => column.Remove(indicator));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(AnimationState.Canceled, indicator.ClockState);
        await StepAsync(app, 400);
        Assert.AreEqual(2, indicator.FrameIndex, "a detached indicator no longer advances");

        await OnDispatcherAsync(app, () => column.Add(indicator));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(AnimationState.Running, indicator.ClockState);
        Assert.AreEqual(0, indicator.FrameIndex, "a new attachment starts from the first frame");
        await StepAsync(app, 80);
        Assert.AreEqual(1, indicator.FrameIndex);
        Assert.AreEqual("⠙ Loading", Row(app));
    }

    [TestMethod]
    public async Task ReducedMotionShowsTheFirstFrameWithoutAnimating()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        await using var app = await StartAsync(indicator, new ApplicationOptions { ReducedMotion = true });
        Assert.AreEqual("⠋ Loading", Row(app));
        await StepAsync(app, 400);
        Assert.AreEqual("⠋ Loading", Row(app), "reduced motion keeps the first glyph");
        Assert.AreEqual(0, indicator.FrameIndex);
    }

    // ---- Empty frames ----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnEmptyFrameListDrawsOnlyTheMessageWithNoGlyphAndNoGap()
    {
        var indicator = new LoadingIndicator { Frames = new SpinnerFrames([], TimeSpan.FromMilliseconds(80)), Message = new StyledText("Working") };
        await using var app = await StartAsync(indicator);
        Assert.AreEqual("Working", Row(app));
        await StepAsync(app, 400);
        Assert.AreEqual("Working", Row(app));
        Assert.AreEqual(7, indicator.Measure(new MeasureConstraint(null, null)).Width);
        Assert.IsNull(indicator.ClockState, "no animation is registered without frames");
    }

    [TestMethod]
    public async Task ClearingTheFramesAtRuntimeHidesTheGlyphAndStopsTheAnimation()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Working") };
        await using var app = await StartAsync(indicator);
        await StepAsync(app, 80);
        Assert.AreEqual("⠙ Working", Row(app));

        await OnDispatcherAsync(app, () => indicator.Frames = new SpinnerFrames([], TimeSpan.FromMilliseconds(80)));
        await StepAsync(app, 20);
        Assert.AreEqual("Working", Row(app));
        Assert.AreEqual(AnimationState.Canceled, indicator.ClockState);
    }

    // ---- Layout and style ----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ItMeasuresTheGlyphAColumnAndTheMessageOnOneRow()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("Loading") };
        var size = indicator.Measure(new MeasureConstraint(null, null));
        Assert.AreEqual(1 + 1 + 7, size.Width);
        Assert.AreEqual(1, size.Height);
        Assert.AreEqual(4, indicator.Measure(new MeasureConstraint(4, null)).Width, "capped to the available width");
        Assert.AreEqual(1, new LoadingIndicator().Measure(new MeasureConstraint(null, null)).Width, "no message: just the glyph, no trailing gap");
    }

    [TestMethod]
    public async Task TheGlyphColumnIsAsWideAsTheWidestFrameSoTheMessageDoesNotMove()
    {
        var indicator = new LoadingIndicator { Frames = new SpinnerFrames(["a", "好"], TimeSpan.FromMilliseconds(50)), Message = new StyledText("x") };
        await using var app = await StartAsync(indicator);
        Assert.AreEqual("a  x", Row(app));
        await StepAsync(app, 50);
        Assert.AreEqual("好 x", Row(app));
        Assert.AreEqual(4, indicator.Measure(new MeasureConstraint(null, null)).Width);
    }

    [TestMethod]
    public async Task TheGlyphIsAccentAndAnUnstyledMessageIsMuted()
    {
        await using var app = await StartAsync(new LoadingIndicator { Message = new StyledText("Loading") });
        var theme = app.Application.Theme;
        var frame = app.CaptureFrame();
        Assert.AreEqual(theme.Resolve(ThemeToken.Accent).Foreground, frame[0, 0].Style.Foreground);
        Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[2, 0].Style.Foreground);
        Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[8, 0].Style.Foreground);
    }

    [TestMethod]
    public async Task AMessageRunWithItsOwnStyleKeepsIt()
    {
        var red = new Style(Color.Rgb(255, 0, 0), Color.Default);
        var message = new StyledText([new TextRun("Err ", red), new TextRun("plain")]);
        await using var app = await StartAsync(new LoadingIndicator { Message = message });
        var theme = app.Application.Theme;
        var frame = app.CaptureFrame();
        Assert.AreEqual("⠋ Err plain", Row(app));
        Assert.AreEqual(red.Foreground, frame[2, 0].Style.Foreground);
        Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[6, 0].Style.Foreground);
    }

    [TestMethod]
    public async Task ChangingTheMessageRedraws()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("One") };
        await using var app = await StartAsync(indicator);
        await OnDispatcherAsync(app, () => indicator.Message = new StyledText("Two"));
        await StepAsync(app, 20);
        Assert.AreEqual("⠋ Two", Row(app));
    }

    [TestMethod]
    public async Task ALongMessageIsClippedToTheControlsBounds()
    {
        var indicator = new LoadingIndicator { Message = new StyledText("a message far wider than the twenty-four columns") };
        await using var app = await StartAsync(indicator);
        Assert.AreEqual("⠋ a message far wider th", Row(app));
    }

    // ---- Cancel key ------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ItIsFocusableOnlyWhenItHasACancelKey()
    {
        Assert.IsFalse(new LoadingIndicator().Focusable);
        Assert.IsTrue(new LoadingIndicator { CancelKey = KeyChord.Parse("escape") }.Focusable);
    }

    [TestMethod]
    public async Task ThePressOfTheCancelKeyCancelsTheTokenAndRaisesCancelledOnce()
    {
        var indicator = new LoadingIndicator { CancelKey = KeyChord.Parse("ctrl+g"), Message = new StyledText("Loading") };
        var raised = 0;
        var tokenWasCancelledInHandler = false;
        indicator.Canceled += () => { raised++; tokenWasCancelledInHandler = indicator.Cancellation.IsCancellationRequested; };
        await using var app = await StartAsync(indicator);
        app.Application.SetFocus(indicator);
        Assert.IsFalse(indicator.Cancellation.IsCancellationRequested);

        app.Press("ctrl+g");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, raised);
        Assert.IsTrue(tokenWasCancelledInHandler);
        Assert.IsTrue(indicator.Cancellation.IsCancellationRequested);

        app.Press("ctrl+g");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, raised, "a second press neither raises Canceled again nor changes the token");
    }

    [TestMethod]
    public async Task EscapeWorksAsTheCancelKey()
    {
        var indicator = new LoadingIndicator { CancelKey = KeyChord.Parse("escape") };
        var raised = 0;
        indicator.Canceled += () => raised++;
        await using var app = await StartAsync(indicator);
        app.Application.SetFocus(indicator);

        app.SendKey(new KeyEvent(Key.Escape));
        await StepAsync(app, 100); // a lone ESC waits out the escape timeout before it is delivered
        Assert.AreEqual(1, raised);
        Assert.IsTrue(indicator.Cancellation.IsCancellationRequested);
    }

    [TestMethod]
    public async Task OtherKeysAndReleasesDoNotCancel()
    {
        var indicator = new LoadingIndicator { CancelKey = KeyChord.Parse("ctrl+g") };
        var raised = 0;
        indicator.Canceled += () => raised++;
        await using var app = await StartAsync(indicator);
        app.Application.SetFocus(indicator);

        app.Press("ctrl+h");
        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, KeyAction.Release, "g"));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, raised);
        Assert.IsFalse(indicator.Cancellation.IsCancellationRequested);
    }

    [TestMethod]
    public async Task WithoutACancelKeyNothingCancels()
    {
        var indicator = new LoadingIndicator();
        await using var app = await StartAsync(indicator);
        app.Press("escape");
        await StepAsync(app, 100);
        Assert.IsFalse(indicator.Cancellation.IsCancellationRequested);
    }

    // ---- Spinner.Frames --------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheImmediateModeSpinnerKeepsItsFourAsciiFramesByDefault()
    {
        var expected = new[] { "|", "/", "-", "\\" };
        for (var frame = 0; frame < 9; frame++)
        {
            var buffer = new CellBuffer(new Size(2, 1));
            new Spinner { Frame = frame }.Render(new Rect(0, 0, 2, 1), ref buffer);
            Assert.AreEqual(expected[frame % 4], buffer[0, 0].Glyph);
        }
    }

    [TestMethod]
    public void TheImmediateModeSpinnerCyclesThroughSuppliedFrames()
    {
        var frames = SpinnerFrames.Braille.Frames;
        var buffer = new CellBuffer(new Size(2, 1));
        new Spinner { Frames = frames, Frame = 13 }.Render(new Rect(0, 0, 2, 1), ref buffer);
        Assert.AreEqual(frames[3], buffer[0, 0].Glyph);
    }

    [TestMethod]
    public void TheImmediateModeSpinnerDrawsNothingForAnEmptyFrameList()
    {
        var buffer = new CellBuffer(new Size(2, 1));
        new Spinner { Frames = [], Frame = 3 }.Render(new Rect(0, 0, 2, 1), ref buffer);
        Assert.IsTrue(buffer[0, 0].IsBlank);
    }
}
