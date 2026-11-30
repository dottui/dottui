// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Containers gallery page: transient <see cref="Application.ShowToast"/> notifications, a gated <see cref="Wizard"/> and an <see cref="Accordion"/>.</summary>
public sealed class ContainersPage : Component
{
    protected override Control CreateContent()
    {
        var count = 0;
        Button Toast(string text, ToastKind kind, string message) => new(text, new Command($"containers.toast.{kind}", _ =>
        {
            Application.ShowToast($"{message} (#{++count})", kind);
            return ValueTask.CompletedTask;
        }, text));

        var toasts = new Row { LayoutStyle = new LayoutStyle { Gap = 2 } };
        toasts.Add(Toast("Info", ToastKind.Info, "Indexing finished in the background."));
        toasts.Add(Toast("Success", ToastKind.Success, "Saved."));
        toasts.Add(Toast("Warning", ToastKind.Warning, "The disk is nearly full: this message is deliberately long so that it wraps within forty columns."));
        toasts.Add(Toast("Error", ToastKind.Error, "Could not reach the server."));
        toasts.Add(new Button("Sticky", new Command("containers.toast.sticky", _ =>
        {
            Application.ShowToast("Click me to dismiss.", ToastKind.Info, Timeout.InfiniteTimeSpan);
            return ValueTask.CompletedTask;
        }, "Sticky")));

        var name = new TextInput();
        var newsletter = new CheckBox { Text = "Send me the newsletter" };
        var terms = new CheckBox { Text = "I accept the terms" };
        var plan = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        plan.Add(newsletter);
        plan.Add(terms);
        var confirm = new Label("Everything is ready. Finish needs the terms accepted on the previous step.");
        var wizard = new Wizard
        {
            Steps =
            [
                new WizardStep("Your name", name, () => name.Text.Trim().Length > 0),
                new WizardStep("Preferences", plan, () => terms.IsChecked == true),
                new WizardStep("Review", confirm),
            ],
            Finish = new Command("containers.wizard.finish", _ =>
            {
                Application.ShowToast($"Welcome, {name.Text.Trim()}!", ToastKind.Success);
                return ValueTask.CompletedTask;
            }, "Finish"),
            Cancel = new Command("containers.wizard.cancel", _ =>
            {
                Application.ShowToast("Wizard cancelled.", ToastKind.Warning);
                return ValueTask.CompletedTask;
            }, "Cancel"),
        };

        var accordion = new Accordion
        {
            Sections =
            [
                new AccordionSection("Appearance", new Label("Theme, font size and colours.")),
                new AccordionSection("Keyboard", new Label("Up and Down move between headers; Enter or Space toggles.")),
                new AccordionSection("Account", new Label("Opening a section closes the previous one.")),
            ],
        };
        accordion.SetExpanded(0, true);

        var column = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        column.Add(new Card("Toasts: bottom-right, newest at the bottom, at most five, gone after four seconds or a click", toasts));
        column.Add(new Card("Wizard: Next stays disabled until the step's gate allows it", wizard));
        column.Add(new Card("Accordion: one section open at a time", accordion));
        return column;
    }
}
