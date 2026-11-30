// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Documents;

/// <summary>Resolves a lexer's token kinds to concrete styles from a <see cref="Theme"/>, once per lexer instance.</summary>
internal static class SyntaxStyles
{
    /// <summary>Resolves <paramref name="token"/> from <paramref name="theme"/> (<see cref="Theme.Dark"/> when null) and ORs <paramref name="extra"/> decorations on top.</summary>
    internal static Style Of(Theme? theme, ThemeToken token, TextDecorations extra = TextDecorations.None)
    {
        var style = (theme ?? Theme.Dark).Resolve(token);
        return extra == TextDecorations.None ? style : style with { Decorations = style.Decorations | extra };
    }
}
