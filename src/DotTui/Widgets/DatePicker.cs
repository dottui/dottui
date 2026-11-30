// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A single-row date field with a <see cref="Calendar"/> drop-down. The text is parsed with <see cref="DateOnly.TryParseExact(string, string, IFormatProvider, DateTimeStyles, out DateOnly)"/> against <see cref="Format"/> and <see cref="Culture"/> as it is edited: a date that parses and lies within <see cref="Minimum"/> and <see cref="Maximum"/> becomes <see cref="Value"/>; anything else is drawn with the <see cref="ThemeToken.Error"/> style and leaves <see cref="Value"/> as it was. Empty text clears the value. Alt+Down or Enter opens the calendar below the field; arrows move a day or a week, PageUp and PageDown a month, Enter or a click on a day picks it and Escape closes the calendar without picking.</summary>
public sealed class DatePicker : Control
{
    private const int PopupWidth = 23, PopupHeight = 10;
    private readonly DateInput _input;
    private OverlayHandle? _popup;
    private DateOnly? _value, _minimum, _maximum;
    private string _format = "yyyy-MM-dd";
    private CultureInfo _culture = CultureInfo.CurrentCulture;
    private bool _textValid = true;

    /// <summary>Creates an empty date picker.</summary>
    public DatePicker()
    {
        _input = new DateInput(this) { Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = "Date" } };
        Add(_input);
        Accessibility = new AccessibilityInfo { Role = "datepicker" };
    }

    /// <summary>The chosen date, or null for none. Setting it clamps into <see cref="Minimum"/> and <see cref="Maximum"/>, rewrites the field's text and raises <see cref="ValueChanged"/> when it changes.</summary>
    public DateOnly? Value
    {
        get => _value;
        set => SetValue(value.HasValue ? Clamp(value.Value) : null, updateText: true);
    }

    /// <summary>The format string typed text must match exactly and the value is written with. Defaults to <c>yyyy-MM-dd</c>.</summary>
    public string Format
    {
        get => _format;
        set { _format = string.IsNullOrEmpty(value) ? throw new ArgumentException("A date format is required.", nameof(value)) : value; RewriteText(); }
    }

    /// <summary>The culture used to parse and write dates (month and day names, separators). Defaults to <see cref="CultureInfo.CurrentCulture"/>.</summary>
    public CultureInfo Culture
    {
        get => _culture;
        set { _culture = value ?? throw new ArgumentNullException(nameof(value)); RewriteText(); }
    }

    /// <summary>The earliest accepted date, or null for no lower bound. Lowering it later than <see cref="Value"/> moves the value up to it.</summary>
    public DateOnly? Minimum
    {
        get => _minimum;
        set { _minimum = value; Reclamp(); }
    }

    /// <summary>The latest accepted date, or null for no upper bound. Setting it earlier than <see cref="Value"/> moves the value down to it.</summary>
    public DateOnly? Maximum
    {
        get => _maximum;
        set { _maximum = value; Reclamp(); }
    }

    /// <summary>True unless the field's text is non-empty and either does not match <see cref="Format"/> or lies outside the allowed range; the field is drawn with the error style while it is false.</summary>
    public bool IsTextValid => _textValid;

    /// <summary>True while the calendar drop-down is open.</summary>
    public bool IsCalendarOpen => _popup is { Closed.IsCompleted: false };

    /// <summary>The text in the field. Editing it follows the parsing rules described on the type; setting it behaves like typing it.</summary>
    public string Text
    {
        get => _input.Text;
        set { SetText(value ?? string.Empty); SyncFromText(); }
    }

    /// <summary>Raised when <see cref="Value"/> changes, with the new value (null when cleared).</summary>
    public event Action<DateOnly?>? ValueChanged;
    /// <summary>Binds <see cref="Value"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<DatePicker, DateOnly?> ValueProperty = new(static (c, v) => c.Value = v, static c => c.Value, static (c, h) => c.ValueChanged += h, static (c, h) => c.ValueChanged -= h);

    private DateOnly Clamp(DateOnly date)
    {
        if (_minimum is { } min && date < min) return min;
        if (_maximum is { } max && date > max) return max;
        return date;
    }

    private bool InRange(DateOnly date) => (_minimum is not { } min || date >= min) && (_maximum is not { } max || date <= max);

    private string FormatValue() => _value is { } date ? date.ToString(_format, _culture) : string.Empty;

    private void SetText(string text)
    {
        _input.Text = text;
        _input.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(text).Count;
        _input.SelectionAnchor = null;
        Invalidate();
    }

    private void RewriteText()
    {
        if (_value is null && _input.Text.Length > 0 && !_textValid) return;
        _textValid = true;
        SetText(FormatValue());
    }

    private void Reclamp()
    {
        if (_value is { } current && Clamp(current) is var clamped && clamped != current) SetValue(clamped, updateText: true);
        else SyncFromText();
    }

    private void SetValue(DateOnly? value, bool updateText)
    {
        var changed = value != _value;
        _value = value;
        if (updateText) { _textValid = true; SetText(FormatValue()); }
        Invalidate();
        if (changed) ValueChanged?.Invoke(value);
    }

    private void SyncFromText()
    {
        var text = _input.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _textValid = true;
            SetValue(null, updateText: false);
        }
        else if (DateOnly.TryParseExact(text, _format, _culture, DateTimeStyles.AllowWhiteSpaces, out var parsed) && InRange(parsed))
        {
            _textValid = true;
            SetValue(parsed, updateText: false);
        }
        else
        {
            _textValid = false;
            Invalidate();
        }
    }

    /// <summary>The format's width (or the widest date written so far) plus a cursor column and the two-column drop arrow.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = Math.Max(10, Math.Max(_format.Length, _input.Text.Length)) + 3;
        return new(Math.Min(available.MaxWidth ?? width, width), 1);
    }

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds) => _input.Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width - 2), Math.Min(1, bounds.Height)));

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        _input.StylePatch = _textValid ? default : ThemePatch(ThemeToken.Error);
        if (Bounds.Width < 2) return;
        frame.Render(new Text(IsCalendarOpen ? " \u25b4" : " \u25be", ThemeStyle(ThemeToken.Accent)), new Rect(Bounds.Right - 2, Bounds.Y, 2, 1));
    }

    /// <summary>A press on the arrow column opens the calendar.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        Application.SetFocus(_input);
        OpenCalendar();
        return true;
    }

    /// <inheritdoc/>
    protected override void OnUnmounted() => CloseCalendar();

    private void OpenCalendar()
    {
        if (!IsAttached || IsCalendarOpen) return;
        var start = _value ?? Clamp(DateOnly.FromDateTime(Application.TimeProvider.GetLocalNow().DateTime));
        var popup = new CalendarPopup(this, start);
        _popup = Application.ShowOverlay(popup, OverlayPlacement.Anchored(Bounds, AnchorSide.Below), new OverlayOptions { Modal = false, CloseOnEscape = true, CloseOnOutsideClick = true });
        Invalidate();
    }

    private void CloseCalendar()
    {
        var handle = _popup;
        _popup = null;
        handle?.Close();
        Invalidate();
    }

    private void PickFromCalendar(DateTime date)
    {
        CloseCalendar();
        SetValue(Clamp(DateOnly.FromDateTime(date)), updateText: true);
    }

    private void OnInputBlur()
    {
        if (IsAttached) SyncFromText();
    }

    private sealed class DateInput(DatePicker owner) : TextInput
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Action == KeyAction.Press)
            {
                if (e.Key == Key.Down && e.Modifiers.HasFlag(KeyModifiers.Alt)) { owner.SyncFromText(); owner.OpenCalendar(); return true; }
                if (e.Key == Key.Enter) { owner.SyncFromText(); owner.OpenCalendar(); return true; }
            }
            var before = Text;
            var handled = base.OnKey(e);
            if (handled && Text != before) owner.SyncFromText();
            return handled;
        }

        protected internal override void OnFocusLost() => owner.OnInputBlur();
    }

    private sealed class CalendarPopup : Control
    {
        private readonly DatePicker _owner;
        private readonly DropCalendar _calendar;

        public CalendarPopup(DatePicker owner, DateOnly start)
        {
            _owner = owner;
            _calendar = new DropCalendar(owner) { SelectedDate = start.ToDateTime(TimeOnly.MinValue), Accessibility = new AccessibilityInfo { Role = "grid", AccessibleName = "Calendar" } };
            Add(_calendar);
            Accessibility = new AccessibilityInfo { Role = "dialog", AccessibleName = "Choose a date" };
        }

        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(PopupWidth, PopupHeight);

        protected override void ArrangeCore(Rect bounds) => _calendar.Arrange(new Rect(bounds.X + 1, bounds.Y + 1, Math.Max(0, bounds.Width - 2), Math.Max(0, bounds.Height - 2)));

        protected override void RenderCore(Frame frame) => frame.Render(new Block(ThemeStyle(ThemeToken.BorderFocused)) { Border = BorderStyle.Plain }, Bounds);

        protected internal override bool OnKey(KeyEvent e)
        {
            if (!IsActivationKey(e)) return false;
            _owner.PickFromCalendar(_calendar.SelectedDate);
            return true;
        }
    }

    private sealed class DropCalendar(DatePicker owner) : Calendar
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            if (e.Action == KeyAction.Press && e.Key is Key.PageUp or Key.PageDown)
            {
                SelectedDate = SelectedDate.AddMonths(e.Key == Key.PageUp ? -1 : 1);
                ClampSelection();
                Invalidate();
                return true;
            }
            var handled = base.OnKey(e);
            if (handled) ClampSelection();
            return handled;
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
            var column = (e.Position.X - Bounds.X) / 3;
            var row = e.Position.Y - Bounds.Y - 2;
            if (row < 0 || column is < 0 or > 6 || (e.Position.X - Bounds.X) % 3 == 2) return true;
            var first = new DateTime(SelectedDate.Year, SelectedDate.Month, 1);
            var day = row * 7 + column - (int)first.DayOfWeek + 1;
            if (day < 1 || day > DateTime.DaysInMonth(first.Year, first.Month)) return true;
            var date = DateOnly.FromDateTime(first.AddDays(day - 1));
            if (!owner.InRange(date)) return true;
            owner.PickFromCalendar(first.AddDays(day - 1));
            return true;
        }

        private void ClampSelection()
        {
            var current = DateOnly.FromDateTime(SelectedDate);
            var clamped = owner.Clamp(current);
            if (clamped != current) SelectedDate = clamped.ToDateTime(TimeOnly.MinValue);
        }
    }
}
