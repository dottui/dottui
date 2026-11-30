// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Command palette/modal gallery page: a real <see cref="CommandPalette"/> hosted inside a
/// modal <see cref="Dialog"/> that is actually attached/detached (not merely hidden) on open/close, so
/// <see cref="Dialog"/>'s modal focus-scope push/pop runs for real each time.</summary>
public sealed class CommandPaletteModalPage : Component
{
    protected override Control CreateContent()
    {
        var log = new RichLabel(new RoleText("Nothing run yet", Theme.Fg(Theme.Muted)));
        // Sized to the dialog (40x8, below) so it opens as a compact dialog rather than stretching across
        // the rest of the page; the Row is what makes a Width apply (a Column always gives full width).
        var overlay = new Overlay { LayoutStyle = new LayoutStyle { Width = 40 } };
        PaletteDialog? dialog = null;
        Button? openButton = null;

        // Modal focus contract: opening moves focus into the palette (so typing filters immediately and
        // the dialog's preview-pass Escape handler is on the key route); closing returns it to the button
        // that opened it.
        void Close()
        {
            if (dialog is null) return;
            overlay.Remove(dialog);
            dialog = null;
            Application.SetFocus(openButton);
            Invalidate();
        }

        var commands = new[]
        {
            new Command("gallery.hello", _ =>
            {
                log.Text = new RoleText(new[]
                {
                    new RoleRun("Ran: ", Theme.Fg(Theme.Success)),
                    new RoleRun("Say hello", Theme.Fg(Theme.Accent)),
                });
                Close();
                return ValueTask.CompletedTask;
            }, "Say hello"),
            new Command("gallery.time", _ =>
            {
                log.Text = new RoleText(new[]
                {
                    new RoleRun("Ran: ", Theme.Fg(Theme.Success)),
                    new RoleRun("Show current time", Theme.Fg(Theme.Accent)),
                    new RoleRun($" -> {DateTime.Now:T}", Theme.Plain),
                });
                Close();
                return ValueTask.CompletedTask;
            }, "Show current time"),
            new Command("gallery.close", _ =>
            {
                log.Text = new RoleText(new[]
                {
                    new RoleRun("Ran: ", Theme.Fg(Theme.Success)),
                    new RoleRun("Close palette", Theme.Fg(Theme.Accent)),
                });
                Close();
                return ValueTask.CompletedTask;
            }, "Close palette"),
        };

        var openCommand = new Command("gallery.open-palette", _ =>
        {
            if (dialog is not null) return ValueTask.CompletedTask;
            var palette = new CommandPalette
            {
                Commands = commands,
                Focusable = true,
                LayoutStyle = new LayoutStyle { Height = 6, Width = 38 },
            };
            dialog = new PaletteDialog(Close)
            {
                Title = new StyledText("Command palette"),
                IsModal = true,
                LayoutStyle = new LayoutStyle { Height = 8, Width = 40 },
            };
            dialog.Add(palette);
            overlay.Add(dialog);
            Application.SetFocus(palette);
            return ValueTask.CompletedTask;
        }, "Open command palette");

        var openContent = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        openContent.Add(openButton = new Button("Open command palette", openCommand));
        openContent.Add(new Caption("Type to filter, Up/Down to move, Enter to run, Escape to close."));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Open palette", openContent));
        column.Add(new Card("Last command", log));
        column.Add(new Row([overlay]) { LayoutStyle = new LayoutStyle { Height = 8 } });
        return column;
    }
}

/// <summary>A modal Dialog whose content is a CommandPalette; intercepts Escape in the preview pass
/// (before the palette's own OnKey, which does not handle Escape) to close.</summary>
internal sealed class PaletteDialog : Dialog
{
    private readonly Action _close;
    public PaletteDialog(Action close) => _close = close;

    protected override bool OnPreviewKey(KeyEvent e)
    {
        if (e.Action == KeyAction.Press && e.Key == Key.Escape) { _close(); return true; }
        return false;
    }

    protected override void ArrangeCore(Rect bounds)
    {
        var inner = bounds.Deflate(new Insets(1, 1, 1, 1));
        foreach (var child in Children) if (child.IsVisible) child.Arrange(inner);
    }
}
