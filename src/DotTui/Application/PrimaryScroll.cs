// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui;

public sealed partial class Application
{
    private readonly List<ScrollView> _primaryScrollViews = [];

    /// <summary>The most recently mounted <see cref="ScrollView"/> with <see cref="ScrollView.IsPrimary"/> set, or null while there is none. It is the view a transcript-style screen scrolls with
    /// page, line and top/bottom actions whatever has focus, and the one a mouse wheel event that nothing under the pointer consumed is offered to (so the wheel over a docked editor scrolls the transcript).
    /// Mounting another primary view takes over; unmounting it hands back to the previous one. Dispatcher thread only.</summary>
    public ScrollView? PrimaryScrollView => _primaryScrollViews.Count == 0 ? null : _primaryScrollViews[^1];

    /// <summary>Performs <paramref name="action"/> on <see cref="PrimaryScrollView"/>, whatever has focus. dotTUI binds no keys to it: bind the keys you want, in <see cref="Keymap"/> or a
    /// keybinding registry, to a command that calls this. Dispatcher thread only.</summary>
    /// <param name="action">What to do.</param>
    /// <returns>True if there is a primary view and the action was performed on it; false if there is none.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="action"/> is not a defined <see cref="ScrollAction"/> (only checked when a primary view exists).</exception>
    public bool ScrollPrimary(ScrollAction action)
    {
        if (PrimaryScrollView is not { } view) return false;
        view.Perform(action);
        return true;
    }

    internal void RegisterPrimaryScrollView(ScrollView view)
    {
        _primaryScrollViews.Remove(view);
        _primaryScrollViews.Add(view);
    }

    internal void UnregisterPrimaryScrollView(ScrollView view) => _primaryScrollViews.Remove(view);
}
