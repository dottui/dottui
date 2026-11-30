// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Files gallery page: a <see cref="DirectoryTree"/> rooted at <c>/etc</c> (the current directory where that does not exist), whose unreadable folders show as <c>(access denied)</c>, and buttons that open
/// each <see cref="FileDialog"/> there and report what was chosen.</summary>
public sealed class FilesPage : Component
{
    protected override Control CreateContent()
    {
        var root = Directory.Exists("/etc") ? "/etc" : Environment.CurrentDirectory;
        var status = new RichLabel(new RoleText("Move with the arrows; Enter expands a folder or activates a file", Theme.Fg(Theme.Muted)));

        var tree = new DirectoryTree(root) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        tree.DirectoryChanged += path => status.Text = new RoleText($"Directory: {path}", Theme.Fg(Theme.Success));
        tree.FileActivated += path => status.Text = new RoleText($"Activated: {path}", Theme.Fg(Theme.Success));

        var hidden = new Button("Hidden: off");
        hidden.Command = new Command("files.hidden", _ =>
        {
            tree.ShowHidden = !tree.ShowHidden;
            hidden.Text = tree.ShowHidden ? "Hidden: on" : "Hidden: off";
            return ValueTask.CompletedTask;
        }, "Toggle hidden entries");

        var options = new FileDialogOptions
        {
            InitialDirectory = root,
            Filters = [new FileFilter("All files", ["*"]), new FileFilter("Text", ["*.txt", "*.md", "*.conf"]), new FileFilter("Images", ["*.png", "*.jpg", "*.gif"])],
        };

        void Report(string text) => status.Text = new RoleText(text, Theme.Fg(Theme.Success));
        Button Launch(string text, Func<CancellationToken, Task> show) => new(text, new Command($"files.{text}", async token => await show(token), text));

        var actions = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        actions.Add(hidden);
        actions.Add(Launch("Open file", async token =>
        {
            var files = await FileDialog.ShowOpenAsync(Application, options, token);
            Report(files is null ? "Open: cancelled" : $"Open: {files[0]}");
        }));
        actions.Add(Launch("Open several", async token =>
        {
            var files = await FileDialog.ShowOpenAsync(Application, options with { AllowMultiple = true, Title = "Open several files" }, token);
            Report(files is null ? "Open several: cancelled" : $"Open several: {files.Count} file(s): {string.Join(", ", files.Select(Path.GetFileName))}");
        }));
        actions.Add(Launch("Save as", async token =>
        {
            var path = await FileDialog.ShowSaveAsync(Application, options with { DefaultFileName = "untitled.txt" }, token);
            Report(path is null ? "Save: cancelled" : $"Save: {path}");
        }));
        actions.Add(Launch("Choose folder", async token =>
        {
            var path = await FileDialog.ShowFolderAsync(Application, options, token);
            Report(path is null ? "Folder: cancelled" : $"Folder: {path}");
        }));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card($"Directory tree: {root}", tree) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } });
        column.Add(new Card("Last event", status));
        column.Add(new Card("Actions", actions));
        return column;
    }
}
