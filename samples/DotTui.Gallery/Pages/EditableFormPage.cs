// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Editable form gallery page: real DotTui.Widgets.Field/DotTui.Widgets.Form with synchronous validators,
/// stacked via <see cref="StackedForm"/> (Form itself does not lay its Fields out - see that type's
/// doc comment for why a small subclass is needed here).</summary>
public sealed class EditableFormPage : Component
{
    protected override Control CreateContent()
    {
        var nameInput = new TextInput();
        var emailInput = new TextInput();
        var ageInput = new NumericInput();
        var subscribe = new CheckBox { Text = "Subscribe to updates" };
        var summary = new Caption("Not submitted yet.");

        var nameField = new Field
        {
            Label = "Name (required):",
            Input = new InputWell(nameInput),
            LayoutStyle = new LayoutStyle { Height = 3 },
            Validator = _ => string.IsNullOrWhiteSpace(nameInput.Text)
                ? new ValidationMessage("required", "Name is required.", ValidationSeverity.Error)
                : null,
        };
        var emailField = new Field
        {
            Label = "Email (must contain '@'):",
            Input = new InputWell(emailInput),
            LayoutStyle = new LayoutStyle { Height = 3 },
            Validator = _ => emailInput.Text.Length > 0 && !emailInput.Text.Contains('@')
                ? new ValidationMessage("email", "Email must contain '@'.", ValidationSeverity.Error)
                : null,
        };
        var ageField = new Field
        {
            Label = "Age (0-120, optional):",
            Input = new InputWell(ageInput),
            LayoutStyle = new LayoutStyle { Height = 3 },
            Validator = _ =>
            {
                if (ageInput.Text.Length == 0) { ageInput.Number = null; return null; }
                if (!int.TryParse(ageInput.Text, out var age) || age is < 0 or > 120)
                    return new ValidationMessage("age", "Age must be a whole number from 0 to 120.", ValidationSeverity.Error);
                ageInput.Number = age;
                return null;
            },
        };

        var form = new StackedForm();
        form.Add(nameField);
        form.Add(emailField);
        form.Add(ageField);
        form.LayoutStyle = new LayoutStyle { Height = 9 };

        var submit = new Command("form.submit", _ =>
        {
            var errors = form.ValidateAll();
            // Each field already shows its own message inline, so a failed submit only counts them; that
            // also keeps the result to one line on an 80x24 terminal.
            var result = errors.Count switch
            {
                0 => $"Submitted: {nameInput.Text}, {(emailInput.Text.Length > 0 ? emailInput.Text : "no email")}, age {(ageInput.Number is { } a ? a.ToString() : "not given")}, {(subscribe.IsChecked == true ? "subscribed" : "not subscribed")}.",
                1 => "1 field needs attention: see its message above.",
                _ => $"{errors.Count} fields need attention: see their messages above.",
            };
            summary.Text = result;
            summary.TextTone = Theme.Fg(errors.Count == 0 ? Theme.Success : Theme.Danger);
            return ValueTask.CompletedTask;
        }, "Submit");
        form.Submit = submit;

        var details = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        details.Add(form);
        details.Add(subscribe);
        details.Add(new Button("Submit", submit));

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Your details", details));
        column.Add(new Card("Submission result", summary));
        return column;
    }
}

/// <summary>Form (DotTui core) holds Submit/Cancel commands and exposes <c>Fields =&gt;
/// Children.OfType&lt;Field&gt;()</c> but its own ArrangeCore is the inherited Control default - passing
/// its full bounds through to every child unchanged - so multiple Fields added directly to a plain Form
/// would all overlap at identical bounds. This subclass adds the missing vertical stacking (using each
/// child's own LayoutStyle.Height, since Field.MeasureCore is not overridden and cannot report an
/// intrinsic size) without needing DotTui's internal FlexArrange helper (internal to a different
/// assembly).</summary>
internal sealed class StackedForm : Form
{
    private const int DefaultFieldHeight = 3;

    protected override void ArrangeCore(Rect bounds)
    {
        var y = bounds.Y;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var height = (int)(child.LayoutStyle.Height ?? DefaultFieldHeight);
            var remaining = Math.Max(0, bounds.Bottom - y);
            child.Arrange(new Rect(bounds.X, y, bounds.Width, Math.Min(height, remaining)));
            y += height;
        }
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        double height = 0;
        foreach (var child in Children) if (child.IsVisible) height += child.LayoutStyle.Height ?? DefaultFieldHeight;
        return new DesiredSize(available.MaxWidth ?? 0, available.MaxHeight ?? height);
    }
}
