# Toasts, wizards and accordions

## Toasts

```csharp
public enum ToastKind { Info, Success, Warning, Error }
public sealed partial class Application
{
    public static TimeSpan DefaultToastDuration { get; }   // 4 seconds
    public void ShowToast(string message, ToastKind kind = ToastKind.Info, TimeSpan? duration = null);
}
```

`ShowToast` pins a short, transient message to the bottom-right corner of the screen, one cell in from the edges. Toasts stack with the newest at the bottom; at most five are shown, and showing a sixth dismisses the oldest. Each toast is a bordered box at most 40 columns wide, with the message word-wrapped (line breaks are kept). All the toasts share one width, that of the widest.

A toast is for information the user may ignore, so it never takes focus, is not focusable, and is not modal: keys go to the focused control, and clicks anywhere else go to what is underneath. Escape does not close it. It leaves the screen after `duration` (4 seconds when null), measured on the application's [`TimeProvider`](../concepts/application-model.md) so a test advances it with `TestApplication.Advance`; pass `Timeout.InfiniteTimeSpan` to keep it until clicked. A left click on a toast dismisses it, and the release of that click does not fall through to the control beneath.

The kind picks the theme token (`Info`, `Success`, `Warning`, `Error`) used for the border and a leading glyph (`i`, `✓`, `!`, `✗`), so the kind is also readable without colour. Info and Success toasts have the accessibility role `status`; Warning and Error toasts have `alert`.

`ShowToast` may be called from any thread: off the dispatcher it posts itself there. Internally the stack is one [overlay](../concepts/application-model.md#overlays) placed with `OverlayPlacement.Corner(ScreenCorner.BottomRight)` that holds every live toast, so the stack is laid out together; it opens with the first toast and closes when the last one goes.

## `Wizard`

```csharp
public sealed record WizardStep(string Title, Control Content, Func<bool>? CanAdvance = null);

public sealed class Wizard : Control
{
    public IReadOnlyList<WizardStep> Steps { get; init; }   // at least one
    public int CurrentIndex { get; set; }
    public Command? Finish { get; set; }
    public Command? Cancel { get; set; }
}
```

A multi-step form. The header reads `Step n of m: Title`; below it is the current step's `Content`, and at the bottom a row of Back, Next and Cancel buttons, where Next is replaced by Finish on the last step. Only the current step's content is visible, so only its controls take focus; the wizard measures to its largest step so it keeps one size as the steps change. The buttons follow the content in the Tab order.

`CanAdvance` gates leaving a step, and on the last step it gates Finish. While it returns false the Next (or Finish) button is disabled: drawn with the `Disabled` theme token, skipped by Tab and ignoring clicks. The gate is polled whenever the wizard lays out and draws, so it needs no notification: anything that changes what it reads (typing in a `TextInput`, toggling a `CheckBox`, a `State<T>` write) already requests a redraw. Keep it cheap and side-effect free. Back is disabled on the first step and never gated, so users can always go back; their input in earlier steps is kept because every step's content stays mounted.

Moving to another step with a button puts focus on the first focusable control of the new step, or on the Next or Finish button when the step has none, provided the focus was inside the wizard. Setting `CurrentIndex` jumps straight to a step without consulting `CanAdvance` (it throws `ArgumentOutOfRangeException` for an index outside `Steps`).

`Finish` and `Cancel` are ordinary `Command`s; the wizard does not close or reset itself, so the command decides what happens next (for example closing the dialog the wizard sits in). Pressing a button whose command is null does nothing. The wizard has `Accessibility` role `group` named by the header, and its buttons have role `button`.

## `Accordion`

```csharp
public sealed record AccordionSection(string Title, Control Content);

public sealed class Accordion : Control
{
    public IReadOnlyList<AccordionSection> Sections { get; init; }
    public bool AllowMultipleExpanded { get; init; }
    public IReadOnlySet<int> ExpandedIndices { get; }       // live view
    public void SetExpanded(int index, bool expanded);
}
```

A vertical stack of collapsible sections. Each header is a focusable row: `▸ Title` when collapsed, `▾ Title` when open, drawn with the `Title` theme token and, while focused, `Focus`. Enter, Space (or a typed space) or a left click toggles the section; Up and Down move focus to the previous or next header and stay put at the ends. An open section's content is drawn under its header, indented two columns, and pushes the later headers down.

Every section starts collapsed; call `SetExpanded` (which throws `ArgumentOutOfRangeException` for a bad index) to open some at start-up. Opening a section closes the one that was open unless `AllowMultipleExpanded` is set, in which case `ExpandedIndices` can hold several. A collapsed section's content is hidden, so its controls are skipped by Tab and ignore the pointer; if focus was inside a section when it closes, it moves to that section's header. Headers have `Accessibility` role `button` with the value `expanded` or `collapsed`.
