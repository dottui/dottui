// SPDX-License-Identifier: MIT

using DotTui.Input;
using DotTui.Widgets;

namespace DotTui.Editing;

/// <summary>One suggestion a <see cref="ICompletionProvider"/> offers.</summary>
/// <param name="Value">The text that replaces <see cref="CompletionResult.ReplaceRange"/> when the item is accepted (unless the provider's <see cref="ICompletionProvider.Apply"/> does something else with it).</param>
/// <param name="Label">The text shown in the popup's first column. When empty, <paramref name="Value"/> is shown.</param>
/// <param name="Description">Optional text shown in the second column.</param>
/// <param name="Tag">Optional data of the provider's own, handed back to <see cref="ICompletionProvider.Apply"/>.</param>
public sealed record CompletionItem(string Value, string Label, string? Description = null, object? Tag = null);

/// <summary>Why a <see cref="CompletionController"/> asked its provider for suggestions.</summary>
public enum CompletionTrigger
{
    /// <summary>The user typed one of the provider's trigger characters, or the host called <see cref="CompletionController.Open"/> with <c>force: false</c>.</summary>
    Typed,
    /// <summary>The user pressed Tab with no popup open, or the host called <see cref="CompletionController.Open"/> with <c>force: true</c>. Providers use this to offer suggestions where they would not volunteer them (file names after plain text, say).</summary>
    Forced,
    /// <summary>The popup is open (or is waiting for its first answer) and the text or caret changed since the last request.</summary>
    Refresh,
}

/// <summary>What a provider is asked: the text as it is now and where the caret is.</summary>
/// <param name="Snapshot">The document at the moment of the request. It is disposed when <see cref="ICompletionProvider.GetCompletionsAsync"/> returns (or its task completes), so a provider must not keep it.</param>
/// <param name="Caret">The caret's position in <paramref name="Snapshot"/>.</param>
/// <param name="Force">True when the user asked for suggestions explicitly (Tab): the provider may answer where it otherwise would not. It stays true for the refreshes of a popup that was opened that way.</param>
/// <param name="Trigger">Why the request was made.</param>
public sealed record CompletionRequest(TextSnapshot Snapshot, TextPosition Caret, bool Force, CompletionTrigger Trigger);

/// <summary>A provider's answer: the suggestions and the text they would replace.</summary>
/// <param name="Items">The suggestions, best first. An empty list closes the popup.</param>
/// <param name="ReplaceRange">The span of the document that accepting an item replaces (the word being completed). It refers to the document the request was made against.</param>
public sealed record CompletionResult(IReadOnlyList<CompletionItem> Items, TextRange ReplaceRange);

/// <summary>Supplies completions to a <see cref="CompletionController"/>. The provider decides everything about the text: where a completion applies (it returns null elsewhere), what the suggestions are and what accepting one does.</summary>
public interface ICompletionProvider
{
    /// <summary>The characters that open the popup when typed. A provider that wants none (it is only asked for on Tab) returns an empty list.</summary>
    IReadOnlyList<char> TriggerCharacters { get; }

    /// <summary>Returns the suggestions for <paramref name="request"/>, or null (or an empty list) for none. May run on any thread and may take its time; the controller cancels <paramref name="cancellationToken"/> when a newer request supersedes this one or the popup closes, and drops the answer if the document changed meanwhile.</summary>
    /// <param name="request">What to complete.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The suggestions, or null.</returns>
    ValueTask<CompletionResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken);

    /// <summary>Turns an accepted item into the edit it stands for. The default replaces <see cref="CompletionResult.ReplaceRange"/> with <see cref="CompletionItem.Value"/>, which leaves the caret after it; override to append a space, place the caret inside brackets, or run a command.</summary>
    /// <param name="item">The accepted item.</param>
    /// <param name="result">The result the item came from.</param>
    /// <param name="state">The editor state the command will be applied to.</param>
    /// <returns>The command the controller applies to <paramref name="state"/> as one undo step.</returns>
    EditorCommand Apply(CompletionItem item, CompletionResult result, EditorState state) => new ReplaceRanges([new TextEdit(result.ReplaceRange, item.Value)]);
}

/// <summary>Where a <see cref="CompletionController"/> shows its suggestions.</summary>
public enum CompletionPresentation
{
    /// <summary>Rows below the text, inside the editor's own bounds, as pi draws them. The editor keeps at least one row of text; give it a taller slot for more suggestions.</summary>
    Inline,
    /// <summary>A non-modal overlay anchored below the caret (<see cref="OverlayPlacement.Anchored"/>), which the application flips above the caret when there is no room below.</summary>
    Overlay,
}

