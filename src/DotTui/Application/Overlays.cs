// SPDX-License-Identifier: MIT

using DotTui.Styling;
using DotTui.Widgets;

namespace DotTui;

/// <summary>The side of an anchor rectangle an overlay prefers to open on.</summary>
public enum AnchorSide
{
    /// <summary>Below the anchor, left edges aligned.</summary>
    Below,
    /// <summary>Above the anchor, left edges aligned.</summary>
    Above,
    /// <summary>To the left of the anchor, top edges aligned.</summary>
    Left,
    /// <summary>To the right of the anchor, top edges aligned.</summary>
    Right,
}

/// <summary>A screen corner an overlay can be pinned to.</summary>
public enum ScreenCorner
{
    /// <summary>The top-left corner.</summary>
    TopLeft,
    /// <summary>The top-right corner.</summary>
    TopRight,
    /// <summary>The bottom-left corner.</summary>
    BottomLeft,
    /// <summary>The bottom-right corner.</summary>
    BottomRight,
}

/// <summary>Where an overlay is placed on screen. Create one with <see cref="Centered"/>, <see cref="Anchored"/> or <see cref="Corner"/>.</summary>
public sealed record OverlayPlacement
{
    private enum PlacementKind { Centered, Anchored, Corner }

    private readonly PlacementKind _kind;
    private readonly Size? _size;
    private readonly Rect _anchor;
    private readonly AnchorSide _side;
    private readonly ScreenCorner _corner;
    private readonly int _margin;

    private OverlayPlacement(PlacementKind kind, Size? size = null, Rect anchor = default, AnchorSide side = AnchorSide.Below, ScreenCorner corner = ScreenCorner.TopLeft, int margin = 0)
    {
        _kind = kind; _size = size; _anchor = anchor; _side = side; _corner = corner; _margin = margin;
    }

    /// <summary>Centres the overlay on the screen at <paramref name="size"/>, or at its own desired size when null.</summary>
    /// <param name="size">The overlay's size, or null to use what the content measures to.</param>
    public static OverlayPlacement Centered(Size? size = null) => new(PlacementKind.Centered, size: size);

    /// <summary>Opens the overlay beside <paramref name="anchor"/>, on <paramref name="preferred"/> when it fits and otherwise flipped to the opposite side, then a perpendicular one; if none fits it is clamped into the screen.</summary>
    /// <param name="anchor">The rectangle to open next to, in screen cells.</param>
    /// <param name="preferred">The preferred side.</param>
    public static OverlayPlacement Anchored(Rect anchor, AnchorSide preferred = AnchorSide.Below) => new(PlacementKind.Anchored, anchor: anchor, side: preferred);

    /// <summary>Pins the overlay to a screen corner, <paramref name="margin"/> cells in from both edges.</summary>
    /// <param name="corner">The corner.</param>
    /// <param name="margin">The gap to the screen edges, in cells.</param>
    public static OverlayPlacement Corner(ScreenCorner corner, int margin = 1) => new(PlacementKind.Corner, corner: corner, margin: Math.Max(0, margin));

    /// <summary>Resolves the overlay's rectangle for a content of <paramref name="desired"/> size on a screen of <paramref name="screen"/> size.</summary>
    internal Rect Resolve(Size desired, Size screen)
    {
        var width = Math.Clamp(_size?.Width ?? desired.Width, 0, screen.Width);
        var height = Math.Clamp(_size?.Height ?? desired.Height, 0, screen.Height);
        switch (_kind)
        {
            case PlacementKind.Centered:
                return new Rect((screen.Width - width) / 2, (screen.Height - height) / 2, width, height);
            case PlacementKind.Corner:
                {
                    var x = _corner is ScreenCorner.TopLeft or ScreenCorner.BottomLeft ? _margin : screen.Width - width - _margin;
                    var y = _corner is ScreenCorner.TopLeft or ScreenCorner.TopRight ? _margin : screen.Height - height - _margin;
                    return ClampInto(new Rect(x, y, width, height), screen);
                }
            default:
                {
                    foreach (var side in SidesToTry(_side))
                    {
                        var candidate = At(side, width, height);
                        if (candidate.X >= 0 && candidate.Y >= 0 && candidate.Right <= screen.Width && candidate.Bottom <= screen.Height) return candidate;
                    }
                    return ClampInto(At(_side, width, height), screen);
                }
        }
    }

