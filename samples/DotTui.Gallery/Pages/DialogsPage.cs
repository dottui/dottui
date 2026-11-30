// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Dialogs gallery page: modal <see cref="MessageBox"/> dialogs with each button set, and the answer each returns.</summary>
public sealed class DialogsPage : Component
{
    protected override Control CreateContent()
    {
        var status = new RichLabel(new RoleText("No dialog shown yet", Theme.Fg(Theme.Muted)));

        Button Show(string text, string title, string message, MessageBoxButtons buttons) => new(text, new Command($"dialogs.{text}", async token =>
        {
            var result = await MessageBox.ShowAsync(Application, title, message, buttons, token);
            status.Text = new RoleText($"{title}: {result}", Theme.Fg(Theme.Success));
        }, text));

        var actions = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        actions.Add(Show("OK", "Heads up", "Everything is fine.\n\nEscape or Enter dismisses this box.", MessageBoxButtons.Ok));
        actions.Add(Show("OK / Cancel", "Overwrite", "A file with this name already exists. Overwrite it?", MessageBoxButtons.OkCancel));
        actions.Add(Show("Yes / No", "Quit", "Quit without saving? Escape answers No.", MessageBoxButtons.YesNo));
        actions.Add(Show("Yes / No / Cancel", "Unsaved changes", "Save your changes before closing? This message is deliberately long so that it wraps: the box never grows wider than sixty columns of text.", MessageBoxButtons.YesNoCancel));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Message boxes", actions));
        column.Add(new Card("Last answer", status));

        MenuItem Pick(string name) => new(name, new Command($"dialogs.menu.{name}", _ => { status.Text = new RoleText($"Menu: {name}", Theme.Fg(Theme.Success)); return ValueTask.CompletedTask; }, name));
        var target = new Label("Right-click here, or focus this line and press Shift+F10")
        {
            Focusable = true,
            ContextMenuItems = [Pick("Copy"), Pick("Paste"), new MenuItem("Read only"), new MenuItem("More", Children: [Pick("Select all"), Pick("Find")])],
        };
        column.Add(new Card("Context menu", target));
        return column;
    }
}
