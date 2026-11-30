// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A named group of file name patterns offered by a <see cref="FileDialog"/>, for example <c>new FileFilter("Text", ["*.txt", "*.md"])</c>.</summary>
/// <param name="Name">The name shown in the filter list.</param>
/// <param name="Patterns">Glob patterns matched against file names, ignoring case: <c>*</c> matches any run of characters and <c>?</c> any single one. <c>*.*</c> and <c>*</c> match every file.</param>
public sealed record FileFilter(string Name, IReadOnlyList<string> Patterns)
{
    /// <summary>True when <paramref name="fileName"/> (a name, not a path) matches any of <see cref="Patterns"/>.</summary>
    /// <param name="fileName">The file name to test.</param>
    public bool Matches(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        foreach (var pattern in Patterns)
            if (pattern is "*.*" || GlobMatch(pattern, fileName)) return true;
        return false;
    }

    private static bool GlobMatch(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}

/// <summary>What a <see cref="FileDialog"/> opens with.</summary>
public sealed record FileDialogOptions
{
    /// <summary>The dialog title; empty uses "Open", "Save as" or "Choose folder" to match the dialog.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The directory to show first; null uses the current directory. A directory that does not exist falls back to its nearest existing parent.</summary>
    public string? InitialDirectory { get; init; }

    /// <summary>The file types offered in the filter list; the first is selected. Empty offers every file. Ignored when choosing a folder.</summary>
    public IReadOnlyList<FileFilter> Filters { get; init; } = [];

    /// <summary>Lets <see cref="FileDialog.ShowOpenAsync"/> return several files: Space (or Ctrl+click) marks files, Ctrl+A marks them all.</summary>
    public bool AllowMultiple { get; init; }

    /// <summary>The file name to pre-fill, typically for <see cref="FileDialog.ShowSaveAsync"/>.</summary>
    public string? DefaultFileName { get; init; }
}

/// <summary>Modal dialogs for choosing files and folders: a path field, a <see cref="DirectoryTree"/> of folders, the listing of the current folder with size and modified time, a file name field, a filter list and OK and Cancel
/// buttons. Each method returns null when the dialog is cancelled (Escape, Cancel, cancelling the token, or the application ending).</summary>
public static class FileDialog
{
    /// <summary>Asks for one existing file, or several when <see cref="FileDialogOptions.AllowMultiple"/> is set. The chosen files are those marked, or the highlighted one when none is marked, or the one named in the file name field; a name that does not exist is reported under the field.</summary>
    /// <param name="app">The running application.</param>
    /// <param name="options">What to show.</param>
    /// <param name="cancellationToken">Closes the dialog and returns null when cancelled.</param>
    /// <returns>The full paths chosen, or null when cancelled.</returns>
    public static async ValueTask<IReadOnlyList<string>?> ShowOpenAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default) =>
        await ShowCoreAsync(app, FileDialogMode.Open, options, cancellationToken).ConfigureAwait(false);

