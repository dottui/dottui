// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Widgets;
using DotTui.Input;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:select-list")]
public sealed class SelectListTests
{
    private static SelectListItem<string> Item(string value, string? description = null, string? label = null, string? filterKey = null) =>
        new(value, label ?? value, description, filterKey);

    private static SelectListItem<string>[] Numbered(int count) =>
        Enumerable.Range(0, count).Select(i => Item($"item-{i}", label: $"Item {i}")).ToArray();

    private static async Task<TestApplication> StartAsync(Control root, int width, int height, bool focus = true)
    {
        var app = new TestApplication(root, new Size(width, height));
        await SettleAsync(app);
        if (focus) await OnDispatcherAsync(app, () => app.Application.SetFocus(root));
        await SettleAsync(app);
        return app;
    }

    private static MouseEvent Mouse(MouseAction action, int x, int y, MouseButton button = MouseButton.Left) => new(action, button, new Point(x, y));

    private static void Hover(TestApplication app, int x, int y) => app.Mouse(Mouse(MouseAction.Move, x, y, MouseButton.None));

    private static int IndexOf(string line, string text)
    {
        var index = line.IndexOf(text, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, index, $"'{text}' in '{line}'");
        return index;
    }

    // ---- Ported from pi's select-list.test.ts -----------------------------------------------------------------------------------------------

    // pi: packages/tui/test/select-list.test.ts > SelectList > normalizes multiline descriptions to single line
    [TestMethod]
    public async Task NormalizesMultilineDescriptionsToSingleLine()
    {
        var list = new SelectList<string>([Item("test", "Line one\nLine two\nLine three")]) { MaxVisible = 5 };
        await using var app = await StartAsync(list, 100, 3);

        var rows = Screen(app);
        Assert.Contains("Line one Line two Line three", rows[0]);
        Assert.AreEqual(string.Empty, rows[1], "the description does not spill onto a second row.");
    }

    // pi: packages/tui/test/select-list.test.ts > SelectList > keeps descriptions aligned when the primary text is truncated
    [TestMethod]
    public async Task KeepsDescriptionsAlignedWhenThePrimaryTextIsTruncated()
    {
        var list = new SelectList<string>([Item("short", "short description"), Item("very-long-command-name-that-needs-truncation", "long description")]) { MaxVisible = 5 };
        await using var app = await StartAsync(list, 80, 3);

        var rows = Screen(app);
        Assert.AreEqual(IndexOf(rows[0], "short description"), IndexOf(rows[1], "long description"));
    }

    // pi: packages/tui/test/select-list.test.ts > SelectList > uses the configured minimum primary column width
    [TestMethod]
    public async Task UsesTheConfiguredMinimumPrimaryColumnWidth()
    {
        var list = new SelectList<string>([Item("a", "first"), Item("bb", "second")]) { MaxVisible = 5, PrimaryColumnMinWidth = 12, PrimaryColumnMaxWidth = 20 };
        await using var app = await StartAsync(list, 80, 3);

        var rows = Screen(app);
        Assert.AreEqual(14, IndexOf(rows[0], "first"));
        Assert.AreEqual(14, IndexOf(rows[1], "second"));
    }

    // pi: packages/tui/test/select-list.test.ts > SelectList > uses the configured maximum primary column width
    [TestMethod]
    public async Task UsesTheConfiguredMaximumPrimaryColumnWidth()
    {
        var list = new SelectList<string>([Item("very-long-command-name-that-needs-truncation", "first"), Item("short", "second")]) { MaxVisible = 5, PrimaryColumnMinWidth = 12, PrimaryColumnMaxWidth = 20 };
        await using var app = await StartAsync(list, 80, 3);

        var rows = Screen(app);
        Assert.AreEqual(22, IndexOf(rows[0], "first"));
        Assert.AreEqual(22, IndexOf(rows[1], "second"));
    }

