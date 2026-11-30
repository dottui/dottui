// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>One collapsible section of an <see cref="Accordion"/>.</summary>
/// <param name="Title">The header text.</param>
/// <param name="Content">The control shown while the section is expanded. It must not already be in a tree.</param>
public sealed record AccordionSection(string Title, Control Content);

/// <summary>A vertical stack of collapsible sections. Each header is a focusable row showing <c>▸</c> (collapsed) or <c>▾</c> (expanded) and the title; Enter, Space or a click toggles
/// it, and Up and Down move between headers. A collapsed section's content is hidden, so its controls take no focus. By default opening a section closes the others; set
/// <see cref="AllowMultipleExpanded"/> to let several stay open. Every section starts collapsed: open some with <see cref="SetExpanded"/>.</summary>
public sealed class Accordion : Control
{
    private const int Indent = 2;
    private readonly SortedSet<int> _expanded = [];
    private IReadOnlyList<AccordionSection> _sections = [];
    private AccordionHeader[] _headers = [];

    /// <summary>The sections, top to bottom. Set once, in the initialiser.</summary>
    public IReadOnlyList<AccordionSection> Sections
    {
        get => _sections;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _sections = value;
            _headers = new AccordionHeader[value.Count];
            for (var i = 0; i < value.Count; i++)
            {
                _headers[i] = new AccordionHeader(this, i, value[i].Title);
                value[i].Content.IsVisible = false;
                Add(_headers[i]);
                Add(value[i].Content);
            }
        }
    }

    /// <summary>Whether more than one section may be open at once. When false (the default), opening a section collapses the one that was open.</summary>
    public bool AllowMultipleExpanded { get; init; }

    /// <summary>The indices of the open sections, in ascending order. A live view: it changes as sections open and close.</summary>
    public IReadOnlySet<int> ExpandedIndices => _expanded;

    /// <summary>Opens or closes one section. Opening a section closes the others unless <see cref="AllowMultipleExpanded"/> is set. When focus was inside a section that closes it moves to that section's header.</summary>
    /// <param name="index">The section's index in <see cref="Sections"/>.</param>
    /// <param name="expanded">True to open, false to close.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a valid section index.</exception>
    public void SetExpanded(int index, bool expanded)
    {
        if ((uint)index >= (uint)_sections.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (expanded == _expanded.Contains(index)) return;
        if (expanded)
        {
            if (!AllowMultipleExpanded)
                foreach (var other in _expanded.ToArray()) Close(other);
            _expanded.Add(index);
            _sections[index].Content.IsVisible = true;
            _headers[index].Refresh();
        }
        else Close(index);
        Invalidate();
    }

    private void Close(int index)
    {
        var content = _sections[index].Content;
        var hadFocus = IsAttached && Application.FocusedControl is { } focused && IsWithin(focused, content);
        _expanded.Remove(index);
        content.IsVisible = false;
        _headers[index].Refresh();
        if (hadFocus) Application.SetFocus(_headers[index]);
    }

    private static bool IsWithin(Control control, Control ancestor)
    {
        for (var current = control; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private bool IsExpanded(int index) => _expanded.Contains(index);

    private bool FocusHeader(int index)
    {
        if ((uint)index >= (uint)_headers.Length || !IsAttached) return false;
        Application.SetFocus(_headers[index]);
        return true;
    }

    /// <summary>One row per header plus the open sections' content, indented under its header.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var inner = available.MaxWidth is { } max ? new MeasureConstraint(Math.Max(0, max - Indent), null) : new MeasureConstraint(null, null);
        var width = 0d;
        var height = 0d;
        for (var i = 0; i < _sections.Count; i++)
        {
            width = Math.Max(width, new TextLayout(_sections[i].Title).DisplayWidth + 2);
            height += 1;
            if (!IsExpanded(i)) continue;
            var content = _sections[i].Content.Measure(inner);
            width = Math.Max(width, content.Width + Indent);
            height += Math.Ceiling(content.Height);
        }
        return new DesiredSize(Math.Min(width, available.MaxWidth ?? width), height);
    }

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds)
    {
        var y = bounds.Y;
        var contentWidth = Math.Max(0, bounds.Width - Indent);
        for (var i = 0; i < _sections.Count; i++)
        {
            var content = _sections[i].Content;
            _headers[i].Arrange(y < bounds.Bottom ? new Rect(bounds.X, y, bounds.Width, 1) : new Rect(bounds.X, bounds.Y, 0, 0));
            y++;
            if (!IsExpanded(i)) { content.Arrange(new Rect(bounds.X, bounds.Y, 0, 0)); continue; }
            var height = (int)Math.Ceiling(content.Measure(new MeasureConstraint(contentWidth, null)).Height);
            content.Arrange(new Rect(bounds.X + Indent, y, contentWidth, Math.Max(0, Math.Min(height, bounds.Bottom - y))));
            y += height;
        }
    }

    private sealed class AccordionHeader : Control
    {
        private readonly Accordion _owner;
        private readonly int _index;
        private readonly string _title;

        public AccordionHeader(Accordion owner, int index, string title)
        {
            _owner = owner;
            _index = index;
            _title = title;
            Focusable = true;
            Refresh();
        }

        public void Refresh() =>
            Accessibility = new AccessibilityInfo { Role = "button", AccessibleName = _title, Value = _owner.IsExpanded(_index) ? "expanded" : "collapsed" };

        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(new TextLayout(_title).DisplayWidth + 2, 1);

        protected override void RenderCore(Frame frame)
        {
            var focused = ReferenceEquals(Application.FocusedControl, this);
            var style = ThemeStyle(focused ? ThemeToken.Focus : ThemeToken.Title);
            var line = $"{(_owner.IsExpanded(_index) ? "\u25be" : "\u25b8")} {_title}".PadRight(Bounds.Width);
            frame.Render(new Text(line, style), Bounds);
        }

        protected internal override bool OnKey(KeyEvent e)
        {
            if (IsActivationKey(e)) { Toggle(); return true; }
            if (e.Action != KeyAction.Press || e.Modifiers != KeyModifiers.None) return false;
            return e.Key switch
            {
                Key.Up => _owner.FocusHeader(_index - 1),
                Key.Down => _owner.FocusHeader(_index + 1),
                _ => false,
            };
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Action != MouseAction.Release || e.Button != MouseButton.Left) return false;
            Toggle();
            return true;
        }

        private void Toggle() => _owner.SetExpanded(_index, !_owner.IsExpanded(_index));
    }
}
