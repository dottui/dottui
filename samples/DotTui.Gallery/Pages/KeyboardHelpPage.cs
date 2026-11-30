// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Accessible keyboard-help reference: the real key bindings the shell and the other Gallery
/// pages implement (kept in sync by hand with each page's OnKey wiring). The shell's ? dialog renders
/// <see cref="Shortcuts"/>; this component renders the same list as plain labels.</summary>
public sealed class KeyboardHelpPage : Component
{
    internal static readonly (string Key, string Description)[] Shortcuts =
    [
        ("Up / Down", "choose a page in the page list; move selection in lists, tables, trees and the palette"),
        ("Tab / Shift+Tab", "move focus between controls"),
        ("Escape", "close a dialog, otherwise return focus to the page list"),
        ("Enter / Space", "activate the focused button or checkbox"),
        ("Left / Right", "previous or next page from the page list; switch panes; adjust sliders; move the caret, menu, calendar or breadcrumb selection"),
        ("PageUp / PageDown", "move by one visible editor screen; jump a screen in the virtualised table"),
        ("Home / End", "jump to the first or last row or page"),
        ("+ / r", "increment or reset the immediate-mode counter"),
        ("Space", "pause or resume the animated pages; toggle switches and list items"),
        ("F / M", "cycle the image fit mode / the 3D mesh"),
        ("F2 / F3", "sort the inventory grid / move its selected cell"),
        ("Typing", "edit the focused text field or code editor; filter the command palette"),
        ("? / F1", "show or hide this list"),
        ("q / Ctrl+Q", "quit; the plain keys are ignored while a text field, editor or terminal has focus"),
    ];

    protected override Control CreateContent()
    {
        var column = new Column();
        column.Add(new Label("Keys"));
        foreach (var (key, description) in Shortcuts) column.Add(new Label($"  {key,-18}{description}"));
        return column;
    }
}