    // pi: packages/tui/test/select-list.test.ts > SelectList > allows overriding primary truncation while preserving description alignment
    [TestMethod]
    public async Task AllowsOverridingPrimaryTruncationWhilePreservingDescriptionAlignment()
    {
        var list = new SelectList<string>([Item("very-long-command-name-that-needs-truncation", "first"), Item("short", "second")])
        {
            MaxVisible = 5,
            PrimaryColumnMinWidth = 12,
            PrimaryColumnMaxWidth = 12,
            TruncatePrimary = (text, maxWidth) => new StyledText(text.Length <= maxWidth ? text : text[..Math.Max(0, maxWidth - 1)] + "…"),
        };
        await using var app = await StartAsync(list, 80, 3);

        var rows = Screen(app);
        Assert.Contains("…", rows[0]);
        Assert.AreEqual(IndexOf(rows[0], "first"), IndexOf(rows[1], "second"));
        Assert.AreEqual(14, IndexOf(rows[0], "first"));
    }

    // pi: packages/tui/test/select-list.test.ts > SelectList > keeps descriptions aligned when the primary text is truncated
    // differs from pi: with no minimum width the column shrinks to the widest label (pi pins it at the 32 column maximum), so a short list is compact.
    [TestMethod]
    public async Task TheDefaultColumnShrinksToTheWidestLabel()
    {
        var list = new SelectList<string>([Item("a", "first"), Item("bb", "second")]) { MaxVisible = 5 };
        await using var app = await StartAsync(list, 80, 3);

        var rows = Screen(app);
        Assert.AreEqual(6, IndexOf(rows[0], "first"), "two cursor columns, then the widest label (2) plus the two-column gap.");
        Assert.AreEqual(6, IndexOf(rows[1], "second"));
    }

    // ---- Ported from pi's mouse-components.test.ts -------------------------------------------------------------------------------------------

    // pi: packages/tui/test/mouse-components.test.ts > mouse-aware components > selects and activates list rows
    [TestMethod]
    public async Task SelectsAndActivatesListRows()
    {
        var list = new SelectList<string>(Enumerable.Range(0, 5).Select(i => Item(((char)('a' + i)).ToString(), label: ((char)('A' + i)).ToString())).ToArray()) { MaxVisible = 3 };
        string? selected = null;
        list.Selected += value => selected = value;
        await using var app = await StartAsync(list, 40, 4, focus: false);

        app.Mouse(Mouse(MouseAction.Press, 1, 2));
        await SettleAsync(app);
        Assert.AreEqual("c", list.SelectedItem?.Value);
        Assert.IsNull(selected, "a press only selects.");
        Assert.AreSame(list, app.FocusedControl, "a press focuses the list.");

        app.Mouse(Mouse(MouseAction.Release, 1, 2));
        await SettleAsync(app);
        Assert.AreEqual("c", selected);
    }

    // pi: packages/tui/test/mouse-components.test.ts > mouse-aware components > ignores hover and clicks visible select-list row ${row} after scrolling
    [TestMethod]
    [DataRow(0)]
    [DataRow(4)]
    public async Task IgnoresHoverAndClicksVisibleSelectListRowAfterScrolling(int row)
    {
        var list = new SelectList<string>(Numbered(12)) { MaxVisible = 5, SelectedIndex = 5 };
        var changes = new List<string>();
        string? selected = null;
        list.SelectionChanged += value => changes.Add(value);
        list.Selected += value => selected = value;
        await using var app = await StartAsync(list, 80, 6);

        app.Mouse(Wheel(1, row, -1));
        await SettleAsync(app);
        Assert.AreEqual("item-6", list.SelectedItem?.Value);
        CollectionAssert.AreEqual(new[] { "item-6" }, changes);
        var before = Screen(app);
        StringAssert.EndsWith(before[row], $"Item {4 + row}");

        foreach (var y in new[] { 0, 1, 2, 3, 4, row })
        {
            Hover(app, 1, y);
            await SettleAsync(app);
            CollectionAssert.AreEqual(before, Screen(app), $"hovering row {y} changes nothing.");
        }
        Assert.AreEqual("item-6", list.SelectedItem?.Value);
        CollectionAssert.AreEqual(new[] { "item-6" }, changes);
        Assert.IsNull(selected);

        app.Mouse(Mouse(MouseAction.Press, 1, row));
        await SettleAsync(app);
        app.Mouse(Mouse(MouseAction.Release, 1, row));
        await SettleAsync(app);
        Assert.AreEqual($"item-{4 + row}", selected);
        CollectionAssert.AreEqual(new[] { "item-6", $"item-{4 + row}" }, changes);
    }

