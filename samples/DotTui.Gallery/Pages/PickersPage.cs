// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Pickers gallery page: <see cref="ComboBox{T}"/> with and without free text, each reporting its pick.</summary>
public sealed class PickersPage : Component
{
    private static readonly string[] Languages = ["C#", "F#", "Go", "Java", "JavaScript", "Kotlin", "Python", "Rust", "Swift", "TypeScript", "Visual Basic", "Zig"];

    protected override Control CreateContent()
    {
        var picked = new RichLabel(new RoleText("Nothing picked", Theme.Fg(Theme.Muted)));

        var free = new ComboBox<string> { Items = Languages };
        free.SelectionChanged += item => picked.Text = new RoleText(item is null ? $"Free text: {free.Text}" : $"Picked: {item}", Theme.Fg(Theme.Success));
        var strict = new ComboBox<string> { Items = Languages, AllowFreeText = false };
        strict.SelectionChanged += item => picked.Text = new RoleText($"Strict pick: {item}", Theme.Fg(Theme.Success));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Combo box (type to filter, Down opens, Enter picks)", free));
        column.Add(new Card("Combo box without free text (leaving the field restores the last pick)", strict));
        column.Add(new Card("Result", picked));
        return column;
    }
}
