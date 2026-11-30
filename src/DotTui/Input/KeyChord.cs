// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DotTui.Input;

/// <summary>How <see cref="KeyChord.ToDisplayString"/> spells a chord.</summary>
public enum KeyDisplayStyle
{
    /// <summary>Words joined by <c>+</c>: <c>Ctrl+Shift+P</c>.</summary>
    Words,
    /// <summary>macOS modifier and key glyphs without separators: <c>⌃⇧P</c>.</summary>
    Symbols,
}

/// <summary>One key press as a binding names it: a key and the modifiers held with it, written as a key id such as <c>ctrl+shift+p</c>, <c>alt+enter</c>, <c>ctrl+]</c>, <c>f5</c> or <c>pageUp</c>.
/// The grammar and the name table follow pi's <c>keys.ts</c>. <see cref="Parse"/> and <see cref="ToString"/> round-trip, and <see cref="Matches"/> tests a <see cref="KeyEvent"/> against the chord.</summary>
/// <param name="Key">The named key, or <see cref="Key.Character"/> for a letter, digit or symbol key, which <paramref name="Character"/> then names.</param>
/// <param name="Modifiers">The modifiers that must be held, exactly; Caps Lock and Num Lock never count.</param>
/// <param name="Character">For <see cref="Key.Character"/>: the key's character, lower-case for letters (<c>p</c>, <c>1</c>, <c>]</c>). Null for every named key.</param>
public readonly record struct KeyChord(Key Key, KeyModifiers Modifiers, string? Character = null)
{
    private const KeyModifiers LockModifiers = KeyModifiers.CapsLock | KeyModifiers.NumLock;

    // Canonical modifier order, shared by ToString and ToDisplayString: ctrl, alt, shift, super, then the two the key-id grammar only needs for completeness.
    private static readonly (KeyModifiers Flag, string Id, string Words, string Symbol)[] ModifierTable =
    [
        (KeyModifiers.Control, "ctrl", "Ctrl", "⌃"),
        (KeyModifiers.Alt, "alt", "Alt", "⌥"),
        (KeyModifiers.Shift, "shift", "Shift", "⇧"),
        (KeyModifiers.Super, "super", "Super", "⌘"),
        (KeyModifiers.Hyper, "hyper", "Hyper", "Hyper+"),
        (KeyModifiers.Meta, "meta", "Meta", "Meta+"),
    ];

    /// <summary>Parses a key id: modifiers (<c>ctrl</c>, <c>alt</c>, <c>shift</c>, <c>super</c>, <c>hyper</c>, <c>meta</c>, any order, each at most once) joined to a key by <c>+</c>. The key is a named key
    /// (<c>escape</c>/<c>esc</c>, <c>enter</c>/<c>return</c>, <c>tab</c>, <c>space</c>, <c>backspace</c>, <c>delete</c>, <c>insert</c>, <c>home</c>, <c>end</c>, <c>pageUp</c>, <c>pageDown</c>, <c>up</c>, <c>down</c>,
    /// <c>left</c>, <c>right</c>, <c>f1</c> to <c>f24</c>), a letter, a digit or one of the symbols <c>` - = [ ] \ ; ' , . / ! @ # $ % ^ &amp; * ( ) _ + | ~ { } : &lt; &gt; ?</c>. Names and modifiers are case-insensitive;
    /// a letter's <see cref="Character"/> is stored lower-case.</summary>
    /// <param name="id">The key id, for example <c>ctrl+shift+p</c> or <c>ctrl++</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="FormatException"><paramref name="id"/> is not a key id.</exception>
    public static KeyChord Parse(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return TryParse(id, out var chord, out var error) ? chord : throw new FormatException(error);
    }

    /// <summary>Parses a key id like <see cref="Parse"/> without throwing.</summary>
    /// <param name="id">The key id.</param>
    /// <param name="chord">The parsed chord, or the default value when parsing fails.</param>
    /// <param name="error">Null on success, otherwise why <paramref name="id"/> is not a key id.</param>
    public static bool TryParse([NotNullWhen(true)] string? id, out KeyChord chord, [NotNullWhen(false)] out string? error)
    {
        chord = default;
        if (string.IsNullOrEmpty(id)) { error = "A key id cannot be empty."; return false; }

        // The key is everything after the last '+', except that a '+' key is spelled "+" or "<modifiers>++".
        string keyPart, modifierPart;
        var hasSeparator = true;
        if (id == "+") { keyPart = "+"; modifierPart = ""; hasSeparator = false; }
        else if (id.EndsWith("++", StringComparison.Ordinal)) { keyPart = "+"; modifierPart = id[..^2]; }
        else
        {
            var split = id.LastIndexOf('+');
            if (split < 0) { keyPart = id; modifierPart = ""; hasSeparator = false; }
            else { keyPart = id[(split + 1)..]; modifierPart = id[..split]; }
        }
        if (keyPart.Length == 0) { error = $"The key id '{id}' has no key after its last '+'."; return false; }

        var modifiers = KeyModifiers.None;
        if (hasSeparator)
        {
            foreach (var token in modifierPart.Split('+'))
            {
                if (!TryGetModifier(token, out var flag)) { error = $"'{token}' in key id '{id}' is not a modifier (ctrl, alt, shift, super, hyper, meta)."; return false; }
                if ((modifiers & flag) != 0) { error = $"The key id '{id}' repeats the modifier '{token}'."; return false; }
                modifiers |= flag;
            }
        }

        if (keyPart.Length == 1)
        {
            var c = char.ToLowerInvariant(keyPart[0]);
            if (!KeyNames.IsCharacterKey(c)) { error = $"'{keyPart}' in key id '{id}' is not a key."; return false; }
            chord = new KeyChord(Key.Character, modifiers, c.ToString());
            error = null;
            return true;
        }
        if (!KeyNames.TryGetNamedKey(keyPart, out var key)) { error = $"'{keyPart}' in key id '{id}' is not a key name."; return false; }
        chord = new KeyChord(key, modifiers);
        error = null;
        return true;
    }

    private static bool TryGetModifier(string token, out KeyModifiers flag)
    {
        foreach (var entry in ModifierTable)
        {
            if (!token.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)) continue;
            flag = entry.Flag;
            return true;
        }
        flag = KeyModifiers.None;
        return false;
    }

    /// <summary>The canonical key id: modifiers in the order <c>ctrl+alt+shift+super</c> (then <c>hyper</c>, <c>meta</c>), then the key, so <c>Parse(chord.ToString())</c> returns an equal chord.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        var modifiers = Modifiers & ~LockModifiers;
        foreach (var entry in ModifierTable)
            if ((modifiers & entry.Flag) != 0) text.Append(entry.Id).Append('+');
        return text.Append(Key == Key.Character ? (Character ?? "").ToLowerInvariant() : KeyNames.Canonical(Key)).ToString();
    }

    /// <summary>The chord as a hint or menu shows it: <c>Ctrl+Shift+P</c> with <see cref="KeyDisplayStyle.Words"/>, <c>⌃⇧P</c> with <see cref="KeyDisplayStyle.Symbols"/>.</summary>
    /// <param name="style">The spelling to use.</param>
    public string ToDisplayString(KeyDisplayStyle style = KeyDisplayStyle.Words)
    {
        var symbols = style == KeyDisplayStyle.Symbols;
        var text = new StringBuilder();
        var modifiers = Modifiers & ~LockModifiers;
        foreach (var entry in ModifierTable)
        {
            if ((modifiers & entry.Flag) == 0) continue;
            if (symbols) text.Append(entry.Symbol);
            else text.Append(entry.Words).Append('+');
        }
        if (Key == Key.Character)
        {
            var character = Character ?? "";
            text.Append(character.Length == 1 && char.IsAsciiLetterLower(character[0]) ? character.ToUpperInvariant() : character);
        }
        else text.Append(KeyNames.Display(Key, style));
        return text.ToString();
    }

    /// <summary>Whether <paramref name="e"/> is this chord. Only presses and repeats match: a release never does. Caps Lock and Num Lock are ignored and every other modifier must be exactly those of the chord.
    /// A character key matches the event's text case-insensitively (a typed capital counts as Shift plus the letter, as in pi), then the character a Shift press produced through the Kitty alternate key
    /// (<c>Shift+1</c> is also <c>!</c>), then the Kitty base-layout key - but only when the text is not itself a Latin letter, digit or known symbol, so Ctrl+С on a Russian layout is <c>ctrl+c</c>
    /// while Ctrl+K on Dvorak is never <c>ctrl+v</c>. Legacy encodings pi accepts also match: Ctrl+Space, Ctrl+<c>\</c>, Ctrl+<c>]</c> and Ctrl+<c>_</c> (also <c>ctrl+-</c>) control bytes,
    /// Alt+Backspace, and the <c>ESC b</c>/<c>f</c>/<c>p</c>/<c>n</c> (and <c>ESC B</c>/<c>F</c>) spellings of Alt+Left, Right, Up and Down.</summary>
    /// <param name="e">The event to test.</param>
    public bool Matches(KeyEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Action == KeyAction.Release) return false;
        var modifiers = e.Modifiers & ~LockModifiers;
        switch (e.Key)
        {
            case Key.Character:
                return e.Text is { Length: > 0 } text && MatchesText(e, text, modifiers);
            case Key.Unknown:
                return modifiers == KeyModifiers.Control && e.Text is { Length: 1 } control && MatchesLegacyControl(control[0]);
            default:
                return MatchesNamed(e.Key, modifiers);
        }
    }

    private bool MatchesNamed(Key key, KeyModifiers modifiers)
    {
        var wanted = Modifiers & ~LockModifiers;
        if (wanted != modifiers) return false;
        if (Key == key) return true;
        // A Character chord on " " is the Space key.
        return key == Key.Space && Key == Key.Character && Character == " ";
    }

    // The legacy control bytes the parser reports as Key.Unknown + Control + (byte + 0x40): NUL is Ctrl+Space, FS GS RS US are Ctrl+\ ] ^ _.
    private bool MatchesLegacyControl(char text) => text switch
    {
        '@' => MatchesNamed(Key.Space, KeyModifiers.Control),
        '_' => MatchesCharacter("_", KeyModifiers.Control) || MatchesCharacter("-", KeyModifiers.Control),
        '\\' or ']' or '^' => MatchesCharacter(text.ToString(), KeyModifiers.Control),
        _ => false,
    };

    private bool MatchesText(KeyEvent e, string text, KeyModifiers modifiers)
    {
        if (text == " " && MatchesNamed(Key.Space, modifiers)) return true;
        if (text is "\u007f" or "\b" && MatchesNamed(Key.Backspace, modifiers)) return true;
        if (modifiers == KeyModifiers.Alt)
        {
            var arrow = text switch
            {
                "b" or "B" => Key.Left,
                "f" or "F" => Key.Right,
                "p" => Key.Up,
                "n" => Key.Down,
                _ => Key.Unknown,
            };
            if (arrow != Key.Unknown && MatchesNamed(arrow, modifiers)) return true;
        }
        // ESC followed by a control byte is Ctrl+Alt+key (ESC ESC is Ctrl+Alt+[; byte 0x1f is Ctrl+_ and, on a US keyboard, Ctrl+-).
        if (modifiers == KeyModifiers.Alt && text.Length == 1 && text[0] is >= '\u0001' and <= '\u001f')
        {
            var control = KeyModifiers.Control | KeyModifiers.Alt;
            switch (text[0])
            {
                case <= '\u001a': if (MatchesCharacter(((char)(text[0] + 0x60)).ToString(), control)) return true; break;
                case '\u001b': if (MatchesCharacter("[", control)) return true; break;
                case '\u001c': if (MatchesCharacter("\\", control)) return true; break;
                case '\u001d': if (MatchesCharacter("]", control)) return true; break;
                case '\u001f': if (MatchesCharacter("_", control) || MatchesCharacter("-", control)) return true; break;
            }
        }
        if (MatchesCharacter(text, modifiers)) return true;
        // Shift+1 on a US layout reports '1' with Shift and '!' as the shifted key: the produced character is a binding too.
        if ((modifiers & KeyModifiers.Shift) != 0 && ToText(e.KittyAlternateKey) is { } shifted
            && MatchesCharacter(shifted, modifiers & ~KeyModifiers.Shift)) return true;
        // The base-layout key stands in only for text that is not a known Latin key: a recognised key is authoritative wherever it sits on the keyboard.
        return e.KittyBaseKey is not null && !IsLatinKey(text) && ToText(e.KittyBaseKey) is { } baseKey && MatchesCharacter(baseKey, modifiers);
    }

    private bool MatchesCharacter(string text, KeyModifiers modifiers)
    {
        if (Key != Key.Character || Character is null) return false;
        if (!Character.AsSpan().Equals(text, StringComparison.OrdinalIgnoreCase)) return false;
        // A capital letter is a Shift press even when the terminal reports no Shift (a typed "P" is Shift+p).
        if (text.Length == 1 && char.IsUpper(text[0])) modifiers |= KeyModifiers.Shift;
        return (Modifiers & ~LockModifiers) == modifiers;
    }

    private static bool IsLatinKey(string text) => text.Length > 0 && KeyNames.IsCharacterKey(char.ToLowerInvariant(text[0]));

    private static string? ToText(int? codePoint) =>
        codePoint is { } value && Rune.IsValid(value) && !Rune.IsControl(new Rune(value)) ? char.ConvertFromUtf32(value) : null;

    /// <summary>The key event a press of this chord produces: the named key, or <see cref="Key.Character"/> carrying <see cref="Character"/> as its text. Feeding it to <see cref="Matches"/> on the same chord is true.</summary>
    public KeyEvent ToKeyEvent() => Key == Key.Character ? new KeyEvent(Key, Modifiers, Text: Character) : new KeyEvent(Key, Modifiers);
}