/// <summary>The action ids of <see cref="CompletionController"/> and their default keys, registered with a <see cref="KeybindingRegistry"/> by <see cref="Define(KeybindingRegistry)"/>. The keys act only while a popup is open, except that
/// Tab (when <see cref="Accept"/> is bound to it) opens the popup when none is.</summary>
public static class CompletionKeybindings
{
    /// <summary><c>completion.up</c>: select the previous suggestion, wrapping. Default <c>up</c>.</summary>
    public const string Up = "completion.up";
    /// <summary><c>completion.down</c>: select the next suggestion, wrapping. Default <c>down</c>.</summary>
    public const string Down = "completion.down";
    /// <summary><c>completion.accept</c>: apply the selected suggestion. Default <c>tab</c> and <c>enter</c>.</summary>
    public const string Accept = "completion.accept";
    /// <summary><c>completion.cancel</c>: close the popup without applying anything. Default <c>escape</c>.</summary>
    public const string Cancel = "completion.cancel";

    private static readonly KeybindingDefinition[] Definitions =
    [
        Define(Up, "Select the previous completion", "up"),
        Define(Down, "Select the next completion", "down"),
        Define(Accept, "Apply the selected completion", "tab", "enter"),
        Define(Cancel, "Close the completion popup", "escape"),
    ];

    private static KeybindingDefinition Define(string id, string description, params string[] keys) =>
        new(id, keys.Select(KeyChord.Parse).ToArray(), description);

    /// <summary>Registers every completion action and its default keys with <paramref name="registry"/>, replacing earlier definitions of the same ids (an override set on the registry keeps applying).</summary>
    /// <param name="registry">The registry to define the ids in.</param>
    public static void Define(KeybindingRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var definition in Definitions) registry.Define(definition);
    }

    internal static KeybindingRegistry CreateRegistry()
    {
        var registry = new KeybindingRegistry([]);
        Define(registry);
        return registry;
    }
}

/// <summary>Adds autocomplete to a <see cref="TextEditor"/>: asks an <see cref="ICompletionProvider"/> for suggestions, shows them in a <see cref="CompletionPopup"/> and applies the one the user picks, as pi's editor does.</summary>
/// <remarks>
/// <para>Typing one of the provider's <see cref="ICompletionProvider.TriggerCharacters"/>, pressing Tab with no popup open (<see cref="Open"/> with <c>force: true</c>) or calling <see cref="Open"/> asks the provider. A request waits <see cref="Debounce"/> on the
/// application's <see cref="Application.TimeProvider"/> (a forced one does not) and a newer request cancels the older one, so a burst of keys makes one call. The answer is used only if it is still current: when the document or the caret changed while the provider
/// worked, it is dropped (the newer request is on its way). A null or empty answer closes the popup. After a forced request, a single suggestion is applied at once without showing the popup.</para>
/// <para>While the popup is open, or waiting for its first answer, every change to the text or the caret (typing, deleting, moving, undo, a paste) asks again with <see cref="CompletionTrigger.Refresh"/>, keeping the <see cref="CompletionRequest.Force"/> mode it was opened with.
/// The selection starts on the suggestion whose <see cref="CompletionItem.Value"/> equals the text being replaced, else on the first that starts with it (pi's rule), else on the first.</para>
/// <para>The keys are the <see cref="CompletionKeybindings"/> actions and are offered to the controller before the editor sees them: Up and Down move, Tab and Enter accept, Escape closes. A key that accepts while the popup shows suggestions for text that has since changed
/// closes the popup and then behaves as if it had been closed (Enter inserts its newline, Tab asks afresh). Clicking a suggestion applies it. Applying is one undo step.</para>
/// <para>A provider that throws closes the popup; the exception is not reported. All members must be used on the dispatcher thread.</para>
/// </remarks>
public sealed class CompletionController
{
    private readonly TextEditor _editor;
    private readonly ICompletionProvider _provider;
    private readonly KeybindingRegistry _keys;
    private int _maxVisible = 5;
    private int _generation;
    private CancellationTokenSource? _cts;
    private ITimer? _timer;
    private bool _pending;
    private CompletionTrigger _pendingTrigger;
    private bool _force;
    private CompletionResult? _result;
    private long _resultVersion;
    private int _resultCaret;
    private long _seenVersion;
    private int _seenCaret;
    private CompletionPopup? _popup;
    private OverlayHandle? _handle;
    private Rect _anchor;
    private bool _closingOverlay;

