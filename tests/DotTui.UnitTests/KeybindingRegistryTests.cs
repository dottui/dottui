// SPDX-License-Identifier: MIT

using DotTui.Input;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:keybinding-registry")]
public sealed class KeybindingRegistryTests
{
    private static KeybindingDefinition Def(string id, params string[] keys) => new(id, [.. keys.Select(KeyChord.Parse)]);

    // The subset of pi's TUI_KEYBINDINGS the ported tests read, with pi's default keys.
    private static KeybindingRegistry PiRegistry() => new(
    [
        Def("tui.editor.cursorUp", "up"),
        Def("tui.editor.cursorLeft", "left", "ctrl+b"),
        Def("tui.editor.historyPrevious"),
        Def("tui.editor.historyNext"),
        Def("tui.editor.cursorLineStart", "home", "ctrl+a"),
        Def("tui.editor.cursorLineEnd", "end", "ctrl+e"),
        Def("tui.editor.pageUp", "pageUp", "ctrl+pageUp"),
        Def("tui.editor.pageDown", "pageDown", "ctrl+pageDown"),
        Def("tui.input.newLine", "shift+enter", "ctrl+j"),
        Def("tui.input.submit", "enter"),
        Def("tui.select.up", "up"),
        Def("tui.select.confirm", "enter"),
        Def("tui.altScreen.pageUp", "pageUp"),
        Def("tui.altScreen.halfPageUp"),
        Def("tui.altScreen.previousPrompt", "ctrl+shift+up", "ctrl+up"),
        Def("tui.altScreen.search", "ctrl+shift+f"),
        Def("tui.altScreen.searchNext", "enter", "ctrl+g"),
        Def("tui.altScreen.searchPrevious", "shift+enter", "ctrl+shift+g"),
        Def("tui.altScreen.top", "ctrl+home"),
    ]);

    private static Dictionary<string, IReadOnlyList<KeyChord>> Overrides(params (string Id, string[] Keys)[] entries) =>
        entries.ToDictionary(e => e.Id, e => (IReadOnlyList<KeyChord>)[.. e.Keys.Select(KeyChord.Parse)]);

    private static string[] Ids(IEnumerable<KeyChord> chords) => [.. chords.Select(c => c.ToString())];

    private static KeyEvent Press(string id) => KeyChord.Parse(id).ToKeyEvent();

    // ---- Ported from pi ----------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > binds Ctrl+J as a default newline alias
    // differs from pi: pi matches the raw LF byte; dotTUI's parser reads LF as Enter (so it is the submit key), and Ctrl+J arrives as CSI u.
    [TestMethod]
    public void BindsCtrlJAsADefaultNewlineAlias()
    {
        var keybindings = PiRegistry();

        CollectionAssert.AreEqual(new[] { "shift+enter", "ctrl+j" }, Ids(keybindings.GetKeys("tui.input.newLine")));
        Assert.IsTrue(keybindings.Matches(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "j"), "tui.input.newLine"));
        Assert.IsFalse(keybindings.Matches(new KeyEvent(Key.Enter), "tui.input.newLine"));
        Assert.IsTrue(keybindings.Matches(new KeyEvent(Key.Enter), "tui.input.submit"));
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > binds modified and unmodified editor viewport navigation
    [TestMethod]
    public void BindsModifiedAndUnmodifiedEditorViewportNavigation()
    {
        var keybindings = PiRegistry();

        CollectionAssert.AreEqual(new[] { "home", "ctrl+a" }, Ids(keybindings.GetKeys("tui.editor.cursorLineStart")));
        CollectionAssert.AreEqual(new[] { "end", "ctrl+e" }, Ids(keybindings.GetKeys("tui.editor.cursorLineEnd")));
        CollectionAssert.AreEqual(new[] { "pageUp", "ctrl+pageUp" }, Ids(keybindings.GetKeys("tui.editor.pageUp")));
        CollectionAssert.AreEqual(new[] { "pageDown", "ctrl+pageDown" }, Ids(keybindings.GetKeys("tui.editor.pageDown")));
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > leaves dedicated prompt history navigation unbound by default
    [TestMethod]
    public void LeavesDedicatedPromptHistoryNavigationUnboundByDefault()
    {
        var keybindings = PiRegistry();

        Assert.IsEmpty(keybindings.GetKeys("tui.editor.historyPrevious"));
        Assert.IsEmpty(keybindings.GetKeys("tui.editor.historyNext"));
        Assert.IsFalse(keybindings.Matches(Press("up"), "tui.editor.historyPrevious"));
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > binds unmodified terminal viewport shortcuts to alternate-screen navigation
    [TestMethod]
    public void BindsUnmodifiedTerminalViewportShortcutsToAlternateScreenNavigation()
    {
        var keybindings = PiRegistry();

        CollectionAssert.AreEqual(new[] { "pageUp" }, Ids(keybindings.GetKeys("tui.altScreen.pageUp")));
        Assert.IsEmpty(keybindings.GetKeys("tui.altScreen.halfPageUp"));
        CollectionAssert.AreEqual(new[] { "ctrl+shift+up", "ctrl+up" }, Ids(keybindings.GetKeys("tui.altScreen.previousPrompt")));
        CollectionAssert.AreEqual(new[] { "ctrl+shift+f" }, Ids(keybindings.GetKeys("tui.altScreen.search")));
        CollectionAssert.AreEqual(new[] { "enter", "ctrl+g" }, Ids(keybindings.GetKeys("tui.altScreen.searchNext")));
        CollectionAssert.AreEqual(new[] { "shift+enter", "ctrl+shift+g" }, Ids(keybindings.GetKeys("tui.altScreen.searchPrevious")));
        CollectionAssert.AreEqual(new[] { "ctrl+home" }, Ids(keybindings.GetKeys("tui.altScreen.top")));
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > does not evict selector confirm when input submit is rebound
    [TestMethod]
    public void DoesNotEvictSelectorConfirmWhenInputSubmitIsRebound()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["enter", "ctrl+enter"])));

