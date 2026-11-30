// SPDX-License-Identifier: MIT

using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Clipboard gallery page: a real <see cref="IClipboard"/> round trip through <see cref="Application.Clipboard"/>.
/// Copy keeps a local copy and, on terminals that support OSC 52, also writes the host clipboard. Paste returns the
/// local copy; set <c>ApplicationOptions.AllowClipboardRead</c> to let it read the host clipboard instead.</summary>
public sealed class ClipboardPage : Component
{

    protected override Control CreateContent()
    {
        var sourceInput = new TextInput { Text = "Hello from DotTui!" };
        var pasted = new RichLabel(new RoleText("Nothing pasted yet", Theme.Fg(Theme.Muted)));
        var status = new RichLabel(new RoleText("Nothing copied yet", Theme.Fg(Theme.Muted)));

        var copyCommand = new Command("clipboard.copy", async token =>
        {
            var result = await Application.Clipboard.WriteTextAsync(sourceInput.Text, token);
            var style = result.Status == ClipboardStatus.Success
                ? Theme.Fg(Theme.Success)
                : Theme.Fg(Theme.Danger);
            status.Text = new RoleText($"Write: {result.Status}", style);
        }, "Copy");

        var pasteCommand = new Command("clipboard.paste", async token =>
        {
            var result = await Application.Clipboard.ReadTextAsync(token);
            var succeeded = result.Status == ClipboardStatus.Success;
            pasted.Text = new RoleText(
                succeeded ? $"Pasted: {result.Text}" : $"Paste failed: {result.Status}",
                Theme.Fg(succeeded ? Theme.Success : Theme.Danger));
        }, "Paste");

        var actions = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        actions.Add(new Button("Copy", copyCommand));
        actions.Add(new Button("Paste", pasteCommand));

        var source = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        source.Add(new InputWell(sourceInput));
        source.Add(actions);

        var resultContent = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        resultContent.Add(pasted);
        resultContent.Add(status);

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Source", source));
        column.Add(new Card("Pasted result", resultContent));
        return column;
    }
}
