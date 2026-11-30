// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>The buttons a <see cref="MessageBox"/> offers.</summary>
public enum MessageBoxButtons
{
    /// <summary>OK.</summary>
    Ok,
    /// <summary>OK and Cancel.</summary>
    OkCancel,
    /// <summary>Yes and No.</summary>
    YesNo,
    /// <summary>Yes, No and Cancel.</summary>
    YesNoCancel,
}

/// <summary>How a <see cref="MessageBox"/> was answered.</summary>
public enum MessageBoxResult
{
    /// <summary>OK was chosen, or the box was dismissed and OK was its only button.</summary>
    Ok,
    /// <summary>Cancel was chosen, or the box was dismissed and Cancel was offered.</summary>
    Cancel,
    /// <summary>Yes was chosen.</summary>
    Yes,
    /// <summary>No was chosen, or the box was dismissed with Yes and No as the only buttons.</summary>
    No,
}

/// <summary>A modal message dialog.</summary>
public static class MessageBox
{
    private const int MaxMessageWidth = 60;

    /// <summary>Shows a centred modal dialog and waits for an answer. Escape, cancelling <paramref name="cancellationToken"/> and the application ending all dismiss it with the
    /// same result: Cancel when offered, otherwise No for <see cref="MessageBoxButtons.YesNo"/>, otherwise OK. The message is wrapped to at most 60 columns. Left and Right
    /// (or Tab) move between buttons; Enter or Space presses the focused one.</summary>
    /// <param name="app">The running application.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="message">The message; line breaks are kept.</param>
    /// <param name="buttons">The buttons to offer.</param>
    /// <param name="cancellationToken">Closes the dialog with its dismissal result when cancelled.</param>
    /// <returns>The answer.</returns>
    public static async ValueTask<MessageBoxResult> ShowAsync(Application app, string title, string message, MessageBoxButtons buttons = MessageBoxButtons.Ok, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        var dismissal = DismissalResult(buttons);
        if (cancellationToken.IsCancellationRequested) return dismissal;
        var answer = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        OverlayHandle? handle = null;
        await app.Dispatcher.InvokeAsync(() =>
        {
            var dialog = new MessageBoxDialog(title, message, buttons, result => { answer.TrySetResult(result); handle?.Close(); });
            handle = app.ShowOverlay(dialog, OverlayPlacement.Centered(), new OverlayOptions { Modal = true, CloseOnOutsideClick = false });
            _ = handle.Closed.ContinueWith(_ => answer.TrySetResult(dismissal), TaskScheduler.Default);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        using var registration = cancellationToken.Register(() =>
        {
            answer.TrySetResult(dismissal);
            _ = app.Dispatcher.PostAsync(() => handle?.Close());
        });
        return await answer.Task.ConfigureAwait(false);
    }

    internal static MessageBoxResult DismissalResult(MessageBoxButtons buttons) => buttons switch
    {
        MessageBoxButtons.OkCancel or MessageBoxButtons.YesNoCancel => MessageBoxResult.Cancel,
        MessageBoxButtons.YesNo => MessageBoxResult.No,
        _ => MessageBoxResult.Ok,
    };

    internal static int MaxWidth => MaxMessageWidth;
}

internal sealed class MessageBoxDialog : Dialog
{
    private const int ButtonGap = 2;
    private readonly IReadOnlyList<string> _lines;
    private readonly Button[] _buttons;
    private readonly int _contentWidth;

    public MessageBoxDialog(string title, string message, MessageBoxButtons buttons, Action<MessageBoxResult> answer)
    {
        IsModal = true;
        Title = new StyledText(title);
        Accessibility = new AccessibilityInfo { Role = "dialog", AccessibleName = title, Description = message };
        var lines = new List<string>();
        foreach (var raw in message.ReplaceLineEndings("\n").Split('\n'))
        {
            var wrapped = new TextLayout(raw).Wrap(MessageBox.MaxWidth, TextWrap.Word);
            if (wrapped.Count == 0) lines.Add(string.Empty); else lines.AddRange(wrapped);
        }
        _lines = lines;
        var specs = buttons switch
        {
            MessageBoxButtons.OkCancel => new[] { ("OK", MessageBoxResult.Ok), ("Cancel", MessageBoxResult.Cancel) },
            MessageBoxButtons.YesNo => new[] { ("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No) },
            MessageBoxButtons.YesNoCancel => new[] { ("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No), ("Cancel", MessageBoxResult.Cancel) },
            _ => new[] { ("OK", MessageBoxResult.Ok) },
        };
        _buttons = specs.Select(spec =>
        {
            var (text, result) = spec;
            var button = new Button(text, new Command($"messagebox.{text.ToLowerInvariant()}", _ => { answer(result); return ValueTask.CompletedTask; }, text));
            button.Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = text };
            return button;
        }).ToArray();
        foreach (var button in _buttons) Add(button);
        var buttonRow = _buttons.Sum(b => b.Text.Length + 4) + ButtonGap * (_buttons.Length - 1);
        _contentWidth = Math.Max(Math.Max(buttonRow, lines.Max(l => new TextLayout(l).DisplayWidth)), new TextLayout(title).DisplayWidth + 2);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(_contentWidth + 4, _lines.Count + 4);

    protected override void ArrangeCore(Rect bounds)
    {
        var rowWidth = _buttons.Sum(b => b.Text.Length + 4) + ButtonGap * (_buttons.Length - 1);
        var x = bounds.X + Math.Max(1, (bounds.Width - rowWidth) / 2);
        var y = bounds.Bottom - 2;
        foreach (var button in _buttons)
        {
            var width = button.Text.Length + 4;
            button.Arrange(new Rect(x, y, width, 1));
            x += width + ButtonGap;
        }
    }

    protected override void RenderCore(Frame frame)
    {
        base.RenderCore(frame);
        var style = ThemeStyle(ThemeToken.Text);
        for (var i = 0; i < _lines.Count; i++)
        {
            var y = Bounds.Y + 1 + i;
            if (y >= Bounds.Bottom - 2) break;
            frame.Render(new Text(_lines[i], style), new Rect(Bounds.X + 2, y, Math.Max(0, Bounds.Width - 4), 1));
        }
    }

    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key is not (Key.Left or Key.Right)) return false;
        Application.FocusNext(backward: e.Key == Key.Left);
        return true;
    }
}
