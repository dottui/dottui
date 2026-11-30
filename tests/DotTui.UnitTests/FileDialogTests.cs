// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:file-dialog")]
public sealed class FileDialogTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static TestApplication NewApp() => new(new Label("root"), new Size(100, 30));

    private static string Screen(TestApplication app) => string.Join('\n', TempDirectoryFixture.Rows(app));

    private static Task WaitForTextAsync(TestApplication app, string text) =>
        TempDirectoryFixture.UntilAsync(app, () => Screen(app).Contains(text, StringComparison.Ordinal));

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        app.SendKey(new KeyEvent(key, modifiers));
        await TempDirectoryFixture.SettleAsync(app);
    }

    private static async Task TypeAsync(TestApplication app, string text)
    {
        app.TypeText(text);
        await TempDirectoryFixture.SettleAsync(app);
    }

    private static async Task<(TestApplication App, Task<IReadOnlyList<string>?> Result)> OpenAsync(string root, FileDialogOptions? options = null, CancellationToken ct = default, string waitFor = "zeta.txt")
    {
        var app = NewApp();
        var result = FileDialog.ShowOpenAsync(app.Application, (options ?? new FileDialogOptions()) with { InitialDirectory = root }, ct).AsTask();
        await WaitForTextAsync(app, waitFor);
        return (app, result);
    }

    [TestMethod]
    public async Task OpenListsTheFolderWithoutHiddenEntriesAndEnterReturnsTheHighlightedFile()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root);
        await using var _ = app;

        var screen = Screen(app);
        Assert.Contains("alpha/", screen);
        Assert.Contains("Beta/", screen);
        Assert.Contains("apple.md", screen);
        Assert.Contains("notes.TXT", screen);
        Assert.DoesNotContain(".hidden", screen);
        Assert.DoesNotContain(".secret", screen);
        Assert.Contains("zeta.txt", screen);

        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("apple.md") }, (await result.WaitAsync(Timeout))!.ToArray());
    }

    [TestMethod]
    public async Task EnteringAFolderListsItAndTheParentRowGoesBack()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root);
        await using var _ = app;

        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "inner.txt");
        Assert.Contains(fixture.PathOf("alpha"), Screen(app));
        Assert.DoesNotContain("zeta.txt", Screen(app));

        await PressAsync(app, Key.Up);
        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "zeta.txt");
        Assert.IsFalse(result.IsCompleted);

        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "inner.txt");
        await PressAsync(app, Key.Backspace);
        await WaitForTextAsync(app, "zeta.txt");
        Assert.IsFalse(result.IsCompleted);
    }

    [TestMethod]
    public async Task FiltersKeepFoldersAndMatchPatternsIgnoringCase()
    {
        using var fixture = new TempDirectoryFixture();
        var options = new FileDialogOptions
        {
            Filters = [new FileFilter("Text", ["*.txt"]), new FileFilter("Markdown", ["*.md", "*.markdown"]), new FileFilter("Everything", ["*.*"])],
        };
        var (app, result) = await OpenAsync(fixture.Root, options);
        await using var _ = app;

        var screen = Screen(app);
        Assert.Contains("Text (*.txt)", screen);
        Assert.Contains("notes.TXT", screen);
        Assert.Contains("zeta.txt", screen);
        Assert.Contains("alpha/", screen, "folders always stay");
        Assert.DoesNotContain("apple.md", screen);

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        await TempDirectoryFixture.UntilAsync(app, () => Screen(app).Contains("apple.md", StringComparison.Ordinal));
        screen = Screen(app);
        Assert.Contains("Markdown (*.md, *.markdown)", screen);
        Assert.DoesNotContain("zeta.txt", screen);
        Assert.IsFalse(result.IsCompleted);
    }

    [TestMethod]
    public void FileFilterGlobsMatchIgnoringCase()
    {
        var filter = new FileFilter("Mixed", ["*.cs", "read?e.*", "Makefile"]);
        Assert.IsTrue(filter.Matches("Program.CS"));
        Assert.IsTrue(filter.Matches("readme.md"));
        Assert.IsTrue(filter.Matches("makefile"));
        Assert.IsFalse(filter.Matches("readme"));
        Assert.IsFalse(filter.Matches("Program.csx"));
        Assert.IsTrue(new FileFilter("All", ["*.*"]).Matches("no-extension"));
    }

    [TestMethod]
    public async Task SeveralFilesCanBeMarkedAndAreReturnedInListOrder()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root, new FileDialogOptions { AllowMultiple = true });
        await using var _ = app;

        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Space);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Space);
        Assert.Contains("* notes.TXT", Screen(app));
        Assert.Contains("* zeta.txt", Screen(app));
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("notes.TXT"), fixture.PathOf("zeta.txt") }, (await result.WaitAsync(Timeout))!.ToArray());
    }

    [TestMethod]
    public async Task ControlAMarksEveryFileButNoFolder()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root, new FileDialogOptions { AllowMultiple = true });
        await using var _ = app;

        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "a"));
        await TempDirectoryFixture.SettleAsync(app);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("apple.md"), fixture.PathOf("notes.TXT"), fixture.PathOf("zeta.txt") }, (await result.WaitAsync(Timeout))!.ToArray());
    }

    [TestMethod]
    public async Task ATypedNameIsResolvedAndAMissingOneIsReportedUnderTheField()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root);
        await using var _ = app;

        await PressAsync(app, Key.Tab);
        await TypeAsync(app, "nope.txt");
        await PressAsync(app, Key.Enter);
        Assert.Contains("File not found: nope.txt", Screen(app));
        Assert.IsFalse(result.IsCompleted);

        await PressAsync(app, Key.Backspace);
        Assert.DoesNotContain("File not found", Screen(app), "typing again clears the message");

        for (var i = 0; i < 8; i++) await PressAsync(app, Key.Backspace);
        await TypeAsync(app, "zeta.txt");
        await PressAsync(app, Key.Enter);
        CollectionAssert.AreEqual(new[] { fixture.PathOf("zeta.txt") }, (await result.WaitAsync(Timeout))!.ToArray());
    }

    [TestMethod]
    public async Task ThePathFieldNavigatesToAFolderAndReportsOneThatDoesNotExist()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root);
        await using var _ = app;

        app.SendKey(new KeyEvent(Key.Tab, KeyModifiers.Shift));
        await TempDirectoryFixture.SettleAsync(app);
        app.SendKey(new KeyEvent(Key.Tab, KeyModifiers.Shift));
        await TempDirectoryFixture.SettleAsync(app);
        await PressAsync(app, Key.End);
        await TypeAsync(app, "/missing");
        await PressAsync(app, Key.Enter);
        Assert.Contains("Folder not found: ", Screen(app));

        for (var i = 0; i < "/missing".Length; i++) await PressAsync(app, Key.Backspace);
        await TypeAsync(app, "/alpha");
        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "inner.txt");
        Assert.IsFalse(result.IsCompleted);
    }

    [TestMethod]
    public async Task ClickingAFolderInTheTreeShowsItsContents()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.Root);
        await using var _ = app;

        var folder = "\u25b8 dottui-files-";
        await WaitForTextAsync(app, folder);
        var rows = TempDirectoryFixture.Rows(app);
        var y = Array.FindIndex(rows, row => row.Contains(folder, StringComparison.Ordinal));
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(rows[y].IndexOf(folder, StringComparison.Ordinal), y)));
        await WaitForTextAsync(app, "\u25b8 alpha");
        rows = TempDirectoryFixture.Rows(app);
        y = Array.FindIndex(rows, row => row.Contains("\u25b8 alpha", StringComparison.Ordinal));
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(rows[y].IndexOf("alpha", StringComparison.Ordinal) + 1, y)));
        await WaitForTextAsync(app, "inner.txt");
        Assert.Contains(fixture.PathOf("alpha"), Screen(app));
        Assert.IsFalse(result.IsCompleted);
    }

    [TestMethod]
    public async Task AnUnreadableFolderShowsAnAccessDeniedRow()
    {
        using var fixture = new TempDirectoryFixture();
        if (!fixture.TryAddUnreadableDirectory()) { Assert.Inconclusive("This platform or user cannot remove read access from a directory."); return; }
        var (app, _) = await OpenAsync(fixture.Root);
        await using var _ = app;

        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "(access denied)");
    }

    [TestMethod]
    public async Task SaveReturnsTheTypedPathAndAsksBeforeReplacingAFile()
    {
        using var fixture = new TempDirectoryFixture();
        var app = NewApp();
        await using var _ = app;
        var result = FileDialog.ShowSaveAsync(app.Application, new FileDialogOptions { InitialDirectory = fixture.Root, DefaultFileName = "fresh.txt" }).AsTask();
        await WaitForTextAsync(app, "zeta.txt");
        Assert.Contains("fresh.txt", Screen(app));
        Assert.Contains("Save", Screen(app));

        await PressAsync(app, Key.Enter);
        Assert.AreEqual(fixture.PathOf("fresh.txt"), await result.WaitAsync(Timeout));
    }

    [TestMethod]
    public async Task SaveOverExistingFileAsksAndOnlyYesReplaces()
    {
        using var fixture = new TempDirectoryFixture();
        var app = NewApp();
        await using var _ = app;
        var result = FileDialog.ShowSaveAsync(app.Application, new FileDialogOptions { InitialDirectory = fixture.Root, DefaultFileName = "zeta.txt" }).AsTask();
        await WaitForTextAsync(app, "zeta.txt");

        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "already exists");
        await PressAsync(app, Key.Escape);
        Assert.DoesNotContain("already exists", Screen(app));
        Assert.IsFalse(result.IsCompleted, "answering No keeps the dialog open");

        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "already exists");
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(fixture.PathOf("zeta.txt"), await result.WaitAsync(Timeout));
    }

    [TestMethod]
    public async Task SaveIntoAFolderThatDoesNotExistIsRefused()
    {
        using var fixture = new TempDirectoryFixture();
        var app = NewApp();
        await using var _ = app;
        var result = FileDialog.ShowSaveAsync(app.Application, new FileDialogOptions { InitialDirectory = fixture.Root, DefaultFileName = "missing" + Path.DirectorySeparatorChar + "x.txt" }).AsTask();
        await WaitForTextAsync(app, "zeta.txt");

        await PressAsync(app, Key.Enter);
        Assert.Contains("Folder not found", Screen(app));
        Assert.IsFalse(result.IsCompleted);
    }

    [TestMethod]
    public async Task FolderModeListsOnlyFoldersAndReturnsTheCurrentOneOrANamedOne()
    {
        using var fixture = new TempDirectoryFixture();
        var app = NewApp();
        await using var _ = app;
        var result = FileDialog.ShowFolderAsync(app.Application, new FileDialogOptions { InitialDirectory = fixture.Root }).AsTask();
        await WaitForTextAsync(app, "alpha/");
        Assert.DoesNotContain("zeta.txt", Screen(app));
        Assert.DoesNotContain("Filter:", Screen(app));
        Assert.Contains("Choose folder", Screen(app));

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Tab);
        await TypeAsync(app, "Beta");
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(fixture.PathOf("Beta"), await result.WaitAsync(Timeout));
    }

    [TestMethod]
    public async Task FolderModeReturnsTheFolderBrowsedInto()
    {
        using var fixture = new TempDirectoryFixture();
        var app = NewApp();
        await using var _ = app;
        var result = FileDialog.ShowFolderAsync(app.Application, new FileDialogOptions { InitialDirectory = fixture.Root }).AsTask();
        await WaitForTextAsync(app, "alpha/");

        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Enter);
        await WaitForTextAsync(app, "deep/");
        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Tab);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual(fixture.PathOf("alpha"), await result.WaitAsync(Timeout));
    }

    [TestMethod]
    public async Task EscapeTheCancelButtonAndTheTokenAllReturnNull()
    {
        using var fixture = new TempDirectoryFixture();
        var (escape, escaped) = await OpenAsync(fixture.Root);
        await using (escape)
        {
            await PressAsync(escape, Key.Escape);
            Assert.IsNull(await escaped.WaitAsync(Timeout));
            Assert.DoesNotContain("zeta.txt", Screen(escape), "the dialog closed");
        }

        var (button, clicked) = await OpenAsync(fixture.Root);
        await using (button)
        {
            var rows = TempDirectoryFixture.Rows(button);
            var y = Array.FindIndex(rows, row => row.Contains("[Cancel]", StringComparison.Ordinal));
            button.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(rows[y].IndexOf("[Cancel]", StringComparison.Ordinal) + 2, y)));
            await TempDirectoryFixture.SettleAsync(button);
            Assert.IsNull(await clicked.WaitAsync(Timeout));
        }

        using var source = new CancellationTokenSource();
        var (token, cancelled) = await OpenAsync(fixture.Root, ct: source.Token);
        await using (token)
        {
            await source.CancelAsync();
            await TempDirectoryFixture.SettleAsync(token);
            Assert.IsNull(await cancelled.WaitAsync(Timeout));
        }
    }

    [TestMethod]
    public async Task AFolderThatDoesNotExistFallsBackToItsNearestExistingParent()
    {
        using var fixture = new TempDirectoryFixture();
        var (app, result) = await OpenAsync(fixture.PathOf("alpha", "no", "such"), waitFor: "inner.txt");
        await using var _ = app;

        Assert.Contains("inner.txt", Screen(app));
        Assert.IsFalse(result.IsCompleted);
    }
}
