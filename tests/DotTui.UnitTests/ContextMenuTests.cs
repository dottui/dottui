// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:context-menu")]
public sealed class ContextMenuTests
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

    private static string Screen(TestApplication app)
    {
        var frame = app.CaptureFrame();
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < frame.Size.Height; y++)
        {
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
            text.Append('\n');
        }
        return text.ToString();
    }

    private static (Command Command, List<string> Log) Recorder(string name, List<string>? log = null)
    {
        log ??= [];
        return (new Command(name, _ => { log.Add(name); return ValueTask.CompletedTask; }), log);
    }

    private static async Task<OverlayHandle> OpenAsync(TestApplication app, IReadOnlyList<MenuItem> items, Point at)
    {
        OverlayHandle? handle = null;
        await app.Application.Dispatcher.InvokeAsync(() => { handle = ContextMenu.ShowAt(app.Application, at, items); return ValueTask.CompletedTask; });
        await SettleAsync(app);
        return handle!;
    }

    [TestMethod]
    public async Task EnterRunsTheActiveItemAndClosesTheMenu()
    {
        var log = new List<string>();
        var (copy, _) = Recorder("copy", log);
        var (paste, _) = Recorder("paste", log);
        await using var app = new TestApplication(new Label("root"), new Size(30, 10));
        var handle = await OpenAsync(app, [new MenuItem("Copy", copy), new MenuItem("Paste", paste)], new Point(2, 2));
        Assert.Contains("Copy", Screen(app));

        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        Assert.IsTrue(handle.Closed.IsCompleted);
        CollectionAssert.AreEqual(new[] { "paste" }, log);
    }

    [TestMethod]
    public async Task DisabledItemsAreSkippedAndNeverRun()
    {
        var log = new List<string>();
        var (run, _) = Recorder("run", log);
        await using var app = new TestApplication(new Label("root"), new Size(30, 10));
        await OpenAsync(app, [new MenuItem("Header"), new MenuItem("Run", run)], new Point(2, 2));
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { "run" }, log, "the first enabled item is active, the disabled header is skipped");
    }

    [TestMethod]
    public async Task RightOpensTheSubmenuAndLeftOrEscapeCloseOneLevel()
    {
        var log = new List<string>();
        var (open, _) = Recorder("open-recent", log);
        var sub = new MenuItem("Recent", Children: [new MenuItem("a.txt", open)]);
        await using var app = new TestApplication(new Label("root"), new Size(40, 10));
        var handle = await OpenAsync(app, [sub], new Point(2, 2));

        await PressAsync(app, Key.Right);
        Assert.Contains("a.txt", Screen(app));
        await PressAsync(app, Key.Left);
        Assert.DoesNotContain("a.txt", Screen(app), "Left closed the submenu only");
        Assert.IsFalse(handle.Closed.IsCompleted);

        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Escape);
        Assert.DoesNotContain("a.txt", Screen(app), "Escape closed the submenu only");
        Assert.IsFalse(handle.Closed.IsCompleted);

        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Enter);
        Assert.IsTrue(handle.Closed.IsCompleted, "running a nested item closes the whole chain");
        CollectionAssert.AreEqual(new[] { "open-recent" }, log);
    }

    [TestMethod]
    public async Task ClickingAnItemRunsItAndHoverMovesTheHighlight()
    {
        var log = new List<string>();
        var (one, _) = Recorder("one", log);
        var (two, _) = Recorder("two", log);
        await using var app = new TestApplication(new Label("root"), new Size(30, 10));
        var handle = await OpenAsync(app, [new MenuItem("One", one), new MenuItem("Two", two)], new Point(4, 3));

        app.Mouse(new MouseEvent(MouseAction.Move, MouseButton.None, new Point(5, 5)));
        await SettleAsync(app);
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(5, 5)));
        await SettleAsync(app);
        Assert.IsTrue(handle.Closed.IsCompleted);
        CollectionAssert.AreEqual(new[] { "two" }, log);
    }

    [TestMethod]
    public async Task RightClickAndShiftF10OpenTheControlsMenu()
    {
        var (act, log) = Recorder("act");
        var target = new Label("target") { ContextMenuItems = [new MenuItem("Act", act)], Focusable = true };
        await using var app = new TestApplication(new Column([target]), new Size(30, 10));

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Right, new Point(1, 0)));
        await SettleAsync(app);
        Assert.Contains("Act", Screen(app));
        await PressAsync(app, Key.Escape);
        Assert.DoesNotContain("Act", Screen(app));

        app.Application.SetFocus(target);
        await SettleAsync(app);
        await PressAsync(app, Key.F10, KeyModifiers.Shift);
        Assert.Contains("Act", Screen(app));
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { "act" }, log);
    }

    [TestMethod]
    public async Task MenuBarOpensSubmenusBelowAnEntryOnEnterDownAndClick()
    {
        var (item, log) = Recorder("new");
        var bar = new MenuBar { Items = [new MenuItem("File", Children: [new MenuItem("New", item)]), new MenuItem("Quit", item)], Focusable = true };
        await using var app = new TestApplication(new Column([bar]), new Size(30, 10));
        app.Application.SetFocus(bar);
        await SettleAsync(app);

        await PressAsync(app, Key.Right);
        await PressAsync(app, Key.Enter);
        Assert.Contains("New", Screen(app), "Enter on an entry with children opens them");
        await PressAsync(app, Key.Escape);
        Assert.DoesNotContain("New", Screen(app));

        await PressAsync(app, Key.Down);
        Assert.Contains("New", Screen(app), "Down opens them too");
        await PressAsync(app, Key.Escape);

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(2, 0)));
        await SettleAsync(app);
        Assert.Contains("New", Screen(app), "a click opens them");
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { "new" }, log);
    }
}