        CollectionAssert.AreEqual(new[] { "enter", "ctrl+enter" }, Ids(keybindings.GetKeys("tui.input.submit")));
        CollectionAssert.AreEqual(new[] { "enter" }, Ids(keybindings.GetKeys("tui.select.confirm")));
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > does not evict cursor bindings when another action reuses the same key
    [TestMethod]
    public void DoesNotEvictCursorBindingsWhenAnotherActionReusesTheSameKey()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.select.up", ["up", "ctrl+p"])));

        CollectionAssert.AreEqual(new[] { "up", "ctrl+p" }, Ids(keybindings.GetKeys("tui.select.up")));
        CollectionAssert.AreEqual(new[] { "up" }, Ids(keybindings.GetKeys("tui.editor.cursorUp")));
        Assert.IsEmpty(keybindings.Conflicts, "reusing a default is not a conflict");
    }

    // pi: packages/tui/test/keybindings.test.ts > KeybindingsManager > still reports direct user binding conflicts without evicting defaults
    [TestMethod]
    public void StillReportsDirectUserBindingConflictsWithoutEvictingDefaults()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x"]), ("tui.select.confirm", ["ctrl+x"])));

        var conflict = Assert.ContainsSingle(keybindings.Conflicts);
        Assert.AreEqual(KeyChord.Parse("ctrl+x"), conflict.Chord);
        CollectionAssert.AreEqual(new[] { "tui.input.submit", "tui.select.confirm" }, conflict.Ids.ToArray());
        CollectionAssert.AreEqual(new[] { "left", "ctrl+b" }, Ids(keybindings.GetKeys("tui.editor.cursorLeft")));
    }

    // ---- Overrides ---------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void AnOverrideReplacesEveryDefaultOfItsId()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.editor.cursorLeft", ["alt+h"])));

        CollectionAssert.AreEqual(new[] { "alt+h" }, Ids(keybindings.GetKeys("tui.editor.cursorLeft")));
        Assert.IsTrue(keybindings.Matches(Press("alt+h"), "tui.editor.cursorLeft"));
        Assert.IsFalse(keybindings.Matches(Press("left"), "tui.editor.cursorLeft"));
        Assert.IsFalse(keybindings.Matches(Press("ctrl+b"), "tui.editor.cursorLeft"));
    }

    [TestMethod]
    public void AnEmptyOverrideDisablesTheAction()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", [])));

        Assert.IsEmpty(keybindings.GetKeys("tui.input.submit"));
        Assert.IsFalse(keybindings.Matches(Press("enter"), "tui.input.submit"));
        Assert.IsTrue(keybindings.Matches(Press("enter"), "tui.select.confirm"), "the other action keeps the key");
        Assert.IsTrue(keybindings.Resolved.ContainsKey("tui.input.submit"), "disabled is still defined");
        Assert.IsEmpty(keybindings.Resolved["tui.input.submit"]);
    }

    [TestMethod]
    public void SetOverridesReplacesThePreviousOverridesWholesale()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x"])));
        keybindings.SetOverrides(Overrides(("tui.select.up", ["ctrl+p"])));

        CollectionAssert.AreEqual(new[] { "enter" }, Ids(keybindings.GetKeys("tui.input.submit")), "the first override is gone");
        CollectionAssert.AreEqual(new[] { "ctrl+p" }, Ids(keybindings.GetKeys("tui.select.up")));

        keybindings.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>());
        CollectionAssert.AreEqual(new[] { "up" }, Ids(keybindings.GetKeys("tui.select.up")));
    }

    [TestMethod]
    public void OverridesAreCopiedSoLaterMutationDoesNothing()
    {
        var keybindings = PiRegistry();
        var overrides = Overrides(("tui.input.submit", ["ctrl+x"]));
        keybindings.SetOverrides(overrides);
        overrides["tui.input.submit"] = [KeyChord.Parse("ctrl+y")];
        overrides.Remove("tui.input.submit");

        CollectionAssert.AreEqual(new[] { "ctrl+x" }, Ids(keybindings.GetKeys("tui.input.submit")));
    }

    [TestMethod]
    public void DuplicateChordsOfOneIdAreListedOnceInTheOrderGiven()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x", "enter", "CTRL+X", "ctrl+x"])));

        CollectionAssert.AreEqual(new[] { "ctrl+x", "enter" }, Ids(keybindings.GetKeys("tui.input.submit")));
        Assert.IsEmpty(keybindings.Conflicts, "one id repeating a chord is not a conflict");
    }

    [TestMethod]
    public void ConflictsCompareChordsNotSpellingsAndListEveryClaimant()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(
            ("tui.input.submit", ["ctrl+shift+x"]),
            ("tui.select.confirm", ["shift+ctrl+x"]),
            ("tui.select.up", ["SHIFT+CTRL+X", "ctrl+q"])));

        var conflict = Assert.ContainsSingle(keybindings.Conflicts);
        Assert.AreEqual("ctrl+shift+x", conflict.Chord.ToString());
        CollectionAssert.AreEqual(new[] { "tui.input.submit", "tui.select.confirm", "tui.select.up" }, conflict.Ids.ToArray());
    }

    [TestMethod]
    public void ConflictsIgnoreOverridesForIdsNoDefinitionCarries()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x"]), ("nobody.defined.this", ["ctrl+x"])));

        Assert.IsEmpty(keybindings.Conflicts);
        Assert.IsEmpty(keybindings.GetKeys("nobody.defined.this"));
        Assert.IsFalse(keybindings.Resolved.ContainsKey("nobody.defined.this"));
    }

    [TestMethod]
    public void AnOverrideForAnIdDefinedLaterApplies()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("later.action", ["ctrl+l"]), ("tui.input.submit", ["ctrl+l"])));
        Assert.IsEmpty(keybindings.Conflicts);

        keybindings.Define(Def("later.action", "f2"));

        CollectionAssert.AreEqual(new[] { "ctrl+l" }, Ids(keybindings.GetKeys("later.action")), "the override outranks the new default");
        var conflict = Assert.ContainsSingle(keybindings.Conflicts);
        CollectionAssert.AreEqual(new[] { "later.action", "tui.input.submit" }, conflict.Ids.ToArray());
    }

    // ---- Define ------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void DefineReplacesAnExistingIdsDefaults()
    {
        var keybindings = PiRegistry();
        keybindings.Define(Def("tui.input.submit", "ctrl+enter"));

        CollectionAssert.AreEqual(new[] { "ctrl+enter" }, Ids(keybindings.GetKeys("tui.input.submit")));
        Assert.IsFalse(keybindings.Matches(Press("enter"), "tui.input.submit"));
    }

    [TestMethod]
    public void DefineAddsANewId()
    {
        var keybindings = PiRegistry();
        keybindings.Define(Def("app.quit", "ctrl+q"));

        Assert.IsTrue(keybindings.Matches(Press("ctrl+q"), "app.quit"));
        CollectionAssert.AreEqual(new[] { "ctrl+q" }, Ids(keybindings.Resolved["app.quit"]));
    }

    [TestMethod]
    public void DefineKeepsAnExistingOverride()
    {
        var keybindings = PiRegistry();
        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x"])));
        keybindings.Define(Def("tui.input.submit", "ctrl+enter"));

        CollectionAssert.AreEqual(new[] { "ctrl+x" }, Ids(keybindings.GetKeys("tui.input.submit")));
    }

    [TestMethod]
    public void ALaterDefinitionInTheConstructorWinsToo()
    {
        var keybindings = new KeybindingRegistry([Def("a", "ctrl+a"), Def("a", "ctrl+b")]);

        CollectionAssert.AreEqual(new[] { "ctrl+b" }, Ids(keybindings.GetKeys("a")));
    }

    [TestMethod]
    public void DefinitionsNeedAnId()
    {
        var keybindings = PiRegistry();

        Assert.ThrowsExactly<ArgumentException>(() => keybindings.Define(Def("")));
        Assert.ThrowsExactly<ArgumentException>(() => keybindings.Define(Def("  ")));
        Assert.ThrowsExactly<ArgumentException>(() => new KeybindingRegistry([Def("")]));
        Assert.ThrowsExactly<ArgumentNullException>(() => keybindings.Define(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new KeybindingRegistry(null!));
    }

    // ---- Matching and snapshots -----------------------------------------------------------------------------------------------------

    [TestMethod]
    public void MatchesAnyOfTheIdsKeysAndNeverOnARelease()
    {
        var keybindings = PiRegistry();

        Assert.IsTrue(keybindings.Matches(Press("left"), "tui.editor.cursorLeft"));
        Assert.IsTrue(keybindings.Matches(Press("ctrl+b"), "tui.editor.cursorLeft"));
        Assert.IsFalse(keybindings.Matches(Press("right"), "tui.editor.cursorLeft"));
        Assert.IsFalse(keybindings.Matches(new KeyEvent(Key.Left, Action: KeyAction.Release), "tui.editor.cursorLeft"));
        Assert.IsFalse(keybindings.Matches(Press("left"), "unknown.id"));
        Assert.IsEmpty(keybindings.GetKeys("unknown.id"));
    }

    [TestMethod]
    public void ResolvedIsASnapshotOfEveryDefinedId()
    {
        var keybindings = PiRegistry();
        var before = keybindings.Resolved;
        Assert.AreEqual(19, before.Count);
        Assert.IsEmpty(before["tui.editor.historyNext"]);

        keybindings.SetOverrides(Overrides(("tui.input.submit", ["ctrl+x"])));

        CollectionAssert.AreEqual(new[] { "enter" }, Ids(before["tui.input.submit"]), "the earlier snapshot is unchanged");
        CollectionAssert.AreEqual(new[] { "ctrl+x" }, Ids(keybindings.Resolved["tui.input.submit"]));
    }

    [TestMethod]
    public void MatchesWorksOnLayoutsThroughTheBaseKey()
    {
        var keybindings = new KeybindingRegistry([Def("app.copy", "ctrl+c")]);

        Assert.IsTrue(keybindings.Matches(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "с", KittyBaseKey: 99), "app.copy"));
    }

    // ---- Changed -----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ChangedIsRaisedAfterDefineAndAfterSetOverridesNotAfterConstruction()
    {
        var states = new List<string>();
        var keybindings = new KeybindingRegistry([Def("a", "ctrl+a")]);
        keybindings.Changed += (sender, _) =>
        {
            Assert.AreSame(keybindings, sender);
            states.Add(string.Join(",", keybindings.GetKeys("a").Select(k => k.ToString())));
        };
        Assert.IsEmpty(states, "construction raises nothing");

        keybindings.Define(Def("a", "ctrl+b"));
        keybindings.SetOverrides(Overrides(("a", ["ctrl+c"])));
        keybindings.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>());

        CollectionAssert.AreEqual(new[] { "ctrl+b", "ctrl+c", "ctrl+b" }, states, "handlers see the rebuilt state");
    }

    [TestMethod]
    public void SetOverridesRejectsNulls()
    {
        var keybindings = PiRegistry();

        Assert.ThrowsExactly<ArgumentNullException>(() => keybindings.SetOverrides(null!));
        Assert.ThrowsExactly<ArgumentException>(() => keybindings.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { ["a"] = null! }));
    }
}
