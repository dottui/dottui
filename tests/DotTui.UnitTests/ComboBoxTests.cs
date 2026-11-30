// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:combo-box")]
public sealed class ComboBoxTests
{
    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task PressAsync(TestApplication app, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        app.SendKey(new KeyEvent(key, modifiers));
        await SettleAsync(app);
    }

    private static async Task TypeAsync(TestApplication app, string text)
    {
        app.TypeText(text);
        await SettleAsync(app);
    }

    private static string[] Rows(TestApplication app)
    {
        var frame = app.CaptureFrame();
        var rows = new string[frame.Size.Height];
        for (var y = 0; y < rows.Length; y++)
        {
            var text = new System.Text.StringBuilder();
            for (var x = 0; x < frame.Size.Width; x++) text.Append(frame[x, y].Glyph);
            rows[y] = text.ToString();
        }
        return rows;
    }

    private static async Task<(TestApplication App, ComboBox<string> Combo)> StartAsync(IReadOnlyList<string> items, bool allowFreeText = true)
    {
        var combo = new ComboBox<string> { Items = items, AllowFreeText = allowFreeText };
        var app = new TestApplication(new Column([combo, new Label("below")]), new Size(30, 14));
        app.SendKey(new KeyEvent(Key.Tab));
        await SettleAsync(app);
        return (app, combo);
    }

    private static readonly string[] Fruit = ["apple", "apricot", "banana", "grape"];

    [TestMethod]
    public async Task TypingFiltersBySubsequenceAndOpensTheDropDown()
    {
        var (app, combo) = await StartAsync(Fruit);
        await using var _ = app;
        await TypeAsync(app, "ap");

        Assert.IsTrue(combo.IsDropDownOpen);
        var screen = string.Join('\n', Rows(app));
        Assert.Contains("apple", screen);
        Assert.Contains("apricot", screen);
        Assert.Contains("grape", screen, "g-r-a-p-e contains a then p");
        Assert.DoesNotContain("banana", screen);
    }

    [TestMethod]
    public async Task EnterPicksTheBestMatchAndRaisesSelectionChanged()
    {
        var (app, combo) = await StartAsync(Fruit);
        await using var _ = app;
        var raised = new List<string?>();
        combo.SelectionChanged += raised.Add;

        await TypeAsync(app, "gr");
        await PressAsync(app, Key.Enter);

        Assert.AreEqual("grape", combo.SelectedItem);
        Assert.AreEqual("grape", combo.Text);
        Assert.IsFalse(combo.IsDropDownOpen);
        CollectionAssert.AreEqual(new string?[] { "grape" }, raised);
    }

    [TestMethod]
    public async Task DropDownOrdersMatchesByPiFuzzyScore()
    {
        // pi scores for "a": "Alpha" -15 (match at index 0), "Zulu Alpha" -9.5 (word start at 5), "Yankee Alpha" +0.1 (mid-word).
        // The previous integer scorer put "Zulu Alpha" ahead of "Alpha" on a tie.
        var (app, _) = await StartAsync(["Zulu Alpha", "Yankee Alpha", "Alpha"]);
        await using var _ = app;
        await TypeAsync(app, "a");

        var order = Rows(app)
            .Where(r => r.Contains("Alpha", StringComparison.Ordinal))
            .Select(r => r.Contains("Zulu", StringComparison.Ordinal) ? "Zulu" : r.Contains("Yankee", StringComparison.Ordinal) ? "Yankee" : "Alpha")
            .ToArray();
        CollectionAssert.AreEqual(new[] { "Alpha", "Zulu", "Yankee" }, order);
    }

    [TestMethod]
    public async Task DownOpensWithEveryItemAndArrowsMoveTheHighlight()
    {
        var (app, combo) = await StartAsync(Fruit);
        await using var _ = app;
        await PressAsync(app, Key.Down);
        Assert.IsTrue(combo.IsDropDownOpen);
        Assert.Contains("banana", string.Join('\n', Rows(app)));

        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Down);
        await PressAsync(app, Key.Up);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual("apricot", combo.SelectedItem, "from the first item: Down, Down, Up lands on the second");
    }

    [TestMethod]
    public async Task AtMostEightRowsAreShownAndEscapeClosesWithoutPicking()
    {
        var items = Enumerable.Range(1, 12).Select(i => $"item{i:00}").ToArray();
        var (app, combo) = await StartAsync(items);
        await using var _ = app;
        await PressAsync(app, Key.Down, KeyModifiers.Alt);
        var rows = Rows(app);
        Assert.AreEqual(8, rows.Count(r => r.Contains("item", StringComparison.Ordinal)));
        Assert.DoesNotContain("item09", string.Join('\n', rows));

        await PressAsync(app, Key.Escape);
        Assert.IsFalse(combo.IsDropDownOpen);
        Assert.IsNull(combo.SelectedItem);
        Assert.DoesNotContain("item01", string.Join('\n', Rows(app)));
    }

    [TestMethod]
    public async Task FreeTextIsAcceptedWhenAllowedAndClearsThePick()
    {
        var (app, combo) = await StartAsync(Fruit);
        await using var _ = app;
        var raised = new List<string?>();
        await TypeAsync(app, "ba");
        await PressAsync(app, Key.Enter);
        combo.SelectionChanged += raised.Add;
        Assert.AreEqual("banana", combo.SelectedItem);

        for (var i = 0; i < 6; i++) await PressAsync(app, Key.Backspace);
        await TypeAsync(app, "kiwi");
        await PressAsync(app, Key.Escape);
        await PressAsync(app, Key.Enter);
        Assert.AreEqual("kiwi", combo.Text);
        Assert.IsNull(combo.SelectedItem);
        CollectionAssert.AreEqual(new string?[] { null }, raised);
    }

    [TestMethod]
    public async Task WithoutFreeTextLeavingTheFieldRestoresTheLastPick()
    {
        var (app, combo) = await StartAsync(Fruit, allowFreeText: false);
        await using var _ = app;
        await TypeAsync(app, "gr");
        await PressAsync(app, Key.Enter);
        Assert.AreEqual("grape", combo.Text);

        for (var i = 0; i < 5; i++) await PressAsync(app, Key.Backspace);
        await TypeAsync(app, "zzz");
        await PressAsync(app, Key.Escape);
        Assert.AreEqual("zzz", combo.Text);
        app.Application.SetFocus(null);
        await SettleAsync(app);
        Assert.AreEqual("grape", combo.Text, "text that matches no item reverts when focus leaves");
    }

    [TestMethod]
    public async Task ClickingADropDownRowPicksIt()
    {
        var (app, combo) = await StartAsync(Fruit);
        await using var _ = app;
        await PressAsync(app, Key.Down);
        var rows = Rows(app);
        var y = Array.FindIndex(rows, r => r.Contains("banana", StringComparison.Ordinal));
        Assert.IsTrue(y >= 0);
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(rows[y].IndexOf("banana", StringComparison.Ordinal) + 1, y)));
        await SettleAsync(app);
        Assert.AreEqual("banana", combo.SelectedItem);
        Assert.IsFalse(combo.IsDropDownOpen);
    }
}
