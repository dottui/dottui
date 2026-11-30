// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.CompletionControllerTests;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>How suggestions look and respond to the pointer: inline under the text or in an overlay under the caret, label and description columns, a click applying an item.</summary>
[TestClass]
[TestCategory("acceptance:completion-popup")]
public sealed class CompletionPopupTests
{
    private static ScriptedProvider Commands() => new()
    {
        Handler = (request, _) => new(CompletionControllerTests.Prefixed(request, "/model", "/compact", "/theme", "/thinking")),
    };

    private static int ColumnOf(string row, string text)
    {
        var column = row.IndexOf(text, StringComparison.Ordinal);
        Assert.AreNotEqual(-1, column, $"'{text}' in '{row}'");
        return column;
    }

    // ---- Inline ----

    [TestMethod]
    public async Task InlineRowsSitBelowTheTextInsideTheEditorsBounds()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, width: 60, height: 8);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        var rows = Screen(app);
        Assert.AreEqual(CompletionPresentation.Inline, controller.Popup?.Presentation);
        Assert.AreEqual("/", rows[0], "the text keeps its place at the top.");
        Assert.Contains("→ /model", rows[4]);
        Assert.Contains("/compact", rows[5]);
        Assert.Contains("/theme", rows[6]);
        Assert.Contains("/thinking", rows[7], "four suggestions fit MaxVisible (5): no scroll line, and they end at the editor's bottom edge.");
        Assert.HasCount(1, editor.Children);
        Assert.AreSame(controller.Popup, editor.Children[0]);
    }

    [TestMethod]
    public async Task InlineRowsShowLabelAndDescriptionColumnsAligned()
    {
        var provider = new ScriptedProvider
        {
            Handler = (request, _) => new(new CompletionResult(
            [
                new CompletionItem("/model", "/model", "Select a model"),
                new CompletionItem("/compact", "/compact", "Summarise the conversation"),
                new CompletionItem("/x", "/x"),
            ], TextRange.FromOffsets(0, request.Caret.Offset))),
        };
        var (app, _, _) = await StartAsync(provider, width: 80, height: 8);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        var rows = Screen(app);
        var model = ColumnOf(rows[5], "Select a model");
        Assert.AreEqual(model, ColumnOf(rows[6], "Summarise the conversation"), "descriptions line up in a second column.");
        Assert.DoesNotContain("Select", rows[7], "an item without a description has only its label.");
        Assert.Contains("/x", rows[7]);
    }

    [TestMethod]
    public async Task InlineRowsLeaveAtLeastOneRowOfText()
    {
        var provider = Commands();
        var (app, editor, _) = await StartAsync(provider, width: 40, height: 3);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        var rows = Screen(app);
        Assert.AreEqual("/", rows[0]);
        Assert.Contains("→ /model", rows[1]);
        Assert.Contains("(1/4)", rows[2], "one row of suggestions and the scroll line are all there is room for.");
        Assert.AreEqual(1, editor.State.Document.LineCount);
    }

    [TestMethod]
    public async Task TheCaretStaysInTheTextAreaWhileThePopupIsOpen()
    {
        var provider = Commands();
        var (app, editor, _) = await StartAsync(provider, "first line\n", width: 40, height: 6);
        await using var _ = app;

        await TypeAsync(app, "/m");
        await WaitAsync(app);

        Assert.AreEqual(1, editor.CaretCell?.Y);
        Assert.AreEqual(2, editor.CaretCell?.X);
        var rows = Screen(app);
        Assert.AreEqual("first line", rows[0]);
        Assert.AreEqual("/m", rows[1]);
        Assert.Contains("→ /model", rows[5], "the single suggestion for '/m' takes the editor's last row.");
    }

    [TestMethod]
    public async Task ClosingTheInlinePopupGivesTheRowsBack()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 6);
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.Contains("→ /model", Screen(app)[2]);

        await PressAsync(app, "escape");
        await WaitAsync(app);

        Assert.IsFalse(controller.IsOpen);
        Assert.IsEmpty(editor.Children);
        Assert.IsTrue(Screen(app).Skip(1).All(row => row.Length == 0), "nothing is drawn below the text.");
    }

    [TestMethod]
    public async Task ClickingAnInlineSuggestionAppliesItAndKeepsFocusInTheEditor()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, width: 60, height: 8);
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        var row = Array.FindIndex(Screen(app), r => r.Contains("/theme", StringComparison.Ordinal));

        Click(app, 6, row);
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("/theme", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
        Assert.AreSame(editor, app.FocusedControl, "the popup never takes focus.");
    }

    [TestMethod]
    public async Task APressMovesTheSelectionAndAReleaseElsewhereAppliesNothing()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, width: 60, height: 8);
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);

        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(6, 6)));
        await app.PumpUntilIdleAsync();
        Assert.AreEqual("/theme", controller.SelectedItem?.Value);
        app.Mouse(new MouseEvent(MouseAction.Release, MouseButton.Left, new Point(6, 7)));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("/", TextOf(editor));
        Assert.IsTrue(controller.IsOpen);
    }

    [TestMethod]
    public async Task TheWheelMovesTheSelection()
    {
        var provider = Commands();
        var (app, _, controller) = await StartAsync(provider, width: 60, height: 8);
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);

        app.Mouse(Wheel(6, 4, -1));
        app.Mouse(Wheel(6, 4, -1));
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("/theme", controller.SelectedItem?.Value);
    }

    [TestMethod]
    public async Task ClickingTheTextAboveThePopupMovesTheCaretAndRefreshes()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 8);
        await using var _ = app;
        await TypeAsync(app, "/m");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);
        var before = provider.Requests.Count;

        Click(app, 1, 0);
        await WaitAsync(app);

        Assert.AreEqual(1, editor.State.Caret.Position.Offset);
        Assert.IsGreaterThan(before, provider.Requests.Count, "moving the caret asks again.");
        Assert.AreEqual(new Seen("/m", 1, false, CompletionTrigger.Refresh), provider.Requests[^1]);
    }

    // ---- Overlay ----

    private static CompletionController Overlay(TextEditor editor, ICompletionProvider provider) => new(editor, provider) { Presentation = CompletionPresentation.Overlay };

    private static ScriptedProvider TwoCommands() => new()
    {
        Handler = (request, _) => new(new CompletionResult([new CompletionItem("/model", "/model"), new CompletionItem("/compact", "/compact")], TextRange.FromOffsets(0, request.Caret.Offset))),
    };

    [TestMethod]
    public async Task OverlayRowsAppearBelowTheCaretCell()
    {
        var provider = Commands();
        var (app, editor, controller) = await StartAsync(provider, "see ", width: 60, height: 10, create: e => Overlay(e, provider));
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        var rows = Screen(app);
        Assert.AreEqual(CompletionPresentation.Overlay, controller.Popup?.Presentation);
        Assert.IsEmpty(editor.Children, "an overlay popup is not part of the editor.");
        Assert.AreEqual("see /", rows[0]);
        Assert.AreEqual(5, ColumnOf(rows[1], "→ /model"), "the popup's left edge is under the caret cell.");
        Assert.Contains("/compact", rows[2]);
        Assert.Contains("/thinking", rows[4]);
        Assert.AreEqual(5, rows.Count(r => r.Length > 0), "the text row and four suggestion rows are all that is drawn.");
    }

    [TestMethod]
    public async Task OverlayPopupIsAsWideAsItsContentNeeds()
    {
        var provider = TwoCommands();
        var (app, _, controller) = await StartAsync(provider, width: 60, height: 10, create: e => Overlay(e, provider));
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        Assert.AreEqual(20, controller.Popup?.Bounds.Width, "short labels and no descriptions: the 20-column minimum.");
        Assert.AreEqual(2, controller.Popup?.Bounds.Height);
    }

    [TestMethod]
    public async Task OverlayFollowsTheCaretAsYouType()
    {
        var provider = Commands();
        var (app, _, controller) = await StartAsync(provider, "ab ", width: 60, height: 10, create: e => Overlay(e, provider));
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.AreEqual(4, controller.Popup?.Bounds.X);

        await TypeAsync(app, "mo");
        await WaitAsync(app);

        var rows = Screen(app);
        Assert.IsTrue(controller.IsOpen);
        Assert.AreEqual(6, controller.Popup?.Bounds.X, "the overlay moved two columns with the caret.");
        Assert.AreEqual(6, ColumnOf(rows[1], "→ /model"));
    }

    [TestMethod]
    public async Task OverlayFlipsAboveTheCaretWhenThereIsNoRoomBelow()
    {
        var provider = TwoCommands();
        var (app, _, controller) = await StartAsync(provider, "a\nb\nc\n", width: 40, height: 4, create: e => Overlay(e, provider));
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);

        var rows = Screen(app);
        Assert.IsTrue(controller.IsOpen);
        Assert.AreEqual("/", rows[3], "the caret's own row is never covered.");
        Assert.Contains("→ /model", rows[1]);
        Assert.Contains("/compact", rows[2]);
    }

    [TestMethod]
    public async Task EscapeClosesTheOverlay()
    {
        var provider = TwoCommands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 6, create: e => Overlay(e, provider));
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.Contains("→ /model", Screen(app)[1]);

        await PressAsync(app, "escape");
        await WaitAsync(app);

        Assert.IsFalse(controller.IsOpen);
        Assert.IsNull(controller.Popup);
        Assert.AreEqual("/", TextOf(editor));
        Assert.DoesNotContain("model", string.Concat(Screen(app)));
    }

    [TestMethod]
    public async Task ClickingOutsideTheOverlayDismissesIt()
    {
        var provider = TwoCommands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 8, create: e => Overlay(e, provider));
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        Click(app, 30, 6);
        await WaitAsync(app);

        Assert.IsFalse(controller.IsOpen, "an outside click closes the non-modal overlay, and the controller follows.");
        Assert.DoesNotContain("compact", string.Concat(Screen(app)));
        Assert.AreSame(editor, app.FocusedControl);
    }

    [TestMethod]
    public async Task ClickingAnOverlaySuggestionAppliesItAndKeepsFocusInTheEditor()
    {
        var provider = TwoCommands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 8, create: e => Overlay(e, provider));
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);
        var row = Array.FindIndex(Screen(app), r => r.Contains("/compact", StringComparison.Ordinal));

        Click(app, 3, row);
        await WaitAsync(app);

        Assert.AreEqual("/compact", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
        Assert.AreSame(editor, app.FocusedControl);
        Assert.DoesNotContain("→", string.Concat(Screen(app)));
    }

    [TestMethod]
    public async Task OverlayKeysDriveThePopupLikeInlineOnes()
    {
        var provider = TwoCommands();
        var (app, editor, controller) = await StartAsync(provider, width: 40, height: 8, create: e => Overlay(e, provider));
        await using var _ = app;
        await TypeAsync(app, "/");
        await WaitAsync(app);

        await PressAsync(app, "down");
        await WaitAsync(app);
        Assert.Contains("→ /compact", string.Join('\n', Screen(app)));
        await PressAsync(app, "enter");

        Assert.AreEqual("/compact", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    // ---- The popup control on its own ----

    private static CompletionItem[] Items(int count) => [.. Enumerable.Range(0, count).Select(i => new CompletionItem($"v{i}", $"label{i}"))];

    [TestMethod]
    public void SetItemsReplacesTheRowsAndSelects()
    {
        var popup = new CompletionPopup();
        Assert.IsEmpty(popup.Items);
        Assert.IsNull(popup.SelectedItem);
        Assert.AreEqual(0, popup.SelectedIndex);

        popup.SetItems(Items(4), 2);
        Assert.HasCount(4, popup.Items);
        Assert.AreEqual(2, popup.SelectedIndex);
        Assert.AreEqual("v2", popup.SelectedItem?.Value);

        popup.SetItems(Items(2), 9);
        Assert.AreEqual(1, popup.SelectedIndex, "the selection is clamped to the rows that exist.");
        popup.SetItems([]);
        Assert.IsNull(popup.SelectedItem);
        Assert.Throws<ArgumentNullException>(() => popup.SetItems(null!));
    }

    [TestMethod]
    public void MoveSelectionWrapsInBothDirections()
    {
        var popup = new CompletionPopup();
        popup.MoveSelection(1);
        popup.SetItems(Items(3));

        popup.MoveSelection(-1);
        Assert.AreEqual(2, popup.SelectedIndex);
        popup.MoveSelection(1);
        Assert.AreEqual(0, popup.SelectedIndex);
        popup.MoveSelection(4);
        Assert.AreEqual(1, popup.SelectedIndex);
        popup.MoveSelection(-5);
        Assert.AreEqual(2, popup.SelectedIndex);
    }

    [TestMethod]
    public void MeasureAsksForTheRowsAndAScrollLine()
    {
        var popup = new CompletionPopup { MaxVisible = 5 };
        popup.SetItems(Items(3));
        Assert.AreEqual(3, popup.Measure(new MeasureConstraint(80, 20)).Height);
        popup.SetItems(Items(8));
        Assert.AreEqual(6, popup.Measure(new MeasureConstraint(80, 20)).Height, "five rows and the (1/8) line.");
        popup.MaxVisible = 3;
        Assert.AreEqual(4, popup.Measure(new MeasureConstraint(80, 20)).Height);
        Assert.AreEqual(2, popup.Measure(new MeasureConstraint(80, 2)).Height, "never more than offered.");
    }

    [TestMethod]
    public void InlineWidthIsTheOfferedWidth()
    {
        var popup = new CompletionPopup(CompletionPresentation.Inline);
        popup.SetItems(Items(2));
        Assert.AreEqual(77, popup.Measure(new MeasureConstraint(77, 10)).Width);
        Assert.AreEqual(60, popup.Measure(new MeasureConstraint(null, null)).Width);
    }

    [TestMethod]
    public void OverlayWidthFollowsTheContentWithinItsLimits()
    {
        var plain = new CompletionPopup(CompletionPresentation.Overlay);
        plain.SetItems(Items(2));
        Assert.AreEqual(20, plain.Measure(new MeasureConstraint(100, 10)).Width, "the minimum.");

        var wide = new CompletionPopup(CompletionPresentation.Overlay);
        wide.SetItems([new CompletionItem("v", new string('x', 30))]);
        Assert.AreEqual(34, wide.Measure(new MeasureConstraint(100, 10)).Width, "cursor, label, and two spare columns.");

        var described = new CompletionPopup(CompletionPresentation.Overlay);
        described.SetItems([new CompletionItem("v", "short", "What it does")]);
        Assert.AreEqual(50, described.Measure(new MeasureConstraint(100, 10)).Width, "room for the description column.");

        var limited = new CompletionPopup(CompletionPresentation.Overlay) { MaxWidth = 30 };
        limited.SetItems([new CompletionItem("v", "short", "What it does")]);
        Assert.AreEqual(30, limited.Measure(new MeasureConstraint(100, 10)).Width, "MaxWidth caps it.");
        Assert.AreEqual(25, limited.Measure(new MeasureConstraint(25, 10)).Width, "so does the space offered.");
    }
}
