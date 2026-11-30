// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:file-tree")]
public sealed class DirectoryTreeTests
{
    private static async Task<(TestApplication App, DirectoryTree Tree)> StartAsync(string root, Action<DirectoryTree>? configure = null)
    {
        var tree = new DirectoryTree(root);
        configure?.Invoke(tree);
        var app = new TestApplication(tree, new Size(50, 16));
        app.SendKey(new KeyEvent(Key.Tab));
        await TempDirectoryFixture.UntilAsync(app, () => !tree.IsLoading);
        await TempDirectoryFixture.SettleAsync(app);
        return (app, tree);
    }

    private static string[] Entries(TestApplication app) =>
        TempDirectoryFixture.Rows(app).Skip(1).Select(row => row.Trim()).TakeWhile(row => row.Length > 0).ToArray();

    private static async Task PressAsync(TestApplication app, DirectoryTree tree, Key key)
    {
        app.SendKey(new KeyEvent(key));
        await TempDirectoryFixture.UntilAsync(app, () => !tree.IsLoading);
        await TempDirectoryFixture.SettleAsync(app);
    }

    [TestMethod]
    public async Task ListsDirectoriesFirstThenFilesIgnoringCaseAndHidesHiddenEntries()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, _) = await StartAsync(fixture.Root);
        await using var _ = app;

        CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));
    }

    [TestMethod]
    public async Task ShowHiddenListsDotFilesAndHiddenDirectories()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, _) = await StartAsync(fixture.Root, tree => tree.ShowHidden = true);
        await using var _ = app;

        CollectionAssert.AreEqual(new[] { "\u25b8 .secret", "\u25b8 alpha", "\u25b8 Beta", ".hidden", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));
    }

    [TestMethod]
    public async Task FilterAndDirectoriesOnlyNarrowTheListing()
    {
        using var fixture = new TempDirectoryFixture();
        var (filtered, _) = await StartAsync(fixture.Root, tree => tree.Filter = info => info is DirectoryInfo || info.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase));
        await using (filtered)
            CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "notes.TXT", "zeta.txt" }, Entries(filtered));

        var (directories, _) = await StartAsync(fixture.Root, tree => tree.DirectoriesOnly = true);
        await using (directories)
            CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta" }, Entries(directories));
    }

    [TestMethod]
    public async Task EntriesAreEnumeratedOnThePoolNotTheDispatcher()
    {
        using var fixture = new TempDirectoryFixture();
        var threads = new System.Collections.Concurrent.ConcurrentBag<bool>();
        var (app, _) = await StartAsync(fixture.Root, tree => tree.Filter = _ => { threads.Add(Thread.CurrentThread.IsThreadPoolThread); return true; });
        await using var _ = app;

        Assert.IsNotEmpty(threads);
        Assert.IsTrue(threads.All(onPool => onPool));
    }

    [TestMethod]
    public async Task KeysExpandCollapseMoveAndActivate()
    {
        using var fixture = new TempDirectoryFixture();
        var activated = new List<string>();
        var changed = new List<string>();
        var (app, tree) = await StartAsync(fixture.Root, t =>
        {
            t.FileActivated += activated.Add;
            t.DirectoryChanged += changed.Add;
        });
        await using var _ = app;

        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("alpha"), tree.ActivePath);
        await PressAsync(app, tree, Key.Right);
        CollectionAssert.AreEqual(new[] { "\u25be alpha", "\u25b8 deep", "inner.txt", "\u25b8 Beta", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));

        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("alpha", "deep"), tree.CurrentDirectory);
        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("alpha", "inner.txt"), tree.ActivePath);
        Assert.AreEqual(fixture.PathOf("alpha"), tree.CurrentDirectory, "a file's directory is its parent");
        await PressAsync(app, tree, Key.Enter);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("alpha", "inner.txt") }, activated);

        await PressAsync(app, tree, Key.Left);
        Assert.AreEqual(fixture.PathOf("alpha"), tree.ActivePath, "Left on a file steps out to its directory");
        await PressAsync(app, tree, Key.Left);
        CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));
        CollectionAssert.AreEqual(new[] { fixture.PathOf("alpha"), fixture.PathOf("alpha", "deep"), fixture.PathOf("alpha") }, changed);

        await PressAsync(app, tree, Key.End);
        Assert.AreEqual(fixture.PathOf("zeta.txt"), tree.ActivePath);
        await PressAsync(app, tree, Key.Home);
        Assert.AreEqual(fixture.Root, tree.ActivePath);
    }

    [TestMethod]
    public async Task EnterTogglesADirectory()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;

        await PressAsync(app, tree, Key.Down);
        await PressAsync(app, tree, Key.Enter);
        Assert.Contains("inner.txt", string.Join('\n', Entries(app)));
        await PressAsync(app, tree, Key.Enter);
        Assert.DoesNotContain("inner.txt", string.Join('\n', Entries(app)));
    }

    [TestMethod]
    public async Task ClicksSelectToggleAndDoubleClickActivates()
    {
        using var fixture = new TempDirectoryFixture();
        var activated = new List<string>();
        var (app, tree) = await StartAsync(fixture.Root, t => t.FileActivated += activated.Add);
        await using var _ = app;

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(6, 2)));
        await TempDirectoryFixture.SettleAsync(app);
        Assert.AreEqual(fixture.PathOf("Beta"), tree.ActivePath);

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(2, 1)));
        await TempDirectoryFixture.UntilAsync(app, () => !tree.IsLoading);
        await TempDirectoryFixture.SettleAsync(app);
        Assert.Contains("inner.txt", string.Join('\n', Entries(app)), "a press on the arrow expands");
        Assert.AreEqual(fixture.PathOf("alpha"), tree.ActivePath);

        var zeta = Array.FindIndex(TempDirectoryFixture.Rows(app), row => row.Contains("zeta.txt", StringComparison.Ordinal));
        var press = new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(6, zeta));
        app.Mouse(press);
        app.Mouse(press);
        await TempDirectoryFixture.SettleAsync(app);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("zeta.txt") }, activated);
    }

    [TestMethod]
    public async Task AnUnreadableDirectoryGetsOneDisabledChildThatNavigationSkips()
    {
        using var fixture = new TempDirectoryFixture();
        if (!fixture.TryAddUnreadableDirectory()) { Assert.Inconclusive("This platform or user cannot remove read access from a directory."); return; }
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;

        await PressAsync(app, tree, Key.Down);
        await PressAsync(app, tree, Key.Down);
        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("locked"), tree.ActivePath);
        await PressAsync(app, tree, Key.Right);
        CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "\u25be locked", "(access denied)", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));

        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("apple.md"), tree.ActivePath, "the disabled row is skipped");
        await PressAsync(app, tree, Key.Up);
        Assert.AreEqual(fixture.PathOf("locked"), tree.ActivePath);
    }

    [TestMethod]
    public async Task ASymbolicLinkToADirectoryIsShownAsADirectoryButOnlyExpandedOnRequest()
    {
        using var fixture = new TempDirectoryFixture();
        if (!fixture.TryAddSymbolicLink()) { Assert.Inconclusive("This platform or user cannot create symbolic links."); return; }
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;

        CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "\u25b8 link \u2192", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));
        await PressAsync(app, tree, Key.Down);
        await PressAsync(app, tree, Key.Down);
        await PressAsync(app, tree, Key.Down);
        Assert.AreEqual(fixture.PathOf("link"), tree.ActivePath);
        await PressAsync(app, tree, Key.Right);
        CollectionAssert.AreEqual(new[] { "\u25b8 alpha", "\u25b8 Beta", "\u25be link \u2192", "\u25b8 deep", "inner.txt", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));
    }

    [TestMethod]
    public async Task RevealStopsWithACancellationWhenItsTokenIsCancelled()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Exception? thrown = null;
        await app.Application.Dispatcher.InvokeAsync(async () =>
        {
            try { await tree.RevealAsync(fixture.PathOf("alpha", "deep", "leaf.txt"), cancelled.Token); }
            catch (OperationCanceledException e) { thrown = e; }
        });

        Assert.IsNotNull(thrown, "a reveal whose token is cancelled ends with OperationCanceledException");
        Assert.AreNotEqual(fixture.PathOf("alpha", "deep", "leaf.txt"), tree.ActivePath, "a cancelled reveal highlights nothing new");
    }

    [TestMethod]
    public async Task RevealExpandsDownToAPathAndHighlightsIt()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;

        var found = false;
        await app.Application.Dispatcher.InvokeAsync(async () => found = await tree.RevealAsync(fixture.PathOf("alpha", "deep", "leaf.txt")));
        await TempDirectoryFixture.SettleAsync(app);
        Assert.IsTrue(found);
        Assert.AreEqual(fixture.PathOf("alpha", "deep", "leaf.txt"), tree.ActivePath);
        CollectionAssert.AreEqual(new[] { "\u25be alpha", "\u25be deep", "leaf.txt", "inner.txt", "\u25b8 Beta", "apple.md", "notes.TXT", "zeta.txt" }, Entries(app));

        await app.Application.Dispatcher.InvokeAsync(async () => found = await tree.RevealAsync(fixture.PathOf("alpha", "missing", "x.txt")));
        Assert.IsFalse(found);
        Assert.AreEqual(fixture.PathOf("alpha"), tree.ActivePath, "the deepest directory that exists is highlighted");

        await app.Application.Dispatcher.InvokeAsync(async () => found = await tree.RevealAsync(Path.GetTempPath() + "elsewhere"));
        Assert.IsFalse(found, "a path outside the root is not revealed");
    }

    [TestMethod]
    public async Task LongNamesAreClippedToTheTreesWidthWithAnEllipsis()
    {
        using var fixture = new TempDirectoryFixture();
        File.WriteAllText(fixture.PathOf("a-very-long-file-name.txt"), "x");
        var tree = new DirectoryTree(fixture.Root) { LayoutStyle = new LayoutStyle { Width = 12 } };
        var row = new Row();
        row.Add(tree);
        row.Add(new Label("RIGHT"));
        var app = new TestApplication(row, new Size(30, 12));
        await using var _ = app;
        await TempDirectoryFixture.UntilAsync(app, () => !tree.IsLoading);
        await TempDirectoryFixture.SettleAsync(app);

        var line = TempDirectoryFixture.Rows(app).Single(r => r.Contains("a-very-", StringComparison.Ordinal));
        Assert.AreEqual("    a-very-\u2026", line.TrimEnd(), "clipped to the tree's 12 columns; nothing spills into the space to its right");
    }

    [TestMethod]
    public async Task ChangingTheRootStartsAgainFromTheNewRoot()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, tree) = await StartAsync(fixture.Root);
        await using var _ = app;

        tree.RootPath = fixture.PathOf("alpha");
        await TempDirectoryFixture.UntilAsync(app, () => !tree.IsLoading);
        await TempDirectoryFixture.SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "\u25b8 deep", "inner.txt" }, Entries(app));
        Assert.AreEqual(fixture.PathOf("alpha"), tree.CurrentDirectory);
    }
}
