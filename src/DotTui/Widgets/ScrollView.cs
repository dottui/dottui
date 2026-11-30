// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>The directions a <see cref="ScrollView"/> scrolls in, and so how it lays its children out.</summary>
public enum ScrollAxes
{
    /// <summary>Children are stacked top to bottom, each measured at the viewport's width, and the view scrolls vertically.</summary>
    Vertical,
    /// <summary>Children are placed left to right, each measured at the viewport's height, and the view scrolls horizontally.</summary>
    Horizontal,
    /// <summary>Every child is measured unconstrained and placed at the same origin; the view scrolls in both directions over the largest child.</summary>
    Both,
}

/// <summary>Scrollable viewport over its children. <see cref="Axes"/> chooses the layout: <see cref="ScrollAxes.Both"/> (the default) places every child at one origin at its unconstrained
/// size, while <see cref="ScrollAxes.Vertical"/> and <see cref="ScrollAxes.Horizontal"/> stack the children along the scroll axis and measure each at the viewport's size on the other axis, so wrapping
/// text wraps at the view's width. The view honours its own <see cref="LayoutStyle.Padding"/>, each child's <see cref="LayoutStyle.Margin"/> and the view's <see cref="LayoutStyle.Gap"/>, as <see cref="Column"/> does,
/// keeps <see cref="State"/>'s content and viewport extents current on every arrange, and clips its children to the viewport.</summary>
public class ScrollView : Control
{
    private readonly List<Control> _visible = [];
    private int[] _sizes = [];
    private int[] _crossSizes = [];
    private Rect _contentArea;
    private int[] _starts = [];
    private readonly Dictionary<Control, HeightEntry> _heights = new(ReferenceEqualityComparer.Instance);

    private sealed class HeightEntry
    {
        public long Version = -1;
        public int Epoch;
        public int Width0 = -1, Height0, Width1 = -1, Height1;
    }

    /// <summary>Tracks scroll offset and content/viewport extents for this view; also the
    /// <see cref="DotTui.Widgets.Scrollbar.Target"/> a <see cref="DotTui.Widgets.Scrollbar"/> binds to. The viewport extent excludes the view's padding.</summary>
    public ScrollState State { get; } = new();

    /// <summary>How the children are laid out and which directions scroll. Defaults to <see cref="ScrollAxes.Both"/>.</summary>
    public ScrollAxes Axes { get; init; } = ScrollAxes.Both;

    /// <summary>Whether a <see cref="ScrollAxes.Vertical"/> view caches each child's height and keeps the cost of a frame proportional to what is on screen rather than to the number of children. Ignored for the other axes.
    /// The cache holds one height per child and width (two widths, so the width changes of a scrollbar appearing do not thrash it), valid while the child's <see cref="Control.SubtreeVersion"/> and the
    /// application's theme and capabilities are unchanged, so a child that changes size must call <c>Invalidate</c> when it does (a control that redraws itself already does). Only children within one viewport
    /// above and two below the visible rows are given real bounds; the rest get an empty rectangle, so they are neither rendered nor hit-tested. Measuring every child once is still needed to know the content height.</summary>
    public bool Virtualize { get; init; }

    private bool Stacked => Axes != ScrollAxes.Both;
    private bool Vertical => Axes != ScrollAxes.Horizontal;

    private static MeasureConstraint Deflate(MeasureConstraint available, Insets insets) =>
        new(available.MaxWidth is { } w ? Math.Max(0, w - insets.Horizontal) : null,
            available.MaxHeight is { } h ? Math.Max(0, h - insets.Vertical) : null);

