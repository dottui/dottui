// SPDX-License-Identifier: MIT

using DotTui.Testing;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;
using DotTui.Input;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:settings-list")]
public sealed class SettingsListTests
{
    private static SettingsItem Mode() => new("tui-mode", "TUI mode", null, "regular", ["regular", "fullscreen"]);

    private static async Task<TestApplication> StartAsync(Control root, int width, int height)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        await OnDispatcherAsync(app, () => app.Application.SetFocus(root));
        await SettleAsync(app);
        return app;
    }

    private static MouseEvent Mouse(MouseAction action, int x, int y, MouseButton button = MouseButton.Left) => new(action, button, new Point(x, y));

    private static List<(string Id, string Value)> Track(SettingsList list)
    {
        var changes = new List<(string, string)>();
        list.Changed += (id, value) => changes.Add((id, value));
        return changes;
    }

    private static async Task TypeAsync(TestApplication app, string text)
    {
        app.TypeText(text);
        await SettleAsync(app);
    }

    // ---- Ported from pi's settings-list.test.ts ---------------------------------------------------------------------------------------------

    // pi: packages/tui/test/settings-list.test.ts > SettingsList > includes spaces in an active search instead of changing the selected setting
    [TestMethod]
    public async Task IncludesSpacesInAnActiveSearchInsteadOfChangingTheSelectedSetting()
    {
        var list = new SettingsList([Mode()]) { Searchable = true };
        var changes = Track(list);
        await using var app = await StartAsync(list, 80, 10);

        await TypeAsync(app, "TUI mode");
        Assert.AreEqual(0, changes.Count);
        Assert.Contains("TUI mode", Screen(app)[0]);

        app.Press("enter");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("tui-mode", "fullscreen") }, changes);
    }

    // pi: packages/tui/test/settings-list.test.ts > SettingsList > keeps Space as a change shortcut before a search query is entered
    [TestMethod]
    public async Task KeepsSpaceAsAChangeShortcutBeforeASearchQueryIsEntered()
    {
        var list = new SettingsList([Mode()]) { Searchable = true };
        var changes = Track(list);
        await using var app = await StartAsync(list, 80, 10);

        await TypeAsync(app, " ");
        CollectionAssert.AreEqual(new[] { ("tui-mode", "fullscreen") }, changes);
    }

    // ---- Ported from pi's mouse-components.test.ts -------------------------------------------------------------------------------------------

    // pi: packages/tui/test/mouse-components.test.ts > mouse-aware components > activates settings rows
    [TestMethod]
    public async Task ActivatesSettingsRows()
    {
        var list = new SettingsList(
        [
            new("mode", "Mode", null, "one", ["one", "two"]),
            new("other", "Other", null, "off", ["off", "on"]),
            new("third", "Third", null, "low", ["low", "high"]),
            new("fourth", "Fourth", null, "x", ["x", "y"]),
        ])
        { MaxVisible = 3 };
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 8);

        app.Mouse(Mouse(MouseAction.Press, 1, 2));
        app.Mouse(Mouse(MouseAction.Release, 1, 2));
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("third", "high") }, changes);
    }

    // pi: packages/tui/test/mouse-components.test.ts > mouse-aware components > ignores hover and clicks visible settings row ${row} after scrolling
    [TestMethod]
    [DataRow(0)]
    [DataRow(4)]
    public async Task IgnoresHoverAndClicksVisibleSettingsRowAfterScrolling(int row)
    {
        var list = new SettingsList(Enumerable.Range(0, 12).Select(i => new SettingsItem($"item-{i}", $"Item {i}", $"Description {i}", "off", ["off", "on"])).ToArray())
        {
            MaxVisible = 5,
            Searchable = true,
            Cursor = "> ",
        };
        var changes = Track(list);
        await using var app = await StartAsync(list, 80, 20);

        await OnDispatcherAsync(app, () => list.SelectItem("item-5"));
        app.Mouse(Wheel(1, row + 2, -1));
        await SettleAsync(app);
        var before = Screen(app);
        StringAssert.StartsWith(before[4], "> Item 6");
        StringAssert.StartsWith(before[row + 2], row == 4 ? "  Item 8" : "  Item 4");

        foreach (var y in new[] { 0, 1, 2, 3, 4, row })
        {
            app.Mouse(Mouse(MouseAction.Move, 1, y + 2, MouseButton.None));
            await SettleAsync(app);
            CollectionAssert.AreEqual(before, Screen(app), $"hovering row {y + 2} changes nothing.");
        }
        Assert.AreEqual(0, changes.Count);

        app.Mouse(Mouse(MouseAction.Press, 1, row + 2));
        await SettleAsync(app);
        app.Mouse(Mouse(MouseAction.Release, 1, row + 2));
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ($"item-{4 + row}", "on") }, changes);
    }

    // pi: packages/tui/test/mouse-components.test.ts > mouse-aware components > keeps a settings list focused when a click in its submenu closes the submenu
    [TestMethod]
    public async Task KeepsASettingsListFocusedWhenAClickInItsSubmenuClosesTheSubmenu()
    {
        var list = new SettingsList(
        [
            new("theme", "Theme", null, "first", Submenu: (_, done) => ThemeMenu(done)),
            new("other", "Other", null, "off", ["off", "on"]),
        ]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 30, 6);

        app.Press("enter");
        await SettleAsync(app);
        Assert.IsTrue(list.IsSubmenuOpen);
        // Press and release on the submenu's second row selects it and closes the submenu.
        app.Mouse(Mouse(MouseAction.Press, 2, 1));
        app.Mouse(Mouse(MouseAction.Release, 2, 1));
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("theme", "second") }, changes);
        Assert.IsFalse(list.IsSubmenuOpen);
        Assert.AreSame(list, app.FocusedControl);

        // Keys reach the visible list again instead of the closed submenu.
        app.Press("down");
        app.Press("enter");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("theme", "second"), ("other", "on") }, changes);
    }

    private static Control ThemeMenu(Action<string?> done)
    {
        var inner = new SelectList<string>([new("first", "First"), new("second", "Second")]);
        inner.Selected += value => done(value);
        inner.Canceled += () => done(null);
        return new Column([inner]);
    }

    // ---- Values and submenus ----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task EnterStepsThroughTheValuesAndWrapsToTheFirst()
    {
        var list = new SettingsList([new("level", "Level", null, "low", ["low", "mid", "high"])]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 6);

        app.Press("enter");
        app.Press("enter");
        app.Press("enter");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("level", "mid"), ("level", "high"), ("level", "low") }, changes);
        Assert.AreEqual("low", list.Items[0].CurrentValue);
        Assert.Contains("low", Screen(app)[0]);
    }

    [TestMethod]
    public async Task AValueOutsideTheValuesCyclesToTheFirstAndASettingWithoutValuesIsInert()
    {
        var list = new SettingsList([new("a", "A", null, "custom", ["x", "y"]), new("b", "B", null, "fixed")]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 6);

        app.Press("enter");
        app.Press("down");
        app.Press("enter");
        app.Press("space");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("a", "x") }, changes);
    }

    [TestMethod]
    public async Task ASubmenuReplacesTheListAndItsChoiceChangesTheSetting()
    {
        string? received = null;
        var list = new SettingsList([new("theme", "Theme", "The colour theme.", "dark", Submenu: (current, done) => { received = current; return ThemeMenu(done); })]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 8);

        app.Press("enter");
        await SettleAsync(app);
        Assert.AreEqual("dark", received, "the factory gets the current value.");
        CollectionAssert.AreEqual(new[] { "→ First", "  Second" }, Screen(app).Where(r => r.Length > 0).ToArray(), "the submenu has the list's whole area; nothing of the list shows.");
        Assert.IsInstanceOfType<SelectList<string>>(app.FocusedControl, "the submenu's list has the focus.");

        app.Press("down");
        app.Press("enter");
        await SettleAsync(app);
        Assert.IsFalse(list.IsSubmenuOpen);
        CollectionAssert.AreEqual(new[] { ("theme", "second") }, changes);
        Assert.AreEqual("second", list.SelectedItem?.CurrentValue);
        Assert.Contains("Theme", Screen(app)[0]);
        Assert.Contains("second", Screen(app)[0]);
    }

    [TestMethod]
    public async Task ACancelledSubmenuLeavesTheValueAlone()
    {
        var list = new SettingsList([new("theme", "Theme", null, "dark", Submenu: (_, done) => ThemeMenu(done))]);
        var changes = Track(list);
        var cancelled = 0;
        list.Canceled += () => cancelled++;
        await using var app = await StartAsync(list, 40, 8);

        app.Press("enter");
        app.Press("escape");
        await SettleAsync(app);
        Assert.IsFalse(list.IsSubmenuOpen);
        Assert.AreEqual(0, changes.Count);
        Assert.AreEqual("dark", list.Items[0].CurrentValue);
        Assert.AreEqual(0, cancelled, "cancelling a submenu is not cancelling the list.");
        Assert.AreSame(list, app.FocusedControl);
    }

    private sealed class Inert : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, 1);
        protected override void RenderCore(Frame frame) => frame.Render(new Text("inert submenu"), Bounds);
    }

    [TestMethod]
    public async Task EscapeClosesASubmenuThatDoesNotUseIt()
    {
        var list = new SettingsList([new("x", "X", null, "1", Submenu: (_, _) => new Inert())]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 4);

        app.Press("enter");
        await SettleAsync(app);
        Assert.IsTrue(list.IsSubmenuOpen);
        Assert.AreEqual("inert submenu", Screen(app)[0]);
        Assert.AreSame(list, app.FocusedControl, "with nothing focusable in the submenu the list keeps the focus.");

        app.Press("escape");
        await SettleAsync(app);
        Assert.IsFalse(list.IsSubmenuOpen);
        Assert.AreEqual(0, changes.Count);
    }

    [TestMethod]
    public async Task ADoneCallbackCalledTwiceOrBeforeTheFactoryReturnsActsOnce()
    {
        Action<string?>? saved = null;
        var list = new SettingsList(
        [
            new("late", "Late", null, "a", Submenu: (_, done) => { saved = done; return new Inert(); }),
            new("early", "Early", null, "b", Submenu: (_, done) => { done("c"); done("d"); return new Inert(); }),
        ]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 4);

        app.Press("enter");
        await SettleAsync(app);
        await OnDispatcherAsync(app, () => { saved!("a2"); saved!("a3"); });
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("late", "a2") }, changes);
        Assert.IsFalse(list.IsSubmenuOpen);

        app.Press("down");
        app.Press("enter");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("late", "a2"), ("early", "c") }, changes);
        Assert.IsFalse(list.IsSubmenuOpen, "a submenu finished before it was returned never opens.");
    }

    [TestMethod]
    public void ASubmenuFactoryThatThrowsLeavesTheListUsable()
    {
        var list = new SettingsList([new("x", "X", null, "1", Submenu: (_, _) => throw new InvalidOperationException("boom")), new("y", "Y", null, "a", ["a", "b"])]);
        var changes = Track(list);

        Assert.Throws<InvalidOperationException>(() => list.OnKey(new KeyEvent(Key.Enter)));
        Assert.IsFalse(list.IsSubmenuOpen);
        Assert.IsTrue(list.OnKey(new KeyEvent(Key.Down)));
        Assert.IsTrue(list.OnKey(new KeyEvent(Key.Enter)));
        CollectionAssert.AreEqual(new[] { ("y", "b") }, changes);
    }

    // ---- Search -----------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SearchNarrowsTheSettingsByLabelWithFuzzyMatching()
    {
        var list = new SettingsList(
        [
            new("theme", "Theme", null, "dark"),
            new("steering", "Steering mode", null, "one-at-a-time"),
            new("thinking", "Thinking level", null, "off"),
        ])
        { Searchable = true, Hint = "" };
        await using var app = await StartAsync(list, 50, 8);

        await TypeAsync(app, "thin");
        CollectionAssert.AreEqual(new[] { "thin", "", "→ Thinking level  off" }, Screen(app).Where((r, i) => i < 3).ToArray());
        Assert.AreEqual("thinking", list.SelectedItem?.Id);

        await TypeAsync(app, "zzz");
        Assert.IsNull(list.SelectedItem);
        Assert.AreEqual("  No matching settings", Screen(app)[2]);
    }

    [TestMethod]
    public async Task ChangingTheSearchSelectsTheFirstMatch()
    {
        var list = new SettingsList(Enumerable.Range(0, 6).Select(i => new SettingsItem($"s{i}", $"Setting {i}", null, "v")).ToArray()) { Searchable = true };
        await using var app = await StartAsync(list, 50, 12);

        app.Press("down");
        app.Press("down");
        await SettleAsync(app);
        Assert.AreEqual(2, list.SelectedIndex);
        await TypeAsync(app, "5");
        Assert.AreEqual("s5", list.SelectedItem?.Id);
        Assert.AreEqual(0, list.SelectedIndex);
    }

    [TestMethod]
    public async Task SearchEditingUsesTheEditorKeys()
    {
        var list = new SettingsList([Mode(), new("b", "Beta", null, "x")]) { Searchable = true };
        await using var app = await StartAsync(list, 50, 8);

        await TypeAsync(app, "alpha beta");
        app.Press("ctrl+w");
        await SettleAsync(app);
        Assert.StartsWith("alpha", Screen(app)[0]);
        Assert.DoesNotContain("beta", Screen(app)[0]);
        app.Press("ctrl+u");
        await SettleAsync(app);
        Assert.AreEqual(string.Empty, Screen(app)[0]);
        Assert.IsNotNull(app.CaptureFrame().Cursor, "the caret is shown while the list has the focus.");
    }

    [TestMethod]
    public async Task TheCaretFollowsTheSearchTextAndAClickPlacesIt()
    {
        var list = new SettingsList([Mode()]) { Searchable = true };
        await using var app = await StartAsync(list, 50, 8);

        await TypeAsync(app, "abc");
        Assert.AreEqual(new Point(3, 0), app.CaptureFrame().Cursor);

        app.Mouse(Mouse(MouseAction.Press, 1, 0));
        app.Mouse(Mouse(MouseAction.Release, 1, 0));
        await SettleAsync(app);
        Assert.AreEqual(new Point(1, 0), app.CaptureFrame().Cursor);
        await TypeAsync(app, "X");
        Assert.StartsWith("aXbc", Screen(app)[0]);
    }

    // ---- Layout -----------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task LaysOutLabelsValuesDescriptionAndHint()
    {
        var list = new SettingsList(
        [
            new("mode", "Mode", "Choose how the interface is drawn on this terminal, then restart.", "one", ["one", "two"]),
            new("verbose", "Verbose", null, "off", ["off", "on"]),
        ])
        { Hint = "  the hint" };
        await using var app = await StartAsync(list, 32, 12);

        CollectionAssert.AreEqual(
            new[]
            {
                "→ Mode     one",
                "  Verbose  off",
                "",
                "  Choose how the interface is",
                "  drawn on this terminal, then",
                "  restart.",
                "",
                "  the hint",
            },
            Screen(app).Where((r, i) => i < 8).ToArray());
    }

    [TestMethod]
    public async Task ShowsTheSelectedPositionWhenSettingsExceedMaxVisible()
    {
        var list = new SettingsList(Enumerable.Range(0, 6).Select(i => new SettingsItem($"s{i}", $"S{i}", null, "v")).ToArray()) { MaxVisible = 3, Hint = "" };
        await using var app = await StartAsync(list, 30, 6);

        CollectionAssert.AreEqual(new[] { "→ S0  v", "  S1  v", "  S2  v", "  (1/6)", "", "" }, Screen(app));
        app.Press("up");
        await SettleAsync(app);
        Assert.AreEqual(5, list.SelectedIndex);
        CollectionAssert.AreEqual(new[] { "  S3  v", "  S4  v", "→ S5  v", "  (6/6)", "", "" }, Screen(app));
    }

    [TestMethod]
    public async Task TruncatesLongLabelsAndValuesToTheWidth()
    {
        var list = new SettingsList([new("x", new string('L', 50), null, new string('V', 50))]) { Hint = "" };
        await using var app = await StartAsync(list, 60, 3);

        Assert.AreEqual("→ " + new string('L', 36) + "  " + new string('V', 18), Screen(app)[0], "labels stop at 36 columns; the value gets what is left less a two-column margin.");
    }

    [TestMethod]
    public async Task ShowsTheNoSettingsMessage()
    {
        var list = new SettingsList([]) { Hint = "" };
        await using var app = await StartAsync(list, 40, 3);

        Assert.AreEqual("  No settings available", Screen(app)[0]);
        Assert.IsNull(list.SelectedItem);
        app.Press("down");
        app.Press("enter");
        await SettleAsync(app);
    }

    [TestMethod]
    public async Task TheDefaultHintNamesTheKeysAndFollowsTheRegistry()
    {
        var plain = new SettingsList([Mode()]);
        await using (var app = await StartAsync(plain, 60, 5))
            Assert.AreEqual("  Enter/Space to change · Esc to cancel", Screen(app)[2]);

        var registry = new KeybindingRegistry([]);
        ListKeybindings.Define(registry);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [ListKeybindings.Cancel] = [KeyChord.Parse("ctrl+q")] });
        var searchable = new SettingsList([Mode()]) { Searchable = true, Keybindings = registry };
        await using (var app = await StartAsync(searchable, 60, 6))
            Assert.AreEqual("  Type to search · Enter/Space to change · Ctrl+Q to cancel", Screen(app)[4]);
    }

    // ---- Keys, events and the programmatic API ----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task UpAndDownWrapAndTheWheelStopsAtTheEnds()
    {
        var list = new SettingsList(Enumerable.Range(0, 3).Select(i => new SettingsItem($"s{i}", $"S{i}", null, "v")).ToArray());
        await using var app = await StartAsync(list, 30, 6);

        app.Press("up");
        await SettleAsync(app);
        Assert.AreEqual(2, list.SelectedIndex);
        app.Press("down");
        await SettleAsync(app);
        Assert.AreEqual(0, list.SelectedIndex);

        Notch(app, 1, 1, -5);
        await SettleAsync(app);
        Assert.AreEqual(2, list.SelectedIndex);
        Notch(app, 1, 1, 1);
        await SettleAsync(app);
        Assert.AreEqual(1, list.SelectedIndex);
    }

    [TestMethod]
    public async Task CancelRaisesCancelledOnlyWithASubscriber()
    {
        var list = new SettingsList([Mode()]);
        var host = new CancelHost(list);
        await using var app = await StartAsync(host, 30, 6);
        await OnDispatcherAsync(app, () => app.Application.SetFocus(list));
        await SettleAsync(app);

        app.Press("escape");
        await SettleAsync(app);
        Assert.AreEqual(1, host.Escapes, "with no subscriber Escape reaches the parent.");

        var cancelled = 0;
        list.Canceled += () => cancelled++;
        app.Press("escape");
        await SettleAsync(app);
        Assert.AreEqual(1, cancelled);
        Assert.AreEqual(1, host.Escapes);
    }

    private sealed class CancelHost : Control
    {
        public CancelHost(Control child) => Add(child);
        public int Escapes { get; private set; }
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Key != Key.Escape || e.Action != KeyAction.Press) return false;
            Escapes++;
            return true;
        }
    }

    [TestMethod]
    public async Task UpdateValueAndSelectItemWorkWithoutRaisingChanged()
    {
        var list = new SettingsList([Mode(), new("b", "Beta", null, "x")]);
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 5);

        await OnDispatcherAsync(app, () =>
        {
            list.UpdateValue("b", "y");
            list.UpdateValue("missing", "z");
            Assert.IsTrue(list.SelectItem("b"));
            Assert.IsFalse(list.SelectItem("missing"));
        });
        await SettleAsync(app);
        Assert.AreEqual("y", list.Items[1].CurrentValue);
        Assert.AreEqual("b", list.SelectedItem?.Id);
        Assert.AreEqual(0, changes.Count);
        Assert.Contains("y", Screen(app)[1]);
    }

    [TestMethod]
    public async Task KeysFollowASharedRegistryWithOverrides()
    {
        var registry = new KeybindingRegistry([]);
        ListKeybindings.Define(registry);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [ListKeybindings.Confirm] = [KeyChord.Parse("f2")] });
        var list = new SettingsList([Mode()]) { Keybindings = registry };
        var changes = Track(list);
        await using var app = await StartAsync(list, 40, 5);

        app.Press("enter");
        await SettleAsync(app);
        Assert.AreEqual(0, changes.Count);
        app.Press("f2");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { ("tui-mode", "fullscreen") }, changes);
    }

    [TestMethod]
    public async Task StyleOverridesReplaceTheThemeAndNullPatchesFallBackToIt()
    {
        var accent = Color.Rgb(10, 200, 30);
        var muted = Color.Rgb(90, 90, 90);
        var custom = new SettingsList([new("a", "A", "About a", "one"), new("b", "B", null, "two")]) { Styles = new SettingsListStyles(Selected: new StylePatch(Foreground: accent), Value: new StylePatch(Foreground: muted)) };
        await using (var app = await StartAsync(custom, 40, 6))
        {
            var frame = app.CaptureFrame();
            Assert.AreEqual(accent, frame[2, 0].Style.Foreground, "selected label");
            Assert.AreEqual(accent, frame[5, 0].Style.Foreground, "selected value");
            Assert.AreEqual(muted, frame[5, 1].Style.Foreground, "unselected value");
        }

        var themed = new SettingsList([new("a", "A", "About a", "one"), new("b", "B", null, "two")]);
        await using (var app = await StartAsync(themed, 40, 6))
        {
            var frame = app.CaptureFrame();
            var theme = Theme.Dark;
            Assert.AreEqual(theme.Resolve(ThemeToken.Selection).Background, frame[2, 0].Style.Background);
            Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[5, 1].Style.Foreground, "values use TextMuted.");
            Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[3, 3].Style.Foreground, "the description uses TextMuted.");
        }
    }

    [TestMethod]
    public void RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new SettingsList(null!));
        var list = new SettingsList([Mode()]);
        Assert.Throws<ArgumentNullException>(() => list.UpdateValue("tui-mode", null!));
        Assert.Throws<ArgumentNullException>(() => _ = new SettingsList([Mode()]) { Keybindings = null! });
    }
}