    /// <summary>Asks for the path of a file to write. The name is typed in the file name field (or taken from a file highlighted in the list); choosing a file that already exists first asks, with a <see cref="MessageBox"/>, whether to replace it.</summary>
    /// <param name="app">The running application.</param>
    /// <param name="options">What to show.</param>
    /// <param name="cancellationToken">Closes the dialog and returns null when cancelled.</param>
    /// <returns>The full path chosen, or null when cancelled.</returns>
    public static async ValueTask<string?> ShowSaveAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default) =>
        (await ShowCoreAsync(app, FileDialogMode.Save, options, cancellationToken).ConfigureAwait(false))?[0];

    /// <summary>Asks for a folder: the one currently shown, or the one named in the folder field, which must exist.</summary>
    /// <param name="app">The running application.</param>
    /// <param name="options">What to show.</param>
    /// <param name="cancellationToken">Closes the dialog and returns null when cancelled.</param>
    /// <returns>The full path chosen, or null when cancelled.</returns>
    public static async ValueTask<string?> ShowFolderAsync(Application app, FileDialogOptions options, CancellationToken cancellationToken = default) =>
        (await ShowCoreAsync(app, FileDialogMode.Folder, options, cancellationToken).ConfigureAwait(false))?[0];

    private static async ValueTask<IReadOnlyList<string>?> ShowCoreAsync(Application app, FileDialogMode mode, FileDialogOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        if (cancellationToken.IsCancellationRequested) return null;
        var answer = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        OverlayHandle? handle = null;
        await app.Dispatcher.InvokeAsync(() =>
        {
            var view = new FileDialogView(mode, options, result => { answer.TrySetResult(result); handle?.Close(); });
            handle = app.ShowOverlay(view, OverlayPlacement.Centered(), new OverlayOptions { Modal = true, CloseOnOutsideClick = false });
            view.FocusInitial();
            _ = handle.Closed.ContinueWith(_ => answer.TrySetResult(null), TaskScheduler.Default);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        using var registration = cancellationToken.Register(() =>
        {
            answer.TrySetResult(null);
            _ = app.Dispatcher.PostAsync(() => handle?.Close());
        });
        return await answer.Task.ConfigureAwait(false);
    }
}

internal enum FileDialogMode { Open, Save, Folder }

/// <summary>One row of the file dialog's listing, with everything it draws read up front on the thread pool.</summary>
internal sealed record FileListRow(string Name, string Path, bool IsDirectory, bool IsParent, long Size, DateTime Modified);

/// <summary>The listing of one folder: name, size and modified time. Up, Down, PageUp, PageDown, Home and End move; Enter or a double click opens a folder or activates a file; with several-file selection, Space or Ctrl+click marks a file and Ctrl+A marks them all; Backspace goes up a level.</summary>
internal sealed class FileList : Control
{
    private IReadOnlyList<FileListRow> _rows = [];
    private readonly HashSet<string> _marked = new(StringComparer.Ordinal);
    private readonly bool _multiple;
    private string? _message;
    private int _active;
    private int _scroll;

    public FileList(bool multiple)
    {
        _multiple = multiple;
        Focusable = true;
        Accessibility = new AccessibilityInfo { Role = "list", AccessibleName = "Files" };
    }

    public event Action<FileListRow>? Activated;
    public event Action<FileListRow?>? ActiveChanged;
    public event Action? GoUp;

    public FileListRow? ActiveRow => _active >= 0 && _active < _rows.Count ? _rows[_active] : null;

    public IReadOnlyList<string> MarkedPaths => _rows.Where(row => _marked.Contains(row.Path)).Select(row => row.Path).ToArray();

    public IReadOnlyList<FileListRow> Rows => _rows;

    public void SetRows(IReadOnlyList<FileListRow> rows, string? message, string? select)
    {
        var previous = ActiveRow?.Path;
        _rows = rows;
        _message = message;
        _marked.IntersectWith(rows.Select(row => row.Path));
        _active = 0;
        _scroll = 0;
        var index = select is null ? -1 : rows.ToList().FindIndex(row => !row.IsParent && string.Equals(row.Name, select, StringComparison.Ordinal));
        if (index < 0 && select is null && previous is not null) index = rows.ToList().FindIndex(row => string.Equals(row.Path, previous, StringComparison.Ordinal));
        if (index >= 0) _active = index;
        else if (rows.Count > 1 && rows[0].IsParent) _active = 1;
        Invalidate();
    }

    public void ClearMarks() { _marked.Clear(); Invalidate(); }

    private void MoveTo(int index, bool force = false)
    {
        if (_rows.Count == 0) return;
        index = Math.Clamp(index, 0, _rows.Count - 1);
        if (index == _active && !force) return;
        _active = index;
        Invalidate();
        ActiveChanged?.Invoke(ActiveRow);
    }

    private void Toggle(int index)
    {
        if (!_multiple || index < 0 || index >= _rows.Count || _rows[index].IsDirectory) return;
        if (!_marked.Remove(_rows[index].Path)) _marked.Add(_rows[index].Path);
        Invalidate();
    }

    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var page = Math.Max(1, Bounds.Height - 2);
        if (e.Key == Key.Character && e.Modifiers.HasFlag(KeyModifiers.Control) && string.Equals(e.Text, "a", StringComparison.OrdinalIgnoreCase))
        {
            if (!_multiple) return false;
            foreach (var row in _rows) if (!row.IsDirectory) _marked.Add(row.Path);
            Invalidate();
            return true;
        }
        switch (e.Key)
        {
            case Key.Up: MoveTo(_active - 1); return true;
            case Key.Down: MoveTo(_active + 1); return true;
            case Key.PageUp: MoveTo(_active - page); return true;
            case Key.PageDown: MoveTo(_active + page); return true;
            case Key.Home: MoveTo(0); return true;
            case Key.End: MoveTo(_rows.Count - 1); return true;
            case Key.Backspace: GoUp?.Invoke(); return true;
            case Key.Enter:
                if (ActiveRow is { } row) Activated?.Invoke(row);
                return true;
            case Key.Space:
                Toggle(_active);
                return true;
            case Key.Character when IsActivationKey(e):
                Toggle(_active);
                return true;
            default:
                return false;
        }
    }

    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action == MouseAction.Wheel)
        {
            _scroll = Math.Clamp(_scroll - e.WheelDelta * 3, 0, Math.Max(0, _rows.Count - Math.Max(0, Bounds.Height - 1)));
            Invalidate();
            return true;
        }
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        Application.SetFocus(this);
        var index = e.Position.Y - Bounds.Y - 1 + _scroll;
        if (index < 0 || index >= _rows.Count) return true;
        if (e.Modifiers.HasFlag(KeyModifiers.Control) && _multiple) { MoveTo(index, force: true); Toggle(index); return true; }
        MoveTo(index, force: true);
        if (e.ClickCount == 2) Activated?.Invoke(_rows[index]);
        return true;
    }

    private (int Mark, int Name, int Size, int Modified) Columns()
    {
        var width = Bounds.Width;
        var mark = _multiple ? 2 : 0;
        var modified = width >= 46 ? 16 : 0;
        var size = width >= 30 ? 9 : 0;
        var name = Math.Max(1, width - mark - (size > 0 ? size + 1 : 0) - (modified > 0 ? modified + 1 : 0));
        return (mark, name, size, modified);
    }

    protected override void RenderCore(Frame frame)
    {
        var (mark, nameWidth, sizeWidth, modifiedWidth) = Columns();
        var header = new string(' ', mark) + FileDialogView.Fit("Name", nameWidth);
        if (sizeWidth > 0) header += " " + "Size".PadLeft(sizeWidth);
        if (modifiedWidth > 0) header += " " + FileDialogView.Fit("Modified", modifiedWidth);
        frame.Render(new Text(header, ThemeStyle(ThemeToken.Title)), new Rect(Bounds.X, Bounds.Y, Bounds.Width, 1));
        var rows = Math.Max(0, Bounds.Height - 1);
        if (_active < _scroll) _scroll = _active;
        else if (_active >= _scroll + rows) _scroll = _active - rows + 1;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _rows.Count - rows));
        var focused = IsFocusWithin;
        for (var y = 0; y < rows && _scroll + y < _rows.Count; y++)
        {
            var index = _scroll + y;
            var row = _rows[index];
            var text = _multiple ? (_marked.Contains(row.Path) ? "* " : "  ") : string.Empty;
            text += FileDialogView.Fit(row.IsDirectory && !row.IsParent ? row.Name + "/" : row.Name, nameWidth);
            if (sizeWidth > 0) text += " " + (row.IsDirectory ? string.Empty : FileDialogView.FormatSize(row.Size)).PadLeft(sizeWidth);
            if (modifiedWidth > 0) text += " " + (row.IsParent ? string.Empty : row.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            var style = index == _active ? ThemeStyle(focused ? ThemeToken.Selection : ThemeToken.SelectionInactive)
                : row.IsDirectory ? ThemeStyle(ThemeToken.Accent)
                : ThemeStyle(ThemeToken.Text);
            frame.Render(new Text(text.PadRight(Bounds.Width), style), new Rect(Bounds.X, Bounds.Y + 1 + y, Bounds.Width, 1));
        }
        var shown = Math.Max(0, Math.Min(rows, _rows.Count - _scroll));
        if (_message is not null && shown < rows)
            frame.Render(new Text(_message, ThemeStyle(ThemeToken.Disabled)), new Rect(Bounds.X + (_multiple ? 2 : 0), Bounds.Y + 1 + shown, Math.Max(0, Bounds.Width - (_multiple ? 2 : 0)), 1));
    }
}

