// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Interactive input controls gallery page: adjust values with arrow keys, Space, or the
/// selection lists' navigation keys; each control's current value is shown beside it.</summary>
public sealed class InputsPage : Component
{
    protected override Control CreateContent()
    {
        var sliderValue = new RichLabel("35", Theme.Caption);
        var slider = new FeedbackSlider(sliderValue)
        {
            Minimum = 0,
            Maximum = 100,
            Step = 5,
            Value = 35,
        };
        slider.UpdateValue();

        var modes = new[] { "Explore", "Build", "Review" };
        var radioValue = new RichLabel(modes[0], Theme.Caption);
        var radio = new FeedbackRadioGroup(radioValue) { Items = modes, SelectedIndex = 0 };

        var toggleValue = new RichLabel("Off", Theme.Caption);
        var toggle = new FeedbackToggle("Live preview", toggleValue);

        var languages = new[] { "C#", "F#", "Visual Basic" };
        var selectValue = new RichLabel(languages[0], Theme.Caption);
        var select = new SelectHost(languages, selectValue);

        var features = new[] { "Syntax", "Themes", "Search" };
        var multiValue = new RichLabel("None", Theme.Caption);
        var multi = new MultiSelectHost(features, multiValue);

        var calendarValue = new RichLabel(DateTime.Today.ToString("ddd, dd MMM"), Theme.Caption);
        var calendar = new FeedbackCalendar(calendarValue);

        var cards = new InputShowcaseLayout();
        cards.Add(new Card("Slider · Left/Right", new InputFeedbackRow(slider, sliderValue)));
        cards.Add(new Card("Toggle · Enter/Space", new InputFeedbackRow(toggle, toggleValue)));
        cards.Add(new Card("Radio group · Up/Down", new InputFeedbackRow(radio, radioValue)));
        cards.Add(new Card("Select · Up/Down", new InputFeedbackRow(select, selectValue)));
        cards.Add(new Card("Multi-select · arrows/Space", new InputFeedbackRow(multi, multiValue)));
        cards.Add(new Card("Calendar · arrows", new InputFeedbackRow(calendar, calendarValue)));
        return cards;
    }
}

/// <summary>Places an input beside its live value, keeping feedback visible without adding a row.</summary>
internal sealed class InputFeedbackRow : Control
{
    private readonly Control _input;
    private readonly RichLabel _value;

    public InputFeedbackRow(Control input, RichLabel value)
    {
        _input = input;
        _value = value;
        Add(input);
        Add(value);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var input = _input.Measure(available);
        return new DesiredSize(available.MaxWidth ?? input.Width + 12, input.Height);
    }

    protected override void ArrangeCore(Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            _input.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            _value.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            return;
        }

        var valueWidth = Math.Max(1, bounds.Width / 3);
        var inputWidth = Math.Max(0, bounds.Width - valueWidth - 1);
        _input.Arrange(new Rect(bounds.X, bounds.Y, inputWidth, bounds.Height));
        _value.Arrange(new Rect(bounds.X + inputWidth + 1, bounds.Y, valueWidth, 1));
    }
}

/// <summary>Arranges six input cards in three compact rows, retaining two columns at normal terminal
/// widths and stacking them when the available width is too small for useful side-by-side controls.</summary>
internal sealed class InputShowcaseLayout : Control
{
    protected override DesiredSize MeasureCore(MeasureConstraint available) =>
        new(available.MaxWidth ?? 72, 18);

    protected override void ArrangeCore(Rect bounds)
    {
        var children = Children;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            foreach (var child in children) child.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
            return;
        }

        if (bounds.Width < 44)
        {
            var height = Math.Max(0, bounds.Height / children.Count);
            for (var i = 0; i < children.Count; i++)
                children[i].Arrange(new Rect(bounds.X, bounds.Y + i * height, bounds.Width, height));
            return;
        }

        var leftWidth = (bounds.Width - 1) / 2;
        var rightWidth = bounds.Width - leftWidth - 1;
        var rowHeights = new[] { Math.Min(3, bounds.Height), Math.Min(5, Math.Max(0, bounds.Height - 3)), Math.Max(0, bounds.Height - 8) };
        var y = bounds.Y;
        for (var row = 0; row < 3; row++)
        {
            var height = rowHeights[row];
            children[row * 2].Arrange(new Rect(bounds.X, y, leftWidth, height));
            children[row * 2 + 1].Arrange(new Rect(bounds.X + leftWidth + 1, y, rightWidth, height));
            y += height;
        }
    }
}