    /// <summary>Attaches a controller to <paramref name="editor"/> (as <see cref="TextEditor.Completion"/>).</summary>
    /// <param name="editor">The editor to complete in.</param>
    /// <param name="provider">Where the suggestions come from.</param>
    /// <param name="keys">The registry that maps keys to the <see cref="CompletionKeybindings"/> actions. Null (the default) uses a private registry with the default keys; pass a shared one on which <see cref="CompletionKeybindings.Define(KeybindingRegistry)"/> has been called to let users rebind them.</param>
    /// <exception cref="ArgumentNullException"><paramref name="editor"/> or <paramref name="provider"/> is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="editor"/> already has a controller.</exception>
    public CompletionController(TextEditor editor, ICompletionProvider provider, KeybindingRegistry? keys = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(provider);
        if (editor.Completion is not null) throw new InvalidOperationException("The editor already has a completion controller.");
        _editor = editor;
        _provider = provider;
        _keys = keys ?? CompletionKeybindings.CreateRegistry();
        _seenVersion = editor.State.Document.Version;
        _seenCaret = editor.State.Caret.Position.Offset;
        editor.Completion = this;
    }

    /// <summary>How long a request waits after the last change before the provider is asked. Defaults to 20 ms; zero asks at once. A forced request never waits. Measured on the application's <see cref="Application.TimeProvider"/>.</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>The most suggestions shown at once (the popup adds a <c>(3/20)</c> line below when there are more). Defaults to 5; a value below 1 shows one.</summary>
    public int MaxVisible
    {
        get => _maxVisible;
        set
        {
            _maxVisible = Math.Max(1, value);
            if (_popup is not null) _popup.MaxVisible = _maxVisible;
            _editor.Invalidate();
        }
    }

    /// <summary>Where the suggestions are shown. <see cref="CompletionPresentation.Inline"/> by default.</summary>
    public CompletionPresentation Presentation { get; init; } = CompletionPresentation.Inline;

    /// <summary>Style overrides for the popup's rows; a null patch uses the theme (see <see cref="SelectListStyles"/>).</summary>
    public SelectListStyles Styles { get; init; } = new();

    /// <summary>The editor this controller completes in.</summary>
    public TextEditor Editor => _editor;

    /// <summary>Whether the popup is showing suggestions. False while a first request is still waiting or running.</summary>
    public bool IsOpen => _result is not null;

    /// <summary>The suggestions on show, or an empty list when the popup is closed.</summary>
    public IReadOnlyList<CompletionItem> Items => _result?.Items ?? [];

    /// <summary>The selected suggestion, or null when the popup is closed.</summary>
    public CompletionItem? SelectedItem => _popup?.SelectedItem;

    /// <summary>The popup showing the suggestions, or null when it is closed (or an overlay has not been placed yet because the editor has not been drawn).</summary>
    public CompletionPopup? Popup => _popup;

    /// <summary>Asks the provider for suggestions at the caret. Does nothing for a read-only editor or one that is not mounted in a running application.</summary>
    /// <param name="force">True to ask as Tab does: at once, with <see cref="CompletionTrigger.Forced"/>, and applying a single suggestion without showing it. False to ask as typing a trigger character does, after <see cref="Debounce"/>.</param>
    public void Open(bool force)
    {
        if (_editor.State.ReadOnly || _editor.MountedApplication is null) return;
        _pending = true;
        _pendingTrigger = force ? CompletionTrigger.Forced : CompletionTrigger.Typed;
        _force = force;
        Schedule(_pendingTrigger, force ? TimeSpan.Zero : Debounce);
    }

    /// <summary>Cancels any request in flight and closes the popup without applying anything.</summary>
    public void Close() => Reset();

    /// <summary>Applies the selected suggestion and closes the popup.</summary>
    /// <returns>True when a suggestion was applied. False when the popup is closed, or when its suggestions are for text that has since changed (it is closed instead).</returns>
    public bool Accept() => _popup?.SelectedItem is { } item && Apply(item);

    internal bool Apply(CompletionItem item)
    {
        if (_result is not { } result) return false;
        if (IsStale) { Reset(); return false; }
        Reset();
        var state = _editor.State;
        if (state.ReadOnly) return false;
        state.Apply(_provider.Apply(item, result, state));
        Seen();
        _editor.Invalidate();
        return true;
    }

