// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:scroll-virtualization")]
public sealed class SubtreeVersionTests
{
    private sealed class Plain : Control;

    private static Control Tree(out Control middle, out Control leaf, out Control sibling)
    {
        var root = new Plain();
        middle = new Plain();
        leaf = new Plain();
        sibling = new Plain();
        middle.Add(leaf);
        root.Add(middle);
        root.Add(sibling);
        return root;
    }

    [TestMethod]
    public void InvalidateBumpsTheControlAndEveryAncestorButNotItsSiblings()
    {
        var root = Tree(out var middle, out var leaf, out var sibling);
        var before = (root.SubtreeVersion, middle.SubtreeVersion, leaf.SubtreeVersion, sibling.SubtreeVersion);

        leaf.Invalidate();

        Assert.IsGreaterThan(before.Item1, root.SubtreeVersion);
        Assert.IsGreaterThan(before.Item2, middle.SubtreeVersion);
        Assert.IsGreaterThan(before.Item3, leaf.SubtreeVersion);
        Assert.AreEqual(before.Item4, sibling.SubtreeVersion);
    }

    [TestMethod]
    public void AddingAndRemovingAChildBumpsTheParentChain()
    {
        var root = Tree(out var middle, out _, out _);
        var rootBefore = root.SubtreeVersion;
        var middleBefore = middle.SubtreeVersion;

        var added = new Plain();
        middle.Add(added);
        Assert.IsGreaterThan(middleBefore, middle.SubtreeVersion);
        Assert.IsGreaterThan(rootBefore, root.SubtreeVersion);

        rootBefore = root.SubtreeVersion;
        middleBefore = middle.SubtreeVersion;
        middle.Remove(added);
        Assert.IsGreaterThan(middleBefore, middle.SubtreeVersion);
        Assert.IsGreaterThan(rootBefore, root.SubtreeVersion);
    }

    [TestMethod]
    public void ChangingVisibilityOrLayoutStyleBumpsTheChain()
    {
        var root = Tree(out _, out var leaf, out _);
        var before = root.SubtreeVersion;
        leaf.IsVisible = false;
        Assert.IsGreaterThan(before, root.SubtreeVersion);

        before = root.SubtreeVersion;
        leaf.LayoutStyle = new LayoutStyle { Height = 3 };
        Assert.IsGreaterThan(before, root.SubtreeVersion);
    }

    [TestMethod]
    public void SettingTheSameVisibilityDoesNotBump()
    {
        var root = Tree(out _, out var leaf, out _);
        var before = root.SubtreeVersion;

        leaf.IsVisible = true;

        Assert.AreEqual(before, root.SubtreeVersion);
    }

    [TestMethod]
    public void SetThemeAdvancesTheLayoutEpoch()
    {
        var application = new Application();
        var before = application.LayoutEpoch;

        application.SetTheme(Theme.Light);

        Assert.IsGreaterThan(before, application.LayoutEpoch);
    }

    [TestMethod]
    public async Task ACapabilitiesChangeAdvancesTheLayoutEpoch()
    {
        await using var app = new TestApplication(new Plain(), new Size(10, 3));
        await app.PumpUntilIdleAsync();
        var before = app.Application.LayoutEpoch;

        app.TypeText("\x1b]4;1;#010203\a");
        await app.PumpUntilIdleAsync();

        Assert.IsGreaterThan(before, app.Application.LayoutEpoch);
    }
}
