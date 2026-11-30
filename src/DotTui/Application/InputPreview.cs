// SPDX-License-Identifier: MIT

using DotTui.Input;

namespace DotTui;

/// <summary>What an <see cref="InputPreviewHandler"/> decided about one terminal event.</summary>
public enum InputPreviewAction
{
    /// <summary>Let the event continue: the next handler sees it, and if none intervenes the application dispatches it as usual.</summary>
    Pass,
    /// <summary>Swallow the event: no later handler, DevTools, focused control or <see cref="Keymap"/> sees it.</summary>
    Consume,
    /// <summary>Swallow the event and dispatch <see cref="InputPreviewResult.Replacement"/> in its place, in order, without previewing them again.</summary>
    Replace,
}

/// <summary>An <see cref="InputPreviewHandler"/>'s verdict on one event. <c>default</c> is <see cref="Pass"/>.</summary>
/// <param name="Action">What to do with the event.</param>
/// <param name="Replacement">The events to dispatch instead when <paramref name="Action"/> is <see cref="InputPreviewAction.Replace"/>; null or empty drops the event, like <see cref="Consume"/>.</param>
public readonly record struct InputPreviewResult(InputPreviewAction Action, IReadOnlyList<TerminalEvent>? Replacement = null)
{
    /// <summary>Leaves the event alone.</summary>
    public static InputPreviewResult Pass { get; } = new(InputPreviewAction.Pass);

    /// <summary>Swallows the event.</summary>
    public static InputPreviewResult Consume { get; } = new(InputPreviewAction.Consume);

    /// <summary>Swallows the event and dispatches <paramref name="events"/> in its place. The replacements bypass <see cref="Application.PreviewInput"/>, so a handler that rewrites one event into another cannot loop.</summary>
    /// <param name="events">The events to dispatch, in order; none may be null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> or one of its elements is null.</exception>
    public static InputPreviewResult Replace(params TerminalEvent[] events)
    {
        ArgumentNullException.ThrowIfNull(events);
        foreach (var e in events) ArgumentNullException.ThrowIfNull(e, nameof(events));
        return new(InputPreviewAction.Replace, [.. events]);
    }
}

/// <summary>Looks at a terminal event before the application dispatches it. It runs on the dispatcher thread, so it may read and change application state.</summary>
/// <param name="e">The event: a <see cref="KeyEvent"/>, <see cref="TextInputEvent"/>, <see cref="PasteEvent"/>, <see cref="MouseEvent"/> or <see cref="FocusEvent"/>.</param>
/// <returns>What to do with <paramref name="e"/>.</returns>
public delegate InputPreviewResult InputPreviewHandler(TerminalEvent e);

public sealed partial class Application
{
    /// <summary>Raised on the dispatcher for every key, typed-text, paste, mouse and focus event, before DevTools, focus dispatch, overlays or <see cref="Keymap"/> see it. Handlers run in subscription
    /// order and the first one to return <see cref="InputPreviewResult.Consume"/> or <see cref="InputPreviewResult.Replace(TerminalEvent[])"/> decides the event; later handlers do not run.
    /// Replacement events are dispatched without previewing them again. Resize, capability and close events are not previewed. An exception thrown by a handler is not caught.
    /// Handlers see typed events, not raw bytes: an escape sequence the input parser has decoded arrives as one <see cref="KeyEvent"/> (or <see cref="MouseEvent"/>), and rewriting it means returning a different event.</summary>
    public event InputPreviewHandler? PreviewInput;

    private static bool IsPreviewable(TerminalEvent e) => e is KeyEvent or TextInputEvent or PasteEvent or MouseEvent or FocusEvent;

    /// <summary>Runs every <see cref="PreviewInput"/> handler in subscription order until one consumes or replaces <paramref name="e"/>.</summary>
    private static InputPreviewResult RunPreview(InputPreviewHandler handlers, TerminalEvent e)
    {
        foreach (var handler in handlers.GetInvocationList())
        {
            var result = ((InputPreviewHandler)handler)(e);
            if (result.Action != InputPreviewAction.Pass) return result;
        }
        return InputPreviewResult.Pass;
    }
}