/// <summary>The dialog behind <see cref="FileDialog"/>.</summary>
internal sealed class FileDialogView : Dialog
{
    private const int LabelWidth = 8;
    private readonly FileDialogMode _mode;
    private readonly FileDialogOptions _options;
    private readonly Action<IReadOnlyList<string>?> _complete;
    private readonly DialogInput _path;
    private readonly DialogInput _name;
    private readonly DirectoryTree _tree;
    private readonly FileList _list;
    private readonly ComboBox<FileFilter>? _filter;
    private readonly Button _ok;
    private readonly Button _cancel;
    private IReadOnlyList<FileListRow> _all = [];
    private string? _listMessage;
    private string _directory = string.Empty;
    private string _autoName = string.Empty;
    private string? _error;
    private bool _syncingTree;
    private bool _accepting;
    private bool _completed;
    private int _listingGeneration;

    public FileDialogView(FileDialogMode mode, FileDialogOptions options, Action<IReadOnlyList<string>?> complete)
    {
        _mode = mode;
        _options = options;
        _complete = complete;
        IsModal = true;
        var title = options.Title.Length > 0 ? options.Title : mode switch { FileDialogMode.Save => "Save as", FileDialogMode.Folder => "Choose folder", _ => "Open" };
        Title = new StyledText(title);
        Accessibility = new AccessibilityInfo { Role = "dialog", AccessibleName = title };
        var initial = ExistingDirectory(options.InitialDirectory ?? Environment.CurrentDirectory);

        _path = new DialogInput(NavigateToTypedPath) { Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = "Path" } };
        _tree = new DirectoryTree(Path.GetPathRoot(initial) ?? Path.DirectorySeparatorChar.ToString()) { DirectoriesOnly = true };
        _tree.Accessibility = new AccessibilityInfo { Role = "tree", AccessibleName = "Folders" };
        _list = new FileList(options.AllowMultiple && mode == FileDialogMode.Open);
        _name = new DialogInput(() => _ = AcceptAsync()) { Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = mode == FileDialogMode.Folder ? "Folder name" : "File name" } };
        if (mode != FileDialogMode.Folder)
        {
            var filters = options.Filters.Count > 0 ? options.Filters : [new FileFilter("All files", ["*"])];
            _filter = new ComboBox<FileFilter>
            {
                Items = filters,
                Format = filter => $"{filter.Name} ({string.Join(", ", filter.Patterns)})",
                AllowFreeText = false,
                Accessibility = new AccessibilityInfo { Role = "combobox", AccessibleName = "File type" },
            };
            _filter.SelectedItem = filters[0];
            _filter.SelectionChanged += _ => { ApplyFilter(); };
        }
        var okText = mode switch { FileDialogMode.Save => "Save", FileDialogMode.Folder => "Select", _ => "Open" };
        _ok = new Button(okText, new Command("filedialog.ok", _ => new ValueTask(AcceptAsync()), okText)) { Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = okText } };
        _cancel = new Button("Cancel", new Command("filedialog.cancel", _ => { Complete(null); return ValueTask.CompletedTask; }, "Cancel")) { Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = "Cancel" } };

        Add(_path);
        Add(_tree);
        Add(_list);
        Add(_name);
        if (_filter is not null) Add(_filter);
        Add(_ok);
        Add(_cancel);

        if (options.DefaultFileName is { Length: > 0 } defaultName) _name.Text = defaultName;
        _name.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_name.Text).Count;
        _tree.DirectoryChanged += OnTreeDirectoryChanged;
        _list.Activated += OnListActivated;
        _list.ActiveChanged += OnListActiveChanged;
        _list.GoUp += GoUp;
        NavigateTo(initial, syncTree: true, select: null);
    }

    public void FocusInitial() => Application.SetFocus(_mode switch { FileDialogMode.Open => _list, FileDialogMode.Save => _name, _ => _tree });

    private static string ExistingDirectory(string path)
    {
        string? current;
        try { current = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { current = Environment.CurrentDirectory; }
        while (current is not null && !Directory.Exists(current)) current = Path.GetDirectoryName(current);
        return current ?? Environment.CurrentDirectory;
    }

    private void Complete(IReadOnlyList<string>? result)
    {
        if (_completed) return;
        _completed = true;
        _listingGeneration++;
        _complete(result);
    }

    private void SetError(string? message)
    {
        _error = message;
        Invalidate();
    }

    private void OnTreeDirectoryChanged(string directory)
    {
        if (_syncingTree || string.Equals(directory, _directory, StringComparison.Ordinal)) return;
        NavigateTo(directory, syncTree: false, select: null);
    }

    private void OnListActiveChanged(FileListRow? row)
    {
        if (_mode == FileDialogMode.Folder || row is null || row.IsDirectory) return;
        _autoName = row.Name;
        _name.Text = row.Name;
        _name.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(row.Name).Count;
        _name.SelectionAnchor = null;
    }

    private void OnListActivated(FileListRow row)
    {
        if (row.IsDirectory) NavigateTo(row.Path, syncTree: true, select: row.IsParent ? Path.GetFileName(_directory) : null);
        else
        {
            OnListActiveChanged(row);
            if (_mode != FileDialogMode.Folder) _ = AcceptAsync();
        }
    }

    private void GoUp()
    {
        if (Directory.GetParent(_directory) is { } parent) NavigateTo(parent.FullName, syncTree: true, select: Path.GetFileName(_directory));
    }

    private string Resolve(string typed) => Path.IsPathRooted(typed) ? Path.GetFullPath(typed) : Path.GetFullPath(Path.Combine(_directory, typed));

    private void NavigateToTypedPath()
    {
        var typed = _path.Text.Trim();
        if (typed.Length == 0) { _path.Text = _directory; return; }
        string full;
        try { full = Resolve(typed); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { SetError($"Invalid path: {typed}"); return; }
        if (Directory.Exists(full)) { SetError(null); NavigateTo(full, syncTree: true, select: null); }
        else if (File.Exists(full)) { SetError(null); NavigateTo(Path.GetDirectoryName(full) ?? _directory, syncTree: true, select: Path.GetFileName(full)); }
        else SetError($"Folder not found: {typed}");
    }

    private void NavigateTo(string directory, bool syncTree, string? select)
    {
        _directory = Path.GetFullPath(directory);
        _path.Text = _directory;
        _path.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_directory).Count;
        _path.SelectionAnchor = null;
        _list.ClearMarks();
        if (_name.Text == _autoName) { _name.Text = string.Empty; _name.CursorPosition = 0; _autoName = string.Empty; }
        SetError(null);
        _ = LoadListingAsync(_directory, select);
        if (syncTree) _ = SyncTreeAsync(_directory);
        Invalidate();
    }

    private async Task SyncTreeAsync(string directory)
    {
        var root = Path.GetPathRoot(directory);
        if (root is not null && !string.Equals(root, _tree.RootPath, StringComparison.Ordinal)) _tree.RootPath = root;
        _syncingTree = true;
        try { await _tree.RevealAsync(directory); }
        finally { _syncingTree = false; }
    }

    private async Task LoadListingAsync(string directory, string? select)
    {
        var generation = ++_listingGeneration;
        var foldersOnly = _mode == FileDialogMode.Folder;
        var (rows, message) = await Task.Run(() => ReadDirectory(directory, foldersOnly)).ConfigureAwait(true);
        if (generation != _listingGeneration) return;
        _all = rows;
        _listMessage = message;
        ApplyFilter(select);
    }

    private static (IReadOnlyList<FileListRow> Rows, string? Message) ReadDirectory(string directory, bool foldersOnly)
    {
        var rows = new List<FileListRow>();
        if (Directory.GetParent(directory) is { } parent) rows.Add(new FileListRow("..", parent.FullName, IsDirectory: true, IsParent: true, 0, default));
        string? message = null;
        foreach (var item in DirectoryTree.Enumerate(new DirectoryInfo(directory), showHidden: false, directoriesOnly: foldersOnly, filter: null))
        {
            if (item.Info is not { } info) { message = item.Message; continue; }
            long size = 0;
            DateTime modified = default;
            try
            {
                if (info is FileInfo file) size = file.Length;
                modified = info.LastWriteTime;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            rows.Add(new FileListRow(info.Name, info.FullName, info is DirectoryInfo, IsParent: false, size, modified));
        }
        return (rows, message);
    }

    private void ApplyFilter(string? select = null)
    {
        var filter = _filter?.SelectedItem;
        var rows = filter is null ? _all : _all.Where(row => row.IsDirectory || filter.Matches(row.Name)).ToArray();
        var hasEntries = rows.Any(row => !row.IsParent);
        _list.SetRows(rows, _listMessage ?? (hasEntries ? null : "(empty)"), select);
    }

    private async Task AcceptAsync()
    {
        if (_accepting || _completed) return;
        _accepting = true;
        try { await AcceptCoreAsync(); }
        finally { _accepting = false; }
    }

    private async Task AcceptCoreAsync()
    {
        SetError(null);
        var typed = _name.Text.Trim();
        switch (_mode)
        {
            case FileDialogMode.Open:
                {
                    var edited = typed.Length > 0 && typed != _autoName;
                    if (edited)
                    {
                        if (!TryResolve(typed, out var path)) return;
                        if (File.Exists(path)) Complete([path]);
                        else if (Directory.Exists(path)) { _name.Text = string.Empty; _autoName = string.Empty; NavigateTo(path, syncTree: true, select: null); }
                        else SetError($"File not found: {typed}");
                        return;
                    }
                    var marked = _list.MarkedPaths;
                    if (marked.Count > 0) Complete(marked);
                    else if (_list.ActiveRow is { IsDirectory: false } row) Complete([row.Path]);
                    else SetError("Choose a file to open");
                    return;
                }
            case FileDialogMode.Save:
                {
                    if (typed.Length == 0) { SetError("Enter a file name"); return; }
                    if (!TryResolve(typed, out var path)) return;
                    if (Directory.Exists(path)) { _name.Text = string.Empty; _autoName = string.Empty; NavigateTo(path, syncTree: true, select: null); return; }
                    var parent = Path.GetDirectoryName(path);
                    if (parent is null || !Directory.Exists(parent)) { SetError($"Folder not found: {parent}"); return; }
                    if (File.Exists(path))
                    {
                        var answer = await MessageBox.ShowAsync(Application, "Replace file", $"\"{Path.GetFileName(path)}\" already exists.\n\nReplace it?", MessageBoxButtons.YesNo);
                        if (answer != MessageBoxResult.Yes || _completed) return;
                    }
                    Complete([path]);
                    return;
                }
            default:
                {
                    var target = _directory;
                    if (typed.Length > 0)
                    {
                        if (!TryResolve(typed, out target)) return;
                        if (!Directory.Exists(target)) { SetError($"Folder not found: {typed}"); return; }
                    }
                    Complete([target]);
                    return;
                }
        }
    }

    private bool TryResolve(string typed, out string path)
    {
        try { path = Resolve(typed); return true; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            path = string.Empty;
            SetError($"Invalid path: {typed}");
            return false;
        }
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var screenWidth = available.MaxWidth ?? 100;
        var screenHeight = available.MaxHeight ?? 30;
        return new DesiredSize(Math.Min(screenWidth, Math.Max(48, screenWidth * 8 / 10)), Math.Min(screenHeight, Math.Max(18, screenHeight * 8 / 10)));
    }

    protected override void ArrangeCore(Rect bounds)
    {
        var x = bounds.X + 2;
        var width = Math.Max(0, bounds.Width - 4);
        var inputX = x + LabelWidth;
        var inputWidth = Math.Max(1, width - LabelWidth);
        _path.Arrange(new Rect(inputX, bounds.Y + 1, inputWidth, 1));
        var listTop = bounds.Y + 3;
        var nameY = bounds.Bottom - 6;
        var listHeight = Math.Max(0, nameY - 1 - listTop);
        var treeWidth = Math.Clamp(width * 3 / 10, Math.Min(16, width / 2), Math.Max(1, width / 2));
        _tree.Arrange(new Rect(x, listTop, treeWidth, listHeight));
        _list.Arrange(new Rect(x + treeWidth + 2, listTop, Math.Max(0, width - treeWidth - 2), listHeight));
        _name.Arrange(new Rect(inputX, nameY, inputWidth, 1));
        _filter?.Arrange(new Rect(inputX, nameY + 1, Math.Min(inputWidth, 56), 1));
        var buttons = _ok.Text.Length + 4 + 2 + _cancel.Text.Length + 4;
        var buttonX = bounds.Right - 2 - buttons;
        _ok.Arrange(new Rect(buttonX, bounds.Bottom - 2, _ok.Text.Length + 4, 1));
        _cancel.Arrange(new Rect(buttonX + _ok.Text.Length + 4 + 2, bounds.Bottom - 2, _cancel.Text.Length + 4, 1));
    }

    protected override void RenderCore(Frame frame)
    {
        base.RenderCore(frame);
        var label = ThemeStyle(ThemeToken.TextMuted);
        frame.Render(new Text("Path:", label), new Rect(Bounds.X + 2, Bounds.Y + 1, LabelWidth, 1));
        frame.Render(new Text(_mode == FileDialogMode.Folder ? "Folder:" : "Name:", label), new Rect(Bounds.X + 2, Bounds.Bottom - 6, LabelWidth, 1));
        if (_filter is not null) frame.Render(new Text("Filter:", label), new Rect(Bounds.X + 2, Bounds.Bottom - 5, LabelWidth, 1));
        var treeRight = _tree.Bounds.Right;
        if (_list.Bounds.Height > 0) frame.Render(new Separator(Axis.Vertical, ThemeStyle(ThemeToken.Border)), new Rect(treeRight + 1, _list.Bounds.Y, 1, _list.Bounds.Height));
        if (_error is not null) frame.Render(new Text(_error, ThemeStyle(ThemeToken.Error)), new Rect(Bounds.X + 2 + LabelWidth, Bounds.Bottom - 4, Math.Max(0, Bounds.Width - 4 - LabelWidth), 1));
    }

    protected internal override bool OnPreviewKey(KeyEvent e)
    {
        if (_error is not null && e.Action == KeyAction.Press) SetError(null);
        return false;
    }

    internal static string Fit(string text, int width)
    {
        var clipped = DirectoryTree.Clip(text, width);
        return clipped + new string(' ', Math.Max(0, width - new TextLayout(clipped).DisplayWidth));
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    private sealed class DialogInput(Action onEnter) : TextInput
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Action == KeyAction.Press && e.Key == Key.Enter) { onEnter(); return true; }
            return base.OnKey(e);
        }
    }
}