    // ---- Filtering --------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task PrefixFilterMatchesTheFilterKeyOrTheLabelIgnoringCase()
    {
        var list = new SelectList<string>([Item("1", label: "Compact"), Item("2", label: "Model", filterKey: "/model"), Item("3", label: "Copy")]);
        await using var app = await StartAsync(list, 40, 5);

        await OnDispatcherAsync(app, () => list.Filter = "CO");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "→ Compact", "  Copy" }, Screen(app).Where(r => r.Length > 0).ToArray());

        await OnDispatcherAsync(app, () => list.Filter = "/mo");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "→ Model" }, Screen(app).Where(r => r.Length > 0).ToArray(), "the filter key replaces the label for matching.");
    }

    [TestMethod]
    public async Task FuzzyFilterKeepsSubsequenceMatchesBestFirst()
    {
        var list = new SelectList<string>([Item("1", label: "gemini-2.5-pro"), Item("2", label: "claude-sonnet-4-5"), Item("3", label: "gpt-5.1-codex")]) { FilterMode = ListFilterMode.Fuzzy };
        await using var app = await StartAsync(list, 40, 5);

        await OnDispatcherAsync(app, () => list.Filter = "gpt5");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "→ gpt-5.1-codex" }, Screen(app).Where(r => r.Length > 0).ToArray());

        await OnDispatcherAsync(app, () => list.Filter = "c");
        await SettleAsync(app);
        var expected = Fuzzy.Filter(new[] { "gemini-2.5-pro", "claude-sonnet-4-5", "gpt-5.1-codex" }, "c", s => s);
        CollectionAssert.AreEqual(expected.Select((s, i) => (i == 0 ? "→ " : "  ") + s).ToArray(), Screen(app).Where(r => r.Length > 0).ToArray(), "rows follow Fuzzy.Filter's order.");
    }

    [TestMethod]
    public async Task FilterModeNoneIgnoresTheFilterText()
    {
        var list = new SelectList<string>(Numbered(3)) { FilterMode = ListFilterMode.None };
        await using var app = await StartAsync(list, 40, 5);

        await OnDispatcherAsync(app, () => list.Filter = "zzz");
        await SettleAsync(app);
        Assert.AreEqual(3, list.Count);
    }

    [TestMethod]
    public async Task ChangingTheFilterSelectsTheFirstRowWithoutRaisingSelectionChanged()
    {
        var list = new SelectList<string>(Numbered(12)) { MaxVisible = 5, SelectedIndex = 7 };
        var changes = 0;
        list.SelectionChanged += _ => changes++;
        await using var app = await StartAsync(list, 40, 6);

        await OnDispatcherAsync(app, () => list.Filter = "item 1");
        await SettleAsync(app);
        Assert.AreEqual(0, list.SelectedIndex);
        Assert.AreEqual("item-1", list.SelectedItem?.Value);
        Assert.AreEqual(3, list.Count, "Item 1, Item 10 and Item 11.");
        Assert.AreEqual(0, changes);
    }

    [TestMethod]
    public async Task ShowsTheNoMatchMessageWhenTheFilterKeepsNothing()
    {
        var list = new SelectList<string>(Numbered(3));
        var picked = 0;
        list.Selected += _ => picked++;
        await using var app = await StartAsync(list, 40, 3);

        await OnDispatcherAsync(app, () => list.Filter = "zzz");
        await SettleAsync(app);
        Assert.AreEqual("  No matching items", Screen(app)[0]);
        Assert.IsNull(list.SelectedItem);

        app.Press("enter");
        app.Press("down");
        app.Mouse(Mouse(MouseAction.Press, 1, 0));
        await SettleAsync(app);
        Assert.AreEqual(0, picked);
        Assert.AreEqual("  No matching items", Screen(app)[0]);
    }

    // ---- Scroll information and windowing ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ShowsTheSelectedPositionWhenItemsExceedMaxVisible()
    {
        var list = new SelectList<string>(Numbered(12)) { MaxVisible = 5, SelectedIndex = 6 };
        await using var app = await StartAsync(list, 40, 6);

        CollectionAssert.AreEqual(new[] { "  Item 4", "  Item 5", "→ Item 6", "  Item 7", "  Item 8", "  (7/12)" }, Screen(app), "the selected row is in the middle of the rows.");
    }

    [TestMethod]
    public async Task ShowsNoScrollInfoWhenEverythingFitsOrWhenSwitchedOff()
    {
        var fits = new SelectList<string>(Numbered(3)) { MaxVisible = 5 };
        await using (var app = await StartAsync(fits, 40, 5))
            CollectionAssert.AreEqual(new[] { "→ Item 0", "  Item 1", "  Item 2", "", "" }, Screen(app));

        var off = new SelectList<string>(Numbered(12)) { MaxVisible = 5, ShowScrollInfo = false };
        await using (var app = await StartAsync(off, 40, 6))
            CollectionAssert.AreEqual(new[] { "→ Item 0", "  Item 1", "  Item 2", "  Item 3", "  Item 4", "" }, Screen(app));
    }

    [TestMethod]
    public async Task FewerRowsFitThanMaxVisibleWhenTheBoundsAreShort()
    {
        var list = new SelectList<string>(Numbered(12)) { MaxVisible = 8 };
        await using var app = await StartAsync(list, 40, 4);

        CollectionAssert.AreEqual(new[] { "→ Item 0", "  Item 1", "  Item 2", "  (1/12)" }, Screen(app), "a row is given up for the scroll line.");
    }

    // ---- Keys -------------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task UpWrapsToTheLastItemAndDownWrapsToTheFirstRaisingSelectionChanged()
    {
        var list = new SelectList<string>(Numbered(3));
        var changes = new List<string>();
        list.SelectionChanged += value => changes.Add(value);
        await using var app = await StartAsync(list, 40, 3);

        app.Press("up");
        await SettleAsync(app);
        Assert.AreEqual(2, list.SelectedIndex);
        app.Press("down");
        await SettleAsync(app);
        Assert.AreEqual(0, list.SelectedIndex);
        app.Press("down");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "item-2", "item-0", "item-1" }, changes);
    }

    [TestMethod]
    public async Task PageKeysMoveByTheVisibleRowsAndStopAtTheEnds()
    {
        var list = new SelectList<string>(Numbered(12)) { MaxVisible = 5 };
        await using var app = await StartAsync(list, 40, 6);

        app.Press("pageDown");
        await SettleAsync(app);
        Assert.AreEqual(5, list.SelectedIndex);
        app.Press("pageDown");
        app.Press("pageDown");
        await SettleAsync(app);
        Assert.AreEqual(11, list.SelectedIndex);
        app.Press("pageUp");
        await SettleAsync(app);
        Assert.AreEqual(6, list.SelectedIndex);
        app.Press("pageUp");
        app.Press("pageUp");
        await SettleAsync(app);
        Assert.AreEqual(0, list.SelectedIndex);
    }

    [TestMethod]
    public async Task EnterRaisesSelectedAndEscapeRaisesCancelled()
    {
        var list = new SelectList<string>(Numbered(3));
        var picked = new List<string>();
        var cancelled = 0;
        list.Selected += value => picked.Add(value);
        list.Canceled += () => cancelled++;
        await using var app = await StartAsync(list, 40, 3);

        app.Press("down");
        app.Press("enter");
        app.Press("escape");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "item-1" }, picked);
        Assert.AreEqual(1, cancelled);
    }

    [TestMethod]
    public async Task EscapeWithoutASubscriberBubblesToTheParent()
    {
        var list = new SelectList<string>(Numbered(3));
        var host = new EscapeHost(list);
        await using var app = await StartAsync(host, 40, 3, focus: false);
        await OnDispatcherAsync(app, () => app.Application.SetFocus(list));
        await SettleAsync(app);

        app.Press("escape");
        await SettleAsync(app);
        Assert.AreEqual(1, host.Escapes);
    }

    private sealed class EscapeHost : Control
    {
        public EscapeHost(Control child) => Add(child);
        public int Escapes { get; private set; }
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Key != Key.Escape || e.Action != KeyAction.Press) return false;
            Escapes++;
            return true;
        }
    }

    [TestMethod]
    public async Task ReleasesAreIgnored()
    {
        var list = new SelectList<string>(Numbered(3));
        await using var app = await StartAsync(list, 40, 3);

        app.SendKey(new KeyEvent(Key.Down, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        Assert.AreEqual(0, list.SelectedIndex);
    }

    [TestMethod]
    public async Task KeysFollowASharedRegistryWithOverrides()
    {
        var registry = new KeybindingRegistry([]);
        ListKeybindings.Define(registry);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>
        {
            [ListKeybindings.Confirm] = [KeyChord.Parse("f2")],
            [ListKeybindings.Down] = [KeyChord.Parse("ctrl+n")],
        });
        var list = new SelectList<string>(Numbered(3)) { Keybindings = registry };
        var picked = new List<string>();
        list.Selected += value => picked.Add(value);
        await using var app = await StartAsync(list, 40, 3);

        app.Press("enter");
        app.Press("down");
        await SettleAsync(app);
        Assert.AreEqual(0, picked.Count, "the default keys no longer apply.");
        Assert.AreEqual(0, list.SelectedIndex);

        app.Press("ctrl+n");
        app.Press("f2");
        await SettleAsync(app);
        CollectionAssert.AreEqual(new[] { "item-1" }, picked);
    }

    [TestMethod]
    public void DefaultKeybindingsAreDefinedOnARegistry()
    {
        var registry = new KeybindingRegistry([]);
        ListKeybindings.Define(registry);

        var expected = new Dictionary<string, string>
        {
            [ListKeybindings.Up] = "up",
            [ListKeybindings.Down] = "down",
            [ListKeybindings.PageUp] = "pageUp",
            [ListKeybindings.PageDown] = "pageDown",
            [ListKeybindings.Confirm] = "enter",
            [ListKeybindings.Cancel] = "escape",
        };
        foreach (var (id, key) in expected)
            CollectionAssert.AreEqual(new[] { KeyChord.Parse(key) }, registry.GetKeys(id).ToArray(), id);
        Assert.Throws<ArgumentNullException>(() => ListKeybindings.Define(null!));
    }

    // ---- Mouse ------------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheWheelMovesOneRowPerNotchAndStopsAtTheEnds()
    {
        var list = new SelectList<string>(Numbered(4));
        var changes = 0;
        list.SelectionChanged += _ => changes++;
        await using var app = await StartAsync(list, 40, 4);

        Notch(app, 1, 1, -5);
        await SettleAsync(app);
        Assert.AreEqual(3, list.SelectedIndex);
        Assert.AreEqual(3, changes, "the notches past the end change nothing.");

        Notch(app, 1, 1, 2);
        await SettleAsync(app);
        Assert.AreEqual(1, list.SelectedIndex);
    }

    [TestMethod]
    public async Task ReleasingOnAnotherRowPicksNothing()
    {
        var list = new SelectList<string>(Numbered(4));
        var picked = 0;
        list.Selected += _ => picked++;
        await using var app = await StartAsync(list, 40, 4);

        app.Mouse(Mouse(MouseAction.Press, 1, 1));
        app.Mouse(Mouse(MouseAction.Release, 1, 2));
        await SettleAsync(app);
        Assert.AreEqual(0, picked);
        Assert.AreEqual(1, list.SelectedIndex);
    }

    [TestMethod]
    public async Task ClicksOutsideTheRowsAreNotUsed()
    {
        var list = new SelectList<string>(Numbered(2));
        var picked = 0;
        list.Selected += _ => picked++;
        await using var app = await StartAsync(list, 40, 5);

        Click(app, 1, 4);
        await SettleAsync(app);
        Assert.AreEqual(0, picked);
    }

    // ---- Virtualisation and source changes --------------------------------------------------------------------------------------------------

    private sealed class CountingSource(int count) : IItemSource<SelectListItem<int>>
    {
        public int Reads { get; private set; }
        public int Count => count;
        public SelectListItem<int> GetItem(int index) { Reads++; return new SelectListItem<int>(index, $"Item {index}"); }
        public object GetKey(int index) => index;
        public event EventHandler? Invalidated { add { } remove { } }
    }

    [TestMethod]
    public async Task ReadsOnlyTheVisibleRowsFromALargeSource()
    {
        var source = new CountingSource(100_000);
        var list = new SelectList<int>(source) { MaxVisible = 5, PrimaryColumnMinWidth = 20, PrimaryColumnMaxWidth = 20 };
        await using var app = await StartAsync(list, 40, 6);
        Assert.IsLessThan(20, source.Reads, "the first frame reads the visible rows and their overscan, not the source.");

        await OnDispatcherAsync(app, () => list.SelectedIndex = 50_000);
        await SettleAsync(app);
        Assert.IsLessThan(40, source.Reads);
        CollectionAssert.AreEqual(new[] { "  Item 49998", "  Item 49999", "→ Item 50000", "  Item 50001", "  Item 50002", "  (50001/100000)" }, Screen(app));
    }

    private sealed class MutableSource : IItemSource<SelectListItem<string>>
    {
        public List<SelectListItem<string>> Items { get; } = [];
        public int Count => Items.Count;
        public SelectListItem<string> GetItem(int index) => Items[index];
        public object GetKey(int index) => Items[index].Value;
        public event EventHandler? Invalidated;
        public void Raise() => Invalidated?.Invoke(this, EventArgs.Empty);
    }

    [TestMethod]
    public async Task ASourceChangeKeepsTheSelectedItemSelectedWhenItIsStillThere()
    {
        var source = new MutableSource();
        source.Items.AddRange([Item("a"), Item("b"), Item("c")]);
        var list = new SelectList<string>(source) { SelectedIndex = 2 };
        await using var app = await StartAsync(list, 40, 6);

        await OnDispatcherAsync(app, () => { source.Items.Insert(0, Item("z")); source.Raise(); });
        await SettleAsync(app);
        Assert.AreEqual(3, list.SelectedIndex);
        Assert.AreEqual("c", list.SelectedItem?.Value);
        CollectionAssert.AreEqual(new[] { "  z", "  a", "  b", "→ c" }, Screen(app).Where(r => r.Length > 0).ToArray());

        await OnDispatcherAsync(app, () => { source.Items.RemoveAll(i => i.Value == "c"); source.Raise(); });
        await SettleAsync(app);
        Assert.AreEqual(2, list.SelectedIndex, "when the selected item is gone the row stays where it was, within range.");
        Assert.AreEqual("b", list.SelectedItem?.Value);
    }

    [TestMethod]
    public async Task AnEmptyLabelShowsTheValue()
    {
        var list = new SelectList<string>([new SelectListItem<string>("by-value", "")]);
        await using var app = await StartAsync(list, 40, 2);

        Assert.AreEqual("→ by-value", Screen(app)[0]);
    }

    // ---- Styles -----------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task StyleOverridesReplaceTheThemeAndNullPatchesFallBackToIt()
    {
        var accent = Color.Rgb(10, 200, 30);
        var muted = Color.Rgb(90, 90, 90);
        var custom = new SelectList<string>([Item("a", "described"), Item("b", "other")]) { Styles = new SelectListStyles(Selected: new StylePatch(Foreground: accent), Description: new StylePatch(Foreground: muted)), PrimaryColumnMinWidth = 6, PrimaryColumnMaxWidth = 6 };
        await using (var app = await StartAsync(custom, 60, 3))
        {
            var frame = app.CaptureFrame();
            Assert.AreEqual(accent, frame[2, 0].Style.Foreground, "the selected row's label");
            Assert.AreEqual(accent, frame[20, 0].Style.Foreground, "the selected row's description takes the selected style too.");
            Assert.AreEqual(muted, frame[9, 1].Style.Foreground, "an unselected row's description");
        }

        var themed = new SelectList<string>([Item("a", "described"), Item("b", "other")]) { PrimaryColumnMinWidth = 6, PrimaryColumnMaxWidth = 6 };
        await using (var app = await StartAsync(themed, 60, 3))
        {
            var frame = app.CaptureFrame();
            var theme = Theme.Dark;
            Assert.AreEqual(theme.Resolve(ThemeToken.Selection).Background, frame[2, 0].Style.Background, "the selected row uses the Selection token.");
            Assert.AreEqual(theme.Resolve(ThemeToken.TextMuted).Foreground, frame[9, 1].Style.Foreground, "descriptions use TextMuted.");
        }
    }

    [TestMethod]
    public void RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new SelectList<string>((IItemSource<SelectListItem<string>>)null!));
        Assert.Throws<ArgumentNullException>(() => new SelectList<string>((IReadOnlyList<SelectListItem<string>>)null!));
        var list = new SelectList<string>(Numbered(1));
        Assert.Throws<ArgumentNullException>(() => list.Filter = null!);
        Assert.Throws<ArgumentNullException>(() => _ = new SelectList<string>(Numbered(1)) { Keybindings = null! });
    }
}
