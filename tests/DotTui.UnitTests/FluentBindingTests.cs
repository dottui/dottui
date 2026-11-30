// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:fluent-binding")]
public sealed class FluentBindingTests
{
    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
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

    private static async Task<TestApplication> StartAsync(Control root, int width = 40, int height = 8)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        return app;
    }

    private static async Task OnDispatcherAsync(TestApplication app, Action action)
    {
        await app.Application.Dispatcher.InvokeAsync(() => { action(); return ValueTask.CompletedTask; });
        await SettleAsync(app);
    }

    private static async Task PressAsync(TestApplication app, Key key)
    {
        app.SendKey(new KeyEvent(key));
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task NestedWriteDuringNotificationNeverLeavesAStaleValue()
    {
        await using var dispatcher = new Dispatcher();
        var s = new State<int>(0);
        var applied = new List<int>();
        await dispatcher.PostAsync(() =>
        {
            Binding.Create(s, v => v, v => { if (v > 10) s.Value = 10; });
            Binding.Create(s, v => v, applied.Add);
            s.Value = 15;
        });

        Assert.AreEqual(10, applied[^1]);
        var firstTen = applied.IndexOf(10);
        Assert.IsFalse(applied.Skip(firstTen).Contains(15));
        Assert.AreEqual(10, s.Value);
    }

    [TestMethod]
    public async Task OneWayBindingAppliesOnMountAndRepaintsOnChange()
    {
        var s = new State<string>("first");
        var count = new State<int>(1);
        var root = new Column().AddChildren(
            new Label().Bind(Label.TextProperty, s),
            new Label().Bind(count, (l, v) => l.Text = $"n={v}"));
        await using var app = await StartAsync(root);

        StringAssert.StartsWith(Rows(app)[0], "first");
        StringAssert.StartsWith(Rows(app)[1], "n=1");

        await OnDispatcherAsync(app, () => { s.Value = "second"; count.Value = 2; });

        StringAssert.StartsWith(Rows(app)[0], "second");
        StringAssert.StartsWith(Rows(app)[1], "n=2");
    }

    [TestMethod]
    public async Task BindingsStopOnUnmountAndReapplyOnRemount()
    {
        var s = new State<string>("first");
        var label = new Label().Bind(Label.TextProperty, s);
        var root = new Column().AddChildren(label);
        await using var app = await StartAsync(root);
        Assert.AreEqual("first", label.Text);

        await OnDispatcherAsync(app, () => { root.Remove(label); s.Value = "while detached"; });
        Assert.AreEqual("first", label.Text);

        await OnDispatcherAsync(app, () => root.Add(label));
        Assert.AreEqual("while detached", label.Text);
    }

    [TestMethod]
    public async Task BindingAddedToAMountedControlAppliesImmediately()
    {
        var s = new State<string>("bound");
        var label = new Label("unbound");
        await using var app = await StartAsync(new Column().AddChildren(label));

        await OnDispatcherAsync(app, () => label.Bind(Label.TextProperty, s));
        Assert.AreEqual("bound", label.Text);

        await OnDispatcherAsync(app, () => s.Value = "changed");
        Assert.AreEqual("changed", label.Text);
    }

    [TestMethod]
    public async Task TwoWayTextInputWritesTypedTextToState()
    {
        var s = new State<string>(string.Empty);
        var input = new TextInput().BindTwoWay(TextInput.TextProperty, s);
        var root = new Column().AddChildren(input, new Label().Bind(Label.TextProperty, s));
        await using var app = await StartAsync(root);

        await PressAsync(app, Key.Tab);
        app.TypeText("abc");
        await SettleAsync(app);

        Assert.AreEqual("abc", s.Value);
        StringAssert.StartsWith(Rows(app)[1], "abc");

        await OnDispatcherAsync(app, () => s.Value = "xyz");
        Assert.AreEqual("xyz", input.Text);
    }

    [TestMethod]
    public async Task TwoWayStateWinsOnMount()
    {
        var s = new State<string>("state");
        var input = new TextInput { Text = "control" }.BindTwoWay(TextInput.TextProperty, s);
        await using var app = await StartAsync(new Column().AddChildren(input));

        Assert.AreEqual("state", input.Text);
        Assert.AreEqual("state", s.Value);
    }

    [TestMethod]
    public async Task TwoWayConvertersRoundTrip()
    {
        var percent = new State<int>(0);
        var slider = new Slider { Step = 0.1 }.BindTwoWay(Slider.ValueProperty, percent, p => p / 100.0, v => (int)Math.Round(v * 100));
        await using var app = await StartAsync(new Column().AddChildren(slider));

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Right);
        Assert.AreEqual(10, percent.Value);

        await OnDispatcherAsync(app, () => percent.Value = 50);
        Assert.AreEqual(0.5, slider.Value);
    }

    [TestMethod]
    public async Task CoercedTargetValueFlowsBackToState()
    {
        var d = new State<DateOnly?>(new DateOnly(2030, 1, 1));
        var picker = new DatePicker { Maximum = new DateOnly(2026, 12, 31) }.BindTwoWay(DatePicker.ValueProperty, d);
        var label = new Label().Bind(Label.TextProperty, d, v => v?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none");
        await using var app = await StartAsync(new Column().AddChildren(picker, label));

        Assert.AreEqual(new DateOnly(2026, 12, 31), d.Value);

        await OnDispatcherAsync(app, () => d.Value = new DateOnly(2031, 6, 1));

        Assert.AreEqual(new DateOnly(2026, 12, 31), d.Value);
        Assert.AreEqual("2026-12-31", label.Text);
    }

    [TestMethod]
    public async Task UserInputOnToggleSwitchReachesState()
    {
        var b = new State<bool?>(false);
        await using var app = await StartAsync(new Column().AddChildren(new ToggleSwitch().BindTwoWay(CheckBox.IsCheckedProperty, b)));

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Space);

        Assert.AreEqual(true, b.Value);
    }

    [TestMethod]
    public async Task UserInputOnRadioGroupReachesState()
    {
        var i = new State<int>(-1);
        var group = new RadioGroup<string> { Items = ["a", "b"] }.BindTwoWay(RadioGroup<string>.SelectedIndexProperty, i);
        await using var app = await StartAsync(new Column().AddChildren(group));

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Down);

        Assert.AreEqual(0, i.Value);
    }

    [TestMethod]
    public async Task UserInputOnTabsReachesState()
    {
        var t = new State<int>(0);
        var tabs = new Tabs { Titles = ["one", "two"] }.AddChildren(new Label("p1"), new Label("p2")).BindTwoWay(Tabs.ActiveIndexProperty, t);
        await using var app = await StartAsync(new Column().AddChildren(tabs));

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Right);

        Assert.AreEqual(1, t.Value);
    }

    [TestMethod]
    public void EqualSetRaisesNoChangeEvent()
    {
        var raised = 0;

        var input = new TextInput();
        input.TextChanged += _ => raised++;
        input.Text = "x"; input.Text = "x";
        Assert.AreEqual(1, raised);

        raised = 0;
        var check = new CheckBox();
        check.IsCheckedChanged += _ => raised++;
        check.IsChecked = true; check.IsChecked = true;
        Assert.AreEqual(1, raised);

        raised = 0;
        var radio = new RadioGroup<int>();
        radio.SelectedIndexChanged += _ => raised++;
        radio.SelectedIndex = 2; radio.SelectedIndex = 2;
        Assert.AreEqual(1, raised);

        raised = 0;
        var slider = new Slider();
        slider.ValueChanged += _ => raised++;
        slider.Value = 0.5; slider.Value = 0.5;
        Assert.AreEqual(1, raised);
        slider.Value = double.NaN; slider.Value = double.NaN;
        Assert.AreEqual(2, raised);

        raised = 0;
        var tabs = new Tabs();
        tabs.ActiveIndexChanged += _ => raised++;
        tabs.ActiveIndex = 3; tabs.ActiveIndex = 3;
        Assert.AreEqual(1, raised);
    }

    [TestMethod]
    public async Task AddAtAndAddDockedPlaceChildren()
    {
        var cell = new Label("b");
        var grid = new Grid { Rows = [Constraint.Length(1), Constraint.Length(1)] }.AddAt(cell, row: 1, column: 0);
        await using (var app = await StartAsync(grid, 20, 4))
        {
            Assert.AreEqual(1, cell.Bounds.Y);
        }

        var top = new Label("t") { LayoutStyle = new LayoutStyle { Height = 1 } };
        var fill = new Label("f");
        var dock = new Dock().AddDocked(top, DockSide.Top).AddDocked(fill, DockSide.Fill);
        await using (var app = await StartAsync(dock, 20, 4))
        {
            Assert.AreEqual(0, top.Bounds.Y);
            Assert.AreEqual(1, fill.Bounds.Y);
        }
    }

    [TestMethod]
    public async Task WithLayoutMergesIntoTheExistingStyle()
    {
        var middle = new Label("b") { LayoutStyle = new LayoutStyle { Height = 1 } }.WithLayout(grow: 1);
        var row = new Row().AddChildren(new Label("a"), middle, new Label("c"));
        await using var app = await StartAsync(row, 20, 4);

        Assert.AreEqual(18, middle.Bounds.Width);
        Assert.AreEqual(1, middle.LayoutStyle.Height);
    }
}
