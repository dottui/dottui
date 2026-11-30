// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:tooltip")]
public sealed class TooltipTests
{
    [TestMethod]
    public async Task HoverAndFocusOpenHintIndependentlyAndTerminalFocusSuspendsOnlyAutomaticVisibility()
    {
        var target = new Button("Target");
        var other = new Button("Other");
        var tooltip = new Tooltip { Target = target, Text = "Hint" };
        await using var app = new TestApplication(new TooltipHost(target, other, tooltip), new Size(10, 2));

        Assert.IsFalse(tooltip.IsVisible);
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(tooltip.IsVisible, "hover opens without keyboard focus.");
        tooltip.IsOpen = true;
        tooltip.IsOpen = false;
        Assert.IsTrue(tooltip.IsVisible, "clearing a manual open request does not suppress active hover.");
        await Refresh(app);
        Assert.AreEqual("H", app.CaptureFrame()[0, 1].Glyph);
        Assert.IsTrue(app.CaptureFrame()[0, 1].Style.Decorations.HasFlag(TextDecorations.Reverse));
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 1)));
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(target.IsPointerOver, "the passive tooltip does not intercept its underlying target.");
        Assert.IsFalse(tooltip.IsPointerOver);

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(9, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(tooltip.IsVisible, "leaving closes an unfocused hint.");

        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(target, app.FocusedControl);
        Assert.IsTrue(tooltip.IsVisible);
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(9, 0)));
        app.Focus(false);
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(tooltip.IsVisible, "terminal focus loss suspends automatic hints.");
        app.Focus(true);
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(tooltip.IsVisible, "terminal focus gain restores the focus contribution.");
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(other, app.FocusedControl);
        Assert.IsFalse(tooltip.IsVisible, "losing both target focus and hover closes the hint.");
    }

    [TestMethod]
    public async Task ManualOpenWithoutTargetRemainsVisibleAndPaintsText()
    {
        var tooltip = new Tooltip { Text = "Manual", IsOpen = true };
        await using var app = new TestApplication(new SingleTooltipHost(tooltip), new Size(8, 2));

        Assert.IsTrue(tooltip.IsVisible);
        Assert.AreEqual("M", app.CaptureFrame()[0, 1].Glyph);
        Assert.IsFalse(tooltip.IsHitTestVisible);
        Assert.IsFalse(tooltip.Focusable);
    }

    [TestMethod]
    public async Task HiddenAndDifferentApplicationTargetsDoNotOpenAutomatically()
    {
        var target = new Button("Target");
        var tooltip = new Tooltip { Target = target, Text = "Hint" };
        await using var app = new TestApplication(new TooltipHost(target, null, tooltip), new Size(10, 2));
        target.IsVisible = false;
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(tooltip.IsVisible);
        await app.DisposeAsync();

        var foreignTarget = new Button("Foreign");
        var foreignTooltip = new Tooltip { Target = target, Text = "Foreign" };
        await using var otherApp = new TestApplication(new TooltipHost(foreignTarget, null, foreignTooltip), new Size(10, 2));
        otherApp.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await otherApp.PumpUntilIdleAsync();
        Assert.IsFalse(foreignTooltip.IsVisible);
    }

    private sealed class TooltipHost : Control
    {
        private readonly Control _target;
        private readonly Control? _other;
        private readonly Tooltip _tooltip;
        public TooltipHost(Control target, Control? other, Tooltip tooltip)
        {
            _target = target;
            _other = other;
            _tooltip = tooltip;
            Add(target);
            if (other is not null) Add(other);
            Add(tooltip);
        }
        protected override void ArrangeCore(Rect bounds)
        {
            var targetWidth = _other is null ? bounds.Width : bounds.Width / 2;
            _target.Arrange(new Rect(bounds.X, bounds.Y, targetWidth, bounds.Height));
            _other?.Arrange(new Rect(bounds.X + targetWidth, bounds.Y, bounds.Width - targetWidth, 1));
            _tooltip.Arrange(new Rect(bounds.X, bounds.Y + 1, bounds.Width, Math.Max(0, bounds.Height - 1)));
        }
    }

    private sealed class SingleTooltipHost : Control
    {
        private readonly Tooltip _tooltip;
        public SingleTooltipHost(Tooltip tooltip) { _tooltip = tooltip; Add(tooltip); }
        protected override void ArrangeCore(Rect bounds) => _tooltip.Arrange(new Rect(bounds.X, bounds.Y + 1, bounds.Width, Math.Max(0, bounds.Height - 1)));
    }
    private static async Task Refresh(TestApplication app)
    {
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }
}
