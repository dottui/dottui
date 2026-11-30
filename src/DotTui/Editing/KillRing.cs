// SPDX-License-Identifier: MIT

namespace DotTui.Editing;

/// <summary>An Emacs-style ring of killed (cut) text, a port of pi's <c>kill-ring.ts</c>. <see cref="EditorState"/> fills it with <see cref="Kill"/> commands
/// (consecutive kills accumulate into one entry), <see cref="Yank"/> inserts <see cref="Current"/> and <see cref="YankPop"/> cycles through older entries.
/// A ring may be shared by several editors, so a kill in one can be yanked in another. It is not thread safe.</summary>
public sealed class KillRing
{
    private readonly List<string> _entries = [];
    private int _capacity = 60;

    /// <summary>The most entries the ring keeps; adding past it drops the oldest entry. Defaults to 60.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int Capacity
    {
        get => _capacity;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _capacity = value;
        }
    }

    /// <summary>The number of entries in the ring.</summary>
    public int Count => _entries.Count;

    /// <summary>The most recent entry, which <see cref="Yank"/> inserts, or null when the ring is empty.</summary>
    public string? Current => _entries.Count > 0 ? _entries[^1] : null;

    /// <summary>Adds killed text to the ring.</summary>
    /// <param name="text">The killed text; empty text is ignored.</param>
    /// <param name="prepend">When accumulating, whether <paramref name="text"/> goes before the latest entry (a backward kill) or after it (a forward kill).</param>
    /// <param name="accumulate">Whether to merge <paramref name="text"/> into the latest entry instead of starting a new one. With an empty ring it starts one.</param>
    public void Add(string text, bool prepend, bool accumulate)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return;
        if (accumulate && _entries.Count > 0)
        {
            var last = _entries[^1];
            _entries[^1] = prepend ? text + last : last + text;
            return;
        }
        _entries.Add(text);
        if (_entries.Count > Capacity) _entries.RemoveAt(0);
    }

    /// <summary>Moves the latest entry to the front so the next older one becomes <see cref="Current"/>. A ring with fewer than two entries does not change.</summary>
    /// <returns>The new <see cref="Current"/>, or null when the ring is empty.</returns>
    public string? Rotate()
    {
        if (_entries.Count > 1)
        {
            var last = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            _entries.Insert(0, last);
        }
        return Current;
    }
}