    private bool IsStale => _result is not null && (_resultVersion != _editor.State.Document.Version || _resultCaret != _editor.State.Caret.Position.Offset);

    private void Seen()
    {
        _seenVersion = _editor.State.Document.Version;
        _seenCaret = _editor.State.Caret.Position.Offset;
    }

    // ---- editor hooks ----

    /// <summary>Offers a key to the controller before the editor handles it.</summary>
    internal bool HandleKey(KeyEvent e)
    {
        if (_result is not null)
        {
            if (_keys.Matches(e, CompletionKeybindings.Cancel)) { Reset(); return true; }
            if (_keys.Matches(e, CompletionKeybindings.Up)) { _popup?.MoveSelection(-1); return true; }
            if (_keys.Matches(e, CompletionKeybindings.Down)) { _popup?.MoveSelection(1); return true; }
            if (!_keys.Matches(e, CompletionKeybindings.Accept)) return false;
            if (e.Action != KeyAction.Press) return true;
            if (!IsStale && Accept()) return true;
            Reset();
        }
        else if (_pending && _keys.Matches(e, CompletionKeybindings.Cancel))
        {
            Reset();
            return false;
        }
        if (e.Action == KeyAction.Press && e.Key == Key.Tab && _keys.Matches(e, CompletionKeybindings.Accept) && !_editor.State.ReadOnly && _editor.MountedApplication is not null)
        {
            Open(force: true);
            return true;
        }
        return false;
    }

    /// <summary>Tells the controller the editor may have changed: after a command (which, when it types a trigger character, opens the popup) and after anything else that could have moved the text or the caret.</summary>
    internal void EditorChanged(EditorCommand? command)
    {
        var state = _editor.State;
        var version = state.Document.Version;
        var caret = state.Caret.Position.Offset;
        var changed = version != _seenVersion || caret != _seenCaret;
        _seenVersion = version;
        _seenCaret = caret;
        if (!changed || state.ReadOnly) return;
        if (_result is not null) Schedule(CompletionTrigger.Refresh, Debounce);
        else if (_pending) Schedule(_pendingTrigger, _pendingTrigger == CompletionTrigger.Forced ? TimeSpan.Zero : Debounce);
        else if (command is InsertText { Kind: InsertKind.Typing, Text.Length: > 0 } typed && IsTrigger(typed.Text[^1]))
        {
            _pending = true;
            _pendingTrigger = CompletionTrigger.Typed;
            _force = false;
            Schedule(CompletionTrigger.Typed, Debounce);
        }
    }

    private bool IsTrigger(char c)
    {
        var triggers = _provider.TriggerCharacters;
        for (var i = 0; i < triggers.Count; i++) if (triggers[i] == c) return true;
        return false;
    }

    /// <summary>Called after the editor has drawn, when the caret's cell is known: notices changes made behind the editor's back and moves an overlay that no longer sits under the caret.</summary>
    internal void Rendered()
    {
        EditorChanged(null);
        if (Presentation != CompletionPresentation.Overlay || _result is null || _editor.CaretCell is not { } cell) return;
        if (_handle is not null && _anchor == new Rect(cell.X, cell.Y, 1, 1)) return;
        if (_editor.MountedApplication is { } app) _ = Post(app, SyncOverlay);
    }

    internal void EditorUnmounted()
    {
        Reset();
    }

    // ---- requests ----

    private void Schedule(CompletionTrigger trigger, TimeSpan delay)
    {
        CancelRequest();
        if (_editor.MountedApplication is not { } app) { Reset(); return; }
        var generation = ++_generation;
        var force = _force;
        if (delay <= TimeSpan.Zero)
        {
            _ = RunAsync(app, generation, trigger, force);
            return;
        }
        _timer = app.TimeProvider.CreateTimer(_ => _ = Post(app, () =>
        {
            if (generation != _generation) return;
            DisposeTimer();
            _ = RunAsync(app, generation, trigger, force);
        }), null, delay, Timeout.InfiniteTimeSpan);
    }

    private static async ValueTask Post(Application app, Action action)
    {
        try { await app.Dispatcher.PostAsync(action); }
        catch (ObjectDisposedException) { }
    }

    private void CancelRequest()
    {
        DisposeTimer();
        _generation++;
        if (_cts is { } cts) { _cts = null; cts.Cancel(); }
    }

