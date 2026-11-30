// SPDX-License-Identifier: MIT

namespace DotTui.Input;

/// <summary>The key-id name table shared by <see cref="KeyChord"/> parsing and formatting: the named keys (plus the aliases <c>esc</c> and <c>return</c>), the
/// character keys (letters, digits and the symbol set pi's <c>keys.ts</c> accepts) and how each is displayed.</summary>
internal static class KeyNames
{
    /// <summary>Every symbol a key id may name as its key, as in pi's <c>SYMBOL_KEYS</c>.</summary>
    public const string Symbols = "`-=[]\\;',./!@#$%^&*()_+|~{}:<>?";

    private static readonly Dictionary<string, Key> ByName = BuildByName();

    private static Dictionary<string, Key> BuildByName()
    {
        var names = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase)
        {
            ["escape"] = Key.Escape,
            ["esc"] = Key.Escape,
            ["enter"] = Key.Enter,
            ["return"] = Key.Enter,
            ["tab"] = Key.Tab,
            ["space"] = Key.Space,
            ["backspace"] = Key.Backspace,
            ["delete"] = Key.Delete,
            ["insert"] = Key.Insert,
            ["home"] = Key.Home,
            ["end"] = Key.End,
            ["pageUp"] = Key.PageUp,
            ["pageDown"] = Key.PageDown,
            ["up"] = Key.Up,
            ["down"] = Key.Down,
            ["left"] = Key.Left,
            ["right"] = Key.Right,
        };
        for (var n = 1; n <= 24; n++) names[$"f{n}"] = Key.F1 + (n - 1);
        return names;
    }

    /// <summary>Resolves a named key (case-insensitively, aliases included); false for anything else, including single characters.</summary>
    public static bool TryGetNamedKey(string name, out Key key) => ByName.TryGetValue(name, out key);

    /// <summary>True for the characters a key id may use as its key: <c>a-z</c>, <c>0-9</c> and <see cref="Symbols"/>.</summary>
    public static bool IsCharacterKey(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9' || Symbols.Contains(c);

    /// <summary>The canonical key-id spelling of a named key.</summary>
    public static string Canonical(Key key) => key switch
    {
        Key.Escape => "escape",
        Key.Enter => "enter",
        Key.Tab => "tab",
        Key.Space => "space",
        Key.Backspace => "backspace",
        Key.Delete => "delete",
        Key.Insert => "insert",
        Key.Home => "home",
        Key.End => "end",
        Key.PageUp => "pageUp",
        Key.PageDown => "pageDown",
        Key.Up => "up",
        Key.Down => "down",
        Key.Left => "left",
        Key.Right => "right",
        >= Key.F1 and <= Key.F24 => $"f{key - Key.F1 + 1}",
        _ => key.ToString().ToLowerInvariant(),
    };

    /// <summary>How a named key reads in a hint or menu.</summary>
    public static string Display(Key key, KeyDisplayStyle style) => style == KeyDisplayStyle.Symbols
        ? key switch
        {
            Key.Escape => "⎋",
            Key.Enter => "↩",
            Key.Tab => "⇥",
            Key.Backspace => "⌫",
            Key.Delete => "⌦",
            Key.Home => "↖",
            Key.End => "↘",
            Key.PageUp => "⇞",
            Key.PageDown => "⇟",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Left => "←",
            Key.Right => "→",
            _ => DisplayWords(key),
        }
        : DisplayWords(key);

    private static string DisplayWords(Key key) => key switch
    {
        Key.Escape => "Esc",
        Key.Enter => "Enter",
        Key.Tab => "Tab",
        Key.Space => "Space",
        Key.Backspace => "Backspace",
        Key.Delete => "Delete",
        Key.Insert => "Insert",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        >= Key.F1 and <= Key.F24 => $"F{key - Key.F1 + 1}",
        _ => key.ToString(),
    };
}
