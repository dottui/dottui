# File tree and file dialogs

`DirectoryTree` shows a file system as a lazily loaded tree. It is a retained `Control`, and it is also the left-hand pane of the file dialogs described at the end of this page.

## `DirectoryTree`

```csharp
public sealed class DirectoryTree : Control
{
    public DirectoryTree();                      // rooted at the root of the current directory
    public DirectoryTree(string rootPath);
    public string RootPath { get; set; }
    public bool ShowHidden { get; set; }         // default false
    public bool DirectoriesOnly { get; set; }
    public Func<FileSystemInfo, bool>? Filter { get; set; }
    public string ActivePath { get; }
    public string CurrentDirectory { get; }
    public int ActiveIndex { get; }
    public bool IsLoading { get; }
    public event Action<string>? FileActivated;
    public event Action<string>? DirectoryChanged;
    public Task<bool> RevealAsync(string path, CancellationToken cancellationToken = default);
}
```

- **Loading.** A directory is listed the first time it is expanded, on a thread-pool thread (`DirectoryInfo.EnumerateFileSystemInfos`), so a slow or huge directory never blocks the dispatcher. While it loads, the expanded row ends in `…` and `IsLoading` is true. Directories come first, then files, each sorted by name with `StringComparer.OrdinalIgnoreCase`.
- **Hidden entries.** An entry is hidden when its name starts with `.` or it has `FileAttributes.Hidden`. They are listed only while `ShowHidden` is true.
- **Filtering.** `DirectoriesOnly` drops files. `Filter` is called on the thread-pool thread for every remaining entry, directories included, so return `true` for the directories that should stay navigable. Changing `RootPath`, `ShowHidden`, `DirectoriesOnly` or `Filter` discards what was loaded and starts again, collapsed, with the root highlighted. If `Filter` throws, the directory that was being listed shows a single `(error: ...)` row instead.
- **Unreadable directories.** A directory that cannot be listed gets one disabled child: `(access denied)` for `UnauthorizedAccessException`, `(unreadable)` for any other `IOException`. Disabled rows are drawn with the theme's `Disabled` style and skipped by Up and Down.
- **Symbolic links.** A link to a directory is shown as a directory with a `→` suffix. It is never expanded unless the user expands it (or `RevealAsync` is asked for a path through it), so a link loop cannot expand by itself.
- **Keys.** Up, Down, PageUp, PageDown, Home and End move. Right expands a directory, or steps into an expanded one. Left collapses an expanded directory, or steps out to the parent. Enter or Space expands or collapses a directory and raises `FileActivated` with the full path of a file.
- **Mouse.** A press highlights a row; a press on the `▸`/`▾` glyph also expands or collapses it; a double click does what Enter does; the wheel scrolls.
- **Events.** `DirectoryChanged` is raised with the new `CurrentDirectory` whenever it changes: the highlighted directory, or the directory containing the highlighted file.
- **`RevealAsync(path)`** expands the directories from the root down to `path`, listing each in turn, and highlights it (the target itself is not expanded). If the row is out of view it is scrolled to the upper third of the tree, so that the entries below it are visible once it is expanded. It returns `false` when the path is outside `RootPath`, hidden, filtered out or missing; the deepest directory found is then highlighted.
- **Theming and clipping.** The highlighted row uses `ThemeToken.Selection` (`SelectionInactive` while the tree is not focused), directories use `Accent`, files `Text`. Rows are clipped to the control's width with a trailing `…`. The control's `Accessibility` has role `tree` and the highlighted path as its value.

Internally the tree wraps `TreeNode<T>`, `Tree<T>` (for flattening) and an `IAsyncChildSource<T>`, with an internal item type that wraps `FileSystemInfo` so that the disabled message rows can sit in the same tree.

## `FileDialog`