/// <summary>Slider that reports each keyboard-driven value change to its adjacent feedback label.</summary>
internal sealed class FeedbackSlider : Slider
{
    private readonly RichLabel _value;

    public FeedbackSlider(RichLabel value) => _value = value;

    internal void UpdateValue() => _value.Text = new RoleText(Value.ToString("F0"), Theme.Caption);

    protected override bool OnKey(KeyEvent e)
    {
        var before = Value;
        var handled = base.OnKey(e);
        if (Value != before) UpdateValue();
        return handled;
    }
}

/// <summary>Radio group that reports its selected item after Up/Down navigation.</summary>
internal sealed class FeedbackRadioGroup : RadioGroup<string>
{
    private readonly RichLabel _value;

    public FeedbackRadioGroup(RichLabel value) => _value = value;

    protected override bool OnKey(KeyEvent e)
    {
        var before = SelectedIndex;
        var handled = base.OnKey(e);
        if (SelectedIndex != before && SelectedIndex >= 0 && SelectedIndex < Items.Count)
            _value.Text = new RoleText(Items[SelectedIndex], Theme.Caption);
        return handled;
    }
}

/// <summary>Toggle switch that reports its new on/off value after activation.</summary>
internal sealed class FeedbackToggle : ToggleSwitch
{
    private readonly RichLabel _value;

    public FeedbackToggle(string text, RichLabel value)
    {
        Text = text;
        _value = value;
    }

    protected override bool OnKey(KeyEvent e)
    {
        var before = IsChecked;
        var handled = base.OnKey(e);
        if (IsChecked != before) _value.Text = new RoleText(IsChecked == true ? "On" : "Off", Theme.Caption);
        return handled;
    }
}

/// <summary>Focusable host for the immediate-mode select list, with arrow-key selection and live feedback.</summary>
internal sealed class SelectHost : Control
{
    private readonly Select<string> _select;
    private readonly RichLabel _value;

    public SelectHost(IReadOnlyList<string> items, RichLabel value)
    {
        Focusable = true;
        _value = value;
        _select = new Select<string>(items) { SelectedIndex = 0 };
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 12, 3);

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0) frame.Render(_select, Bounds);
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || _select.Items.Count == 0) return false;
        var index = _select.SelectedIndex;
        switch (e.Key)
        {
            case Key.Up: index = (index - 1 + _select.Items.Count) % _select.Items.Count; break;
            case Key.Down: index = (index + 1) % _select.Items.Count; break;
            default: return false;
        }
        _select.SelectedIndex = index;
        _value.Text = new RoleText(_select.Format(_select.Items.GetItem(index)), Theme.Caption);
        Invalidate();
        return true;
    }
}

/// <summary>Focusable host for the immediate-mode multi-select list, supporting navigation and Space toggling.</summary>
internal sealed class MultiSelectHost : Control
{
    private readonly HashSet<int> _selected = [];
    private readonly MultiSelect<string> _multi;
    private readonly RichLabel _value;

    public MultiSelectHost(IReadOnlyList<string> items, RichLabel value)
    {
        Focusable = true;
        _value = value;
        _multi = new MultiSelect<string>(items) { ActiveIndex = 0, Selected = _selected };
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 12, 3);

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0) frame.Render(_multi, Bounds);
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || _multi.Items.Count == 0) return false;
        switch (e.Key)
        {
            case Key.Up: _multi.ActiveIndex = (_multi.ActiveIndex - 1 + _multi.Items.Count) % _multi.Items.Count; break;
            case Key.Down: _multi.ActiveIndex = (_multi.ActiveIndex + 1) % _multi.Items.Count; break;
            case Key.Space:
                if (!_selected.Add(_multi.ActiveIndex)) _selected.Remove(_multi.ActiveIndex);
                UpdateValue();
                break;
            default: return false;
        }
        Invalidate();
        return true;
    }

    private void UpdateValue()
    {
        var chosen = _selected.OrderBy(index => index).Select(index => _multi.Items.GetItem(index));
        var text = string.Join(", ", chosen);
        _value.Text = new RoleText(text.Length == 0 ? "None" : text, Theme.Caption);
    }
}

/// <summary>Calendar that reports the highlighted date after arrow-key movement.</summary>
internal sealed class FeedbackCalendar : Calendar
{
    private readonly RichLabel _value;

    public FeedbackCalendar(RichLabel value) => _value = value;

    protected override bool OnKey(KeyEvent e)
    {
        var before = SelectedDate;
        var handled = base.OnKey(e);
        if (SelectedDate != before)
            _value.Text = new RoleText(SelectedDate.ToString("ddd, dd MMM"), Theme.Caption);
        return handled;
    }
}

