// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using DotTui.Input;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:key-chords")]
public sealed class KeyChordMatchTests
{
    private const string Esc = "\u001b";

    // Decodes wire bytes through the production parser, as a session would, and turns typed text into the Key.Character press the application dispatches for it.
    private static KeyEvent Decode(string bytes)
    {
        var events = new InputParser().Parse(Encoding.UTF8.GetBytes(bytes));
        Assert.HasCount(1, events, $"'{bytes.Replace(Esc, "ESC")}' must decode to exactly one event");
        return events[0] switch
        {
            KeyEvent key => key,
            TextInputEvent text => new KeyEvent(Key.Character, Text: text.Text),
            var other => throw new AssertFailedException($"Unexpected {other}"),
        };
    }

    private static bool Matches(string bytes, string id) => KeyChord.Parse(id).Matches(Decode(bytes));

    // ---- Kitty protocol with alternate keys (non-Latin layouts) ------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match Ctrl+c when pressing Ctrl+С (Cyrillic) with base layout key
    [TestMethod]
    public void ShouldMatchCtrlCWhenPressingCtrlCyrillicEsWithBaseLayoutKey() => Assert.IsTrue(Matches($"{Esc}[1089::99;5u", "ctrl+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match Ctrl+d when pressing Ctrl+В (Cyrillic) with base layout key
    [TestMethod]
    public void ShouldMatchCtrlDWhenPressingCtrlCyrillicVeWithBaseLayoutKey() => Assert.IsTrue(Matches($"{Esc}[1074::100;5u", "ctrl+d"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match Ctrl+z when pressing Ctrl+Я (Cyrillic) with base layout key
    [TestMethod]
    public void ShouldMatchCtrlZWhenPressingCtrlCyrillicYaWithBaseLayoutKey() => Assert.IsTrue(Matches($"{Esc}[1103::122;5u", "ctrl+z"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match Ctrl+Shift+p with base layout key
    [TestMethod]
    public void ShouldMatchCtrlShiftPWithBaseLayoutKey() => Assert.IsTrue(Matches($"{Esc}[1079::112;6u", "ctrl+shift+p"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should still match direct codepoint when no base layout key
    [TestMethod]
    public void ShouldStillMatchDirectCodepointWhenNoBaseLayoutKey() => Assert.IsTrue(Matches($"{Esc}[99;5u", "ctrl+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match super-modified Kitty bindings, including combined modifiers
    [TestMethod]
    public void ShouldMatchSuperModifiedKittyBindingsIncludingCombinedModifiers()
    {
        Assert.IsTrue(Matches($"{Esc}[107;9u", "super+k"));
        Assert.IsTrue(Matches($"{Esc}[13;9u", "super+enter"));
        Assert.IsTrue(Matches($"{Esc}[107;13u", "ctrl+super+k"));
        Assert.IsTrue(Matches($"{Esc}[107;14u", "ctrl+shift+super+k"));
        Assert.IsFalse(Matches($"{Esc}[107;13u", "super+k"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match digit bindings via Kitty CSI-u
    [TestMethod]
    public void ShouldMatchDigitBindingsViaKittyCsiU()
    {
        Assert.IsTrue(Matches($"{Esc}[49u", "1"));
        Assert.IsTrue(Matches($"{Esc}[49;5u", "ctrl+1"));
        Assert.IsFalse(Matches($"{Esc}[49;5u", "ctrl+2"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should normalize Kitty keypad functional keys to logical digits, symbols, and navigation
    [TestMethod]
    public void ShouldNormalizeKittyKeypadFunctionalKeysToLogicalDigitsSymbolsAndNavigation()
    {
        Assert.IsTrue(Matches($"{Esc}[57400u", "1"));
        Assert.IsTrue(Matches($"{Esc}[57410u", "/"));
        Assert.IsTrue(Matches($"{Esc}[57417u", "left"));
        Assert.IsTrue(Matches($"{Esc}[57426u", "delete"));
        Assert.IsTrue(Matches($"{Esc}[57399u", "0"));
        Assert.IsTrue(Matches($"{Esc}[57409u", "."));
        Assert.IsTrue(Matches($"{Esc}[57413u", "+"));
        Assert.IsTrue(Matches($"{Esc}[57416u", ","));
        Assert.IsTrue(Matches($"{Esc}[57414u", "enter"));
        Assert.IsTrue(Matches($"{Esc}[57418u", "right"));
        Assert.IsTrue(Matches($"{Esc}[57419u", "up"));
        Assert.IsTrue(Matches($"{Esc}[57420u", "down"));
        Assert.IsTrue(Matches($"{Esc}[57421u", "pageUp"));
        Assert.IsTrue(Matches($"{Esc}[57422u", "pageDown"));
        Assert.IsTrue(Matches($"{Esc}[57423u", "home"));
        Assert.IsTrue(Matches($"{Esc}[57424u", "end"));
        Assert.IsTrue(Matches($"{Esc}[57425u", "insert"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should handle shifted key in format
    [TestMethod]
    public void ShouldHandleShiftedKeyInFormat() => Assert.IsTrue(Matches($"{Esc}[99:67:99;2u", "shift+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should handle event type in format
    // differs from pi: pi matches the release of Ctrl+С; a KeyChord never matches a release, because bindings fire on presses and only controls that set WantsKeyRelease see releases.
    [TestMethod]
    public void ShouldHandleEventTypeInFormat()
    {
        Assert.IsFalse(Matches($"{Esc}[1089::99;5:3u", "ctrl+c"), "release");
        Assert.IsTrue(Matches($"{Esc}[1089::99;5:1u", "ctrl+c"), "press");
        Assert.IsTrue(Matches($"{Esc}[1089::99;5:2u", "ctrl+c"), "repeat");
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should handle full format with shifted key, base key, and event type
    [TestMethod]
    public void ShouldHandleFullFormatWithShiftedKeyBaseKeyAndEventType() => Assert.IsTrue(Matches($"{Esc}[1089:1057:99;6:2u", "ctrl+shift+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should prefer codepoint for Latin letters even when base layout differs
    [TestMethod]
    public void ShouldPreferCodepointForLatinLettersEvenWhenBaseLayoutDiffers()
    {
        Assert.IsTrue(Matches($"{Esc}[107::118;5u", "ctrl+k"));
        Assert.IsFalse(Matches($"{Esc}[107::118;5u", "ctrl+v"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should prefer codepoint for symbol keys even when base layout differs
    [TestMethod]
    public void ShouldPreferCodepointForSymbolKeysEvenWhenBaseLayoutDiffers()
    {
        Assert.IsTrue(Matches($"{Esc}[47::91;5u", "ctrl+/"));
        Assert.IsFalse(Matches($"{Esc}[47::91;5u", "ctrl+["));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should not match wrong key even with base layout
    [TestMethod]
    public void ShouldNotMatchWrongKeyEvenWithBaseLayout() => Assert.IsFalse(Matches($"{Esc}[1089::99;5u", "ctrl+d"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should not match wrong modifiers even with base layout
    [TestMethod]
    public void ShouldNotMatchWrongModifiersEvenWithBaseLayout() => Assert.IsFalse(Matches($"{Esc}[1089::99;5u", "ctrl+shift+c"));

    [TestMethod]
    public void DigitsAreAuthoritativeSoAnAzertyBaseKeyNeverRedirectsThem()
    {
        // AZERTY reports '&' with base key '1' for the top-row 1 key; the codepoint is what the user typed.
        Assert.IsTrue(Matches($"{Esc}[38::49;5u", "ctrl+&"));
        Assert.IsFalse(Matches($"{Esc}[38::49;5u", "ctrl+1"));
    }

    [TestMethod]
    public void ThePressedShiftedSymbolMatchesAsTheProducedCharacter()
    {
        // Shift+1 on a US layout: codepoint '1', shifted key '!', Shift held.
        Assert.IsTrue(Matches($"{Esc}[49:33;2u", "shift+1"));
        Assert.IsTrue(Matches($"{Esc}[49:33;2u", "!"));
        Assert.IsFalse(Matches($"{Esc}[49:33;2u", "1"));
        Assert.IsTrue(Matches($"{Esc}[49:33;6u", "ctrl+!"));
    }

    [TestMethod]
    public void LockModifiersAreIgnored()
    {
        Assert.IsTrue(Matches($"{Esc}[99;69u", "ctrl+c"), "ctrl + caps lock");
        Assert.IsTrue(Matches($"{Esc}[99;133u", "ctrl+c"), "ctrl + num lock");
        Assert.IsTrue(KeyChord.Parse("ctrl+c").Matches(new KeyEvent(Key.Character, KeyModifiers.Control | KeyModifiers.CapsLock, Text: "c")));
    }

    [TestMethod]
    public void ModifiersMustBeExactlyTheChords()
    {
        Assert.IsFalse(Matches($"{Esc}[99;7u", "ctrl+c"), "ctrl+alt is not ctrl");
        Assert.IsFalse(Matches($"{Esc}[99;5u", "c"));
        Assert.IsFalse(Matches($"{Esc}[99;17u", "c"), "hyper is not plain");
        Assert.IsFalse(Matches($"{Esc}[99;17u", "ctrl+c"));
        Assert.IsTrue(Matches($"{Esc}[13;2u", "shift+enter"));
        Assert.IsFalse(Matches($"{Esc}[13;2u", "enter"));
    }

    [TestMethod]
    public void ReleasesNeverMatchAndRepeatsDo()
    {
        var chord = KeyChord.Parse("enter");
        Assert.IsTrue(chord.Matches(new KeyEvent(Key.Enter)));
        Assert.IsTrue(chord.Matches(new KeyEvent(Key.Enter, Action: KeyAction.Repeat)));
        Assert.IsFalse(chord.Matches(new KeyEvent(Key.Enter, Action: KeyAction.Release)));
        Assert.IsFalse(KeyChord.Parse("ctrl+c").Matches(new KeyEvent(Key.Character, KeyModifiers.Control, KeyAction.Release, Text: "c")));
    }

    [TestMethod]
    public void ATypedCapitalIsShiftPlusTheLetter()
    {
        // pi: legacy shift+letter produces the upper-case letter.
        Assert.IsTrue(Matches("P", "shift+p"));
        Assert.IsFalse(Matches("P", "p"));
        Assert.IsTrue(Matches("p", "p"));
        Assert.IsFalse(Matches("p", "shift+p"));
        Assert.IsTrue(Matches("!", "!"));
        Assert.IsFalse(Matches("!", "shift+1"));
    }

    [TestMethod]
    public void AChordWithoutACharacterMatchesNoCharacterKey()
    {
        var chord = new KeyChord(Key.Character, KeyModifiers.Control);
        Assert.IsFalse(chord.Matches(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "c")));
    }

    [TestMethod]
    public void MatchesRejectsANullEvent() => Assert.ThrowsExactly<ArgumentNullException>(() => KeyChord.Parse("a").Matches(null!));

    // ---- modifyOtherKeys matching ------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Ctrl+c
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysCtrlC() => Assert.IsTrue(Matches($"{Esc}[27;5;99~", "ctrl+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Ctrl+d
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysCtrlD() => Assert.IsTrue(Matches($"{Esc}[27;5;100~", "ctrl+d"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Ctrl+z
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysCtrlZ() => Assert.IsTrue(Matches($"{Esc}[27;5;122~", "ctrl+z"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Enter variants
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysEnterVariants()
    {
        Assert.IsTrue(Matches($"{Esc}[27;5;13~", "ctrl+enter"));
        Assert.IsTrue(Matches($"{Esc}[27;2;13~", "shift+enter"));
        Assert.IsTrue(Matches($"{Esc}[27;3;13~", "alt+enter"));
        Assert.IsFalse(Matches($"{Esc}[27;2;13~", "enter"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Tab variants
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysTabVariants()
    {
        Assert.IsTrue(Matches($"{Esc}[27;2;9~", "shift+tab"));
        Assert.IsTrue(Matches($"{Esc}[27;5;9~", "ctrl+tab"));
        Assert.IsTrue(Matches($"{Esc}[27;3;9~", "alt+tab"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Backspace variants
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysBackspaceVariants()
    {
        Assert.IsTrue(Matches($"{Esc}[27;1;127~", "backspace"));
        Assert.IsTrue(Matches($"{Esc}[27;5;127~", "ctrl+backspace"));
        Assert.IsTrue(Matches($"{Esc}[27;3;127~", "alt+backspace"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Escape
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysEscape() => Assert.IsTrue(Matches($"{Esc}[27;1;27~", "escape"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Space variants
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysSpaceVariants()
    {
        Assert.IsTrue(Matches($"{Esc}[27;1;32~", "space"));
        Assert.IsTrue(Matches($"{Esc}[27;5;32~", "ctrl+space"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys symbol combos
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysSymbolCombos() => Assert.IsTrue(Matches($"{Esc}[27;5;47~", "ctrl+/"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys digit combos
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysDigitCombos()
    {
        Assert.IsTrue(Matches($"{Esc}[27;5;49~", "ctrl+1"));
        Assert.IsTrue(Matches($"{Esc}[27;2;49~", "shift+1"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys shifted uppercase letters
    [TestMethod]
    public void ShouldMatchXtermModifyOtherKeysShiftedUppercaseLetters()
    {
        Assert.IsTrue(Matches($"{Esc}[27;2;69~", "shift+e"));
        Assert.IsTrue(Matches($"{Esc}[27;6;69~", "ctrl+shift+e"));
        Assert.IsFalse(Matches($"{Esc}[27;2;69~", "e"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match Ctrl+Alt+letter via CSI-u when kitty inactive
    [TestMethod]
    public void ShouldMatchCtrlAltLetterViaCsiUWhenKittyInactive() => Assert.IsTrue(Matches($"{Esc}[104;7u", "ctrl+alt+h"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match Ctrl+Alt+letter via xterm modifyOtherKeys
    [TestMethod]
    public void ShouldMatchCtrlAltLetterViaXtermModifyOtherKeys() => Assert.IsTrue(Matches($"{Esc}[27;7;104~", "ctrl+alt+h"));

    // ---- Legacy key matching -----------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy Ctrl+c
    [TestMethod]
    public void ShouldMatchLegacyCtrlC() => Assert.IsTrue(Matches("\u0003", "ctrl+c"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy Ctrl+d
    [TestMethod]
    public void ShouldMatchLegacyCtrlD() => Assert.IsTrue(Matches("\u0004", "ctrl+d"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match escape key
    // differs from pi: a lone ESC byte reaches the parser only after EscapeTimeout, so the event is built directly instead of decoded.
    [TestMethod]
    public void ShouldMatchEscapeKey()
    {
        Assert.IsTrue(KeyChord.Parse("escape").Matches(new KeyEvent(Key.Escape)));
        Assert.IsTrue(KeyChord.Parse("esc").Matches(new KeyEvent(Key.Escape)));
        Assert.IsFalse(KeyChord.Parse("escape").Matches(new KeyEvent(Key.Escape, KeyModifiers.Shift)));
        Assert.IsTrue(Matches($"{Esc}[27u", "escape"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy linefeed as enter
    [TestMethod]
    public void ShouldMatchLegacyLinefeedAsEnter() => Assert.IsTrue(Matches("\n", "enter"));

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should treat linefeed as shift+enter when kitty active
    // differs from pi: dotTUI's parser reads LF as Enter whatever the negotiated protocol, so no legacy mapping turns it into Shift+Enter; a terminal that maps Shift+Enter to LF is configured per terminal.
    [TestMethod]
    public void ShouldTreatLinefeedAsShiftEnterWhenKittyActive()
    {
        Assert.IsTrue(Matches("\n", "enter"));
        Assert.IsFalse(Matches("\n", "shift+enter"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should parse ctrl+space
    [TestMethod]
    public void ShouldParseCtrlSpace()
    {
        Assert.IsTrue(Matches("\u0000", "ctrl+space"));
        Assert.IsFalse(Matches("\u0000", "space"));
        Assert.IsTrue(Matches(" ", "space"));
        Assert.IsFalse(Matches(" ", "ctrl+space"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy Ctrl+symbol
    [TestMethod]
    public void ShouldMatchLegacyCtrlSymbol()
    {
        Assert.IsTrue(Matches("\u001c", "ctrl+\\"));
        Assert.IsTrue(Matches("\u001d", "ctrl+]"));
        Assert.IsTrue(Matches("\u001f", "ctrl+_"));
        Assert.IsTrue(Matches("\u001f", "ctrl+-"));
        Assert.IsFalse(Matches("\u001d", "ctrl+\\"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy Ctrl+Alt+symbol
    [TestMethod]
    public void ShouldMatchLegacyCtrlAltSymbol()
    {
        Assert.IsTrue(Matches($"{Esc}{Esc}", "ctrl+alt+["));
        Assert.IsTrue(Matches($"{Esc}\u001c", "ctrl+alt+\\"));
        Assert.IsTrue(Matches($"{Esc}\u001d", "ctrl+alt+]"));
        Assert.IsTrue(Matches($"{Esc}\u001f", "ctrl+alt+_"));
        Assert.IsTrue(Matches($"{Esc}\u001f", "ctrl+alt+-"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should treat raw 0x08 as plain backspace outside Windows Terminal
    // differs from pi: the parser reads 0x08 as Backspace on every terminal, so it is never Ctrl+H.
    [TestMethod]
    public void ShouldTreatRaw0x08AsPlainBackspaceOutsideWindowsTerminal()
    {
        Assert.IsTrue(Matches("\u007f", "backspace"));
        Assert.IsFalse(Matches("\u007f", "ctrl+backspace"));
        Assert.IsTrue(Matches("\b", "backspace"));
        Assert.IsFalse(Matches("\b", "ctrl+backspace"));
        Assert.IsFalse(Matches("\b", "ctrl+h"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should treat raw 0x08 as ctrl+backspace in local Windows Terminal
    // differs from pi: dotTUI has no Windows Terminal heuristic; a terminal that wants Ctrl+Backspace to be distinguishable reports it through the Kitty protocol or modifyOtherKeys.
    [TestMethod]
    public void ShouldTreatRaw0x08AsCtrlBackspaceInLocalWindowsTerminal()
    {
        Assert.IsTrue(Matches("\b", "backspace"));
        Assert.IsFalse(Matches("\b", "ctrl+backspace"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should treat raw 0x08 as plain backspace in Windows Terminal over SSH
    [TestMethod]
    public void ShouldTreatRaw0x08AsPlainBackspaceInWindowsTerminalOverSsh()
    {
        Assert.IsTrue(Matches("\b", "backspace"));
        Assert.IsFalse(Matches("\b", "ctrl+backspace"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should parse legacy alt-prefixed sequences when kitty inactive
    [TestMethod]
    public void ShouldParseLegacyAltPrefixedSequencesWhenKittyInactive()
    {
        Assert.IsTrue(Matches($"{Esc} ", "alt+space"));
        Assert.IsTrue(Matches($"{Esc}\b", "alt+backspace"));
        Assert.IsTrue(Matches($"{Esc}\u007f", "alt+backspace"));
        Assert.IsTrue(Matches($"{Esc}\u0003", "ctrl+alt+c"));
        Assert.IsTrue(Matches($"{Esc}B", "alt+left"));
        Assert.IsTrue(Matches($"{Esc}F", "alt+right"));
        Assert.IsTrue(Matches($"{Esc}a", "alt+a"));
        Assert.IsTrue(Matches($"{Esc}1", "alt+1"));
        Assert.IsTrue(Matches($"{Esc},", "alt+,"));
        Assert.IsTrue(Matches($"{Esc}.", "alt+."));
        Assert.IsTrue(Matches($"{Esc}y", "alt+y"));
        Assert.IsTrue(Matches($"{Esc}z", "alt+z"));
        Assert.IsFalse(Matches($"{Esc}a", "alt+b"));
        Assert.IsFalse(Matches($"{Esc}a", "a"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should parse legacy alt-prefixed sequences when kitty inactive (the kitty-active half)
    // differs from pi: nothing in a KeyChord depends on whether the Kitty protocol is active, so the ESC-prefixed forms keep matching; a Kitty terminal never sends them.
    [TestMethod]
    public void ShouldParseLegacyAltPrefixedSequencesWhenKittyActive()
    {
        Assert.IsTrue(Matches($"{Esc} ", "alt+space"));
        Assert.IsTrue(Matches($"{Esc}\u0003", "ctrl+alt+c"));
        Assert.IsTrue(Matches($"{Esc}B", "alt+left"));
        Assert.IsTrue(Matches($"{Esc}a", "alt+a"));
        Assert.IsTrue(Matches($"{Esc}[97;3u", "alt+a"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match arrow keys
    [TestMethod]
    public void ShouldMatchArrowKeys()
    {
        Assert.IsTrue(Matches($"{Esc}[A", "up"));
        Assert.IsTrue(Matches($"{Esc}[B", "down"));
        Assert.IsTrue(Matches($"{Esc}[C", "right"));
        Assert.IsTrue(Matches($"{Esc}[D", "left"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match SS3 arrows and home/end
    [TestMethod]
    public void ShouldMatchSs3ArrowsAndHomeEnd()
    {
        Assert.IsTrue(Matches($"{Esc}OA", "up"));
        Assert.IsTrue(Matches($"{Esc}OB", "down"));
        Assert.IsTrue(Matches($"{Esc}OC", "right"));
        Assert.IsTrue(Matches($"{Esc}OD", "left"));
        Assert.IsTrue(Matches($"{Esc}OH", "home"));
        Assert.IsTrue(Matches($"{Esc}OF", "end"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match xterm Ctrl-modified viewport navigation
    [TestMethod]
    public void ShouldMatchXtermCtrlModifiedViewportNavigation()
    {
        Assert.IsTrue(Matches($"{Esc}[1;5H", "ctrl+home"));
        Assert.IsTrue(Matches($"{Esc}[1;5F", "ctrl+end"));
        Assert.IsTrue(Matches($"{Esc}[5;5~", "ctrl+pageUp"));
        Assert.IsTrue(Matches($"{Esc}[6;5~", "ctrl+pageDown"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match legacy function keys and clear
    // differs from pi: dotTUI has no Clear key, so "clear" is not a key id and ESC [ E is not a key.
    [TestMethod]
    public void ShouldMatchLegacyFunctionKeysAndClear()
    {
        Assert.IsTrue(Matches($"{Esc}OP", "f1"));
        Assert.IsTrue(Matches($"{Esc}[24~", "f12"));
        Assert.IsFalse(KeyChord.TryParse("clear", out _, out _));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match alt+arrows
    [TestMethod]
    public void ShouldMatchAltArrows()
    {
        Assert.IsTrue(Matches($"{Esc}p", "alt+up"));
        Assert.IsFalse(Matches($"{Esc}p", "up"));
        Assert.IsTrue(Matches($"{Esc}n", "alt+down"));
        Assert.IsTrue(Matches($"{Esc}b", "alt+left"));
        Assert.IsTrue(Matches($"{Esc}f", "alt+right"));
        Assert.IsTrue(Matches($"{Esc}[1;3D", "alt+left"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Legacy key matching > should match rxvt modifier sequences
    // differs from pi: the parser does not decode rxvt's CSI a/b/c/d, CSI n $ and CSI n ^ spellings (it rejects them), so nothing reaches a chord from them; the xterm spellings of the same keys match.
    [TestMethod]
    public void ShouldMatchRxvtModifierSequences()
    {
        Assert.IsInstanceOfType<InputRejectedEvent>(new InputParser().Parse(Encoding.ASCII.GetBytes($"{Esc}[a")).Single());
        Assert.IsTrue(Matches($"{Esc}[1;2A", "shift+up"));
        Assert.IsTrue(Matches($"{Esc}[1;5A", "ctrl+up"));
        Assert.IsTrue(Matches($"{Esc}[2;2~", "shift+insert"));
        Assert.IsTrue(Matches($"{Esc}[2;5~", "ctrl+insert"));
        Assert.IsTrue(Matches($"{Esc}[1;2H", "shift+home"));
    }

    // ---- decodePrintableKey ------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > decodePrintableKey > should decode printable xterm modifyOtherKeys sequences
    // differs from pi: pi's decoder returns undefined for non-printable input; here the event's Text carries the character and a control or Alt modifier tells the consumer not to insert it.
    [TestMethod]
    public void ShouldDecodePrintableXtermModifyOtherKeysSequences()
    {
        var upper = Decode($"{Esc}[27;2;69~");
        Assert.AreEqual("E", upper.Text);
        Assert.AreEqual(KeyModifiers.Shift, upper.Modifiers);
        Assert.AreEqual("Ä", Decode($"{Esc}[27;2;196~").Text);
        Assert.AreEqual(" ", Decode($"{Esc}[27;2;32~").Text);
        Assert.AreEqual(Key.Enter, Decode($"{Esc}[27;2;13~").Key);
        Assert.IsNull(Decode($"{Esc}[27;2;13~").Text);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Shift, Decode($"{Esc}[27;6;69~").Modifiers);
    }

    // ---- Keymap ------------------------------------------------------------------------------------------------------------------

    private static Command Cmd(List<string> fired, string id) => new(id, _ => { fired.Add(id); return ValueTask.CompletedTask; });

    [TestMethod]
    public void KeymapBindsAChordTheSameWayMatchesDoes()
    {
        var fired = new List<string>();
        var keymap = new Keymap();
        keymap.Bind(Cmd(fired, "copy"), KeyChord.Parse("ctrl+c"));

        Assert.IsTrue(keymap.TryHandle(Decode($"{Esc}[1089::99;5u")), "Ctrl+С on a Russian layout");
        Assert.IsTrue(keymap.TryHandle(Decode("\u0003")), "legacy ETX");
        Assert.IsFalse(keymap.TryHandle(Decode($"{Esc}[99;7u")), "ctrl+alt+c");
        CollectionAssert.AreEqual(new[] { "copy", "copy" }, fired);
    }

    [TestMethod]
    public void KeymapNeverFiresOnAReleaseOrAMatchingRepeat()
    {
        var fired = new List<string>();
        var keymap = new Keymap();
        keymap.Bind(Cmd(fired, "go"), KeyChord.Parse("f5"));

        Assert.IsFalse(keymap.TryHandle(new KeyEvent(Key.F5, Action: KeyAction.Release)));
        Assert.IsFalse(keymap.TryHandle(new KeyEvent(Key.F5, Action: KeyAction.Repeat)));
        Assert.IsEmpty(fired);
        Assert.IsTrue(keymap.TryHandle(new KeyEvent(Key.F5)));
        CollectionAssert.AreEqual(new[] { "go" }, fired);
    }

    [TestMethod]
    public void TheTupleOverloadConvertsToChordsAndSharesTheMatchingPath()
    {
        var fired = new List<string>();
        var keymap = new Keymap();
        keymap.Bind(Cmd(fired, "f5"), (Key.F5, KeyModifiers.None));
        keymap.Bind(Cmd(fired, "space"), (Key.Space, KeyModifiers.Control));

        Assert.IsTrue(keymap.TryHandle(new KeyEvent(Key.F5)));
        Assert.IsTrue(keymap.TryHandle(Decode("\u0000")), "Ctrl+Space arrives as a control byte, not Key.Space");
        Assert.IsFalse(keymap.TryHandle(new KeyEvent(Key.F5, KeyModifiers.Shift)));
        CollectionAssert.AreEqual(new[] { "f5", "space" }, fired);
    }

    [TestMethod]
    public void ATupleAndAChordForTheSameKeysAreOneBinding()
    {
        var fired = new List<string>();
        var keymap = new Keymap();
        keymap.Bind(Cmd(fired, "first"), (Key.F5, KeyModifiers.None));
        keymap.Bind(Cmd(fired, "second"), KeyChord.Parse("f5"));

        Assert.IsTrue(keymap.TryHandle(new KeyEvent(Key.F5)));
        CollectionAssert.AreEqual(new[] { "second" }, fired, "the later binding replaces the earlier");

        keymap.Unbind(KeyChord.Parse("f5"));
        Assert.IsFalse(keymap.TryHandle(new KeyEvent(Key.F5)));
        keymap.Bind(Cmd(fired, "third"), KeyChord.Parse("f5"));
        keymap.Unbind((Key.F5, KeyModifiers.None));
        Assert.IsFalse(keymap.TryHandle(new KeyEvent(Key.F5)));
    }

    [TestMethod]
    public void ATwoChordBindingNeedsBothPressesWithinTheTimeout()
    {
        var clock = new ManualTimeProvider();
        var fired = new List<string>();
        var keymap = new Keymap(clock);
        keymap.Bind(Cmd(fired, "chord"), KeyChord.Parse("ctrl+k"), KeyChord.Parse("ctrl+s"));
        keymap.Bind(Cmd(fired, "single"), KeyChord.Parse("ctrl+q"));

        Assert.IsFalse(keymap.TryHandle(Decode("\u000b")), "ctrl+k starts the chord");
        Assert.IsEmpty(fired);
        Assert.IsTrue(keymap.TryHandle(Decode("\u0013")), "ctrl+s completes it");
        CollectionAssert.AreEqual(new[] { "chord" }, fired);

        Assert.IsFalse(keymap.TryHandle(Decode("\u000b")));
        clock.Advance(keymap.ChordTimeout + TimeSpan.FromMilliseconds(1));
        Assert.IsFalse(keymap.TryHandle(Decode("\u0013")), "too late: ctrl+s alone is unbound");
        Assert.IsTrue(keymap.TryHandle(Decode("\u0011")), "a single chord still fires");
        CollectionAssert.AreEqual(new[] { "chord", "single" }, fired);
    }

    [TestMethod]
    public void AWrongSecondKeyCancelsThePendingChord()
    {
        var fired = new List<string>();
        var keymap = new Keymap();
        keymap.Bind(Cmd(fired, "chord"), KeyChord.Parse("ctrl+k"), KeyChord.Parse("ctrl+s"));

        Assert.IsFalse(keymap.TryHandle(Decode("\u000b")));
        Assert.IsFalse(keymap.TryHandle(Decode("\u0001")));
        Assert.IsFalse(keymap.TryHandle(Decode("\u0013")), "the pending prefix is gone");
        Assert.IsEmpty(fired);

        Assert.IsFalse(keymap.TryHandle(Decode("\u000b")));
        keymap.CancelPending();
        Assert.IsFalse(keymap.TryHandle(Decode("\u0013")));
        Assert.IsEmpty(fired);
    }

    [TestMethod]
    public void KeymapRejectsChordsItCannotMatch()
    {
        var keymap = new Keymap();
        var command = Cmd([], "x");

        Assert.ThrowsExactly<ArgumentException>(() => keymap.Bind(command, new KeyChord(Key.Character, KeyModifiers.Control)));
        Assert.ThrowsExactly<ArgumentException>(() => keymap.Bind(command, (Key.Character, KeyModifiers.Control)));
        Assert.ThrowsExactly<ArgumentException>(() => keymap.Bind(command, (Key.F1, KeyModifiers.None), (Key.F2, KeyModifiers.None), (Key.F3, KeyModifiers.None)));
        Assert.ThrowsExactly<ArgumentException>(() => keymap.Bind(command));
        Assert.ThrowsExactly<ArgumentNullException>(() => keymap.Bind(null!, KeyChord.Parse("f5")));
    }

    // ---- TestApplication.Press ----------------------------------------------------------------------------------------------------

    private sealed class KeyProbe : Control
    {
        public KeyProbe() { Focusable = true; }
        public List<KeyEvent> Seen { get; } = [];
        protected internal override bool OnKey(KeyEvent e) { Seen.Add(e); return true; }
    }

    [TestMethod]
    [DataRow("ctrl+q")]
    [DataRow("ctrl+shift+p")]
    [DataRow("shift+p")]
    [DataRow("alt+enter")]
    [DataRow("shift+tab")]
    [DataRow("f5")]
    [DataRow("ctrl+]")]
    [DataRow("alt+,")]
    [DataRow("ctrl++")]
    [DataRow("pageDown")]
    [DataRow("ctrl+home")]
    [DataRow("escape")]
    [DataRow("space")]
    [DataRow("p")]
    [DataRow("1")]
    [DataRow("!")]
    public async Task PressSendsTheKeyTheIdNamesThroughTheRealParser(string id)
    {
        var probe = new KeyProbe();
        await using var app = new TestApplication(new Column([probe]), new Size(10, 3));
        app.Application.SetFocus(probe);

        app.Press(id);
        await app.PumpUntilIdleAsync();

        var seen = Assert.ContainsSingle(probe.Seen);
        Assert.IsTrue(KeyChord.Parse(id).Matches(seen), $"{id} arrived as {seen}");
    }

    [TestMethod]
    public async Task PressFiresAKeymapBindingMadeFromTheSameId()
    {
        var fired = new List<string>();
        await using var app = new TestApplication(new Column([new KeyProbe { Id = "p" }]), new Size(10, 3));
        foreach (var id in new[] { "ctrl+s", "alt+enter", "f2" })
            app.Application.Keymap.Bind(Cmd(fired, id), KeyChord.Parse(id));

        app.Press("ctrl+s");
        app.Press("f2");
        app.Press("alt+enter");
        app.Press("ctrl+d");
        await app.PumpUntilIdleAsync();

        CollectionAssert.AreEqual(new[] { "ctrl+s", "f2", "alt+enter" }, fired);
    }

    [TestMethod]
    public async Task PressRejectsAnIdThatIsNotAKey()
    {
        await using var app = new TestApplication(new Column([]), new Size(10, 3));

        Assert.ThrowsExactly<FormatException>(() => app.Press("ctrl+nope"));
        Assert.ThrowsExactly<ArgumentNullException>(() => app.Press(null!));
    }
}
