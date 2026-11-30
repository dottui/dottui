// SPDX-License-Identifier: MIT

using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A vertical menu of <see cref="MenuItem"/>s shown in an overlay. Up and Down move (skipping disabled items), Enter or a click runs the item's command and closes the whole
/// chain of menus, Right opens an item's <see cref="MenuItem.Children"/> as a nested menu, and Left or Escape close one level. An item with neither a command nor children is disabled.
/// Open one with <see cref="ShowAt"/>, or set <see cref="Control.ContextMenuItems"/> on a control to have right-click and Shift+F10 open it.</summary>
public sealed class ContextMenu : Control
{
    private readonly IReadOnlyList<MenuItem> _items;
    private readonly ContextMenu? _parent;
    private ContextMenu? _child;
    private OverlayHandle? _handle;
    private int _active = -1;

    private ContextMenu(IReadOnlyList<MenuItem> items, ContextMenu? parent)
    {
        _items = items;
        _parent = parent;
        Focusable = true;
        Accessibility = new AccessibilityInfo { Role = "menu" };
        _active = Enumerable.Range(0, items.Count).FirstOrDefault(i => IsItemEnabled(items[i]), -1);
    }

    /// <summary>The entries, top to bottom.</summary>
    public IReadOnlyList<MenuItem> Items => _items;

    /// <summary>The highlighted entry, or -1 when none is enabled.</summary>
    public int ActiveIndex => _active;

    /// <summary>Opens a menu with its top-left corner at <paramref name="position"/> (flipped or clamped to stay on screen) and returns the overlay handle of that top-level menu; closing it closes every nested menu too. Dispatcher thread only.</summary>
    /// <param name="app">The running application.</param>
    /// <param name="position">The screen cell the menu opens at, normally the pointer.</param>
    /// <param name="items">The entries; an empty list opens nothing useful but is allowed.</param>
    /// <returns>The overlay handle.</returns>
    public static OverlayHandle ShowAt(Application app, Point position, IReadOnlyList<MenuItem> items) =>
        Show(app, OverlayPlacement.Anchored(new Rect(position.X, position.Y - 1, 1, 1), AnchorSide.Below), items, parent: null);

    /// <summary>Opens a menu directly below (or, when there is no room, above) <paramref name="anchor"/>, as a menu bar does for a top-level entry.</summary>
    internal static OverlayHandle ShowBelow(Application app, Rect anchor, IReadOnlyList<MenuItem> items) =>
        Show(app, OverlayPlacement.Anchored(anchor, AnchorSide.Below), items, parent: null);

    private static OverlayHandle Show(Application app, OverlayPlacement placement, IReadOnlyList<MenuItem> items, ContextMenu? parent)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(items);
        var menu = new ContextMenu(items, parent);
        menu._handle = app.ShowOverlay(menu, placement, new OverlayOptions { Modal = false, CloseOnEscape = true, CloseOnOutsideClick = true });
        return menu._handle;
    }

    private static bool IsItemEnabled(MenuItem item) => item.Command is not null || item.Children is { Count: > 0 };

    private static bool HasChildren(MenuItem item) => item.Children is { Count: > 0 };

    private int TextWidth => _items.Count == 0 ? 0 : _items.Max(i => new TextLayout(i.Text).DisplayWidth);

    private bool AnySubmenu => _items.Any(HasChildren);

    /// <summary>Sized to the widest entry plus padding, a submenu arrow column when any entry has children, and a border.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(TextWidth + 2 + (AnySubmenu ? 2 : 0) + 2, _items.Count + 2);

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        frame.Render(new Block(ThemeStyle(ThemeToken.BorderFocused)) { Border = BorderStyle.Plain }, Bounds);
        var inner = new Rect(Bounds.X + 1, Bounds.Y + 1, Math.Max(0, Bounds.Width - 2), Math.Max(0, Bounds.Height - 2));
        for (var i = 0; i < _items.Count && i < inner.Height; i++)
        {
            var item = _items[i];
            var style = !IsItemEnabled(item) ? ThemeStyle(ThemeToken.Disabled) : i == _active ? ThemeStyle(ThemeToken.Selection) : ThemeStyle(ThemeToken.Text);
            var arrow = HasChildren(item) ? "\u25b8" : " ";
            var text = $" {item.Text}".PadRight(Math.Max(0, inner.Width - (AnySubmenu ? 2 : 0))) + (AnySubmenu ? $" {arrow}" : string.Empty);
            frame.Render(new Text(text, style), new Rect(inner.X, inner.Y + i, inner.Width, 1));
        }
    }

    /// <inheritdoc/>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        switch (e.Key)
        {
            case Key.Up: Move(-1); return true;
            case Key.Down: Move(1); return true;
            case Key.Home: Jump(first: true); return true;
            case Key.End: Jump(first: false); return true;
            case Key.Right:
                if (_active >= 0 && HasChildren(_items[_active])) OpenChild(_active);
                return true;
            case Key.Left:
                _handle?.Close();
                return true;
            case Key.Enter or Key.Space:
                Activate(_active);
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc/>
    protected internal override bool OnMouse(MouseEvent e)
    {
        var row = e.Position.Y - Bounds.Y - 1;
        var inside = row >= 0 && row < _items.Count && e.Position.X > Bounds.X && e.Position.X < Bounds.Right - 1;
        if (!inside) return true; // the border: swallow it, never fall through to what is underneath
        if (e.Action == MouseAction.Move && IsItemEnabled(_items[row]) && row != _active)
        {
            _active = row;
            Invalidate();
        }
        else if (e.Action == MouseAction.Press && e.Button == MouseButton.Left) Activate(row);
        return true;
    }

    private void Move(int direction)
    {
        if (_items.Count == 0) return;
        var index = _active;
        for (var step = 0; step < _items.Count; step++)
        {
            index = (index + direction + _items.Count) % _items.Count;
            if (IsItemEnabled(_items[index])) { _active = index; Invalidate(); return; }
        }
    }

    private void Jump(bool first)
    {
        var range = Enumerable.Range(0, _items.Count);
        var target = (first ? range : range.Reverse()).Where(i => IsItemEnabled(_items[i])).Cast<int?>().FirstOrDefault();
        if (target is { } index) { _active = index; Invalidate(); }
    }

    private void Activate(int index)
    {
        if (index < 0 || index >= _items.Count || !IsItemEnabled(_items[index])) return;
        _active = index;
        if (HasChildren(_items[index])) { OpenChild(index); return; }
        var command = _items[index].Command;
        CloseChain();
        if (command is not null) _ = command.TryExecuteAsync();
    }

    private void OpenChild(int index)
    {
        _child?._handle?.Close();
        var anchor = new Rect(Bounds.X, Bounds.Y + 1 + index, Bounds.Width, 1);
        var child = new ContextMenu(_items[index].Children!, this);
        child._handle = Application.ShowOverlay(child, OverlayPlacement.Anchored(anchor, AnchorSide.Right), new OverlayOptions { Modal = false, CloseOnEscape = true, CloseOnOutsideClick = true });
        _child = child;
        Invalidate();
    }

    private void CloseChain()
    {
        var top = this;
        while (top._parent is not null) top = top._parent;
        top._handle?.Close();
    }

    /// <summary>Closes this menu's nested menu with it, and tells the parent it no longer has one.</summary>
    protected override void OnUnmounted()
    {
        var child = _child;
        _child = null;
        child?._handle?.Close();
        if (_parent is not null && ReferenceEquals(_parent._child, this)) _parent._child = null;
    }
}
