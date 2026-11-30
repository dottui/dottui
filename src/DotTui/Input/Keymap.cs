// SPDX-License-Identifier: MIT

using System.Threading.Channels;

namespace DotTui.Input;

/// <summary>Binds Commands to one- or two-key chords with a TimeProvider-driven timeout between the first
/// and second key of a chord (default 750ms). Keys are <see cref="KeyChord"/>s and an event is tested with
/// <see cref="KeyChord.Matches"/>, so a binding honours the Kitty base-layout key, legacy control bytes and
/// never fires on a release. Not thread-safe; only ever driven from the dispatcher thread by Application.DispatchKey.</summary>
public sealed class Keymap
{
    private readonly List<(KeyChord First, KeyChord? Second, Command Command)> _bindings = [];
    private readonly List<KeyEvent> _pending = [];
    private readonly TimeProvider _timeProvider;
    private long _chordStartedAt;
    /// <summary>How long a pending single-key chord prefix stays alive before it is discarded. Default 750ms.</summary>
    public TimeSpan ChordTimeout { get; init; } = TimeSpan.FromMilliseconds(750);
    /// <summary>Creates a keymap with no bindings.</summary>
    /// <param name="timeProvider">Clock used for <see cref="ChordTimeout"/>; defaults to <see cref="TimeProvider.System"/>.</param>
    public Keymap(TimeProvider? timeProvider = null) => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Binds <paramref name="command"/> to a one- or two-key chord, replacing any existing binding for the same chord.</summary>
    /// <param name="command">The command <see cref="TryHandle"/> executes when the chord completes.</param>
    /// <param name="chord">One or two (Key, KeyModifiers) pairs, pressed in order. Each becomes a <see cref="KeyChord"/>, so a pair naming <see cref="Key.Character"/> is rejected: use <see cref="Bind(Command, KeyChord, KeyChord?)"/> with a <see cref="KeyChord.Character"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="chord"/> is empty or longer than two keys, or names <see cref="Key.Character"/>.</exception>
    public void Bind(Command command, params (Key Key, KeyModifiers Modifiers)[] chord)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (chord is not { Length: 1 or 2 }) throw new ArgumentException("Chords must be 1 or 2 keys.", nameof(chord));
        Bind(command, ToChord(chord[0], nameof(chord)), chord.Length == 2 ? ToChord(chord[1], nameof(chord)) : null);
    }

    /// <summary>Binds <paramref name="command"/> to a key chord, or to <paramref name="first"/> followed by <paramref name="second"/> within <see cref="ChordTimeout"/>, replacing any existing binding for the same chords.</summary>
    /// <param name="command">The command <see cref="TryHandle"/> executes when the chord completes.</param>
    /// <param name="first">The first (or only) key, for example <c>KeyChord.Parse("ctrl+k")</c>.</param>
    /// <param name="second">The key that completes a two-key chord; null for a single key.</param>
    /// <exception cref="ArgumentException">A chord names <see cref="Key.Character"/> without a <see cref="KeyChord.Character"/>, so it could never match.</exception>
    public void Bind(Command command, KeyChord first, KeyChord? second = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        Validate(first, nameof(first));
        if (second is { } s) Validate(s, nameof(second));
        var index = IndexOf(first, second);
        if (index >= 0) _bindings[index] = (first, second, command);
        else _bindings.Add((first, second, command));
    }

    /// <summary>Removes the binding for <paramref name="chord"/>, if any.</summary>
    /// <param name="chord">The chord previously passed to <see cref="Bind(Command, ValueTuple{Key, KeyModifiers}[])"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="chord"/> is empty or longer than two keys, or names <see cref="Key.Character"/>.</exception>
    public void Unbind(params (Key Key, KeyModifiers Modifiers)[] chord)
    {
        if (chord is not { Length: 1 or 2 }) throw new ArgumentException("Chords must be 1 or 2 keys.", nameof(chord));
        Unbind(ToChord(chord[0], nameof(chord)), chord.Length == 2 ? ToChord(chord[1], nameof(chord)) : null);
    }

    /// <summary>Removes the binding for <paramref name="first"/> (and <paramref name="second"/>), if any.</summary>
    /// <param name="first">The first (or only) key of the chord previously passed to <see cref="Bind(Command, KeyChord, KeyChord?)"/>.</param>
    /// <param name="second">The second key, or null for a single key.</param>
    public void Unbind(KeyChord first, KeyChord? second = null)
    {
        var index = IndexOf(first, second);
        if (index >= 0) _bindings.RemoveAt(index);
    }

    /// <summary>Feeds one key press into the chord matcher. Returns true if a bound command was found and
    /// dispatched (fire-and-forget). A pending single-key prefix expires after ChordTimeout, at which
    /// point it is discarded and this key starts a fresh match. Repeats and releases never match.</summary>
    public bool TryHandle(KeyEvent key)
    {
        if (key.Action != KeyAction.Press) return false;
        if (_pending.Count > 0 && _timeProvider.GetElapsedTime(_chordStartedAt) > ChordTimeout) _pending.Clear();
        _pending.Add(key);
        var isPrefix = false;
        foreach (var (first, second, command) in _bindings)
        {
            if (_pending.Count == 1)
            {
                if (!first.Matches(key)) continue;
                if (second is null) { _pending.Clear(); _ = command.TryExecuteAsync(); return true; }
                isPrefix = true;
            }
            else if (second is { } next && first.Matches(_pending[0]) && next.Matches(key))
            {
                _pending.Clear();
                _ = command.TryExecuteAsync();
                return true;
            }
        }
        if (isPrefix) { _chordStartedAt = _timeProvider.GetTimestamp(); return false; }
        _pending.Clear();
        return false;
    }

    /// <summary>Explicit prefix cancellation (Escape while a chord is pending).</summary>
    public void CancelPending() => _pending.Clear();

    private int IndexOf(KeyChord first, KeyChord? second)
    {
        var firstId = first.ToString();
        var secondId = second?.ToString();
        for (var i = 0; i < _bindings.Count; i++)
            if (_bindings[i].First.ToString() == firstId && _bindings[i].Second?.ToString() == secondId) return i;
        return -1;
    }

    private static KeyChord ToChord((Key Key, KeyModifiers Modifiers) pair, string parameter)
    {
        var chord = new KeyChord(pair.Key, pair.Modifiers);
        Validate(chord, parameter);
        return chord;
    }

    private static void Validate(KeyChord chord, string parameter)
    {
        if (chord.Key == Key.Character && string.IsNullOrEmpty(chord.Character))
            throw new ArgumentException("A Key.Character chord needs the character it matches; use a KeyChord with a Character, such as KeyChord.Parse(\"ctrl+s\").", parameter);
    }
}
