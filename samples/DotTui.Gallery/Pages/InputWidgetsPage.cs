// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Input widgets gallery page: <see cref="DatePicker"/> with a range, <see cref="MaskedInput"/> with a phone mask, <see cref="ColorPicker"/> and <see cref="BigTextView"/> showing whatever is typed, each reporting its value.</summary>
public sealed class InputWidgetsPage : Component
{
    protected override Control CreateContent()
    {
        var dateResult = new RichLabel(new RoleText("No date yet", Theme.Fg(Theme.Muted)));
        var today = DateOnly.FromDateTime(DateTime.Today);
        var date = new DatePicker { Minimum = today.AddYears(-1), Maximum = today.AddYears(1), Value = today };
        date.ValueChanged += value => dateResult.Text = new RoleText(value is null ? "Date cleared" : $"{value:ddd d MMM yyyy}", Theme.Fg(Theme.Success));

        var phoneResult = new RichLabel(new RoleText("Incomplete", Theme.Fg(Theme.Muted)));
        var phone = new MaskedInput { Mask = "(000) 000-0000", Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = "Phone number" } };
        phone.RawValueChanged += raw => phoneResult.Text = phone.IsComplete
            ? new RoleText($"Complete: {raw}", Theme.Fg(Theme.Success))
            : new RoleText($"Incomplete: {raw}", Theme.Fg(Theme.Muted));

        var colorResult = new RichLabel(new RoleText("Colour: " + Color.Indexed(4), Theme.Fg(Theme.Success)));
        var color = new ColorPicker { Value = Color.Indexed(4) };
        color.ValueChanged += value => colorResult.Text = new RoleText("Colour: " + value, Tone.Fixed(new Style(value, Color.Default)));

        var big = new BigTextView { Text = "Dot" };
        var bigEditor = new BigTextEditor(big) { Text = "Dot", Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = "Big text" } };

        var cards = new ShowcaseLayout(4, 4, 9, 9);
        cards.Add(new Card("Date picker · Alt+Down", new WidgetWithResult(date, 1, dateResult)));
        cards.Add(new Card("Masked input · digits", new WidgetWithResult(phone, 1, phoneResult)));
        cards.Add(new Card("Colour picker · Tab", new WidgetWithResult(color, 6, colorResult)));
        cards.Add(new Card("Big text · type below", new BigTextDemo(bigEditor, big)));
        return cards;
    }
}

/// <summary>A text field that mirrors its text into a <see cref="BigTextView"/> as it is edited.</summary>
internal sealed class BigTextEditor(BigTextView view) : TextInput
{
    protected override bool OnKey(KeyEvent e)
    {
        var handled = base.OnKey(e);
        view.Text = Text;
        return handled;
    }
}

/// <summary>A text field with the big lettering it drives beneath it.</summary>
internal sealed class BigTextDemo : Control
{
    private readonly TextInput _editor;
    private readonly BigTextView _view;

    public BigTextDemo(TextInput editor, BigTextView view)
    {
        _editor = editor;
        _view = view;
        Add(editor);
        Add(view);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 30, 7);

    protected override void ArrangeCore(Rect bounds)
    {
        _editor.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, Math.Min(1, bounds.Height)));
        _view.Arrange(new Rect(bounds.X, bounds.Y + 2, bounds.Width, Math.Max(0, Math.Min(5, bounds.Height - 2))));
    }
}

/// <summary>A widget of a fixed height with a one-row result line beneath it.</summary>
internal sealed class WidgetWithResult : Control
{
    private readonly Control _widget;
    private readonly int _widgetHeight;
    private readonly RichLabel _result;

    public WidgetWithResult(Control widget, int widgetHeight, RichLabel result)
    {
        _widget = widget;
        _widgetHeight = widgetHeight;
        _result = result;
        Add(widget);
        Add(result);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 30, _widgetHeight + 1);

    protected override void ArrangeCore(Rect bounds)
    {
        var height = Math.Min(_widgetHeight, bounds.Height);
        _widget.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, height));
        _result.Arrange(new Rect(bounds.X, bounds.Y + height, bounds.Width, Math.Max(0, Math.Min(1, bounds.Height - height))));
    }
}

/// <summary>Places cards of fixed heights in two columns, or stacked when the page is too narrow for two useful columns.</summary>
internal sealed class ShowcaseLayout : Control
{
    private readonly int[] _heights;

    public ShowcaseLayout(params int[] heights) => _heights = heights;

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 72, _heights.Sum());

    protected override void ArrangeCore(Rect bounds)
    {
        var children = Children;
        var y = bounds.Y;
        if (bounds.Width < 64)
        {
            for (var i = 0; i < children.Count; i++)
            {
                children[i].Arrange(new Rect(bounds.X, y, bounds.Width, Math.Max(0, Math.Min(_heights[i], bounds.Bottom - y))));
                y += _heights[i];
            }
            return;
        }

        var leftWidth = (bounds.Width - 1) / 2;
        var rightWidth = bounds.Width - leftWidth - 1;
        for (var row = 0; row * 2 < children.Count; row++)
        {
            var left = row * 2;
            var right = left + 1;
            var height = Math.Max(_heights[left], right < children.Count ? _heights[right] : 0);
            height = Math.Max(0, Math.Min(height, bounds.Bottom - y));
            children[left].Arrange(new Rect(bounds.X, y, leftWidth, height));
            if (right < children.Count) children[right].Arrange(new Rect(bounds.X + leftWidth + 1, y, rightWidth, height));
            y += height;
        }
    }
}
