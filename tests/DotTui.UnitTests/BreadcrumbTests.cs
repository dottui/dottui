// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:breadcrumb")]
public sealed class BreadcrumbTests
{
    [TestMethod]
    public async Task NavigationKeysSelectWithoutInvokingAndEnterInvokesExactlyOnce()
    {
        var breadcrumb = new TestBreadcrumb { Segments = ["Home", "Projects", "Gallery"] };
        var invoked = new List<int>();
        breadcrumb.SegmentInvoked += invoked.Add;
        await using var app = new TestApplication(breadcrumb, new Size(30, 1));

        Assert.AreEqual(0, breadcrumb.ActiveIndex);
        app.SendKey(new KeyEvent(Key.End));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(2, breadcrumb.ActiveIndex);
        app.SendKey(new KeyEvent(Key.Left));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, breadcrumb.ActiveIndex);
        app.SendKey(new KeyEvent(Key.Home));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, breadcrumb.ActiveIndex);
        app.SendKey(new KeyEvent(Key.Right, Action: KeyAction.Repeat));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, breadcrumb.ActiveIndex);
        Assert.AreEqual(0, invoked.Count);

        Assert.IsFalse(breadcrumb.Send(new KeyEvent(Key.Enter, Action: KeyAction.Repeat)));
        Assert.IsFalse(breadcrumb.Send(new KeyEvent(Key.Enter, Action: KeyAction.Release)));
        Assert.AreEqual(0, invoked.Count);
        app.SendKey(new KeyEvent(Key.Enter));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { 1 }, invoked);
    }

    [TestMethod]
    public async Task DuplicateLabelClicksInvokeTheIndexAndTabFocusesOneBreadcrumbStop()
    {
        var before = new Button("Before");
        var breadcrumb = new Breadcrumb { Segments = ["Same", "Same"] };
        var after = new Button("After");
        var root = new Column([before, breadcrumb, after]);
        var invoked = new List<int>();
        breadcrumb.SegmentInvoked += invoked.Add;
        await using var app = new TestApplication(root, new Size(20, 3));

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(8, 1)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(8, 1)));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(breadcrumb, app.FocusedControl);
        Assert.AreEqual(1, breadcrumb.ActiveIndex);
        CollectionAssert.AreEqual(new[] { 1 }, invoked);

        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(after, app.FocusedControl);
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(before, app.FocusedControl);
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        Assert.AreSame(breadcrumb, app.FocusedControl);
    }

    [TestMethod]
    public async Task SeparatorsEmptyPathsClippedWideGlyphsAndOutsideCellsAreNotHits()
    {
        var breadcrumb = new Breadcrumb { Segments = ["界", "X"] };
        var invoked = new List<int>();
        breadcrumb.SegmentInvoked += invoked.Add;
        await using var app = new TestApplication(breadcrumb, new Size(1, 1));

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(1, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(1, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, invoked.Count, "a clipped half-wide glyph and an outside cell are not segment hits.");

        app.SendKey(new KeyEvent(Key.Right));
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("X", app.CaptureFrame()[0, 0].Glyph);
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { 1 }, invoked);

        await app.DisposeAsync();
        var empty = new Breadcrumb { Segments = [] };
        var emptyInvocations = 0;
        empty.SegmentInvoked += _ => emptyInvocations++;
        await using var emptyApp = new TestApplication(empty, new Size(5, 1));
        Assert.AreEqual(-1, empty.ActiveIndex);
        emptyApp.SendKey(new KeyEvent(Key.Enter));
        emptyApp.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        await emptyApp.PumpUntilIdleAsync();
        Assert.AreEqual(0, emptyInvocations);
        Assert.AreEqual(-1, empty.ActiveIndex);
    }

    [TestMethod]
    public async Task SeparatorClickDoesNotInvokeAndSelectedSegmentScrollsIntoView()
    {
        var breadcrumb = new Breadcrumb { Segments = ["A", "B", "C"] };
        var invoked = new List<int>();
        breadcrumb.SegmentInvoked += invoked.Add;
        await using var app = new TestApplication(breadcrumb, new Size(2, 1));

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(1, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(1, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, invoked.Count, "the initial separator is not a hit region.");

        app.SendKey(new KeyEvent(Key.End));
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("C", app.CaptureFrame()[1, 0].Glyph);
        app.SendKey(new KeyEvent(Key.Enter));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { 2 }, invoked);
    }
    [TestMethod]
    public async Task BlankSegmentHasNoPointerHitRegionButRemainsSelectable()
    {
        var breadcrumb = new Breadcrumb { Segments = ["", "Next"] };
        var invoked = 0;
        breadcrumb.SegmentInvoked += _ => invoked++;
        await using var app = new TestApplication(breadcrumb, new Size(4, 1));

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, breadcrumb.ActiveIndex);
        Assert.AreEqual(0, invoked);
        app.SendKey(new KeyEvent(Key.Right));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, breadcrumb.ActiveIndex);
    }

    private sealed class TestBreadcrumb : Breadcrumb
    {
        public bool Send(KeyEvent e) => base.OnKey(e);
    }
}
