// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Testing;
using DotTui.Widgets;

namespace DotTui.IntegrationTests;

[TestClass]
public sealed class TestApplicationTests
{
    [TestMethod]
    public async Task SendKeyDrivesFocusAndActivationThroughRealParserAndDispatch()
    {
        var clicked = 0;
        var button = new Button("Go", new Command("go", _ => { clicked++; return ValueTask.CompletedTask; }));
        await using var app = new TestApplication(new Column([button]), new Size(20, 3));

        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        app.SendKey(new KeyEvent(Key.Enter));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(1, clicked);
    }

    [TestMethod]
    public async Task TypeTextUpdatesFocusedTextInputThroughRealUtf8Parser()
    {
        var input = new TextInput();
        await using var app = new TestApplication(new Column([input]), new Size(20, 3));

        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        app.TypeText("hi");
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("hi", input.Text);
    }

    [TestMethod]
    public async Task MousePressReleaseActivatesButtonThroughRealSgrParsing()
    {
        var clicked = 0;
        var button = new Button("Click", new Command("click", _ => { clicked++; return ValueTask.CompletedTask; }));
        await using var app = new TestApplication(new Column([button]), new Size(20, 3));
        await app.PumpUntilIdleAsync();

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        await app.PumpUntilIdleAsync();

        Assert.IsTrue(clicked >= 1);
    }

    [TestMethod]
    public async Task AdvanceCompletesAnimationsDeterministicallyViaPendingDeadline()
    {
        var view = new AnimatedProbe();
        await using var app = new TestApplication(new Column([view]), new Size(20, 3));
        await app.PumpUntilIdleAsync();

        Assert.IsTrue(app.PendingDeadline.HasValue, "a running animation should schedule a frame timer");

        app.Advance(TimeSpan.FromSeconds(1));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(10, view.Value);
    }

    [TestMethod]
    public async Task DisposeAsyncTearsDownWithoutHanging()
    {
        var app = new TestApplication(new Label("bye"), new Size(10, 2));
        await app.DisposeAsync();
    }

    private sealed class AnimatedProbe : Control
    {
        public int Value { get; private set; }
        protected override void OnMounted()
        {
            var tween = new Tween<double>(0, 10, TimeSpan.FromMilliseconds(100), v => Value = (int)v, timeProvider: Application.TimeProvider);
            Application.RegisterAnimation(tween);
            tween.Start();
        }
    }
}
