// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>One page of a <see cref="Wizard"/>.</summary>
/// <param name="Title">The step's title, shown in the header as <c>Step n of m: Title</c>.</param>
/// <param name="Content">The control shown while the step is current. It must not already be in a tree.</param>
/// <param name="CanAdvance">Polled on every frame and before every move: while it returns false Next (or Finish, on the last step) is disabled. Null means the step can always be left.</param>
public sealed record WizardStep(string Title, Control Content, Func<bool>? CanAdvance = null);

/// <summary>A multi-step form: a header (<c>Step n of m: Title</c>), the current step's content, and Back, Next (Finish on the last step) and Cancel buttons. Back is disabled on the first
/// step; Next and Finish are disabled while the current step's <see cref="WizardStep.CanAdvance"/> returns false. Only the current step's content is shown, so only its controls take focus.
/// The buttons come after the content in the focus order, and moving to another step puts focus on the first focusable control of the new step (or its primary button) when the focus was inside the wizard.</summary>
public sealed class Wizard : Control
{
    private const int ButtonGap = 2;
    private readonly StepButton _back;
    private readonly StepButton _next;
    private readonly StepButton _finish;
    private readonly StepButton _cancel;
    private IReadOnlyList<WizardStep> _steps = [];
    private int _index;

    /// <summary>Creates a wizard; set <see cref="Steps"/> in the initialiser.</summary>
    public Wizard()
    {
        _back = new StepButton("Back", new Command("wizard.back", _ => { GoTo(_index - 1); return ValueTask.CompletedTask; }, "Back", () => _index > 0));
        _next = new StepButton("Next", new Command("wizard.next", _ => { GoTo(_index + 1); return ValueTask.CompletedTask; }, "Next", () => !IsLast && CurrentCanAdvance));
        _finish = new StepButton("Finish", new Command("wizard.finish", RunFinishAsync, "Finish", () => IsLast && CurrentCanAdvance));
        _cancel = new StepButton("Cancel", new Command("wizard.cancel", RunCancelAsync, "Cancel"));
        foreach (var button in new[] { _back, _next, _finish, _cancel }) button.Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = button.Text };
    }

    /// <summary>The pages, in order. Set once, in the initialiser; there must be at least one.</summary>
    /// <exception cref="ArgumentException">The list is empty.</exception>
    public IReadOnlyList<WizardStep> Steps
    {
        get => _steps;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count == 0) throw new ArgumentException("A wizard needs at least one step.", nameof(value));
            _steps = value;
            // Content first, buttons after, so Tab visits the step's controls before the buttons.
            for (var i = 0; i < value.Count; i++)
            {
                value[i].Content.IsVisible = i == 0;
                Add(value[i].Content);
            }
            Add(_back);
            Add(_next);
            Add(_finish);
            Add(_cancel);
            Refresh();
        }
    }

    /// <summary>The index of the step being shown. Setting it moves there directly, without consulting <see cref="WizardStep.CanAdvance"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a valid step index.</exception>
    public int CurrentIndex
    {
        get => _index;
        set => GoTo(value, enforceGate: false);
    }

    /// <summary>Run when Finish is pressed on the last step (once its <see cref="WizardStep.CanAdvance"/> allows it). The wizard does not close itself.</summary>
    public Command? Finish { get; set; }

    /// <summary>Run when Cancel is pressed. The wizard does not close itself.</summary>
    public Command? Cancel { get; set; }

    private bool IsLast => _index == _steps.Count - 1;

    private bool CurrentCanAdvance => _steps.Count > 0 && (_steps[_index].CanAdvance?.Invoke() ?? true);

    private ValueTask RunFinishAsync(CancellationToken token) => Finish is { } command ? Discard(command.TryExecuteAsync(token)) : ValueTask.CompletedTask;

    private ValueTask RunCancelAsync(CancellationToken token) => Cancel is { } command ? Discard(command.TryExecuteAsync(token)) : ValueTask.CompletedTask;

    private static async ValueTask Discard(ValueTask<bool> pending) => await pending.ConfigureAwait(false);

    private void GoTo(int index, bool enforceGate = true)
    {
        if (index < 0 || index >= _steps.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (index == _index) return;
        if (enforceGate && index > _index && !CurrentCanAdvance) return;
        var hadFocus = IsFocusWithin;
        _index = index;
        Refresh();
        if (hadFocus && IsAttached) Application.SetFocus(FirstFocusable(_steps[_index].Content) ?? (IsLast ? _finish : _next));
        Invalidate();
    }

    private static Control? FirstFocusable(Control control)
    {
        if (!control.IsVisible || !control.IsEnabled) return null;
        if (control.Focusable) return control;
        foreach (var child in control.Children)
            if (FirstFocusable(child) is { } found) return found;
        return null;
    }

    /// <summary>Shows only the current step and the buttons that apply, and enables them according to the steps' gates. Safe to run every frame: unchanged values do nothing.</summary>
    private void Refresh()
    {
        if (_steps.Count == 0) return;
        for (var i = 0; i < _steps.Count; i++) _steps[i].Content.IsVisible = i == _index;
        var last = IsLast;
        _next.IsVisible = !last;
        _finish.IsVisible = last;
        _back.IsEnabled = _index > 0;
        _next.IsEnabled = !last && CurrentCanAdvance;
        _finish.IsEnabled = last && CurrentCanAdvance;
        if (Accessibility?.AccessibleName != Header) Accessibility = new AccessibilityInfo { Role = "group", AccessibleName = Header };
    }

    private string Header => _steps.Count == 0 ? string.Empty : $"Step {_index + 1} of {_steps.Count}: {_steps[_index].Title}";

    private IEnumerable<StepButton> VisibleButtons => [_back, IsLast ? _finish : _next, _cancel];

    /// <summary>The header row, the largest step content (so the wizard keeps one size as the steps change), a blank row each side of it, and the button row.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        if (_steps.Count == 0) return new DesiredSize(0, 0);
        var contentWidth = 0d;
        var contentHeight = 0d;
        foreach (var step in _steps)
        {
            var size = step.Content.Measure(available);
            contentWidth = Math.Max(contentWidth, size.Width);
            contentHeight = Math.Max(contentHeight, size.Height);
        }
        var headerWidth = _steps.Max(s => new TextLayout($"Step {_steps.Count} of {_steps.Count}: {s.Title}").DisplayWidth);
        var buttonsWidth = ButtonRowWidth();
        var width = Math.Max(Math.Max(contentWidth, headerWidth), buttonsWidth);
        return new DesiredSize(Math.Min(width, available.MaxWidth ?? width), contentHeight + 4);
    }

    private int ButtonRowWidth() => VisibleButtons.Sum(b => b.Text.Length + 4) + ButtonGap * 2;

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds)
    {
        Refresh();
        if (_steps.Count == 0) return;
        var content = new Rect(bounds.X, bounds.Y + 2, bounds.Width, Math.Max(0, bounds.Height - 4));
        for (var i = 0; i < _steps.Count; i++)
            _steps[i].Content.Arrange(i == _index ? content : new Rect(bounds.X, bounds.Y, 0, 0));
        var x = bounds.Right - ButtonRowWidth();
        x = Math.Max(bounds.X, x);
        var y = bounds.Bottom - 1;
        foreach (var button in new[] { _back, _next, _finish, _cancel })
        {
            if (!button.IsVisible) { button.Arrange(new Rect(bounds.X, y, 0, 0)); continue; }
            var width = button.Text.Length + 4;
            button.Arrange(new Rect(x, y, width, 1));
            x += width + ButtonGap;
        }
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        Refresh();
        if (_steps.Count == 0) return;
        frame.Render(new Text(Header, ThemeStyle(ThemeToken.Title)), new Rect(Bounds.X, Bounds.Y, Bounds.Width, 1));
    }

    /// <summary>Brings the buttons' enabled state up to date before a key is dispatched inside the wizard, so keys that arrive faster than frames (typing then Tab, a paste) see what the previous key did.</summary>
    protected internal override bool OnPreviewKey(KeyEvent e)
    {
        Refresh();
        return false;
    }

    /// <summary>A push button that draws itself with the <see cref="ThemeToken.Disabled"/> style while it is disabled, which the plain <see cref="Button"/> does not.</summary>
    private sealed class StepButton : Button
    {
        public StepButton(string text, Command command) : base(text, command) { }

        protected override void RenderCore(Frame frame)
        {
            var token = !IsEnabled ? ThemeToken.Disabled : ReferenceEquals(Application.FocusedControl, this) ? ThemeToken.Focus : ThemeToken.Text;
            frame.Render(new ButtonWidget(Text) { Style = ThemeStyle(token) }, Bounds);
        }
    }
}
