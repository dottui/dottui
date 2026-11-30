// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:click-count")]
public sealed class ClickCountTests
{
    private sealed class Probe : Control
    {
        public List<int> Counts { get; } = [];
        protected internal override bool OnMouse(MouseEvent e) { if (e.Action == MouseAction.Press) Counts.Add(e.ClickCount); return true; }
    }

    private static async Task PressAsync(TestApplication app, Point at, int advanceMs)
    {
        app.Advance(TimeSpan.FromMilliseconds(advanceMs));
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, at));
        await app.PumpUntilIdleAsync();
    }

    [TestMethod]
    public async Task RepeatedPressesCountUpToThreeThenWrap()
    {
        var probe = new Probe();
        await using var app = new TestApplication(probe, new Size(10, 3));
        for (var i = 0; i < 5; i++) await PressAsync(app, new Point(2, 1), 100);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 1, 2 }, probe.Counts);
    }

    [TestMethod]
    public async Task AMovedCellOrASlowPressOrAnotherButtonResetsTheCount()
    {
        var probe = new Probe();
        await using var app = new TestApplication(probe, new Size(10, 3));
        await PressAsync(app, new Point(2, 1), 100);
        await PressAsync(app, new Point(3, 1), 100);
        await PressAsync(app, new Point(3, 1), 100);
        await PressAsync(app, new Point(3, 1), 600);
        app.Advance(TimeSpan.FromMilliseconds(50));
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Right, new Point(3, 1)));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { 1, 1, 2, 1, 1 }, probe.Counts);
    }
}