    private void DisposeTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private async Task RunAsync(Application app, int generation, CompletionTrigger trigger, bool force)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var state = _editor.State;
        var version = state.Document.Version;
        var caret = state.Caret.Position;
        CompletionResult? result = null;
        var failed = false;
        try
        {
            using var snapshot = state.Document.Snapshot();
            result = await _provider.GetCompletionsAsync(new CompletionRequest(snapshot, caret, force, trigger), cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        catch (Exception) { failed = true; }
        finally { if (ReferenceEquals(_cts, cts)) _cts = null; }

        // The answer counts only if nothing newer was asked for, the editor is still there, and the text and caret are what the provider saw.
        if (generation != _generation || cts.IsCancellationRequested || _editor.MountedApplication is null) return;
        if (state.Document.Version != version || state.Caret.Position != caret) return;
        if (failed || result is null || result.Items.Count == 0) { Reset(); return; }
        _pending = false;
        if (trigger == CompletionTrigger.Forced && result.Items.Count == 1 && _result is null)
        {
            _result = result;
            _resultVersion = version;
            _resultCaret = caret.Offset;
            Apply(result.Items[0]);
            return;
        }
        _force = force;
        _result = result;
        _resultVersion = version;
        _resultCaret = caret.Offset;
        Show(result);
    }

    // ---- presentation ----

    private void Show(CompletionResult result)
    {
        var selected = BestMatch(result);
        if (Presentation == CompletionPresentation.Inline)
        {
            if (_popup is null)
            {
                _popup = NewPopup();
                _popup.SetItems(result.Items, selected);
                _editor.SetInlinePopup(_popup);
            }
            else _popup.SetItems(result.Items, selected);
        }
        else if (_popup is not null) _popup.SetItems(result.Items, selected);
        else SyncOverlay();
        _editor.Invalidate();
    }

    private CompletionPopup NewPopup()
    {
        var popup = new CompletionPopup(Presentation, Styles) { MaxVisible = _maxVisible };
        popup.ItemPicked += item => Apply(item);
        return popup;
    }

    // Places (or moves) the overlay under the caret cell of the last frame; waits for a frame when there is none yet.
    private void SyncOverlay()
    {
        if (_result is not { } result || Presentation != CompletionPresentation.Overlay || _editor.MountedApplication is not { } app || _editor.CaretCell is not { } cell) return;
        var anchor = new Rect(cell.X, cell.Y, 1, 1);
        if (_handle is not null && _anchor == anchor) return;
        var selected = _popup?.SelectedIndex ?? BestMatch(result);
        RemoveOverlay();
        var popup = NewPopup();
        popup.SetItems(result.Items, selected);
        popup.Dismissed += () => { if (!_closingOverlay && ReferenceEquals(_popup, popup)) Reset(); };
        _popup = popup;
        _anchor = anchor;
        _handle = app.ShowOverlay(popup, OverlayPlacement.Anchored(anchor, AnchorSide.Below), new OverlayOptions { Modal = false, CloseOnEscape = true, CloseOnOutsideClick = true });
    }

    private void RemoveOverlay()
    {
        var handle = _handle;
        _handle = null;
        if (handle is null) return;
        _closingOverlay = true;
        try { handle.Close(); }
        finally { _closingOverlay = false; }
    }

    private int BestMatch(CompletionResult result)
    {
        using var snapshot = _editor.State.Document.Snapshot();
        var start = Math.Clamp(result.ReplaceRange.Start.Offset, 0, snapshot.Length);
        var end = Math.Clamp(result.ReplaceRange.End.Offset, start, snapshot.Length);
        if (end == start) return 0;
        var buffer = new char[end - start];
        snapshot.CopyTo(TextRange.FromOffsets(start, end), buffer);
        var prefix = new string(buffer);
        var firstPrefix = -1;
        for (var i = 0; i < result.Items.Count; i++)
        {
            var value = result.Items[i].Value;
            if (string.Equals(value, prefix, StringComparison.Ordinal)) return i;
            if (firstPrefix < 0 && value.StartsWith(prefix, StringComparison.Ordinal)) firstPrefix = i;
        }
        return Math.Max(0, firstPrefix);
    }

    // Cancels everything and takes the popup down.
    private void Reset()
    {
        CancelRequest();
        _pending = false;
        _result = null;
        var popup = _popup;
        _popup = null;
        if (_handle is not null) RemoveOverlay();
        else if (popup is not null) _editor.SetInlinePopup(null);
        _editor.Invalidate();
    }
}
