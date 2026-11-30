// SPDX-License-Identifier: MIT

using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.Gallery.Pages;

/// <summary>Themes gallery page: switches the whole application between Auto, the built-in themes and a theme
/// loaded from <c>themes/solarized-dark.json</c>, and shows how each semantic token resolves.</summary>
public sealed class ThemesPage : Component
{
    private static readonly string[] TokenNames =
    [
        "text", "textMuted", "accent", "border", "borderFocused", "title", "selection", "selectionInactive", "focus", "disabled",
        "link", "error", "warning", "success", "info", "overlay", "searchMatch", "searchMatchActive",
    ];

    protected override Control CreateContent()
    {
        var status = new RichLabel(new RoleText("Up/Down picks a theme; it applies to the whole Gallery.", Theme.Fg(Theme.Muted)));
        DotTui.Styling.Theme? json = null;
        var path = Path.Combine(AppContext.BaseDirectory, "themes", "solarized-dark.json");
        try { json = DotTui.Styling.Theme.LoadJsonFile(path); }
        catch (Exception e) when (e is IOException or ThemeFormatException)
        {
            status.Text = new RoleText($"Could not load {path}: {e.Message}", Theme.Fg(Theme.Danger));
        }

        (string Name, DotTui.Styling.Theme? Theme)[] choices =
        [
            ("Auto (follow the terminal)", null),
            ("Dark", DotTui.Styling.Theme.Dark),
            ("Light", DotTui.Styling.Theme.Light),
            ("High contrast", DotTui.Styling.Theme.HighContrast),
            ("Solarized dark (JSON file)", json),
        ];
        var picker = new ThemePicker(choices) { SelectedIndex = 0 };

        var form = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        form.Add(new Field { Label = "Name", Input = new TextInput { Text = "Ada" } });
        var bad = new Field
        {
            Label = "Email",
            Input = new TextInput { Text = "not-an-address" },
            Validator = _ => new ValidationMessage("email", "That is not an email address", ValidationSeverity.Error),
        };
        bad.Validate();
        form.Add(bad);
        form.Add(new Button("A button"));

        var left = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        left.Add(new Card("Theme", picker));
        left.Add(new Card("Sample controls", form));
        left.Add(status);

        var right = new Card("Tokens", new TokenSwatches(TokenNames) { LayoutStyle = new LayoutStyle { Height = TokenNames.Length } });

        var row = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        row.Add(left);
        row.Add(right);
        return row;
    }
}

internal sealed class ThemePicker : RadioGroup<string>
{
    private readonly (string Name, DotTui.Styling.Theme? Theme)[] _choices;

    public ThemePicker((string Name, DotTui.Styling.Theme? Theme)[] choices)
    {
        _choices = choices;
        Items = choices.Select(c => c.Name).ToArray();
    }

    protected override bool OnKey(KeyEvent e)
    {
        var before = SelectedIndex;
        var handled = base.OnKey(e);
        if (handled && SelectedIndex != before && SelectedIndex >= 0) Application.SetTheme(_choices[SelectedIndex].Theme);
        return handled;
    }
}

/// <summary>One row per token, each drawn with the style the active theme resolves for it.</summary>
internal sealed class TokenSwatches(string[] names) : Control
{
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, names.Length);

    protected override void RenderCore(Frame frame)
    {
        for (var i = 0; i < names.Length && i < Bounds.Height; i++)
        {
            var style = ThemeStyle(new ThemeToken(names[i]));
            frame.Render(new Text($" {names[i],-20}", style), new Rect(Bounds.X, Bounds.Y + i, Math.Min(22, Bounds.Width), 1));
        }
    }
}
