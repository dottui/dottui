// SPDX-License-Identifier: MIT

using DotTui.Input;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:key-chords")]
public sealed class KeyChordParseTests
{
    private static KeyChord Char(string character, KeyModifiers modifiers = KeyModifiers.None) => new(Key.Character, modifiers, character);

    // ---- Grammar ---------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ParsesModifiersAndACharacterKey()
    {
        Assert.AreEqual(Char("p", KeyModifiers.Control | KeyModifiers.Shift), KeyChord.Parse("ctrl+shift+p"));
        Assert.AreEqual(Char("p"), KeyChord.Parse("p"));
        Assert.AreEqual(Char("1", KeyModifiers.Alt), KeyChord.Parse("alt+1"));
        Assert.AreEqual(Char("k", KeyModifiers.Super), KeyChord.Parse("super+k"));
    }

    [TestMethod]
    public void ParsesNamedKeys()
    {
        Assert.AreEqual(new KeyChord(Key.Enter, KeyModifiers.Alt), KeyChord.Parse("alt+enter"));
        Assert.AreEqual(new KeyChord(Key.F5, KeyModifiers.None), KeyChord.Parse("f5"));
        Assert.AreEqual(new KeyChord(Key.F24, KeyModifiers.None), KeyChord.Parse("f24"));
        Assert.AreEqual(new KeyChord(Key.PageUp, KeyModifiers.None), KeyChord.Parse("pageUp"));
        Assert.AreEqual(new KeyChord(Key.Space, KeyModifiers.Control), KeyChord.Parse("ctrl+space"));
        Assert.AreEqual(new KeyChord(Key.Tab, KeyModifiers.Shift), KeyChord.Parse("shift+tab"));
    }

    [TestMethod]
    [DataRow("esc", Key.Escape)]
    [DataRow("escape", Key.Escape)]
    [DataRow("return", Key.Enter)]
    [DataRow("enter", Key.Enter)]
    public void AcceptsTheAliasesPiAccepts(string id, Key expected) => Assert.AreEqual(new KeyChord(expected, KeyModifiers.None), KeyChord.Parse(id));

    [TestMethod]
    public void IgnoresCaseAndModifierOrder()
    {
        Assert.AreEqual(KeyChord.Parse("ctrl+shift+o"), KeyChord.Parse("shift+ctrl+o"));
        Assert.AreEqual(KeyChord.Parse("ctrl+alt+shift+super+x"), KeyChord.Parse("SUPER+Shift+ALT+Ctrl+X"));
        Assert.AreEqual(new KeyChord(Key.PageDown, KeyModifiers.None), KeyChord.Parse("PAGEDOWN"));
        Assert.AreEqual(Char("p", KeyModifiers.Control), KeyChord.Parse("ctrl+P"));
    }

    [TestMethod]
    public void ParsesEverySymbolKeyIncludingPlus()
    {
        foreach (var symbol in KeyNames.Symbols)
        {
            Assert.AreEqual(Char(symbol.ToString()), KeyChord.Parse(symbol.ToString()), $"'{symbol}'");
            Assert.AreEqual(Char(symbol.ToString(), KeyModifiers.Control), KeyChord.Parse($"ctrl+{symbol}"), $"ctrl+{symbol}");
        }
        Assert.AreEqual(Char("+", KeyModifiers.Control | KeyModifiers.Shift), KeyChord.Parse("ctrl+shift++"));
        Assert.AreEqual(Char("]", KeyModifiers.Control), KeyChord.Parse("ctrl+]"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("ctrl+")]
    [DataRow("+a")]
    [DataRow("++")]
    [DataRow("ctrl++a")]
    [DataRow("ctrl+shift")]
    [DataRow("ctrl+foo")]
    [DataRow("foo+a")]
    [DataRow("ctrl+ctrl+a")]
    [DataRow("ctrl+Ctrl+a")]
    [DataRow("ab")]
    [DataRow("f0")]
    [DataRow("f25")]
    [DataRow(" a")]
    [DataRow("ctrl+ ")]
    [DataRow("é")]
    [DataRow("clear")]
    public void RejectsMalformedIds(string id)
    {
        Assert.IsFalse(KeyChord.TryParse(id, out var chord, out var error), id);
        Assert.AreEqual(default, chord);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error));
        Assert.ThrowsExactly<FormatException>(() => KeyChord.Parse(id));
    }

