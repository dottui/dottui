// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>One row of a <see cref="DirectoryTree"/>: a file system entry, or a disabled message row standing in for children that could not be listed.</summary>
internal sealed record FileNodeItem(FileSystemInfo? Info, string? Message)
{
    public bool IsDisabled => Info is null;
    public bool IsDirectory => Info is DirectoryInfo;
    public bool IsSymbolicLink => Info is not null && (Info.Attributes & FileAttributes.ReparsePoint) != 0;
    public string Label => Info?.Name ?? Message ?? string.Empty;
}

/// <summary>A tree of the directories and files below <see cref="RootPath"/>, loaded lazily one directory at a time on the thread pool. Directories come first, then files, each sorted by name ignoring case.
/// Up and Down move (skipping rows that cannot be used), Right expands a directory or steps into it, Left collapses it or steps out to its parent, and Enter or a double click expands a directory or raises
/// <see cref="FileActivated"/> for a file. A directory that cannot be listed gets a single disabled child, <c>(access denied)</c> or <c>(unreadable)</c>. A symbolic link to a directory is shown as a directory
/// but is only expanded when the user, or <see cref="RevealAsync"/>, asks for it.</summary>
public sealed class DirectoryTree : Control
{
    private const string AccessDenied = "(access denied)";
    private const string Unreadable = "(unreadable)";

    private readonly DirectoryChildSource _source;
    private readonly Dictionary<TreeNode<FileNodeItem>, Task> _loading = [];
    private readonly Dictionary<TreeNode<FileNodeItem>, TreeNode<FileNodeItem>> _parents = [];
    private Tree<FileNodeItem> _tree;
    private TreeNode<FileNodeItem> _root;
    private TreeNode<FileNodeItem> _activeNode;
    private string? _lastDirectory;
    private string _rootPath;
    private bool _showHidden;
    private bool _directoriesOnly;
    private Func<FileSystemInfo, bool>? _filter;
    private int _scroll;
    private int _generation;
    private bool _revealed;

    /// <summary>Creates a tree rooted at the root of the current directory's file system (<c>/</c> on Unix).</summary>
    public DirectoryTree() : this(Path.GetPathRoot(Environment.CurrentDirectory) ?? Path.DirectorySeparatorChar.ToString()) { }

