// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:date-picker")]
public sealed class DatePickerTests
{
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

    private static async Task<(TestApplication App, DatePicker Picker)> StartAsync(DatePicker picker)
    {
        var app = new TestApplication(new Column([picker, new Label("below")]), new Size(40, 14));
        app.SendKey(new KeyEvent(Key.Tab));
        await SettleAsync(app);
        return (app, picker);
    }

    [TestMethod]
    public async Task TypingACompleteDateSetsTheValueAndRaisesValueChanged()
    {
        var (app, picker) = await StartAsync(new DatePicker());
        await using var _ = app;
        var raised = new List<DateOnly?>();
        picker.ValueChanged += raised.Add;

        await TypeAsync(app, "2026-03-14");

        Assert.AreEqual(new DateOnly(2026, 3, 14), picker.Value);
        Assert.IsTrue(picker.IsTextValid);
        CollectionAssert.AreEqual(new DateOnly?[] { new DateOnly(2026, 3, 14) }, raised);
    }

    [TestMethod]
    public async Task InvalidTextKeepsTheOldValueAndIsDrawnWithTheErrorStyle()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        var error = app.Application.Theme.Resolve(ThemeToken.Error).Foreground;
        var normal = app.Application.Theme.Resolve(ThemeToken.Text).Foreground;
        Assert.AreNotEqual(error, normal);
        Assert.AreEqual(normal, app.CaptureFrame()[0, 0].Style.Foreground);

        await PressAsync(app, Key.End);
        await TypeAsync(app, "9");

        Assert.IsFalse(picker.IsTextValid);
        Assert.AreEqual(new DateOnly(2026, 3, 14), picker.Value, "a bad edit never replaces the last good value");
        Assert.AreEqual(error, app.CaptureFrame()[0, 0].Style.Foreground);