    /// <summary>Measures the children as <see cref="Axes"/> describes (stacked children at the offered size on the cross axis, otherwise unconstrained) and returns the largest width/height,
    /// plus padding, filling the available size on constrained axes.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var padding = LayoutStyle.Padding;
        var inner = Deflate(available, padding);
        if (Scrollbar == ScrollbarVisibility.Always)
            inner = Axes == ScrollAxes.Horizontal
                ? new MeasureConstraint(inner.MaxWidth, inner.MaxHeight is { } ih ? Math.Max(0, ih - 1) : null)
                : new MeasureConstraint(inner.MaxWidth is { } iw ? Math.Max(0, iw - 1) : null, inner.MaxHeight);
        double w = 0, h = 0;
        var count = 0;
        foreach (var c in Children)
        {
            if (!c.IsVisible) continue;
            var margin = c.LayoutStyle.Margin;
            double dw, dh;
            if (Virtualize && Axes == ScrollAxes.Vertical && inner.MaxWidth is { } maxWidth)
            {
                dw = Math.Max(0, maxWidth - margin.Horizontal);
                dh = CachedHeight(c, (int)Math.Ceiling(dw));
            }
            else
            {
                var d = c.Measure(MeasureConstraintFor(inner, margin));
                dw = d.Width; dh = d.Height;
            }
            var cw = dw + margin.Horizontal;
            var ch = dh + margin.Vertical;
            switch (Axes)
            {
                case ScrollAxes.Both: w = Math.Max(w, cw); h = Math.Max(h, ch); break;
                case ScrollAxes.Vertical: w = Math.Max(w, cw); h += ch; break;
                default: w += cw; h = Math.Max(h, ch); break;
            }
            count++;
        }
        var gap = Math.Max(0, count - 1) * LayoutStyle.Gap;
        if (Axes == ScrollAxes.Vertical) h += gap;
        else if (Axes == ScrollAxes.Horizontal) w += gap;
        return new DesiredSize(available.MaxWidth ?? (w + padding.Horizontal), available.MaxHeight ?? (h + padding.Vertical));
    }

    private MeasureConstraint MeasureConstraintFor(MeasureConstraint inner, Insets margin) => Axes switch
    {
        ScrollAxes.Vertical => new MeasureConstraint(inner.MaxWidth is { } w ? Math.Max(0, w - margin.Horizontal) : null, null),
        ScrollAxes.Horizontal => new MeasureConstraint(null, inner.MaxHeight is { } h ? Math.Max(0, h - margin.Vertical) : null),
        _ => new MeasureConstraint(null, null),
    };

    /// <summary>Updates <see cref="State"/>'s viewport extent from the padded bounds (less the scrollbar, when showing) and its content extent from the children's measured sizes, then arranges each child offset by
    /// <see cref="ScrollState.Offset"/>.</summary>
    protected override void ArrangeCore(Rect bounds)
    {
        var inner = bounds.Deflate(LayoutStyle.Padding);
        _visible.Clear();
        foreach (var c in Children) if (c.IsVisible) _visible.Add(c);
        var n = _visible.Count;
        if (_sizes.Length < n) { _sizes = new int[Math.Max(n, _sizes.Length * 2)]; _crossSizes = new int[_sizes.Length]; _starts = new int[_sizes.Length]; }

        var vertical = Vertical; // the scroll axis, and the axis the scrollbar lies along
        var crossFull = vertical ? inner.Width : inner.Height;
        var mainViewport = vertical ? inner.Height : inner.Width;
        var canHaveBar = Scrollbar != ScrollbarVisibility.Hidden && crossFull >= 2;
        var virtualize = Virtualize && Axes == ScrollAxes.Vertical;
        int content;
        bool showBar;
        if (!Stacked)
        {
            // One origin: every child at its unconstrained size.
            double contentW = 0, contentH = 0;
            for (var i = 0; i < n; i++)
            {
                var margin = _visible[i].LayoutStyle.Margin;
                var d = _visible[i].Measure(new MeasureConstraint(null, null));
                _crossSizes[i] = (int)Math.Ceiling(d.Width) + margin.Horizontal;
                _sizes[i] = (int)Math.Ceiling(d.Height) + margin.Vertical;
                contentW = Math.Max(contentW, _crossSizes[i]); contentH = Math.Max(contentH, _sizes[i]);
            }
            content = (int)contentH;
            showBar = canHaveBar && (Scrollbar == ScrollbarVisibility.Always || content > mainViewport);
            _barVisible = showBar;
            _contentArea = new Rect(inner.X, inner.Y, Math.Max(0, inner.Width - (showBar ? 1 : 0)), inner.Height);
            State.SetViewportExtent(new Size(_contentArea.Width, _contentArea.Height));
            State.SetContentExtent(new Size((int)contentW, content));
        }
        else
        {
            if (!canHaveBar) { showBar = false; content = MeasureStacked(crossFull, vertical, virtualize); }
            else if (Scrollbar == ScrollbarVisibility.Always) { showBar = true; content = MeasureStacked(crossFull - 1, vertical, virtualize); }
            else
            {
                // Auto: does the content overflow at the full width? The bar then takes a column, which can only make wrapped content taller.
                content = MeasureStacked(crossFull, vertical, virtualize);
                showBar = content > mainViewport;
                if (showBar) content = MeasureStacked(crossFull - 1, vertical, virtualize);
            }
            _barVisible = showBar;
            var barSize = showBar ? 1 : 0;
            _contentArea = vertical ? new Rect(inner.X, inner.Y, Math.Max(0, inner.Width - barSize), inner.Height) : new Rect(inner.X, inner.Y, inner.Width, Math.Max(0, inner.Height - barSize));
            State.SetViewportExtent(new Size(_contentArea.Width, _contentArea.Height));
            State.SetContentExtent(vertical ? new Size(_contentArea.Width, content) : new Size(content, _contentArea.Height));
        }
        _barArea = !showBar ? default : vertical ? new Rect(bounds.Right - 1, inner.Y, 1, inner.Height) : new Rect(inner.X, bounds.Bottom - 1, inner.Width, 1);
        ApplyFollow();

        var area = _contentArea;
        if (!Stacked)
        {
            for (var i = 0; i < n; i++)
            {
                var margin = _visible[i].LayoutStyle.Margin;
                _visible[i].Arrange(new Rect(area.X - State.Offset.X + margin.Left, area.Y - State.Offset.Y + margin.Top, Math.Max(0, _crossSizes[i] - margin.Horizontal), Math.Max(0, _sizes[i] - margin.Vertical)));
            }
            return;
        }

        var offset = vertical ? State.Offset.Y : State.Offset.X;
        var windowStart = (long)offset - area.Height;
        var windowEnd = (long)offset + 2L * area.Height;
        for (var i = 0; i < n; i++)
        {
            var child = _visible[i];
            var margin = child.LayoutStyle.Margin;
            var size = _sizes[i];
            if (virtualize && (_starts[i] + (long)size <= windowStart || _starts[i] >= windowEnd))
            {
                // Off screen by more than a viewport: park it with an empty rectangle so rendering and hit testing skip it.
                if (!child.Bounds.IsEmpty) child.Arrange(new Rect(bounds.X, bounds.Y, 0, 0));
                continue;
            }
            var cursor = (vertical ? area.Y : area.X) - offset + _starts[i];
            child.Arrange(vertical
                ? new Rect(area.X + margin.Left, cursor + margin.Top, Math.Max(0, area.Width - margin.Horizontal), Math.Max(0, size - margin.Vertical))
                : new Rect(cursor + margin.Left, area.Y + margin.Top, Math.Max(0, size - margin.Horizontal), Math.Max(0, area.Height - margin.Vertical)));
        }
        if (virtualize && _heights.Count > n) PruneHeights();
    }

    /// <summary>Measures every visible child at <paramref name="cross"/> on the cross axis, recording each one's main-axis size (with margins) and start, and returns the content's main-axis size.</summary>
    private int MeasureStacked(int cross, bool vertical, bool virtualize)
    {
        var gap = LayoutStyle.Gap;
        long total = 0;
        for (var i = 0; i < _visible.Count; i++)
        {
            var margin = _visible[i].LayoutStyle.Margin;
            var marginCross = vertical ? margin.Horizontal : margin.Vertical;
            var marginMain = vertical ? margin.Vertical : margin.Horizontal;
            var avail = Math.Max(0, cross - marginCross);
            int main;
            if (virtualize) main = CachedHeight(_visible[i], avail);
            else
            {
                var d = _visible[i].Measure(vertical ? new MeasureConstraint(avail, null) : new MeasureConstraint(null, avail));
                main = (int)Math.Ceiling(vertical ? d.Height : d.Width);
            }
            _sizes[i] = main + marginMain;
            _starts[i] = (int)Math.Min(int.MaxValue / 2, total);
            total += _sizes[i] + gap;
        }
        total = Math.Max(0, total - (_visible.Count > 0 ? gap : 0));
        return (int)Math.Min(int.MaxValue / 2, total);
    }

    /// <summary>The measured height of <paramref name="child"/> at <paramref name="width"/>, from the cache while the child's <see cref="Control.SubtreeVersion"/> and the application's layout epoch are unchanged.</summary>
    private int CachedHeight(Control child, int width)
    {
        var epoch = child.ApplicationLayoutEpoch;
        if (!_heights.TryGetValue(child, out var entry)) _heights[child] = entry = new HeightEntry();
        if (entry.Version != child.SubtreeVersion || entry.Epoch != epoch) entry.Width0 = entry.Width1 = -1;
        else if (entry.Width0 == width) return entry.Height0;
        else if (entry.Width1 == width) return entry.Height1;
        var height = (int)Math.Ceiling(child.Measure(new MeasureConstraint(width, null)).Height);
        entry.Width1 = entry.Width0; entry.Height1 = entry.Height0;
        entry.Width0 = width; entry.Height0 = height;
        // Read after measuring: a child that invalidates itself while it measures must not look stale on the next frame.
        entry.Version = child.SubtreeVersion; entry.Epoch = epoch;
        return height;
    }

    private void PruneHeights()
    {
        List<Control>? stale = null;
        foreach (var child in _heights.Keys)
            if (!ReferenceEquals(child.Parent, this) || !child.IsVisible) (stale ??= []).Add(child);
        if (stale is null) return;
        foreach (var child in stale) _heights.Remove(child);
    }

    /// <summary>Renders the children that intersect the viewport through a frame clipped to it (the bounds minus padding and the scrollbar), so a child that is partly scrolled out of view cannot paint over its surroundings,
    /// then draws the scrollbar and, over the last viewport row, the jump-to-latest label when they are showing.</summary>
    protected override void RenderChildren(Frame frame)
    {
        var clipped = frame.Clipped(_contentArea);
        foreach (var child in _visible)
            if (child.IsVisible && !child.Bounds.IsEmpty && child.Bounds.Intersect(_contentArea) is { IsEmpty: false }) child.Render(clipped);
        if (_barVisible) DrawScrollbar(frame);
        if (JumpLabelArea() is { } label) frame.Buffer.PutTextLine(label, JumpToLatestLabel, ThemeStyle(ThemeToken.Overlay));
    }

    /// <summary>A point in the view's padding, on its scrollbar, or on the jump-to-latest label, belongs to the view itself, not to a child that is scrolled behind it.</summary>
    internal override bool CapturesPointAt(Point point) => !_contentArea.Contains(point) || (JumpLabelArea() is { } label && label.Contains(point));

    // ---- Scrollbar --------------------------------------------------------------------------------------------------------------------------------

    private bool _barVisible;
    private Rect _barArea;
    private int? _barGrab;

    /// <summary>When the view draws its own scrollbar: never (the default), only while the content is larger than the viewport, or always. The bar takes the view's last column (the last row of a <see cref="ScrollAxes.Horizontal"/> view) and the
    /// children are measured and laid out in the width that is left, so a bar that appears or disappears reflows wrapping text. It is drawn with <see cref="ThemeToken.ScrollbarTrack"/> and <see cref="ThemeToken.ScrollbarThumb"/>; pressing on the thumb drags it, pressing on
    /// the track jumps there and goes on dragging, and both stop <see cref="Follow"/> like any other user scroll.</summary>
    public ScrollbarVisibility Scrollbar { get; init; } = ScrollbarVisibility.Hidden;

    /// <summary>Whether the scrollbar is showing now (after the last arrange).</summary>
    public bool IsScrollbarVisible => _barVisible;

    private void DrawScrollbar(Frame frame)
    {
        var vertical = MainIsVertical;
        var length = vertical ? _barArea.Height : _barArea.Width;
        if (length <= 0) return;
        var geometry = ScrollbarGeometry.Compute(length, vertical ? State.ViewportExtent.Height : State.ViewportExtent.Width, vertical ? State.ContentExtent.Height : State.ContentExtent.Width, MainOffset);
        var track = new Cell("░", 1, ThemeStyle(ThemeToken.ScrollbarTrack));
        var thumb = new Cell("█", 1, ThemeStyle(ThemeToken.ScrollbarThumb));
        var buffer = frame.Buffer;
        for (var i = 0; i < length; i++)
            buffer.SetCell(vertical ? _barArea.X : _barArea.X + i, vertical ? _barArea.Y + i : _barArea.Y, geometry.IsOnThumb(i) ? thumb : track);
    }

    private bool HandleScrollbarMouse(MouseEvent e)
    {
        var vertical = MainIsVertical;
        var length = vertical ? _barArea.Height : _barArea.Width;
        if (length <= 0) return false;
        var position = vertical ? e.Position.Y - _barArea.Y : e.Position.X - _barArea.X;
        var geometry = ScrollbarGeometry.Compute(length, vertical ? State.ViewportExtent.Height : State.ViewportExtent.Width, vertical ? State.ContentExtent.Height : State.ContentExtent.Width, MainOffset);
        if (e.Action == MouseAction.Press)
        {
            _barGrab = geometry.GrabFor(position);
            if (!geometry.IsOnThumb(position)) ScrollByUser(geometry.OffsetFor(position, _barGrab.Value) - MainOffset, vertical);
            CapturePointer();
            return true;
        }
        if (_barGrab is not { } grab) return false;
        if (e.Action is MouseAction.Drag or MouseAction.Move) ScrollByUser(geometry.OffsetFor(position, grab) - MainOffset, vertical);
        else if (e.Action == MouseAction.Release) { _barGrab = null; ReleasePointer(); }
        return true;
    }

    // ---- Follow end -----------------------------------------------------------------------------------------------------------------------

    private FollowMode _follow;
    private bool _sticking;
    private bool _lastAtEnd = true;
    private bool MainIsVertical => Axes != ScrollAxes.Horizontal;
    private int MainOffset => MainIsVertical ? State.Offset.Y : State.Offset.X;
    private int MainMax => Math.Max(0, MainIsVertical ? State.ContentExtent.Height - State.ViewportExtent.Height : State.ContentExtent.Width - State.ViewportExtent.Width);
    private void SetMainOffset(int offset) => State.ScrollTo(MainIsVertical ? new Point(State.Offset.X, offset) : new Point(offset, State.Offset.Y));

    /// <summary>Whether the view stays at its end as content is added. With <see cref="FollowMode.End"/> the view starts following; a user action that moves it off the end (wheel, keys, scrollbar) stops it and
    /// one that brings it back to the end, or an explicit scroll to the end, starts it again. The end is the bottom, or the right edge of a <see cref="ScrollAxes.Horizontal"/> view. Setting <see cref="FollowMode.End"/> starts following at the next arrange.</summary>
    public FollowMode Follow
    {
        get => _follow;
        set
        {
            if (_follow == value) return;
            _follow = value;
            _sticking = value == FollowMode.End;
            Invalidate();
        }
    }

    /// <summary>Whether the view is scrolled to the end of its content (also true while the content fits). Updated by every arrange and every scroll.</summary>
    public bool IsAtEnd => MainOffset >= MainMax;

    /// <summary>Raised, on the dispatcher thread, whenever <see cref="IsAtEnd"/> changes: after an arrange (content grew or shrank, the viewport resized) and after a scroll. It may be raised from inside layout, so a handler should not change the control tree.</summary>
    public event EventHandler? IsAtEndChanged;

    /// <summary>Whether a view with <see cref="FollowMode.End"/> that has been scrolled away from its end shows <see cref="JumpToLatestLabel"/> on its last row; clicking the label returns to the end. Defaults to true.</summary>
    public bool ShowJumpToLatest { get; init; } = true;

    /// <summary>The text of the jump-to-latest label, drawn verbatim in <see cref="ThemeToken.Overlay"/>, centred across the view on the last viewport row. Defaults to <c>↓ Jump to latest</c>.</summary>
    public string JumpToLatestLabel { get; init; } = "↓ Jump to latest";

    /// <summary>How many rows (or columns, for a <see cref="ScrollAxes.Horizontal"/> view) one wheel notch scrolls. Defaults to 2; a value below 1 scrolls 1.</summary>
    public int WheelLines { get; set; } = 2;

    private Point _knownOffset;

    private void ApplyFollow()
    {
        if (Follow == FollowMode.End)
        {
            // An offset this view did not set (a Scrollbar bound to State moved it, or a smaller content clamped it) is a user scroll: it follows only if it landed on the end.
            if (State.Offset != _knownOffset) _sticking = MainOffset >= MainMax;
            var max = MainMax;
            if (_sticking) { if (MainOffset != max) SetMainOffset(max); }
            else if (MainOffset == max) _sticking = true;
        }
        NotifyAtEnd();
    }

    private void NotifyAtEnd()
    {
        _knownOffset = State.Offset;
        var now = IsAtEnd;
        if (now == _lastAtEnd) return;
        _lastAtEnd = now;
        IsAtEndChanged?.Invoke(this, EventArgs.Empty);
    }

    private int OffsetOf(bool vertical) => vertical ? State.Offset.Y : State.Offset.X;
    private int MaxOf(bool vertical) => Math.Max(0, vertical ? State.ContentExtent.Height - State.ViewportExtent.Height : State.ContentExtent.Width - State.ViewportExtent.Width);
    private void SetOffsetOf(bool vertical, int offset) => State.ScrollTo(vertical ? new Point(State.Offset.X, offset) : new Point(offset, State.Offset.Y));
    private bool CanScroll(bool vertical, int delta) => delta < 0 ? OffsetOf(vertical) > 0 : delta > 0 && OffsetOf(vertical) < MaxOf(vertical);

    /// <summary>A scroll the user asked for: moves by <paramref name="delta"/> along an axis, then (for the main axis) decides whether the view follows the end. Returns the part of the delta that could not be applied.</summary>
    private int ScrollByUser(int delta, bool vertical)
    {
        var max = MaxOf(vertical);
        var start = OffsetOf(vertical);
        var next = Math.Clamp(start + delta, 0, max);
        SetOffsetOf(vertical, next);
        if (vertical == MainIsVertical) _sticking = Follow == FollowMode.End && next >= max;
        NotifyAtEnd();
        Invalidate();
        return delta - (next - start);
    }

    /// <summary>Scrolls to the end of the content, and with <see cref="FollowMode.End"/> starts following it again.</summary>
    private void ScrollToEnd()
    {
        SetMainOffset(MainMax);
        _sticking = Follow == FollowMode.End;
        NotifyAtEnd();
        Invalidate();
    }

    // ---- Actions, keys and the primary view -----------------------------------------------------------------------------------------------

    /// <summary>Whether a wheel event the view cannot use is consumed or offered to the controls above it. <see cref="DotTui.Widgets.Overscroll.Contain"/> (the default) consumes every wheel event over the view, as a nested scrolling region
    /// usually should; <see cref="DotTui.Widgets.Overscroll.Chain"/> returns false from a wheel event that cannot move the view at all (it is already at that end), so it bubbles to an enclosing view. A notch that moves the view even one row is consumed whole.</summary>
    public Overscroll Overscroll { get; init; } = Overscroll.Contain;

    /// <summary>How many rows of the previous page stay in view after <see cref="ScrollAction.PageUp"/> or <see cref="ScrollAction.PageDown"/>. Defaults to 4, as pi does; a page is never less than one row.</summary>
    public int PageOverlap { get; init; } = 4;

    /// <summary>Whether this view is the application's primary scroll view while it is mounted: the target of <see cref="DotTui.Application.ScrollPrimary"/> whatever has focus, and of a mouse wheel event that nothing under the pointer used (the wheel over a docked editor scrolls the transcript).
    /// The most recently mounted primary view wins.</summary>
    public bool IsPrimary { get; init; }

    /// <summary>Scrolls along the view's scroll axis (vertical, or horizontal for <see cref="ScrollAxes.Horizontal"/>) the way a key or an action menu would. A line is one row, a half page half the viewport, a page the viewport less <see cref="PageOverlap"/>;
    /// every amount is at least one row and the offset stays within the content. Like any user scroll it stops <see cref="Follow"/> when it leaves the end and starts it again when it reaches the end; <see cref="ScrollAction.Bottom"/> always follows again.</summary>
    /// <param name="action">What to do.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="action"/> is not a defined <see cref="ScrollAction"/>.</exception>
    public void Perform(ScrollAction action)
    {
        var vertical = MainIsVertical;
        var viewport = Math.Max(0, vertical ? State.ViewportExtent.Height : State.ViewportExtent.Width);
        switch (action)
        {
            case ScrollAction.LineUp: ScrollByUser(-1, vertical); break;
            case ScrollAction.LineDown: ScrollByUser(1, vertical); break;
            case ScrollAction.HalfPageUp: ScrollByUser(-Math.Max(1, viewport / 2), vertical); break;
            case ScrollAction.HalfPageDown: ScrollByUser(Math.Max(1, viewport / 2), vertical); break;
            case ScrollAction.PageUp: ScrollByUser(-Math.Max(1, viewport - Math.Max(0, PageOverlap)), vertical); break;
            case ScrollAction.PageDown: ScrollByUser(Math.Max(1, viewport - Math.Max(0, PageOverlap)), vertical); break;
            case ScrollAction.Top:
                SetMainOffset(0);
                _sticking = Follow == FollowMode.End && MainMax == 0;
                NotifyAtEnd();
                Invalidate();
                break;
            case ScrollAction.Bottom: ScrollToEnd(); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    /// <summary>Scrolls so that <paramref name="child"/> (a child of this view, or a descendant of one) is in view, using the layout of the last arrange. <see cref="ScrollAlignment.Nearest"/> moves as little as possible, and does nothing when the child is already fully visible;
    /// the others place the child at the start, centre or end of the viewport. A child taller than the viewport is aligned to its start. Like <see cref="Perform"/> it stops or resumes <see cref="Follow"/> according to where the view ends up. Does nothing for a hidden child or before the first arrange.</summary>
    /// <param name="child">The control to reveal.</param>
    /// <param name="alignment">Where in the viewport to put it.</param>
    /// <exception cref="ArgumentException"><paramref name="child"/> is not this view's child or descendant.</exception>
    public void ScrollIntoView(Control child, ScrollAlignment alignment = ScrollAlignment.Nearest)
    {
        ArgumentNullException.ThrowIfNull(child);
        var direct = child;
        while (direct.Parent is not null && !ReferenceEquals(direct.Parent, this)) direct = direct.Parent;
        if (!ReferenceEquals(direct.Parent, this)) throw new ArgumentException("The control is not a child or descendant of this ScrollView.", nameof(child));
        var index = _visible.IndexOf(direct);
        if (index < 0 || index >= _sizes.Length) return;
        var vertical = MainIsVertical;
        long start = Stacked ? _starts[index] : 0;
        long size = _sizes[index];
        if (!ReferenceEquals(child, direct) && !child.Bounds.IsEmpty && !direct.Bounds.IsEmpty)
        {
            var margin = direct.LayoutStyle.Margin;
            start += (vertical ? margin.Top : margin.Left) + (vertical ? child.Bounds.Y - direct.Bounds.Y : child.Bounds.X - direct.Bounds.X);
            size = vertical ? child.Bounds.Height : child.Bounds.Width;
        }
        long viewport = vertical ? State.ViewportExtent.Height : State.ViewportExtent.Width;
        long offset = OffsetOf(vertical);
        var target = alignment switch
        {
            ScrollAlignment.Start => start,
            ScrollAlignment.Center => start + size / 2 - viewport / 2,
            ScrollAlignment.End => start + size - viewport,
            _ => start < offset || size > viewport ? start : (start + size > offset + viewport ? start + size - viewport : offset),
        };
        var next = (int)Math.Clamp(target, 0, MaxOf(vertical));
        SetOffsetOf(vertical, next);
        if (vertical == MainIsVertical) _sticking = Follow == FollowMode.End && next >= MaxOf(vertical);
        NotifyAtEnd();
        Invalidate();
    }

    /// <summary>Registers a primary view with the application.</summary>
    protected override void OnMounted()
    {
        if (IsPrimary) Application.RegisterPrimaryScrollView(this);
    }

    /// <summary>Unregisters a primary view from the application.</summary>
    protected override void OnUnmounted()
    {
        if (IsPrimary) Application.UnregisterPrimaryScrollView(this);
    }

    /// <summary>When the view itself has focus (give it <see cref="Control.Focusable"/> to allow that), Up, Down, PageUp, PageDown, Home and End perform <see cref="ScrollAction.LineUp"/>, <see cref="ScrollAction.LineDown"/>,
    /// <see cref="ScrollAction.PageUp"/>, <see cref="ScrollAction.PageDown"/>, <see cref="ScrollAction.Top"/> and <see cref="ScrollAction.Bottom"/>. Only unmodified presses and repeats are handled; the application binds no other keys to the view.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action is not (KeyAction.Press or KeyAction.Repeat) || (e.Modifiers & ~(KeyModifiers.CapsLock | KeyModifiers.NumLock)) != KeyModifiers.None) return false;
        if (!ReferenceEquals(Application.FocusedControl, this)) return false;
        ScrollAction? action = e.Key switch
        {
            Key.Up => ScrollAction.LineUp,
            Key.Down => ScrollAction.LineDown,
            Key.PageUp => ScrollAction.PageUp,
            Key.PageDown => ScrollAction.PageDown,
            Key.Home => ScrollAction.Top,
            Key.End => ScrollAction.Bottom,
            _ => (ScrollAction?)null,
        };
        if (action is not { } performed) return false;
        Perform(performed);
        return true;
    }

    private Rect? JumpLabelArea()
    {
        if (!ShowJumpToLatest || Follow != FollowMode.End || IsAtEnd || _contentArea.IsEmpty || string.IsNullOrEmpty(JumpToLatestLabel)) return null;
        var labelWidth = new TextLayout(JumpToLatestLabel).DisplayWidth;
        var usableRight = Bounds.Right - (_barVisible && MainIsVertical ? 1 : 0);
        var x = Bounds.X + Math.Max(0, (Bounds.Width - labelWidth) / 2);
        var width = Math.Min(labelWidth, usableRight - x);
        return width > 0 ? new Rect(x, _contentArea.Bottom - 1, width, 1) : null;
    }

    /// <summary>The mouse wheel scrolls the view by <see cref="WheelLines"/> rows per notch (up scrolls towards the start; Shift+wheel scrolls a <see cref="ScrollAxes.Both"/> view sideways, and the wheel scrolls a <see cref="ScrollAxes.Horizontal"/> view sideways);
    /// with <see cref="FollowMode.End"/> a scroll away from the end stops following, and a left click on the jump-to-latest label returns to the end. A press on the scrollbar (see <see cref="Scrollbar"/>) starts a drag. A horizontal wheel or trackpad report carries no vertical movement and is ignored.
    /// With <see cref="DotTui.Widgets.Overscroll.Chain"/> a wheel event that cannot move the view is left for an enclosing view.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action == MouseAction.Wheel)
        {
            if (e.WheelDelta == 0) return false;
            var vertical = Axes switch { ScrollAxes.Horizontal => false, ScrollAxes.Both => !e.Modifiers.HasFlag(KeyModifiers.Shift), _ => true };
            var delta = -e.WheelDelta * Math.Max(1, WheelLines);
            if (Overscroll == Overscroll.Chain && !CanScroll(vertical, delta)) return false;
            ScrollByUser(delta, vertical);
            return true;
        }
        if (_barGrab is not null && e.Action is MouseAction.Drag or MouseAction.Move or MouseAction.Release) return HandleScrollbarMouse(e);
        if (e.Action == MouseAction.Press && e.Button == MouseButton.Left && _barVisible && _barArea.Contains(e.Position)) return HandleScrollbarMouse(e);
        if (e.Action == MouseAction.Press && e.Button == MouseButton.Left && JumpLabelArea() is { } label && label.Contains(e.Position))
        {
            ScrollToEnd();
            return true;
        }
        return false;
    }
}