    /// <summary>Creates a tree rooted at <paramref name="rootPath"/>.</summary>
    /// <param name="rootPath">The directory to show as the root.</param>
    public DirectoryTree(string rootPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootPath);
        Focusable = true;
        _source = new DirectoryChildSource(this);
        _rootPath = rootPath;
        (_tree, _root) = BuildTree();
        _activeNode = _root;
        _lastDirectory = CurrentDirectory;
        UpdateAccessibility();
    }

    /// <summary>The directory shown as the root. Setting it discards what has been loaded and starts again, collapsed, with the new root active.</summary>
    public string RootPath
    {
        get => _rootPath;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            if (string.Equals(_rootPath, value, StringComparison.Ordinal)) return;
            _rootPath = value;
            Reload();
        }
    }

    /// <summary>Whether hidden entries (a name starting with <c>.</c>, or <see cref="FileAttributes.Hidden"/>) are listed. Changing it reloads the tree.</summary>
    public bool ShowHidden
    {
        get => _showHidden;
        set { if (_showHidden == value) return; _showHidden = value; Reload(); }
    }

    /// <summary>Lists directories only. Changing it reloads the tree.</summary>
    public bool DirectoriesOnly
    {
        get => _directoriesOnly;
        set { if (_directoriesOnly == value) return; _directoriesOnly = value; Reload(); }
    }

    /// <summary>Decides which entries are listed; it is called on a thread-pool thread for every entry (directories included, so return true for the directories that should stay navigable). Null lists everything. Changing it reloads the tree.</summary>
    public Func<FileSystemInfo, bool>? Filter
    {
        get => _filter;
        set { _filter = value; Reload(); }
    }

    /// <summary>Raised with the full path of a file when Enter is pressed on it or it is double clicked.</summary>
    public event Action<string>? FileActivated;

    /// <summary>Raised with the full path of the new current directory whenever <see cref="CurrentDirectory"/> changes.</summary>
    public event Action<string>? DirectoryChanged;

    /// <summary>The full path of the highlighted entry, or the root when nothing else is highlighted.</summary>
    public string ActivePath => PathOf(_activeNode.Value) ?? _rootPath;

    /// <summary>The directory the highlighted entry is, or lives in.</summary>
    public string CurrentDirectory => _activeNode.Value.Info switch
    {
        DirectoryInfo directory => directory.FullName,
        FileInfo file => file.DirectoryName ?? _rootPath,
        _ => _rootPath,
    };

    /// <summary>The index of the highlighted row among the rows currently visible (expanded) in the tree.</summary>
    public int ActiveIndex => ActiveRow(_tree.Flatten());

    /// <summary>True while at least one directory is being listed.</summary>
    public bool IsLoading
    {
        get { lock (_loading) return _loading.Count > 0; }
    }

    /// <summary>Expands the directories from the root down to <paramref name="path"/> (listing each on the thread pool) and highlights it. A symbolic link along the way is followed because it was asked for explicitly.</summary>
    /// <param name="path">The file or directory to reveal.</param>
    /// <param name="cancellationToken">Stops the reveal. Directories already expanded stay expanded, the highlight does not move, and a listing in progress carries on for the tree's own use.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <returns>True when <paramref name="path"/> was found and highlighted; false when it is outside <see cref="RootPath"/>, hidden or filtered out, or does not exist (the deepest directory that was found is then highlighted).</returns>
    public async Task<bool> RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        cancellationToken.ThrowIfCancellationRequested();
        var generation = _generation;
        var relative = Path.GetRelativePath(Path.GetFullPath(_rootPath), Path.GetFullPath(path));
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)) return false;
        var node = _root;
        var found = true;
        if (relative != ".")
        {
            foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!node.Value.IsDirectory) { found = false; break; }
                await LoadAsync(node).WaitAsync(cancellationToken); // the listing is shared with the tree, so only the wait is abandoned
                if (generation != _generation) return false;
                var next = FindChild(node, segment);
                if (next is null) { found = false; break; }
                node.IsExpanded = true;
                node = next;
            }
        }
        if (generation != _generation) return false;
        _revealed = true;
        SetActive(node);
        Invalidate();
        return found;
    }

    private static TreeNode<FileNodeItem>? FindChild(TreeNode<FileNodeItem> parent, string name)
    {
        TreeNode<FileNodeItem>? insensitive = null;
        foreach (var child in parent.Children ?? [])
        {
            if (child.Value.IsDisabled) continue;
            if (string.Equals(child.Value.Label, name, StringComparison.Ordinal)) return child;
            if (insensitive is null && string.Equals(child.Value.Label, name, StringComparison.OrdinalIgnoreCase)) insensitive = child;
        }
        return insensitive;
    }

    private (Tree<FileNodeItem>, TreeNode<FileNodeItem>) BuildTree()
    {
        var root = new TreeNode<FileNodeItem>(new FileNodeItem(new DirectoryInfo(_rootPath), null), _source) { IsExpanded = true };
        return (new Tree<FileNodeItem>([root]) { Format = item => item.Label }, root);
    }

    private void Reload()
    {
        _generation++;
        lock (_loading) _loading.Clear();
        _parents.Clear();
        (_tree, _root) = BuildTree();
        _activeNode = _root;
        _scroll = 0;
        _lastDirectory = CurrentDirectory;
        UpdateAccessibility();
        Invalidate();
        if (IsAttached) _ = LoadAsync(_root);
    }

    /// <inheritdoc/>
    protected override void OnMounted()
    {
        if (_root.Children is null) _ = LoadAsync(_root);
    }

    /// <inheritdoc/>
    protected override void OnUnmounted() => _generation++;

    private Task LoadAsync(TreeNode<FileNodeItem> node)
    {
        if (node.Children is not null || !node.Value.IsDirectory) return Task.CompletedTask;
        lock (_loading)
        {
            if (_loading.TryGetValue(node, out var existing)) return existing;
            var generation = _generation;
            var task = RunLoadAsync(node, generation);
            if (!task.IsCompleted) _loading[node] = task;
            return task;
        }
    }

    private async Task RunLoadAsync(TreeNode<FileNodeItem> node, int generation)
    {
        try { await node.EnsureChildrenLoadedAsync().ConfigureAwait(true); }
        finally
        {
            lock (_loading) _loading.Remove(node);
            if (generation == _generation)
            {
                if (node.Children is { } children) foreach (var child in children) _parents[child] = node;
                Invalidate();
            }
        }
    }

    private void UpdateAccessibility() =>
        Accessibility = new AccessibilityInfo { Role = "tree", AccessibleName = "Directory tree", Value = ActivePath };

    private static string? PathOf(FileNodeItem item) => item.Info?.FullName;

    private int ActiveRow(IReadOnlyList<(TreeNode<FileNodeItem> Node, int Depth)> rows)
    {
        for (var i = 0; i < rows.Count; i++) if (ReferenceEquals(rows[i].Node, _activeNode)) return i;
        return 0;
    }

    private void SetActive(TreeNode<FileNodeItem> node)
    {
        if (ReferenceEquals(node, _activeNode)) return;
        _activeNode = node;
        UpdateAccessibility();
        Invalidate();
        var directory = CurrentDirectory;
        if (!string.Equals(directory, _lastDirectory, StringComparison.Ordinal))
        {
            _lastDirectory = directory;
            DirectoryChanged?.Invoke(directory);
        }
    }

    private void Expand(TreeNode<FileNodeItem> node)
    {
        if (!node.Value.IsDirectory) return;
        node.IsExpanded = true;
        _ = LoadAsync(node);
        Invalidate();
    }

    private void Collapse(TreeNode<FileNodeItem> node)
    {
        node.IsExpanded = false;
        if (!_tree.Flatten().Any(row => ReferenceEquals(row.Node, _activeNode))) SetActive(node);
        Invalidate();
    }

    private void Activate(TreeNode<FileNodeItem> node)
    {
        if (node.Value.IsDisabled) return;
        if (node.Value.IsDirectory)
        {
            if (node.IsExpanded) Collapse(node); else Expand(node);
        }
        else if (PathOf(node.Value) is { } path) FileActivated?.Invoke(path);
    }

    private void MoveTo(IReadOnlyList<(TreeNode<FileNodeItem> Node, int Depth)> rows, int index, int direction)
    {
        index = Math.Clamp(index, 0, rows.Count - 1);
        while (index >= 0 && index < rows.Count && rows[index].Node.Value.IsDisabled) index += direction;
        if (index < 0 || index >= rows.Count) return;
        SetActive(rows[index].Node);
    }

    /// <inheritdoc/>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var rows = _tree.Flatten();
        var row = ActiveRow(rows);
        var page = Math.Max(1, Bounds.Height - 1);
        switch (e.Key)
        {
            case Key.Up: MoveTo(rows, row - 1, -1); return true;
            case Key.Down: MoveTo(rows, row + 1, 1); return true;
            case Key.PageUp: MoveTo(rows, row - page, -1); return true;
            case Key.PageDown: MoveTo(rows, row + page, 1); return true;
            case Key.Home: MoveTo(rows, 0, 1); return true;
            case Key.End: MoveTo(rows, rows.Count - 1, -1); return true;
            case Key.Right:
                if (_activeNode.Value.IsDirectory)
                {
                    if (!_activeNode.IsExpanded) Expand(_activeNode);
                    else if (row + 1 < rows.Count && rows[row + 1].Depth > rows[row].Depth) MoveTo(rows, row + 1, 1);
                }
                return true;
            case Key.Left:
                if (_activeNode.Value.IsDirectory && _activeNode.IsExpanded && !ReferenceEquals(_activeNode, _root)) Collapse(_activeNode);
                else if (_parents.TryGetValue(_activeNode, out var parent)) SetActive(parent);
                return true;
            case Key.Enter:
            case Key.Space:
                Activate(_activeNode);
                return true;
            case Key.Character when IsActivationKey(e):
                Activate(_activeNode);
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc/>
    protected internal override bool OnMouse(MouseEvent e)
    {
        var rows = _tree.Flatten();
        if (e.Action == MouseAction.Wheel)
        {
            _scroll = Math.Clamp(_scroll - e.WheelDelta * 3, 0, Math.Max(0, rows.Count - Bounds.Height));
            Invalidate();
            return true;
        }
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        Application.SetFocus(this);
        var index = e.Position.Y - Bounds.Y + _scroll;
        if (index < 0 || index >= rows.Count) return true;
        var (node, depth) = rows[index];
        if (node.Value.IsDisabled) return true;
        SetActive(node);
        var glyphStart = Bounds.X + depth * 2;
        if (node.Value.IsDirectory && e.Position.X >= glyphStart && e.Position.X < glyphStart + 2)
        {
            if (node.IsExpanded) Collapse(node); else Expand(node);
        }
        else if (e.ClickCount == 2) Activate(node);
        return true;
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        var rows = _tree.Flatten();
        var active = ActiveRow(rows);
        var height = Bounds.Height;
        if (_revealed)
        {
            _revealed = false;
            if (active < _scroll || active >= _scroll + height) _scroll = Math.Max(0, active - height / 3);
        }
        if (active < _scroll) _scroll = active;
        else if (active >= _scroll + height) _scroll = active - height + 1;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, rows.Count - height));
        var focused = IsFocusWithin;
        for (var y = 0; y < height && _scroll + y < rows.Count; y++)
        {
            var index = _scroll + y;
            var (node, depth) = rows[index];
            var item = node.Value;
            var glyph = item.IsDirectory ? (node.IsExpanded ? "\u25be " : "\u25b8 ") : "  ";
            var label = ReferenceEquals(node, _root) ? _rootPath : item.Label;
            var suffix = item.IsSymbolicLink && item.IsDirectory ? " \u2192" : node.IsExpanded && node.Children is null ? " \u2026" : string.Empty;
            var text = new string(' ', depth * 2) + glyph + label + suffix;
            var isActive = index == active;
            var style = isActive ? ThemeStyle(focused ? ThemeToken.Selection : ThemeToken.SelectionInactive)
                : item.IsDisabled ? ThemeStyle(ThemeToken.Disabled)
                : item.IsDirectory ? ThemeStyle(ThemeToken.Accent)
                : ThemeStyle(ThemeToken.Text);
            var shown = Clip(text, Bounds.Width);
            if (isActive) shown += new string(' ', Math.Max(0, Bounds.Width - new TextLayout(shown).DisplayWidth));
            frame.Render(new Text(shown, style), new Rect(Bounds.X, Bounds.Y + y, Bounds.Width, 1));
        }
    }

    internal static bool IsHidden(FileSystemInfo info) => info.Name.StartsWith('.') || (info.Attributes & FileAttributes.Hidden) != 0;

    /// <summary>Truncates <paramref name="text"/> to at most <paramref name="width"/> terminal columns, ending in an ellipsis when something was cut. Text widgets draw past their area, so anything placed in a narrow pane must be clipped first.</summary>
    internal static string Clip(string text, int width)
    {
        if (width <= 0) return string.Empty;
        if (new TextLayout(text).DisplayWidth <= width) return text;
        var builder = new System.Text.StringBuilder();
        var used = 0;
        foreach (var grapheme in DotTui.Unicode.GraphemeBreaker.Segment(text))
        {
            var graphemeWidth = new TextLayout(grapheme).DisplayWidth;
            if (used + graphemeWidth > width - 1) break;
            builder.Append(grapheme);
            used += graphemeWidth;
        }
        return builder.Append('\u2026').ToString();
    }

    /// <summary>Lists <paramref name="directory"/>: directories first, then files, each ordinal-ignore-case by name. An unreadable directory yields one disabled message row.</summary>
    internal static IReadOnlyList<FileNodeItem> Enumerate(DirectoryInfo directory, bool showHidden, bool directoriesOnly, Func<FileSystemInfo, bool>? filter)
    {
        var directories = new List<FileSystemInfo>();
        var files = new List<FileSystemInfo>();
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false, RecurseSubdirectories = false };
            foreach (var info in directory.EnumerateFileSystemInfos("*", options))
            {
                if (!showHidden && IsHidden(info)) continue;
                var isDirectory = info is DirectoryInfo;
                if (directoriesOnly && !isDirectory) continue;
                if (filter is not null && !filter(info)) continue;
                (isDirectory ? directories : files).Add(info);
            }
        }
        catch (UnauthorizedAccessException) { return [new FileNodeItem(null, AccessDenied)]; }
        catch (System.Security.SecurityException) { return [new FileNodeItem(null, AccessDenied)]; }
        catch (IOException) { return [new FileNodeItem(null, Unreadable)]; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return [new FileNodeItem(null, $"(error: {ex.Message})")]; }
        var comparer = Comparer<FileSystemInfo>.Create((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        directories.Sort(comparer);
        files.Sort(comparer);
        var result = new List<FileNodeItem>(directories.Count + files.Count);
        foreach (var info in directories) result.Add(new FileNodeItem(info, null));
        foreach (var info in files) result.Add(new FileNodeItem(info, null));
        return result;
    }

    private sealed class DirectoryChildSource(DirectoryTree owner) : IAsyncChildSource<FileNodeItem>
    {
        public ValueTask<IReadOnlyList<FileNodeItem>> LoadChildrenAsync(FileNodeItem item, CancellationToken cancellationToken = default)
        {
            if (item.Info is not DirectoryInfo directory) return ValueTask.FromResult<IReadOnlyList<FileNodeItem>>([]);
            var showHidden = owner._showHidden;
            var directoriesOnly = owner._directoriesOnly;
            var filter = owner._filter;
            return new ValueTask<IReadOnlyList<FileNodeItem>>(Task.Run(() => Enumerate(directory, showHidden, directoriesOnly, filter), cancellationToken));
        }
    }
}
