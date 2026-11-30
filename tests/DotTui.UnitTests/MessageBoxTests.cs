// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:message-box")]
public sealed class MessageBoxTests
{
    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task<(Task<MessageBoxResult> Result, TestApplication App)> OpenAsync(MessageBoxButtons buttons, string message = "Proceed?", CancellationToken ct = default, int width = 80)
    {
        var app = new TestApplication(new Label("root"), new Size(width, 14));
        var result = MessageBox.ShowAsync(app.Application, "Confirm", message, buttons, ct).AsTask();
        await SettleAsync(app);
        return (result, app);
    }

    private static string Row(FrameSnapshot frame, int y)
    {
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString();
    }

    private static async Task PressAsync(TestApplication app, Key key)
    {
        app.SendKey(new KeyEvent(key));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task EnterOnTheDefaultButtonAnswersOkOrYes()
    {
        var (ok, okApp) = await OpenAsync(MessageBoxButtons.Ok);
        await using (okApp)
        {
            await PressAsync(okApp, Key.Enter);
            Assert.AreEqual(MessageBoxResult.Ok, await ok.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        var (yes, yesApp) = await OpenAsync(MessageBoxButtons.YesNoCancel);
        await using (yesApp)
        {
            await PressAsync(yesApp, Key.Enter);
            Assert.AreEqual(MessageBoxResult.Yes, await yes.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    [TestMethod]
    public async Task ArrowKeysMoveBetweenButtonsAndWrapAround()
    {
        var (result, app) = await OpenAsync(MessageBoxButtons.YesNoCancel);
        await using var _ = app;
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Left);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(MessageBoxResult.No, await result.WaitAsync(TimeSpan.FromSeconds(5)));

        var (wrapped, wrapApp) = await OpenAsync(MessageBoxButtons.OkCancel);
        await using (wrapApp)
        {
            await PressAsync(wrapApp, Key.Left);
            await PressAsync(wrapApp, Key.Space);
            Assert.AreEqual(MessageBoxResult.Cancel, await wrapped.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    [TestMethod]
    public async Task EscapeDismissesWithCancelThenNoThenOk()
    {
        foreach (var (buttons, expected) in new[]
        {
            (MessageBoxButtons.OkCancel, MessageBoxResult.Cancel),
            (MessageBoxButtons.YesNoCancel, MessageBoxResult.Cancel),
            (MessageBoxButtons.YesNo, MessageBoxResult.No),
            (MessageBoxButtons.Ok, MessageBoxResult.Ok),
        })
        {
            var (result, app) = await OpenAsync(buttons);
            await using (app)
            {
                await PressAsync(app, Key.Escape);
                Assert.AreEqual(expected, await result.WaitAsync(TimeSpan.FromSeconds(5)), buttons.ToString());
            }
        }
    }

    [TestMethod]
    public async Task CancellationClosesTheDialogWithTheDismissalResult()
    {
        using var cts = new CancellationTokenSource();
        var (result, app) = await OpenAsync(MessageBoxButtons.YesNo, ct: cts.Token);
        await using var _ = app;
        cts.Cancel();
        Assert.AreEqual(MessageBoxResult.No, await result.WaitAsync(TimeSpan.FromSeconds(5)));
        await SettleAsync(app);
        Assert.DoesNotContain("Confirm", string.Concat(Enumerable.Range(0, 14).Select(y => Row(app.CaptureFrame(), y))), "the dialog is gone");
    }

    [TestMethod]
    public async Task ClickingAButtonAnswers()
    {
        var (result, app) = await OpenAsync(MessageBoxButtons.YesNo);
        await using var _ = app;
        var frame = app.CaptureFrame();
        (int X, int Y)? no = null;
        for (var y = 0; y < frame.Size.Height && no is null; y++)
        {
            var index = Row(frame, y).IndexOf("[No]", StringComparison.Ordinal);
            if (index >= 0) no = (index + 1, y);
        }
        Assert.IsNotNull(no);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(no.Value.X, no.Value.Y)));
        await SettleAsync(app);
        Assert.AreEqual(MessageBoxResult.No, await result.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task LongMessagesWrapToSixtyColumnsAndKeepTheirLineBreaks()
    {
        var long60 = string.Join(' ', Enumerable.Repeat("word", 30));
        var (result, app) = await OpenAsync(MessageBoxButtons.Ok, long60 + "\n\nSecond paragraph");
        await using var _ = app;
        var frame = app.CaptureFrame();
        var widest = 0;
        var rows = 0;
        for (var y = 0; y < frame.Size.Height; y++)
        {
            var row = Row(frame, y);
            var first = row.IndexOf("word", StringComparison.Ordinal);
            if (first < 0) continue;
            rows++;
            widest = Math.Max(widest, row.LastIndexOf("word", StringComparison.Ordinal) + "word".Length - first);
        }
        Assert.IsTrue(widest <= 60, $"a message line was {widest} columns wide");
        Assert.IsTrue(rows >= 2, "the 149-character paragraph wrapped onto several rows");
        Assert.Contains("Second paragraph", string.Concat(Enumerable.Range(0, frame.Size.Height).Select(y => Row(frame, y))));
        await PressAsync(app, Key.Enter);
        await result.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task TheDialogIsModal()
    {
        var root = new Button("under");
        await using var app = new TestApplication(root, new Size(40, 12));
        var pressed = 0;
        root.Command = new Command("under", _ => { pressed++; return ValueTask.CompletedTask; });
        var result = MessageBox.ShowAsync(app.Application, "Modal", "Block everything", MessageBoxButtons.OkCancel).AsTask();
        await SettleAsync(app);

        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(1, 0)));
        await SettleAsync(app);
        Assert.AreEqual(0, pressed, "input outside the dialog never reaches the root");
        await PressAsync(app, Key.Escape);
        await result.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