```csharp
public static class FileDialog
{
    public static ValueTask<IReadOnlyList<string>?> ShowOpenAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default);
    public static ValueTask<string?> ShowSaveAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default);
    public static ValueTask<string?> ShowFolderAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default);
}

public sealed record FileDialogOptions
{
    public string Title { get; init; }                      // empty: "Open", "Save as" or "Choose folder"
    public string? InitialDirectory { get; init; }          // null: the current directory
    public IReadOnlyList<FileFilter> Filters { get; init; } // empty: every file
    public bool AllowMultiple { get; init; }
    public string? DefaultFileName { get; init; }
}

public sealed record FileFilter(string Name, IReadOnlyList<string> Patterns)
{
    public bool Matches(string fileName);
}
```

Each method opens a modal [overlay](../concepts/application-model.md#overlays), centred at 80% of the screen (at least 48 by 18 cells, never larger than the screen), and completes when it closes. The result is `null` when the dialog is cancelled: Escape, the Cancel button, cancelling the token, or the application ending.

```csharp
var files = await FileDialog.ShowOpenAsync(app, new FileDialogOptions
{
    InitialDirectory = "/etc",
    Filters = [new FileFilter("Text", ["*.txt", "*.md"]), new FileFilter("All files", ["*"])],
    AllowMultiple = true,
});
```

### Layout

From top to bottom: a **Path** field; a [`DirectoryTree`](#directorytree) of folders (directories only) on the left beside the listing of the current folder on the right (Name, Size and Modified, with a `..` row, folders first, hidden entries not shown); a **Name** field (**Folder** when choosing a folder); a **Filter** list (not shown when choosing a folder); a line for validation messages, drawn with the theme's `Error` style; and the OK button (Open, Save or Select) and Cancel. Tab moves between them. The three views of the current folder stay in step: choosing a folder in the tree, opening one in the listing or typing it in the path field changes all of them. The path field accepts a folder, or a file (which opens its folder and highlights it); a path that does not exist is reported as `Folder not found: ...`.

### Keys and mouse

In the listing: Up, Down, PageUp, PageDown, Home and End move; Enter or a double click opens a folder or chooses a file; Backspace goes up a level; with `AllowMultiple` (open only), Space or Ctrl+click marks a file and Ctrl+A marks every file. Typing in the Name field is the alternative to browsing: a relative name is resolved against the current folder, an absolute one is used as is.

### What each method returns

- **`ShowOpenAsync`** returns the full paths of the marked files, otherwise of the highlighted file, otherwise of the file named in the Name field (when you have typed there, the typed name wins). The files must exist: a name that does not is reported as `File not found: name` under the field and the dialog stays open. A name that is a folder opens the folder instead.
- **`ShowSaveAsync`** returns the full path named in the Name field (a file highlighted in the listing copies its name there). The folder must exist (`Folder not found: ...` otherwise). When the file already exists, a Yes/No [`MessageBox`](retained-controls.md#messagebox) asks `"name" already exists. Replace it?`; only Yes returns the path, and No, or Escape, keeps the dialog open. The file is never written by the dialog.
- **`ShowFolderAsync`** lists only folders and returns the folder currently shown, or the folder named in the Folder field, which must exist.

### Filters

`FileFilter.Patterns` are globs matched against the file name, ignoring case: `*` matches any run of characters and `?` any single one, so `*.txt` also matches `NOTES.TXT`. `*` and `*.*` match every file. Folders are always listed whatever the filter is, so that navigation keeps working. The first filter is selected when the dialog opens; the list shows `Name (pattern, pattern)`. The filter list is a [`ComboBox<FileFilter>`](retained-controls.md#comboboxt) without free text, because `Select<T>` is an immediate-mode widget, not a control.

### Notes

- A folder that cannot be listed shows `(access denied)` or `(unreadable)` in the listing, and in the tree as described above.
- If `InitialDirectory` does not exist, the nearest existing parent is used.
- Listing happens on the thread pool, so a large folder never blocks input.
- The listing is the dialog's own control rather than `Table<FileSystemInfo>`: it needs themed rows, marks for several files and its own scrolling, which the immediate `Table<T>` does not offer.
- The dialog sets `Accessibility` on itself (role `dialog`, the title as its name), on its fields, tree, listing and buttons.