    private Rect At(AnchorSide side, int width, int height) => side switch
    {
        AnchorSide.Below => new Rect(_anchor.X, _anchor.Bottom, width, height),
        AnchorSide.Above => new Rect(_anchor.X, _anchor.Y - height, width, height),
        AnchorSide.Left => new Rect(_anchor.X - width, _anchor.Y, width, height),
        _ => new Rect(_anchor.Right, _anchor.Y, width, height),
    };

    private static AnchorSide[] SidesToTry(AnchorSide preferred) => preferred switch
    {
        AnchorSide.Below => [AnchorSide.Below, AnchorSide.Above, AnchorSide.Right, AnchorSide.Left],
        AnchorSide.Above => [AnchorSide.Above, AnchorSide.Below, AnchorSide.Right, AnchorSide.Left],
        AnchorSide.Left => [AnchorSide.Left, AnchorSide.Right, AnchorSide.Below, AnchorSide.Above],
        _ => [AnchorSide.Right, AnchorSide.Left, AnchorSide.Below, AnchorSide.Above],
    };

    private static Rect ClampInto(Rect rect, Size screen) =>
        new(Math.Clamp(rect.X, 0, Math.Max(0, screen.Width - rect.Width)), Math.Clamp(rect.Y, 0, Math.Max(0, screen.Height - rect.Height)), rect.Width, rect.Height);
}

/// <summary>How an overlay behaves.</summary>
public sealed record OverlayOptions
{
    /// <summary>Blocks input to everything beneath it until it closes.</summary>
    public bool Modal { get; init; } = false;
    /// <summary>Closes when Escape reaches the application unhandled.</summary>
    public bool CloseOnEscape { get; init; } = true;
    /// <summary>Closes when a mouse button is pressed outside it. For a non-modal overlay the click then continues to what is underneath; for a modal one it is consumed.</summary>
    public bool CloseOnOutsideClick { get; init; } = true;
}

/// <summary>A live overlay returned by <see cref="Application.ShowOverlay"/>. Closing is idempotent.</summary>
public sealed class OverlayHandle : IDisposable
{
    private readonly Action _close;
    private readonly TaskCompletionSource _closed;

    internal OverlayHandle(Action close, TaskCompletionSource closed) { _close = close; _closed = closed; }

    /// <summary>Completes when the overlay has closed, however that happened.</summary>
    public Task Closed => _closed.Task;

    /// <summary>Closes the overlay, detaching its content and returning focus to the control that had it before. Does nothing when already closed. Dispatcher thread only.</summary>
    public void Close() => _close();

    /// <summary>Equivalent to <see cref="Close"/>.</summary>
    public void Dispose() => Close();
}

public sealed partial class Application
{
    private sealed class OverlayEntry(Control content, OverlayPlacement placement, OverlayOptions options)
    {
        public Control Content { get; } = content;
        public OverlayPlacement Placement { get; } = placement;
        public OverlayOptions Options { get; } = options;
        public Control? PreviousFocus { get; set; }
        public bool TookFocus { get; set; }
        public bool ScopePushed { get; set; }
        public bool Closed { get; set; }
        public TaskCompletionSource ClosedSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<OverlayEntry> _overlays = [];

