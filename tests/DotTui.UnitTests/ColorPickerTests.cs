// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:color-picker")]
public sealed class ColorPickerTests
{
    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None, int times = 1)
    {
        for (var i = 0; i < times; i++) app.SendKey(new KeyEvent(key, modifiers));
        await SettleAsync(app);
    }

    private static string Row(TestApplication app, int y)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
        return text.ToString();
    }

    private static async Task<(TestApplication App, ColorPicker Picker)> StartAsync(Color? initial = null, int tabs = 1)
    {
        var picker = new ColorPicker();
        if (initial is { } value) picker.Value = value;
        var app = new TestApplication(new Column([picker, new Label("below")]), new Size(40, 10));
        await PressAsync(app, Key.Tab, times: tabs);
        return (app, picker);
    }

    [TestMethod]
    public async Task ArrowsMoveOverTheSwatchGridAndEnterPicksAnIndexedColour()
    {
        var (app, picker) = await StartAsync();
        await using var _ = app;
        var raised = new List<Color>();
        picker.ValueChanged += raised.Add;

        await PressAsync(app, Key.Left);
        await PressAsync(app, Key.Up);
        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);

        Assert.AreEqual(Color.Indexed(9), picker.Value, "Right then Down from the first swatch is bright red");
        CollectionAssert.AreEqual(new[] { Color.Indexed(9) }, raised);
        Assert.Contains("#ff0000", Row(app, 5), "the hex field shows the swatch's RGB value");
        Assert.Contains("255", Row(app, 2));
        Assert.AreEqual(Color.Indexed(9), app.CaptureFrame()[4, 1].Style.Background, "the chosen swatch is drawn in its colour");
    }

    [TestMethod]
    public async Task ClickingASwatchPicksIt()
    {
        var (app, picker) = await StartAsync();
        await using var _ = app;

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(4 * 3 + 1, 1)));
        await SettleAsync(app);

        Assert.AreEqual(Color.Indexed(12), picker.Value);
    }

    [TestMethod]
    public async Task SlidersProduceRgbValuesAndKeepTheOtherChannels()
    {
        var (app, picker) = await StartAsync(tabs: 2);
        await using var _ = app;

        await PressAsync(app, Key.Right, times: 3);
        Assert.AreEqual(Color.Rgb(3, 0, 0), picker.Value);
        await PressAsync(app, Key.PageUp);
        Assert.AreEqual(Color.Rgb(19, 0, 0), picker.Value);
        await PressAsync(app, Key.End);
        Assert.AreEqual(Color.Rgb(255, 0, 0), picker.Value);
        await PressAsync(app, Key.Home);
        await PressAsync(app, Key.Left);
        Assert.AreEqual(Color.Rgb(0, 0, 0), picker.Value, "the slider stops at its minimum");

        picker.Value = Color.Indexed(2);
        await PressAsync(app, Key.Right);
        Assert.AreEqual(Color.Rgb(1, 205, 0), picker.Value, "a slider move starts from the swatch's RGB value");
        Assert.Contains("#01cd00", Row(app, 5));
    }

    [TestMethod]
    public async Task ClickingAndDraggingASliderTrackSetsTheChannel()
    {
        var (app, picker) = await StartAsync();
        await using var _ = app;
        var right = picker.Bounds.X + 2 + (picker.Bounds.Width - 6) - 1;

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(picker.Bounds.X + 2, 3)));
        await SettleAsync(app);
        Assert.AreEqual(Color.Default, picker.Value, "a press at the minimum changes nothing");
        app.Mouse(new MouseEvent(MouseAction.Drag, MouseButton.Left, new Point(right, 3)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(right, 3)));
        await SettleAsync(app);

        Assert.AreEqual(Color.Rgb(0, 255, 0), picker.Value, "the second row is the green channel");
    }

    [TestMethod]
    public async Task ATypedHexColourSetsTheValueAndMovesTheSliders()
    {
        var (app, picker) = await StartAsync(tabs: 5);
        await using var _ = app;
        var raised = new List<Color>();
        picker.ValueChanged += raised.Add;

        app.TypeText("#336699");
        await SettleAsync(app);

        Assert.AreEqual(Color.Rgb(0x33, 0x66, 0x99), picker.Value);
        Assert.IsTrue(picker.IsHexValid);
        CollectionAssert.AreEqual(new[] { Color.Rgb(0x33, 0x66, 0x99) }, raised, "only a complete colour counts");
        Assert.Contains("51", Row(app, 2));
        Assert.Contains("102", Row(app, 3));
        Assert.Contains("153", Row(app, 4));
    }

    [TestMethod]
    public async Task InvalidHexTextKeepsTheValueAndIsDrawnWithTheErrorStyle()
    {
        var (app, picker) = await StartAsync(Color.Rgb(0x33, 0x66, 0x99), tabs: 5);
        await using var _ = app;
        var error = app.Application.Theme.Resolve(ThemeToken.Error).Foreground;
        Assert.AreNotEqual(error, app.CaptureFrame()[4, 5].Style.Foreground);

        await PressAsync(app, Key.End);
        app.TypeText("0");
        await SettleAsync(app);

        Assert.IsFalse(picker.IsHexValid);
        Assert.AreEqual(Color.Rgb(0x33, 0x66, 0x99), picker.Value);
        Assert.AreEqual(error, app.CaptureFrame()[4, 5].Style.Foreground);

        await PressAsync(app, Key.Backspace);
        Assert.IsTrue(picker.IsHexValid);
    }

    [TestMethod]
    public async Task SettingValueUpdatesEverythingIncludingExtendedIndexedColours()
    {
        var (app, picker) = await StartAsync();
        await using var _ = app;

        picker.Value = Color.Indexed(200);
        await SettleAsync(app);
        Assert.Contains("#ff00d7", Row(app, 5), "indexed 200 is in the 6x6x6 cube");
        Assert.Contains("215", Row(app, 4));

        picker.Value = Color.Rgb(1, 2, 3);
        await SettleAsync(app);
        Assert.Contains("#010203", Row(app, 5));
    }
}
