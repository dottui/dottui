// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Testing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:focus-pointer")]
public sealed class FocusPointerTests
{
    [TestMethod]
    public async Task TabAndShiftTabCycleFocusForwardAndBackwardAcrossSiblings()
    {
        var a = new Button("A") { Id = "a" };
        var b = new Button("B") { Id = "b" };
        var c = new Button("C") { Id = "c" };
        await using var app = new TestApplication(new Column([a, b, c]), new Size(10, 3));

        await Tab(app);
        Assert.AreSame(a, app.FocusedControl);
        await Tab(app);
        Assert.AreSame(b, app.FocusedControl);
        await Tab(app);
        Assert.AreSame(c, app.FocusedControl);
        await Tab(app); // wraps
        Assert.AreSame(a, app.FocusedControl);

        await Tab(app, backward: true); // wraps backward
        Assert.AreSame(c, app.FocusedControl);
        await Tab(app, backward: true);
        Assert.AreSame(b, app.FocusedControl);
    }

    [TestMethod]
    public async Task DisabledControlIsExcludedFromTabOrder()
    {
        var a = new Button("A") { Id = "a" };
        var disabled = new Button("B") { Id = "b", IsEnabled = false };
        var c = new Button("C") { Id = "c" };
        await using var app = new TestApplication(new Column([a, disabled, c]), new Size(10, 3));

        await Tab(app);
        Assert.AreSame(a, app.FocusedControl);
        await Tab(app);
        Assert.AreSame(c, app.FocusedControl, "the disabled button must be skipped entirely.");
    }

    [TestMethod]
    public async Task NestedModalScopeRestrictsFocusToItsDescendantsUntilPopped()
    {
        var outer = new Button("Outer") { Id = "outer" };
        var inner = new Button("Inner") { Id = "inner" };
        var modal = new ModalScope([inner]) { Id = "modal" };
        await using var app = new TestApplication(new Column([outer, modal]), new Size(10, 4));

        await Tab(app);
        Assert.AreSame(inner, app.FocusedControl, "focus traversal must be confined to the modal scope while it is pushed.");
        await Tab(app); // only one focusable candidate inside the scope - must wrap to itself, never escape to "outer"
        Assert.AreSame(inner, app.FocusedControl);
    }

