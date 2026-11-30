// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Navigation widgets gallery page: menu commands, navigable breadcrumbs and live status
/// segments, plus focus-triggered tooltips and an anchored popover dismissed with Escape.</summary>
public sealed class NavigationPage : Component
{
    protected override Control CreateContent()
    {
        var menuResult = new RichLabel(new RoleText("Choose a menu action", Theme.Fg(Theme.Muted)));
        var pathResult = new RichLabel(new RoleText("Choose a breadcrumb", Theme.Fg(Theme.Muted)));
        var statusHost = new NavigationStatusHost();
        statusHost.SetSegments(["Ready", "No action yet"]);

        void SetResult(RichLabel label, string text)
        {
            label.Text = new RoleText(text, Theme.Fg(Theme.Accent));
            Invalidate();
        }

        var menuBar = new MenuBar
        {
            Focusable = true,
            Items =
            [
                new MenuItem("File", new Command("gallery.nav.file", _ =>
                {
                    SetResult(menuResult, "File menu command ran");
                    statusHost.SetSegments(["File", "Menu command ran"]);
                    return ValueTask.CompletedTask;
                }, "Run File command")),
                new MenuItem("View", new Command("gallery.nav.view", _ =>
                {
                    SetResult(menuResult, "View menu command ran");
                    statusHost.SetSegments(["View", "Menu command ran"]);
                    return ValueTask.CompletedTask;
                }, "Run View command")),
                new MenuItem("Help", new Command("gallery.nav.help", _ =>
                {
                    SetResult(menuResult, "Help menu command ran");
                    statusHost.SetSegments(["Help", "Menu command ran"]);
                    return ValueTask.CompletedTask;
                }, "Run Help command")),
            ],
        };
        var menuContent = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        menuContent.Add(menuBar);
        menuContent.Add(menuResult);

        var breadcrumb = new Breadcrumb
        {
            Segments = ["Home", "Projects", "Gallery"],
            ActiveIndex = 2,
        };
        breadcrumb.SegmentInvoked += index =>
        {
            var destination = breadcrumb.Segments[index];
            SetResult(pathResult, $"Navigated to {destination}");
            statusHost.SetSegments(["Path", destination]);
        };
        var pathContent = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        pathContent.Add(breadcrumb);
        pathContent.Add(pathResult);

        var tipButton = new Button("Focus for tooltip");
        var tooltip = new Tooltip { Target = tipButton, Text = "Focus or hover shows this hint" };
        var tooltipHost = new TooltipHost(tipButton, tooltip);

        var popoverOverlay = new AnchoredPopoverOverlay { LayoutStyle = new LayoutStyle { Height = 6 } };
        PopoverPanel? popover = null;
        Button? popoverButton = null;

        void ClosePopover()
        {
            if (popover is null) return;
            popoverOverlay.Remove(popover);
            popover = null;
            Application.SetFocus(popoverButton);
            Invalidate();
        }

        var togglePopover = new Command("gallery.nav.toggle-popover", _ =>
        {
            if (popover is not null)
            {
                ClosePopover();
                return ValueTask.CompletedTask;
            }

            popover = new PopoverPanel(ClosePopover)
            {
                IsOpen = true,
                Focusable = true,
                LayoutStyle = new LayoutStyle { Width = 34, Height = 4 },
            };
            popover.Add(new Label("Popover anchored below its opener"));
            popoverOverlay.Anchor = popoverButton;
            popoverOverlay.Add(popover);
            Application.SetFocus(popover);
            Invalidate();
            return ValueTask.CompletedTask;
        }, "Toggle anchored popover");
        var interactionContent = new Column { LayoutStyle = new LayoutStyle { Gap = 1 } };
        interactionContent.Add(tooltipHost);
        interactionContent.Add(popoverButton = new Button("Open anchored popover", togglePopover));
        interactionContent.Add(popoverOverlay);

        menuContent.Add(new Caption("The status bar below changes as menu items and breadcrumb selections change."));
        menuContent.Add(new Card("Live status", statusHost));

        var tabs = new Tabs
        {
            Titles = ["Menu & status", "Breadcrumb", "Tooltip & popover"],
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(menuContent);
        tabs.Add(pathContent);
        tabs.Add(interactionContent);
        return new Column([new Card("Navigation widgets · Left/Right switches panes", tabs) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }]);
    }
}

/// <summary>Replaces the immutable-segment StatusBar when an interaction changes its displayed segments.</summary>
internal sealed class NavigationStatusHost : Control
{
    private StatusBar? _statusBar;

    public void SetSegments(IReadOnlyList<string> segments)
    {
        if (_statusBar is not null) Remove(_statusBar);
        _statusBar = new StatusBar { Segments = segments };
        Add(_statusBar);
        Invalidate();
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => _statusBar is null ? new DesiredSize(0, 1) : _statusBar.Measure(available);

    protected override void ArrangeCore(Rect bounds) => _statusBar?.Arrange(bounds);
}

/// <summary>Positions the button and its target-associated Tooltip in a fixed two-row region.</summary>
internal sealed class TooltipHost : Control
{
    private readonly Button _button;
    private readonly Tooltip _tooltip;

    public TooltipHost(Button button, Tooltip tooltip)
    {
        _button = button;
        _tooltip = tooltip;
        Add(button);
        Add(tooltip);
    }

    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 40, 2);

    protected override void ArrangeCore(Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        _button.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, 1));
        _tooltip.Arrange(new Rect(bounds.X, Math.Min(bounds.Bottom - 1, bounds.Y + 1), bounds.Width, 1));
    }
}



/// <summary>Positions the active popover below its opener, clipped to the overlay's available area.</summary>
internal sealed class AnchoredPopoverOverlay : Overlay
{
    public Button? Anchor { get; set; }

    protected override void ArrangeCore(Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var width = Math.Min(bounds.Width, (int)(child.LayoutStyle.Width is { } requestedWidth ? requestedWidth : child.Measure(new MeasureConstraint(bounds.Width, bounds.Height)).Width));
            var height = Math.Min(bounds.Height, (int)(child.LayoutStyle.Height is { } requestedHeight ? requestedHeight : child.Measure(new MeasureConstraint(bounds.Width, bounds.Height)).Height));
            var anchorX = Anchor?.Bounds.X ?? bounds.X;
            var x = Math.Clamp(anchorX, bounds.X, bounds.Right - width);
            child.Arrange(new Rect(x, bounds.Y, width, height));
        }
    }
}

/// <summary>A focusable Popover whose Escape handler closes it and returns focus to its opener.</summary>
internal sealed class PopoverPanel : Popover
{
    private readonly Action _close;

    public PopoverPanel(Action close) => _close = close;

    protected override bool OnPreviewKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key != Key.Escape) return false;
        _close();
        return true;
    }
}
