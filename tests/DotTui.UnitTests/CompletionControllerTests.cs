// SPDX-License-Identifier: MIT

using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DotTui.UnitTests.ScrollViewTestSupport;
using DotTui.Editing;
using DotTui.Input;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>The mechanics of <see cref="CompletionController"/>: when it asks, what it drops, how keys drive it. What a provider suggests stays the provider's business.</summary>
[TestClass]
[TestCategory("acceptance:completion-popup")]
public sealed class CompletionControllerTests
{
    internal sealed record Seen(string Text, int Caret, bool Force, CompletionTrigger Trigger);

    internal class ScriptedProvider : ICompletionProvider
    {
        public IReadOnlyList<char> TriggerCharacters { get; init; } = ['/'];

        public List<Seen> Requests { get; } = [];

        public Func<CompletionRequest, CancellationToken, ValueTask<CompletionResult?>> Handler { get; set; } = (request, _) => new(Prefixed(request, "/model", "/compact", "/theme"));

        public ValueTask<CompletionResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(new Seen(TextOf(request.Snapshot, request.Snapshot.Length), request.Caret.Offset, request.Force, request.Trigger));
            return Handler(request, cancellationToken);
        }
    }

    private sealed class SpacedProvider : ScriptedProvider, ICompletionProvider
    {
        EditorCommand ICompletionProvider.Apply(CompletionItem item, CompletionResult result, EditorState state) =>
            new ReplaceRanges([new TextEdit(result.ReplaceRange, item.Value + " ")]);
    }

    internal static string TextOf(TextSnapshot snapshot, int length)
    {
        var buffer = new char[length];
        snapshot.CopyTo(TextRange.FromOffsets(0, length), buffer);
        return new string(buffer);
    }

    internal static string TextOf(TextEditor editor)
    {
        using var snapshot = editor.State.Document.Snapshot();
        return TextOf(snapshot, snapshot.Length);
    }

    /// <summary>The items whose value starts with the word before the caret (from its last '/'), replacing that word; null when none does. What a slash-command provider does.</summary>
    internal static CompletionResult? Prefixed(CompletionRequest request, params string[] values)
    {
        var text = TextOf(request.Snapshot, request.Caret.Offset);
        var start = Math.Max(0, text.LastIndexOf('/'));
        var prefix = text[start..];
        var items = values.Where(v => v.StartsWith(prefix, StringComparison.Ordinal)).Select(v => new CompletionItem(v, v, $"describes {v}")).ToArray();
        return items.Length == 0 ? null : new CompletionResult(items, TextRange.FromOffsets(start, request.Caret.Offset));
    }

    internal static CompletionResult Result(int replaceEnd, params string[] values) =>
        new([.. values.Select(v => new CompletionItem(v, v))], TextRange.FromOffsets(0, replaceEnd));

    internal static async Task<(TestApplication App, TextEditor Editor, CompletionController Controller)> StartAsync(
        ICompletionProvider provider, string text = "", int width = 40, int height = 8, Func<TextEditor, CompletionController>? create = null, TextEditor? editor = null)
    {
        editor ??= new TextEditor(new EditorState(new TextDocument(text)));
        var controller = create is null ? new CompletionController(editor, provider) : create(editor);
        var app = new TestApplication(editor, new Size(width, height));
        await OnDispatcherAsync(app, () => app.Application.SetFocus(editor));
        await SettleAsync(app);
        if (text.Length > 0) await OnDispatcherAsync(app, () => editor.State.Apply(new Move(MoveDirection.DocumentEnd)));
        await SettleAsync(app);
        return (app, editor, controller);
    }

    internal static async Task TypeAsync(TestApplication app, string text)
    {
        app.TypeText(text);
        await app.PumpUntilIdleAsync();
    }

    internal static async Task PressAsync(TestApplication app, string id)
    {
        app.Press(id);
        await app.PumpUntilIdleAsync();
    }

    /// <summary>Advances the manual clock by <paramref name="milliseconds"/> (default: past the debounce) and lets the work it releases finish.</summary>
    internal static async Task WaitAsync(TestApplication app, int milliseconds = 30)
    {
        app.Advance(TimeSpan.FromMilliseconds(milliseconds));
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(40));
        await app.PumpUntilIdleAsync();
    }

    // ---- Opening ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > debounces @ autocomplete while typing
    [TestMethod]
    public async Task DebouncesAutocompleteWhileTyping()
    {
        var provider = new ScriptedProvider();
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        Assert.IsEmpty(provider.Requests, "the provider is not asked before the debounce has passed.");
        app.Advance(TimeSpan.FromMilliseconds(19));
        await app.PumpUntilIdleAsync();
        Assert.IsEmpty(provider.Requests);
        Assert.IsFalse(controller.IsOpen);

        app.Advance(TimeSpan.FromMilliseconds(1));
        await app.PumpUntilIdleAsync();
        Assert.HasCount(1, provider.Requests);
        Assert.AreEqual(new Seen("/", 1, false, CompletionTrigger.Typed), provider.Requests[0]);
        Assert.IsTrue(controller.IsOpen);
        Assert.IsNotNull(editor.Completion);
    }

    [TestMethod]
    public async Task ABurstOfKeysMakesOneRequestForTheFinalText()
    {
        var provider = new ScriptedProvider();
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await TypeAsync(app, "m");
        await TypeAsync(app, "o");
        await WaitAsync(app);

        Assert.HasCount(1, provider.Requests, "each keystroke restarts the debounce and cancels the one before.");
        Assert.AreEqual(new Seen("/mo", 3, false, CompletionTrigger.Typed), provider.Requests[0]);
        Assert.AreEqual("/model", controller.SelectedItem?.Value);
    }

    [TestMethod]
    public async Task OnlyTriggerCharactersOpenThePopup()
    {
        var provider = new ScriptedProvider { TriggerCharacters = ['@', '#'], Handler = (request, _) => new(Result(request.Caret.Offset, "@main.ts")) };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "hello /");
        await WaitAsync(app);
        Assert.IsEmpty(provider.Requests, "'/' is not one of this provider's trigger characters.");

        await TypeAsync(app, "@");
        await WaitAsync(app);
        Assert.HasCount(1, provider.Requests);
        Assert.IsTrue(controller.IsOpen);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > does not trigger autocomplete during single-line paste
    [TestMethod]
    public async Task DoesNotTriggerAutocompleteDuringSingleLinePaste()
    {
        var provider = new ScriptedProvider();
        var (app, editor, _) = await StartAsync(provider);
        await using var _ = app;

        await OnDispatcherAsync(app, () => editor.State.Apply(new InsertText("/mo", InsertKind.Paste)));
        await WaitAsync(app);
        Assert.IsEmpty(provider.Requests);
    }

    [TestMethod]
    public async Task TheOpenCompletionEffectOpensThePopup()
    {
        var provider = new ScriptedProvider();
        var (app, editor, controller) = await StartAsync(provider, "/m");
        await using var _ = app;

        await app.Application.Dispatcher.InvokeAsync(() => new ValueTask(editor.RunEffectAsync(new OpenCompletionEffect())));
        await WaitAsync(app);

        Assert.HasCount(1, provider.Requests);
        Assert.AreEqual(new Seen("/m", 2, false, CompletionTrigger.Typed), provider.Requests[0]);
        Assert.IsTrue(controller.IsOpen);
    }

    [TestMethod]
    public async Task ReadOnlyEditorsNeverOpenThePopup()
    {
        var provider = new ScriptedProvider();
        var readOnly = new TextEditor(new EditorState(new TextDocument("/m")) { ReadOnly = true });
        var (app, _, controller) = await StartAsync(provider, editor: readOnly);
        await using var _ = app;

        await OnDispatcherAsync(app, () => controller.Open(force: true));
        await PressAsync(app, "tab");
        await WaitAsync(app);
        Assert.IsEmpty(provider.Requests);
        Assert.IsFalse(controller.IsOpen);
    }

    // ---- Force (Tab) ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > shows menu when force-file has multiple suggestions
    [TestMethod]
    public async Task ShowsMenuWhenForceFileHasMultipleSuggestions()
    {
        var provider = new ScriptedProvider
        {
            TriggerCharacters = [],
            Handler = (request, _) => new(request.Force && TextOf(request.Snapshot, request.Caret.Offset) == "src" ? Result(3, "src/", "src.txt") : null),
        };
        var (app, editor, controller) = await StartAsync(provider, "src");
        await using var _ = app;

        await PressAsync(app, "tab");
        Assert.HasCount(1, provider.Requests, "a forced request does not wait for the debounce.");
        Assert.AreEqual(new Seen("src", 3, true, CompletionTrigger.Forced), provider.Requests[0]);
        Assert.AreEqual("src", TextOf(editor));
        Assert.IsTrue(controller.IsOpen);

        await PressAsync(app, "tab");
        Assert.AreEqual("src/", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > auto-applies single force-file suggestion without showing menu
    [TestMethod]
    public async Task AutoAppliesSingleForceFileSuggestionWithoutShowingMenu()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(request.Force ? Result(4, "Workspace/") : null) };
        var (app, editor, controller) = await StartAsync(provider, "Work");
        await using var _ = app;

        await PressAsync(app, "tab");
        Assert.AreEqual("Workspace/", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
        Assert.IsNull(controller.Popup);

        await PressAsync(app, "ctrl+z");
        Assert.AreEqual("Work", TextOf(editor), "undo restores the text before the completion.");
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > keeps suggestions open when typing in force mode (Tab-triggered)
    [TestMethod]
    public async Task KeepsSuggestionsOpenWhenTypingInForceModeTabTriggered()
    {
        string[] files = ["readme.md", "package.json", "src/", "dist/"];
        var provider = new ScriptedProvider
        {
            TriggerCharacters = [],
            Handler = (request, _) =>
            {
                var prefix = TextOf(request.Snapshot, request.Caret.Offset);
                var kept = files.Where(f => f.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
                return new(request.Force && kept.Length > 0 ? Result(request.Caret.Offset, kept) : null);
            },
        };
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await PressAsync(app, "tab");
        Assert.IsTrue(controller.IsOpen);
        Assert.HasCount(4, controller.Items);

        await TypeAsync(app, "r");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);
        Assert.AreEqual(new Seen("r", 1, true, CompletionTrigger.Refresh), provider.Requests[^1], "a refresh keeps the force mode the popup was opened with.");
        Assert.HasCount(1, controller.Items);

        await TypeAsync(app, "e");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        await PressAsync(app, "tab");
        Assert.AreEqual("readme.md", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    // ---- Cancellation and stale answers ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > aborts active @ autocomplete when typing continues
    [TestMethod]
    public async Task AbortsActiveAutocompleteWhenTypingContinues()
    {
        var tokens = new List<CancellationToken>();
        var provider = new ScriptedProvider
        {
            Handler = async (_, token) =>
            {
                tokens.Add(token);
                await Task.Delay(Timeout.Infinite, token);
                return null;
            },
        };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.HasCount(1, tokens);
        Assert.IsFalse(tokens[0].IsCancellationRequested);

        await TypeAsync(app, "m");
        Assert.IsTrue(tokens[0].IsCancellationRequested, "typing supersedes the request that is still running.");
        await WaitAsync(app);
        Assert.HasCount(2, tokens);
        Assert.IsFalse(controller.IsOpen);

        await OnDispatcherAsync(app, controller.Close);
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(tokens[1].IsCancellationRequested, "closing cancels the pending request.");
    }

    [TestMethod]
    public async Task ResultsOfASupersededRequestAreDropped()
    {
        var gates = new List<TaskCompletionSource<CompletionResult?>>();
        var provider = new ScriptedProvider
        {
            Handler = (_, _) =>
            {
                var gate = new TaskCompletionSource<CompletionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return new(gate.Task);
            },
        };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await OnDispatcherAsync(app, () => controller.Open(force: true));
        await app.PumpUntilIdleAsync();
        Assert.HasCount(1, gates);

        await TypeAsync(app, "a");
        Assert.HasCount(2, gates, "the keystroke asks again at once (a forced request does not debounce).");

        gates[1].SetResult(Result(1, "alpha", "apple"));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "alpha", "apple" }, controller.Items.Select(i => i.Value).ToArray());

        gates[0].SetResult(Result(0, "stale-one", "stale-two"));
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "alpha", "apple" }, controller.Items.Select(i => i.Value).ToArray(), "the older request's answer arrives last and is ignored.");
    }

    [TestMethod]
    public async Task AnAnswerForTextThatHasChangedIsDropped()
    {
        var gates = new List<TaskCompletionSource<CompletionResult?>>();
        var provider = new ScriptedProvider
        {
            Handler = (_, _) =>
            {
                var gate = new TaskCompletionSource<CompletionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return new(gate.Task);
            },
        };
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await OnDispatcherAsync(app, () => controller.Open(force: true));
        await app.PumpUntilIdleAsync();
        // The document changes behind the controller's back and the answer lands before anything has noticed.
        await OnDispatcherAsync(app, () =>
        {
            editor.State.Apply(new InsertText("x"));
            gates[0].SetResult(Result(0, "one"));
        });
        await app.PumpUntilIdleAsync();
        await OnDispatcherAsync(app, editor.Invalidate);
        Assert.IsFalse(controller.IsOpen, "the answer was computed for different text.");

        await SettleAsync(app);
        Assert.HasCount(2, gates, "the change is noticed on the next frame and asked about again.");
        gates[1].SetResult(Result(1, "xylophone", "xenon"));
        await app.PumpUntilIdleAsync();
        Assert.IsTrue(controller.IsOpen);
    }

    // ---- Closing ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > hides autocomplete when backspacing slash command to empty
    [TestMethod]
    public async Task HidesAutocompleteWhenBackspacingSlashCommandToEmpty()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(request.Caret.Offset == 0 ? null : Prefixed(request, "/model", "/compact")) };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        await PressAsync(app, "backspace");
        await WaitAsync(app);
        Assert.IsFalse(controller.IsOpen, "an empty prefix matches nothing for this provider.");
        Assert.IsNull(controller.Popup);
    }

    [TestMethod]
    public async Task AnEmptyAnswerClosesAnOpenPopup()
    {
        var provider = new ScriptedProvider();
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);
        provider.Handler = (request, _) => new(new CompletionResult([], TextRange.FromOffsets(0, request.Caret.Offset)));

        await TypeAsync(app, "z");
        await WaitAsync(app);
        Assert.IsFalse(controller.IsOpen);
    }

    [TestMethod]
    public async Task EscapeClosesWithoutApplyingAndIsConsumed()
    {
        var provider = new ScriptedProvider();
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/m");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        await PressAsync(app, "escape");
        await WaitAsync(app);
        Assert.IsFalse(controller.IsOpen);
        Assert.AreEqual("/m", TextOf(editor));
        Assert.AreSame(editor, app.FocusedControl, "Escape was used up closing the popup.");
    }

    [TestMethod]
    public async Task ATypedTriggerThatYieldsNothingLeavesNothingOpen()
    {
        var provider = new ScriptedProvider { Handler = (_, _) => new((CompletionResult?)null) };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.HasCount(1, provider.Requests);
        Assert.IsFalse(controller.IsOpen);
    }

    [TestMethod]
    public async Task AProviderThatThrowsClosesThePopup()
    {
        var provider = new ScriptedProvider();
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);
        provider.Handler = (_, _) => throw new InvalidOperationException("the index is gone");

        await TypeAsync(app, "m");
        await WaitAsync(app);
        Assert.IsFalse(controller.IsOpen);
    }

    // ---- Keys ----

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > applies exact typed slash-argument value on Enter even when first item is highlighted
    [TestMethod]
    public async Task AppliesExactTypedSlashArgumentValueOnEnterEvenWhenFirstItemIsHighlighted()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, "/theme-dark", "/theme", "/themes")) };
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/theme");
        await WaitAsync(app);
        Assert.AreEqual("/theme", controller.SelectedItem?.Value, "an item equal to the text being replaced wins over the first item.");

        await PressAsync(app, "enter");
        Assert.AreEqual("/theme", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Autocomplete > selects first prefix match on Enter when typed arg is not exact match
    [TestMethod]
    public async Task SelectsFirstPrefixMatchOnEnterWhenTypedArgIsNotExactMatch()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, "/other", "/theme-dark", "/theme-light")) };
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/theme");
        await WaitAsync(app);
        Assert.AreEqual("/theme-dark", controller.SelectedItem?.Value, "otherwise the first item starting with the text being replaced.");

        await PressAsync(app, "enter");
        Assert.AreEqual("/theme-dark", TextOf(editor));
    }

    [TestMethod]
    public async Task TheFirstSuggestionIsSelectedWhenNoneMatchesTheTypedText()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, "alpha", "beta")) };
        var (app, _, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/z");
        await WaitAsync(app);

        Assert.AreEqual("alpha", controller.SelectedItem?.Value);
    }

    [TestMethod]
    public async Task UpAndDownMoveTheSelectionAndWrapAndTabAppliesIt()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, "/aa", "/ab", "/ac")) };
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/a");
        await WaitAsync(app);
        Assert.AreEqual("/aa", controller.SelectedItem?.Value);

        await PressAsync(app, "up");
        Assert.AreEqual("/ac", controller.SelectedItem?.Value, "Up wraps from the first to the last.");
        await PressAsync(app, "down");
        Assert.AreEqual("/aa", controller.SelectedItem?.Value, "Down wraps from the last to the first.");
        await PressAsync(app, "down");
        Assert.AreEqual("/ab", controller.SelectedItem?.Value);
        Assert.AreEqual("/a", TextOf(editor), "navigating does not move the caret or change the text.");

        await PressAsync(app, "tab");
        Assert.AreEqual("/ab", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    [TestMethod]
    public async Task EnterAppliesTheSelectedSuggestionInsteadOfInsertingANewline()
    {
        var provider = new ScriptedProvider();
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/mo");
        await WaitAsync(app);
        await PressAsync(app, "enter");

        Assert.AreEqual("/model", TextOf(editor));
        Assert.IsFalse(controller.IsOpen);
    }

    [TestMethod]
    public async Task ApplyingASuggestionIsOneUndoStep()
    {
        var provider = new ScriptedProvider();
        var (app, editor, _) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/mo");
        await WaitAsync(app);
        await PressAsync(app, "tab");
        Assert.AreEqual("/model", TextOf(editor));

        await PressAsync(app, "ctrl+z");
        Assert.AreEqual("/mo", TextOf(editor));
    }

    // pi: packages/tui/test/editor.test.ts > Editor component > Undo > undoes autocomplete
    [TestMethod]
    public async Task UndoesAutocomplete()
    {
        var provider = new ScriptedProvider();
        var (app, editor, _) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        await PressAsync(app, "tab");
        Assert.AreEqual("/model", TextOf(editor));
        await PressAsync(app, "ctrl+z");
        Assert.AreEqual("/", TextOf(editor));
        await PressAsync(app, "ctrl+shift+z");
        Assert.AreEqual("/model", TextOf(editor));
    }

    [TestMethod]
    public async Task AProviderCanTurnAnItemIntoItsOwnCommand()
    {
        var provider = new SpacedProvider();
        var (app, editor, _) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/mo");
        await WaitAsync(app);
        await PressAsync(app, "tab");

        Assert.AreEqual("/model ", TextOf(editor));
    }

    [TestMethod]
    public async Task TheDefaultApplyReplacesTheRangeAndLeavesTheCaretAfterIt()
    {
        var provider = new ScriptedProvider { Handler = (_, _) => new(new CompletionResult([new CompletionItem("world", "world")], TextRange.FromOffsets(6, 8))) };
        var (app, editor, _) = await StartAsync(provider, "hello wo!");
        await using var _ = app;
        await OnDispatcherAsync(app, () => editor.State.Apply(new SetCaret(new TextCaret(new TextPosition(8)))));
        await SettleAsync(app);

        await PressAsync(app, "tab");
        await WaitAsync(app);

        Assert.AreEqual("hello world!", TextOf(editor));
        Assert.AreEqual(11, editor.State.Caret.Position.Offset);
    }

    [TestMethod]
    public async Task SuggestionsForTextThatHasSinceChangedAreNotApplied()
    {
        var provider = new ScriptedProvider();
        var (app, editor, controller) = await StartAsync(provider);
        await using var _ = app;

        await TypeAsync(app, "/mo");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        await TypeAsync(app, "x");
        await PressAsync(app, "enter");

        Assert.IsFalse(controller.IsOpen, "the suggestions describe '/mo', not '/mox'.");
        Assert.AreEqual("/mox\n", TextOf(editor), "Enter then behaves as it does with no popup.");
    }

    [TestMethod]
    public async Task KeysAreRebindableThroughTheRegistry()
    {
        var registry = new KeybindingRegistry([]);
        CompletionKeybindings.Define(registry);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>>
        {
            [CompletionKeybindings.Accept] = [KeyChord.Parse("ctrl+y")],
            [CompletionKeybindings.Down] = [KeyChord.Parse("ctrl+n")],
        });
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, "/aa", "/ab")) };
        var (app, editor, controller) = await StartAsync(provider, create: e => new CompletionController(e, provider, registry));
        await using var _ = app;

        await TypeAsync(app, "/a");
        await WaitAsync(app);
        await PressAsync(app, "ctrl+n");
        Assert.AreEqual("/ab", controller.SelectedItem?.Value);
        await PressAsync(app, "enter");
        Assert.AreEqual("/a\n", TextOf(editor), "Enter no longer accepts: it was rebound, and the popup closes only on text it cannot trust.");
    }

    [TestMethod]
    public async Task ARebindAcceptKeyAppliesTheSuggestion()
    {
        var registry = new KeybindingRegistry([]);
        CompletionKeybindings.Define(registry);
        registry.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [CompletionKeybindings.Accept] = [KeyChord.Parse("ctrl+y")] });
        var provider = new ScriptedProvider();
        var (app, editor, _) = await StartAsync(provider, create: e => new CompletionController(e, provider, registry));
        await using var _ = app;

        await TypeAsync(app, "/mo");
        await WaitAsync(app);
        await PressAsync(app, "ctrl+y");

        Assert.AreEqual("/model", TextOf(editor));
    }

    [TestMethod]
    public void TheDefaultKeysAreRegistered()
    {
        var registry = new KeybindingRegistry([]);
        CompletionKeybindings.Define(registry);

        var expected = new (string Id, string[] Keys)[]
        {
            (CompletionKeybindings.Up, ["up"]),
            (CompletionKeybindings.Down, ["down"]),
            (CompletionKeybindings.Accept, ["tab", "enter"]),
            (CompletionKeybindings.Cancel, ["escape"]),
        };
        foreach (var (id, keys) in expected)
            CollectionAssert.AreEqual(keys.Select(KeyChord.Parse).ToArray(), registry.GetKeys(id).ToArray(), id);
        Assert.Throws<ArgumentNullException>(() => CompletionKeybindings.Define(null!));
    }

    // ---- Presentation settings, construction ----

    [TestMethod]
    public async Task MaxVisibleLimitsTheRowsAndAddsAScrollLine()
    {
        var provider = new ScriptedProvider { Handler = (request, _) => new(Result(request.Caret.Offset, [.. Enumerable.Range(0, 8).Select(i => $"/item{i}")])) };
        var (app, _, controller) = await StartAsync(provider, create: e => new CompletionController(e, provider) { MaxVisible = 3 });
        await using var _ = app;

        await TypeAsync(app, "/");
        await WaitAsync(app);
        var rows = Screen(app);
        Assert.HasCount(8, controller.Items);
        Assert.AreEqual(3, controller.MaxVisible);
        Assert.Contains("→ /item0", rows[4]);
        Assert.Contains("/item1", rows[5]);
        Assert.Contains("/item2", rows[6]);
        Assert.Contains("(1/8)", rows[7]);

        await OnDispatcherAsync(app, () => controller.MaxVisible = 2);
        await SettleAsync(app);
        rows = Screen(app);
        Assert.Contains("→ /item0", rows[5]);
        Assert.Contains("(1/8)", rows[7]);
        Assert.AreEqual(string.Empty, rows[4], "the freed row is empty text area again.");
    }

    [TestMethod]
    public async Task ClosingWhenTheEditorIsUnmountedAndReattachingStartsClean()
    {
        var provider = new ScriptedProvider();
        var holder = new Column();
        var editor = new TextEditor(new EditorState(new TextDocument(string.Empty)));
        holder.Add(editor);
        var controller = new CompletionController(editor, provider);
        await using var app = new TestApplication(holder, new Size(40, 8));
        await OnDispatcherAsync(app, () => app.Application.SetFocus(editor));
        await SettleAsync(app);

        await TypeAsync(app, "/");
        await WaitAsync(app);
        Assert.IsTrue(controller.IsOpen);

        await OnDispatcherAsync(app, () => holder.Remove(editor));
        await SettleAsync(app);
        Assert.IsFalse(controller.IsOpen);
        Assert.IsEmpty(editor.Children, "the inline popup left with the editor.");
    }

    [TestMethod]
    public void ConstructionValidatesItsArguments()
    {
        var editor = new TextEditor(new EditorState(new TextDocument(string.Empty)));
        var provider = new ScriptedProvider();
        Assert.Throws<ArgumentNullException>(() => new CompletionController(null!, provider));
        Assert.Throws<ArgumentNullException>(() => new CompletionController(editor, null!));

        var controller = new CompletionController(editor, provider);
        Assert.AreSame(controller, editor.Completion);
        Assert.AreSame(editor, controller.Editor);
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), controller.Debounce);
        Assert.AreEqual(5, controller.MaxVisible);
        Assert.AreEqual(CompletionPresentation.Inline, controller.Presentation);
        Assert.IsFalse(controller.IsOpen);
        Assert.IsEmpty(controller.Items);
        Assert.IsNull(controller.SelectedItem);
        Assert.IsFalse(controller.Accept());
        Assert.Throws<InvalidOperationException>(() => new CompletionController(editor, provider));
        controller.MaxVisible = 0;
        Assert.AreEqual(1, controller.MaxVisible);
        controller.Open(force: true);
        controller.Close();
        Assert.IsEmpty(provider.Requests, "an editor that is not mounted has nothing to complete.");
    }

    [TestMethod]
    public async Task AZeroDebounceAsksImmediately()
    {
        var provider = new ScriptedProvider();
        var (app, _, controller) = await StartAsync(provider, create: e => new CompletionController(e, provider) { Debounce = TimeSpan.Zero });
        await using var _ = app;

        await TypeAsync(app, "/");

        Assert.IsTrue(controller.IsOpen, "no timer was involved, so no time had to pass.");
    }
}