    [TestMethod]
    public void NullIdIsAnArgumentErrorForParseAndAFailureForTryParse()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => KeyChord.Parse(null!));
        Assert.IsFalse(KeyChord.TryParse(null, out _, out var error));
        Assert.IsNotNull(error);
    }

    [TestMethod]
    public void TryParseReportsNoErrorOnSuccess()
    {
        Assert.IsTrue(KeyChord.TryParse("alt+enter", out var chord, out var error));
        Assert.IsNull(error);
        Assert.AreEqual(new KeyChord(Key.Enter, KeyModifiers.Alt), chord);
    }

    // ---- Canonical form --------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > parseKey > Kitty protocol with alternate keys > should match super-modified Kitty bindings (the id half: the ids parseKey returns)
    // differs from pi: pi's parseKey names ctrl+shift+super+k "shift+ctrl+super+k"; the canonical order here is ctrl+alt+shift+super.
    [TestMethod]
    [DataRow("shift+ctrl+super+k", "ctrl+shift+super+k")]
    [DataRow("super+k", "super+k")]
    [DataRow("super+enter", "super+enter")]
    [DataRow("ctrl+super+k", "ctrl+super+k")]
    [DataRow("shift+ctrl+e", "ctrl+shift+e")]
    [DataRow("alt+ctrl+x", "ctrl+alt+x")]
    [DataRow("super+alt+shift+ctrl+x", "ctrl+alt+shift+super+x")]
    [DataRow("ESC", "escape")]
    [DataRow("Return", "enter")]
    [DataRow("PageUp", "pageUp")]
    [DataRow("F12", "f12")]
    public void ToStringIsTheCanonicalId(string id, string canonical) => Assert.AreEqual(canonical, KeyChord.Parse(id).ToString());

    // pi: packages/tui/test/keys.test.ts > parseKey > Legacy key parsing > should parse special keys / should parse legacy function and modifier sequences (the ids parseKey returns)
    [TestMethod]
    [DataRow("ctrl+c")]
    [DataRow("ctrl+d")]
    [DataRow("escape")]
    [DataRow("tab")]
    [DataRow("enter")]
    [DataRow("ctrl+space")]
    [DataRow("space")]
    [DataRow("1")]
    [DataRow("up")]
    [DataRow("home")]
    [DataRow("end")]
    [DataRow("f1")]
    [DataRow("f12")]
    [DataRow("ctrl+insert")]
    [DataRow("alt+up")]
    [DataRow("pageUp")]
    [DataRow("pageDown")]
    [DataRow("ctrl+\\")]
    [DataRow("ctrl+]")]
    [DataRow("ctrl+-")]
    [DataRow("ctrl+alt+[")]
    [DataRow("ctrl+alt+\\")]
    [DataRow("ctrl+alt+]")]
    [DataRow("ctrl+alt+-")]
    [DataRow("alt+,")]
    [DataRow("alt+.")]
    [DataRow("ctrl+backspace")]
    [DataRow("alt+backspace")]
    [DataRow("shift+enter")]
    [DataRow("alt+left")]
    [DataRow("alt+right")]
    [DataRow("ctrl+pageUp")]
    [DataRow("shift+home")]
    [DataRow("ctrl++")]
    [DataRow("+")]
    public void CanonicalIdsRoundTrip(string id)
    {
        var chord = KeyChord.Parse(id);
        Assert.AreEqual(id, chord.ToString());
        Assert.AreEqual(chord, KeyChord.Parse(chord.ToString()));
    }

    [TestMethod]
    public void EveryKeyTheTableNamesRoundTrips()
    {
        foreach (var key in Enum.GetValues<Key>())
        {
            if (key is Key.Unknown or Key.Character) continue;
            var chord = new KeyChord(key, KeyModifiers.Control | KeyModifiers.Shift);
            Assert.AreEqual(chord, KeyChord.Parse(chord.ToString()), key.ToString());
        }
    }

    [TestMethod]
    public void LockModifiersNeverAppearInTheId() =>
        Assert.AreEqual("ctrl+p", Char("p", KeyModifiers.Control | KeyModifiers.CapsLock | KeyModifiers.NumLock).ToString());

    [TestMethod]
    public void HyperAndMetaRoundTripAfterTheFourPiModifiers()
    {
        var chord = KeyChord.Parse("meta+hyper+ctrl+x");
        Assert.AreEqual("ctrl+hyper+meta+x", chord.ToString());
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Hyper | KeyModifiers.Meta, chord.Modifiers);
    }

    // ---- Display ---------------------------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("ctrl+shift+p", "Ctrl+Shift+P")]
    [DataRow("shift+ctrl+o", "Ctrl+Shift+O")]
    [DataRow("ctrl+alt+shift+super+x", "Ctrl+Alt+Shift+Super+X")]
    [DataRow("alt+enter", "Alt+Enter")]
    [DataRow("escape", "Esc")]
    [DataRow("ctrl+]", "Ctrl+]")]
    [DataRow("ctrl+1", "Ctrl+1")]
    [DataRow("f5", "F5")]
    [DataRow("ctrl+pageUp", "Ctrl+PageUp")]
    [DataRow("ctrl+space", "Ctrl+Space")]
    public void DisplaysWordsByDefault(string id, string expected) => Assert.AreEqual(expected, KeyChord.Parse(id).ToDisplayString());

    [TestMethod]
    [DataRow("ctrl+shift+p", "⌃⇧P")]
    [DataRow("alt+enter", "⌥↩")]
    [DataRow("super+k", "⌘K")]
    [DataRow("ctrl+alt+shift+super+x", "⌃⌥⇧⌘X")]
    [DataRow("escape", "⎋")]
    [DataRow("backspace", "⌫")]
    [DataRow("up", "↑")]
    [DataRow("f5", "F5")]
    [DataRow("space", "Space")]
    public void DisplaysMacGlyphsForTheSymbolsStyle(string id, string expected) =>
        Assert.AreEqual(expected, KeyChord.Parse(id).ToDisplayString(KeyDisplayStyle.Symbols));

    // ---- ToKeyEvent ------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ToKeyEventBuildsTheEventTheChordMatches()
    {
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.Control | KeyModifiers.Shift, Text: "p"), KeyChord.Parse("ctrl+shift+p").ToKeyEvent());
        Assert.AreEqual(new KeyEvent(Key.Enter, KeyModifiers.Alt), KeyChord.Parse("alt+enter").ToKeyEvent());
        foreach (var id in new[] { "ctrl+c", "space", "f5", "shift+tab", "alt+,", "ctrl+]", "pageDown", "1", "ctrl++" })
        {
            var chord = KeyChord.Parse(id);
            Assert.IsTrue(chord.Matches(chord.ToKeyEvent()), id);
        }
    }
}