    [TestMethod]
    public async Task TabNeverLandsOnAControlInAnInactiveTabsPane()
    {
        var first = new Button("First") { Id = "first" };
        var hidden = new Button("Hidden") { Id = "hidden" };
        var tabs = new Tabs { Titles = ["One", "Two"] };
        tabs.Add(new Column([first]));
        tabs.Add(new Column([hidden]));
        await using var app = new TestApplication(tabs, new Size(20, 4));

        await Tab(app);
        Assert.AreSame(tabs, app.FocusedControl, "the tab strip is the first Tab stop.");
        await Tab(app);
        Assert.AreSame(first, app.FocusedControl);
        await Tab(app);
        Assert.AreSame(tabs, app.FocusedControl, "a pane that is not shown must not be a Tab stop: traversal wraps back to the strip.");

        app.SendKey(new KeyEvent(Key.Right, KeyModifiers.None));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, tabs.ActiveIndex);
        app.Advance(TimeSpan.FromMilliseconds(100)); // let a frame re-arrange the panes
        await app.PumpUntilIdleAsync();
        await Tab(app);
        Assert.AreSame(hidden, app.FocusedControl, "switching panes must make the newly shown pane's controls reachable.");
    }

    [TestMethod]
    public async Task PointerActivationRespectsControlBoundsNoPhantomActivationOutsideThem()
    {
        var clicked = 0;
        var button = new Button("Click", new Command("click", _ => { clicked++; return ValueTask.CompletedTask; })) { Id = "btn" };
        await using var app = new TestApplication(new Column([button]), new Size(10, 1)); // button occupies row 0 only
        await app.PumpUntilIdleAsync();

        // A click well below the button's arranged bounds must never phantom-activate it.
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 5)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 5)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(0, clicked);

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(0, 0)));
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(0, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, clicked);
    }

    [TestMethod]
    public async Task HoverTransitionsFollowAncestryAndTerminalFocusWithoutChangingKeyboardFocus()
    {
        var left = new PointerProbe();
        var right = new PointerProbe();
        var root = new HoverHost(left, right);
        await using var app = new TestApplication(root, new Size(8, 1));

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(root.IsPointerOver);
        Assert.IsTrue(left.IsPointerOver);
        Assert.AreEqual(1, root.Entered);
        Assert.AreEqual(1, left.Entered);
        Assert.IsNull(app.FocusedControl);

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(2, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, root.Entered, "motion inside the same ancestry must not churn hover state.");
        Assert.AreEqual(1, left.Entered);

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(6, 0)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, root.Entered, "the shared ancestor remains hovered across siblings.");
        Assert.AreEqual(1, left.Left);
        Assert.AreEqual(1, right.Entered);

        app.Focus(false);
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(root.IsPointerOver);
        Assert.IsFalse(right.IsPointerOver);
        Assert.AreEqual(1, right.Left);
        app.Focus(true);
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(root.IsPointerOver, "terminal focus gain must not restore stale pointer coordinates.");

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(9, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(root.IsPointerOver);
    }

    [TestMethod]
    public async Task EligibilityGeometryRemovalAndCallbackMutationReconcileHoverSafely()
    {
        var left = new PointerProbe { Focusable = true };
        var right = new PointerProbe();
        var root = new HoverHost(left, right);
        await using var app = new TestApplication(root, new Size(8, 1));
        await Tab(app);
        Assert.AreSame(left, app.FocusedControl);
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await app.PumpUntilIdleAsync();

        left.IsVisible = false;
        Assert.IsNull(app.FocusedControl);
        Assert.IsFalse(left.IsPointerOver);
        Assert.AreEqual(1, left.Left);
        left.IsVisible = true;
        Assert.IsTrue(left.IsPointerOver);
        left.IsEnabled = false;
        Assert.IsFalse(left.IsPointerOver);
        Assert.AreEqual(2, left.Left);
        left.IsEnabled = true;
        Assert.IsTrue(left.IsPointerOver);
        root.SetSplit(0);
        root.Arrange(new Rect(0, 0, 8, 1));
        Assert.IsFalse(left.IsPointerOver);
        Assert.IsTrue(right.IsPointerOver, "a changed arrangement re-hit-tests the saved pointer.");
        Assert.AreEqual(3, left.Left);
        root.Remove(left);
        Assert.IsFalse(left.IsPointerOver);

        var selfRemoving = new SelfRemovingProbe();
        var callbackRoot = new HoverHost(selfRemoving, new PointerProbe());
        await app.DisposeAsync();
        await using var callbackApp = new TestApplication(callbackRoot, new Size(8, 1));
        callbackApp.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(1, 0)));
        await callbackApp.PumpUntilIdleAsync();
        Assert.AreEqual(1, selfRemoving.Entered);
        Assert.AreEqual(1, selfRemoving.Left, "the removal callback receives leave while still attached.");
        Assert.IsFalse(selfRemoving.IsPointerOver);
    }

    [TestMethod]
    public async Task ModalScopeOwnsPointerHitsAndPopReconcilesUnderlyingContent()
    {
        var underlying = new PointerProbe();
        var modalChild = new PointerProbe();
        var scope = new ModalScope([modalChild]);
        var root = new ModalHost(underlying, scope);
        await using var app = new TestApplication(root, new Size(8, 1));

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(7, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(underlying.IsPointerOver, "the active modal scope blocks hits outside its bounds.");
        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(2, 0)));
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(modalChild.IsPointerOver);
        root.Remove(scope);
        Assert.IsFalse(modalChild.IsPointerOver);
        Assert.IsTrue(underlying.IsPointerOver, "popping the modal scope re-hits the retained pointer.");
    }

    private sealed class SelfRemovingProbe : PointerProbe
    {
        protected internal override void OnPointerEnter(MouseEvent e)
        {
            base.OnPointerEnter(e);
            Parent!.Remove(this);
        }
    }

    private sealed class ModalHost : Control
    {
        private readonly PointerProbe _underlying;
        private readonly ModalScope _scope;
        public ModalHost(PointerProbe underlying, ModalScope scope)
        {
            _underlying = underlying;
            _scope = scope;
            Add(underlying);
            Add(scope);
        }
        protected override void ArrangeCore(Rect bounds)
        {
            _underlying.Arrange(bounds);
            _scope.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width / 2, bounds.Height));
        }
    }

    private class PointerProbe : Control
    {
        public int Entered { get; private set; }
        public int Left { get; private set; }
        protected internal override void OnPointerEnter(MouseEvent e) => Entered++;
        protected internal override void OnPointerLeave(MouseEvent e) => Left++;
    }

    private sealed class HoverHost(PointerProbe left, PointerProbe right) : Control
    {
        private int? _split;
        public int Entered { get; private set; }
        public void SetSplit(int split) => _split = split;
        protected override void OnMounted() { Add(left); Add(right); }
        protected override void ArrangeCore(Rect bounds)
        {
            var split = Math.Clamp(_split ?? bounds.Width / 2, 0, bounds.Width);
            left.Arrange(new Rect(bounds.X, bounds.Y, split, bounds.Height));
            right.Arrange(new Rect(bounds.X + split, bounds.Y, bounds.Width - split, bounds.Height));
        }
        protected internal override void OnPointerEnter(MouseEvent e) => Entered++;
    }

    private static async Task Tab(TestApplication app, bool backward = false)
    {
        app.SendKey(new KeyEvent(Key.Tab, backward ? KeyModifiers.Shift : KeyModifiers.None));
        await app.PumpUntilIdleAsync();
    }

    /// <summary>A minimal modal-style control: pushes itself as the focus scope while mounted and pops on
    /// unmount, exactly the pattern a real dialog/overlay widget uses (see
    /// <see cref="Application.PushModalScope"/>'s own doc comment).</summary>
    private sealed class ModalScope : Control
    {
        public ModalScope(IEnumerable<Control> children) { foreach (var child in children) Add(child); }
        protected override void OnMounted() => Application.PushModalScope(this);
        protected override void OnUnmounted() => Application.PopModalScope();
    }
}
