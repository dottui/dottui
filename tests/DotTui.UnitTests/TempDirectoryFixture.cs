// SPDX-License-Identifier: MIT

using DotTui.Testing;

namespace DotTui.UnitTests;

/// <summary>A throwaway directory for file system tests: <c>alpha/</c> (with <c>inner.txt</c> and <c>deep/leaf.txt</c>), <c>Beta/</c>, <c>apple.md</c>, <c>zeta.txt</c>, <c>notes.TXT</c>, a hidden file and
/// directory, and, where the platform allows it, a symbolic link <c>link</c> to <c>alpha</c> and an unreadable directory <c>locked</c>.</summary>
internal sealed class TempDirectoryFixture : IDisposable
{
    public TempDirectoryFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "dottui-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, "alpha", "deep"));
        Directory.CreateDirectory(Path.Combine(Root, "Beta"));
        Directory.CreateDirectory(Path.Combine(Root, ".secret"));
        File.WriteAllText(Path.Combine(Root, "alpha", "inner.txt"), "inner");
        File.WriteAllText(Path.Combine(Root, "alpha", "deep", "leaf.txt"), "leaf");
        File.WriteAllText(Path.Combine(Root, "apple.md"), "# apple");
        File.WriteAllText(Path.Combine(Root, "zeta.txt"), "zeta");
        File.WriteAllText(Path.Combine(Root, "notes.TXT"), "notes");
        File.WriteAllText(Path.Combine(Root, ".hidden"), "hidden");
    }

    /// <summary>The fixture's root directory.</summary>
    public string Root { get; }

    /// <summary>Full path of <paramref name="relative"/> under <see cref="Root"/>.</summary>
    public string PathOf(params string[] relative) => Path.Combine([Root, .. relative]);

    /// <summary>Adds the symbolic link <c>link</c> to <c>alpha</c>; false when the platform refuses.</summary>
    public bool TryAddSymbolicLink()
    {
        try { Directory.CreateSymbolicLink(PathOf("link"), PathOf("alpha")); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>Adds the unreadable directory <c>locked</c>; false when the platform has no way to remove read access or the current user is exempt from it.</summary>
    public bool TryAddUnreadableDirectory()
    {
        if (OperatingSystem.IsWindows()) return false;
        var path = PathOf("locked");
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        try { _ = Directory.GetFileSystemEntries(path); }
        catch (UnauthorizedAccessException) { return true; }
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(path);
        return false;
    }

    public void Dispose()
    {
        var locked = PathOf("locked");
        if (!OperatingSystem.IsWindows() && Directory.Exists(locked)) File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }

    public static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    /// <summary>Settles the application repeatedly until <paramref name="done"/> holds; file listing runs on the thread pool in real time, so this polls for up to ten seconds.</summary>
    public static async Task UntilAsync(TestApplication app, Func<bool> done)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            await SettleAsync(app);
            if (done()) return;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The condition did not hold in time.");
            await Task.Delay(10);
        }
    }

    public static string[] Rows(TestApplication app)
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
}