/// <summary>Whether a <see cref="ScrollView"/> keeps its end in view as content is added.</summary>
public enum FollowMode
{
    /// <summary>The offset only changes when the user scrolls.</summary>
    None,
    /// <summary>The view stays at its end while content is added, until the user scrolls away from it.</summary>
    End,
}

/// <summary>What a <see cref="ScrollView"/> does with a wheel event it cannot use.</summary>
public enum Overscroll
{
    /// <summary>The view consumes every wheel event over it.</summary>
    Contain,
    /// <summary>A wheel event that cannot move the view (it is at that end already) is not consumed, so an enclosing scroll view receives it.</summary>
    Chain,
}

/// <summary>An action <see cref="ScrollView.Perform"/> and <see cref="Application.ScrollPrimary"/> can carry out.</summary>
public enum ScrollAction
{
    /// <summary>Back one row.</summary>
    LineUp,
    /// <summary>Forward one row.</summary>
    LineDown,
    /// <summary>Back half the viewport.</summary>
    HalfPageUp,
    /// <summary>Forward half the viewport.</summary>
    HalfPageDown,
    /// <summary>Back the viewport less <see cref="ScrollView.PageOverlap"/> rows.</summary>
    PageUp,
    /// <summary>Forward the viewport less <see cref="ScrollView.PageOverlap"/> rows.</summary>
    PageDown,
    /// <summary>To the start of the content.</summary>
    Top,
    /// <summary>To the end of the content, following it again if <see cref="ScrollView.Follow"/> is <see cref="FollowMode.End"/>.</summary>
    Bottom,
}

/// <summary>Where <see cref="ScrollView.ScrollIntoView"/> puts the control it reveals.</summary>
public enum ScrollAlignment
{
    /// <summary>As little movement as needed; none if the control is already fully in view.</summary>
    Nearest,
    /// <summary>The control's start at the start of the viewport.</summary>
    Start,
    /// <summary>The control centred in the viewport.</summary>
    Center,
    /// <summary>The control's end at the end of the viewport.</summary>
    End,
}

/// <summary>When a <see cref="ScrollView"/> draws its own scrollbar.</summary>
public enum ScrollbarVisibility
{
    /// <summary>Never: the view uses its whole width (or height).</summary>
    Hidden,
    /// <summary>While the content is larger than the viewport.</summary>
    Auto,
    /// <summary>Always, even when the content fits.</summary>
    Always,
}