        await PressAsync(app, Key.Backspace);
        Assert.IsTrue(picker.IsTextValid);
        Assert.AreEqual(normal, app.CaptureFrame()[0, 0].Style.Foreground);
    }

    [TestMethod]
    public async Task DatesOutsideMinimumAndMaximumAreRejected()
    {
        var (app, picker) = await StartAsync(new DatePicker { Minimum = new DateOnly(2026, 1, 1), Maximum = new DateOnly(2026, 12, 31), Value = new DateOnly(2026, 6, 1) });
        await using var _ = app;

        await PressAsync(app, Key.Home);
        await PressAsync(app, Key.Right, KeyModifiers.Shift);
        await PressAsync(app, Key.Right, KeyModifiers.Shift);
        await PressAsync(app, Key.Right, KeyModifiers.Shift);
        await PressAsync(app, Key.Right, KeyModifiers.Shift);
        await TypeAsync(app, "2027");
        Assert.AreEqual("2027-06-01", picker.Text);
        Assert.IsFalse(picker.IsTextValid);
        Assert.AreEqual(new DateOnly(2026, 6, 1), picker.Value);

        picker.Value = new DateOnly(2030, 1, 1);
        Assert.AreEqual(new DateOnly(2026, 12, 31), picker.Value, "programmatic values clamp into range");
        Assert.AreEqual("2026-12-31", picker.Text);
        Assert.IsTrue(picker.IsTextValid);
    }

    [TestMethod]
    public async Task ClearingTheTextClearsTheValue()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        await PressAsync(app, Key.End);
        for (var i = 0; i < 10; i++) await PressAsync(app, Key.Backspace);

        Assert.IsNull(picker.Value);
        Assert.IsTrue(picker.IsTextValid);
    }

    [TestMethod]
    public async Task AltDownOpensTheCalendarAndArrowsThenEnterPick()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        await PressAsync(app, Key.Down, KeyModifiers.Alt);

        Assert.IsTrue(picker.IsCalendarOpen);
        Assert.Contains("March 2026", string.Join('\n', Rows(app)));

        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);

        Assert.IsFalse(picker.IsCalendarOpen);
        Assert.AreEqual(new DateOnly(2026, 3, 22), picker.Value);
        Assert.AreEqual("2026-03-22", picker.Text);
        Assert.IsNotInstanceOfType<DotTui.Widgets.Calendar>(app.Application.FocusedControl, "focus returns to the text field");
    }

    [TestMethod]
    public async Task EnterOpensTheCalendarAndPageKeysMoveByMonth()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        await PressAsync(app, Key.Enter);
        Assert.IsTrue(picker.IsCalendarOpen);

        await PressAsync(app, Key.PageDown);
        Assert.Contains("April 2026", string.Join('\n', Rows(app)));
        await PressAsync(app, Key.Enter);

        Assert.AreEqual(new DateOnly(2026, 4, 14), picker.Value);
    }

    [TestMethod]
    public async Task EscapeClosesTheCalendarWithoutPicking()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        await PressAsync(app, Key.Down, KeyModifiers.Alt);
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Escape);

        Assert.IsFalse(picker.IsCalendarOpen);
        Assert.AreEqual(new DateOnly(2026, 3, 14), picker.Value);
        Assert.AreEqual("2026-03-14", picker.Text);
        Assert.DoesNotContain("March 2026", string.Join('\n', Rows(app)));
    }

    [TestMethod]
    public async Task TheCalendarCannotMovePastMinimumOrMaximum()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14), Minimum = new DateOnly(2026, 3, 10), Maximum = new DateOnly(2026, 3, 20) });
        await using var _ = app;
        await PressAsync(app, Key.Down, KeyModifiers.Alt);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(new DateOnly(2026, 3, 20), picker.Value);

        await PressAsync(app, Key.Down, KeyModifiers.Alt);
        await PressAsync(app, Key.PageUp);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(new DateOnly(2026, 3, 10), picker.Value);
    }

    [TestMethod]
    public async Task ClickingADayPicksItAndClickingOutsideCloses()
    {
        var (app, picker) = await StartAsync(new DatePicker { Value = new DateOnly(2026, 3, 14) });
        await using var _ = app;
        await PressAsync(app, Key.Down, KeyModifiers.Alt);

        var rows = Rows(app);
        var header = Array.FindIndex(rows, r => r.Contains("Su Mo Tu", StringComparison.Ordinal));
        Assert.IsTrue(header >= 0);
        var x0 = rows[header].IndexOf("Su", StringComparison.Ordinal);
        // March 2026 starts on a Sunday, so the 20th is the Friday of the third week.
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(x0 + 5 * 3, header + 1 + 2)));
        await SettleAsync(app);
        Assert.AreEqual(new DateOnly(2026, 3, 20), picker.Value);
        Assert.IsFalse(picker.IsCalendarOpen);

        await PressAsync(app, Key.Down, KeyModifiers.Alt);
        Assert.IsTrue(picker.IsCalendarOpen);
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(38, 13)));
        await SettleAsync(app);
        Assert.IsFalse(picker.IsCalendarOpen);
        Assert.AreEqual(new DateOnly(2026, 3, 20), picker.Value);
    }

    [TestMethod]
    public async Task FormatAndCultureDecideWhatParses()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        string[] months = ["janv.", "fevr.", "mars", "avr.", "mai", "juin", "juil.", "aout", "sept.", "oct.", "nov.", "dec.", ""];
        culture.DateTimeFormat.AbbreviatedMonthNames = months;
        culture.DateTimeFormat.AbbreviatedMonthGenitiveNames = months;
        var (app, picker) = await StartAsync(new DatePicker { Format = "d MMM yyyy", Culture = culture });
        await using var _ = app;

        await TypeAsync(app, "14 mars 2026");
        Assert.AreEqual(new DateOnly(2026, 3, 14), picker.Value);

        picker.Value = new DateOnly(2026, 9, 2);
        Assert.AreEqual("2 sept. 2026", picker.Text);

        picker.Text = "2026-03-14";
        Assert.IsFalse(picker.IsTextValid, "the default format no longer applies");
        Assert.AreEqual(new DateOnly(2026, 9, 2), picker.Value);
    }
}
