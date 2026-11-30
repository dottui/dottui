// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:toast")]
public sealed class ToastTests
{
    /// <summary>Pump, move the clock on by <paramref name="advance"/> (so timers fire and their work runs), then tick once more so the frame those changes invalidated is drawn.</summary>
    private static async Task SettleAsync(TestApplication app, TimeSpan? advance = null)
    {
        await app.PumpUntilIdleAsync();
        if (advance is { } span) { app.Advance(span); await app.PumpUntilIdleAsync(); }
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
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

    private static int RowOf(string[] rows, string text) => Array.FindIndex(rows, r => r.Contains(text, StringComparison.Ordinal));

    private static async Task ShowAsync(TestApplication app, string message, ToastKind kind = ToastKind.Info, TimeSpan? duration = null)
    {
        await app.Application.Dispatcher.InvokeAsync(() => { app.Application.ShowToast(message, kind, duration); return ValueTask.CompletedTask; });
        await SettleAsync(app);
    }

    private static async Task ClickAsync(TestApplication app, Point at)
    {
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, at));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, at));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task AToastAppearsInTheBottomRightCorner()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        await ShowAsync(app, "Saved");
        var rows = Rows(app);
        var row = RowOf(rows, "Saved");
        Assert.AreEqual(11, row, "one message row sits inside the border, one row above the bottom margin");
        var end = rows[row].IndexOf("Saved", StringComparison.Ordinal) + "Saved".Length;
        Assert.IsTrue(end >= 60 - 1 - 3 && end < 59, $"right-aligned with a one cell margin, text ends at column {end}");
    }

    [TestMethod]
    public async Task TheNewestToastIsAtTheBottom()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        await ShowAsync(app, "first");
        await ShowAsync(app, "second");
        await ShowAsync(app, "third");
        var rows = Rows(app);
        Assert.IsTrue(RowOf(rows, "first") < RowOf(rows, "second") && RowOf(rows, "second") < RowOf(rows, "third"));
        Assert.AreEqual(11, RowOf(rows, "third"));
    }

    [TestMethod]
    public async Task AToastGoesAwayAfterTheDefaultFourSeconds()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        await ShowAsync(app, "fleeting");
        await SettleAsync(app, TimeSpan.FromMilliseconds(3500));
        Assert.IsTrue(RowOf(Rows(app), "fleeting") >= 0, "still there before four seconds");
        await SettleAsync(app, TimeSpan.FromMilliseconds(500));
        Assert.AreEqual(-1, RowOf(Rows(app), "fleeting"));
    }

    [TestMethod]
    public async Task ADurationOverridesTheDefaultAndToastsExpireIndependently()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        await ShowAsync(app, "short", ToastKind.Info, TimeSpan.FromSeconds(1));
        await ShowAsync(app, "long", ToastKind.Info, TimeSpan.FromSeconds(10));
        await SettleAsync(app, TimeSpan.FromSeconds(2));
        var rows = Rows(app);
        Assert.AreEqual(-1, RowOf(rows, "short"));
        Assert.AreEqual(11, RowOf(rows, "long"), "the survivor drops into the bottom slot");
        await SettleAsync(app, TimeSpan.FromSeconds(9));
        Assert.AreEqual(-1, RowOf(Rows(app), "long"));
    }

    [TestMethod]
    public async Task ASixthToastDismissesTheOldest()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 30));
        for (var i = 1; i <= 6; i++) await ShowAsync(app, $"toast-{i}");
        var rows = Rows(app);
        Assert.AreEqual(-1, RowOf(rows, "toast-1"));
        for (var i = 2; i <= 6; i++) Assert.IsTrue(RowOf(rows, $"toast-{i}") >= 0, $"toast-{i} visible");
    }

    [TestMethod]
    public async Task LongMessagesWrapWithinFortyColumns()
    {
        await using var app = new TestApplication(new Label("root"), new Size(100, 20));
        const string message = "The quick brown fox jumps over the lazy dog and keeps running through the forest";
        await ShowAsync(app, message);
        var rows = Rows(app);
        var first = RowOf(rows, "The quick");
        var last = RowOf(rows, "forest");
        Assert.IsTrue(first >= 0 && last > first, "the message spans several rows");
        var widest = 0;
        for (var y = 1; y < rows.Length; y++)
        {
            var row = rows[y].TrimEnd();
            if (row.Length == 0) continue;
            widest = Math.Max(widest, row.Length - row.TakeWhile(c => c == ' ').Count());
        }
        Assert.IsTrue(widest > 0 && widest <= 40, $"no row of the toast is wider than 40 columns (widest {widest})");
        var joined = string.Join(' ', Enumerable.Range(1, rows.Length - 1).Select(y => rows[y]));
        foreach (var word in message.Split(' ')) Assert.Contains(word, joined, $"'{word}' survives wrapping");
    }

    [TestMethod]
    public async Task AClickDismissesTheToastWithoutPressingWhatIsBeneathIt()
    {
        var presses = 0;
        var button = new Button("Behind", new Command("press", _ => { presses++; return ValueTask.CompletedTask; }));
        await using var app = new TestApplication(button, new Size(60, 14));
        await ShowAsync(app, "click me");
        var rows = Rows(app);
        var row = RowOf(rows, "click me");
        await ClickAsync(app, new Point(rows[row].IndexOf("click me", StringComparison.Ordinal), row));
        Assert.AreEqual(-1, RowOf(Rows(app), "click me"));
        Assert.AreEqual(0, presses, "the release of the dismissing click does not fall through");
    }

    [TestMethod]
    public async Task ToastsNeverTakeFocusAndLeaveInputToTheApplication()
    {
        var presses = 0;
        var button = new Button("Behind", new Command("press", _ => { presses++; return ValueTask.CompletedTask; }));
        await using var app = new TestApplication(button, new Size(60, 14));
        app.SendKey(new KeyEvent(Key.Tab));
        await SettleAsync(app);
        var focused = app.FocusedControl;
        Assert.AreSame(button, focused);
        await ShowAsync(app, "heads up", ToastKind.Warning);
        Assert.AreSame(focused, app.FocusedControl);
        app.SendKey(new KeyEvent(Key.Enter));
        await SettleAsync(app);
        Assert.AreEqual(1, presses, "keys still reach the focused control");
        app.SendKey(new KeyEvent(Key.Escape));
        await SettleAsync(app);
        Assert.IsTrue(RowOf(Rows(app), "heads up") >= 0, "Escape does not close a toast");
    }

    [TestMethod]
    public async Task ToastsAreNonModalSoTheRestOfTheScreenStaysClickable()
    {
        var presses = 0;
        var button = new Button("Behind", new Command("press", _ => { presses++; return ValueTask.CompletedTask; }));
        await using var app = new TestApplication(button, new Size(60, 14));
        await ShowAsync(app, "ping");
        await ClickAsync(app, new Point(2, 0));
        Assert.AreEqual(1, presses);
        Assert.IsTrue(RowOf(Rows(app), "ping") >= 0, "an outside click leaves the toast alone");
    }

    [TestMethod]
    public async Task EveryKindIsDrawnWithItsThemeColour()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 20));
        var expected = new Dictionary<string, Color?>();
        foreach (var (kind, token) in new[] { (ToastKind.Info, ThemeToken.Info), (ToastKind.Success, ThemeToken.Success), (ToastKind.Warning, ThemeToken.Warning), (ToastKind.Error, ThemeToken.Error) })
        {
            await ShowAsync(app, $"msg-{kind}", kind);
            expected[$"msg-{kind}"] = app.Application.Theme.Resolve(token).Foreground;
        }
        var frame = app.CaptureFrame();
        var rows = Rows(app);
        foreach (var (text, colour) in expected)
        {
            var y = RowOf(rows, text);
            Assert.IsTrue(y >= 0, text);
            var glyphX = rows[y].IndexOf(text, StringComparison.Ordinal) - 2;
            Assert.AreEqual(colour, frame[glyphX, y].Style.Foreground, $"{text}: the glyph carries the kind colour");
        }
        Assert.AreEqual(4, expected.Values.Distinct().Count(), "the four kinds are visually distinct");
    }

    [TestMethod]
    public async Task ShowToastMayBeCalledFromAnyThread()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        await Task.Run(() => app.Application.ShowToast("from afar"));
        await SettleAsync(app);
        Assert.IsTrue(RowOf(Rows(app), "from afar") >= 0);
    }

    [TestMethod]
    public async Task ANonPositiveDurationIsRejected()
    {
        await using var app = new TestApplication(new Label("root"), new Size(60, 14));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => app.Application.ShowToast("x", ToastKind.Info, TimeSpan.Zero));
    }
}