    /// <summary>Shows <paramref name="content"/> above the whole application: attached to this application (so mounting, focus and a modal <see cref="Dialog"/> work as usual), arranged after the root, rendered after it in insertion order and hit-tested before it. Focus moves to the first focusable control in the content, if there is one, and returns to the previously focused control when the overlay closes. Escape (when nothing handled it) and outside clicks close the topmost overlay that allows it. Dispatcher thread only.</summary>
    /// <param name="content">The control to show; it must not already be in a tree.</param>
    /// <param name="placement">Where to place it.</param>
    /// <param name="options">Modality and dismissal; defaults to non-modal, closing on Escape and outside click.</param>
    /// <returns>A handle to close the overlay and await its closing.</returns>
    /// <exception cref="InvalidOperationException">Called off the dispatcher, or <paramref name="content"/> is already in a tree.</exception>
    public OverlayHandle ShowOverlay(Control content, OverlayPlacement placement, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(placement);
        if (!Dispatcher.CheckAccess()) throw new InvalidOperationException("ShowOverlay must be called on the dispatcher thread.");
        if (content.Parent is not null || content.IsAttached) throw new InvalidOperationException("An overlay's content must not already be in a control tree.");
        var entry = new OverlayEntry(content, placement, options ?? new OverlayOptions());
        _overlays.Add(entry);
        entry.PreviousFocus = _focused;
        content.Attach(this, null);
        if (entry.Options.Modal && content is not Dialog { IsModal: true })
        {
            entry.ScopePushed = true;
            PushModalScope(content);
        }
        var focusable = new List<Control>();
        CollectFocusable(content, focusable);
        if (focusable.Count > 0) { SetFocus(focusable[0]); entry.TookFocus = true; }
        Invalidate();
        return new OverlayHandle(() => CloseOverlay(entry), entry.ClosedSignal);
    }

    private void CloseOverlay(OverlayEntry entry)
    {
        if (entry.Closed) return;
        entry.Closed = true;
        _overlays.Remove(entry);
        if (entry.ScopePushed) _modalScopes.Remove(entry.Content);
        var hadFocus = _focused is { } focused && IsDescendantOrSelf(focused, entry.Content);
        if (_pointerCapture is { } captured && IsDescendantOrSelf(captured, entry.Content)) _pointerCapture = null;
        entry.Content.Detach();
        if ((hadFocus || entry.TookFocus) && entry.PreviousFocus is { IsAttached: true, IsVisible: true, IsEnabled: true } previous && _focused is null or { IsAttached: false })
            SetFocus(previous);
        entry.ClosedSignal.TrySetResult();
        ReconcileHover();
        Invalidate();
    }

    private bool CloseTopmostOverlay(bool onEscape)
    {
        for (var i = _overlays.Count - 1; i >= 0; i--)
        {
            var entry = _overlays[i];
            if (onEscape ? !entry.Options.CloseOnEscape : false) { if (entry.Options.Modal) return false; continue; }
            CloseOverlay(entry);
            return true;
        }
        return false;
    }

    private void CloseAllOverlays()
    {
        for (var i = _overlays.Count - 1; i >= 0; i--) CloseOverlay(_overlays[i]);
    }

    private void ArrangeOverlays(Size screen)
    {
        foreach (var entry in _overlays.ToArray())
        {
            var measured = entry.Content.Measure(new MeasureConstraint(screen.Width, screen.Height));
            var desired = new Size((int)Math.Ceiling(measured.Width), (int)Math.Ceiling(measured.Height));
            entry.Content.Arrange(entry.Placement.Resolve(desired, screen));
        }
    }

    private void RenderOverlays(Frame frame)
    {
        foreach (var entry in _overlays.ToArray())
        {
            var bounds = entry.Content.Bounds;
            if (bounds.IsEmpty) continue;
            frame.Buffer.Fill(bounds, Cell.Empty(Theme.Resolve(ThemeToken.Text)));
            entry.Content.Render(frame);
        }
    }

    /// <summary>The topmost control under <paramref name="point"/>, overlays first (a modal overlay hides everything beneath it), then the current modal scope or the root.</summary>
    private Control? HitTestLayers(Point point)
    {
        for (var i = _overlays.Count - 1; i >= 0; i--)
        {
            var hit = _overlays[i].Content.HitTest(point);
            if (hit is not null) return hit;
            if (_overlays[i].Options.Modal) return null;
        }
        return (_modalScopes.Count > 0 ? _modalScopes[^1] : _root)?.HitTest(point);
    }
}
