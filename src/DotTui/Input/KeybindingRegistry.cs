// SPDX-License-Identifier: MIT

namespace DotTui.Input;

/// <summary>Named actions and the keys bound to them: components register a <see cref="KeybindingDefinition"/> with default chords, the application overlays the user's overrides, and a handler asks
/// <see cref="Matches"/> "is this the <c>editor.undo</c> key?" instead of testing chords. Modelled on pi's <c>KeybindingsManager</c>: an override replaces every default of its id, an empty override
/// disables the action, and <see cref="Conflicts"/> reports chords two actions claim in the overrides (defaults never conflict, so a component's own bindings are never evicted). Not thread-safe;
/// use it from the dispatcher thread.</summary>
public sealed class KeybindingRegistry
{
    private readonly Dictionary<string, KeybindingDefinition> _definitions = [];
    private Dictionary<string, KeyChord[]> _overrides = [];
    private Dictionary<string, IReadOnlyList<KeyChord>> _resolved = [];
    private KeybindingConflict[] _conflicts = [];

    /// <summary>Creates a registry holding <paramref name="definitions"/>; a later definition with the same id replaces an earlier one. <see cref="Changed"/> is not raised.</summary>
    /// <param name="definitions">The actions to register.</param>
    public KeybindingRegistry(IEnumerable<KeybindingDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        foreach (var definition in definitions) Store(definition);
        Rebuild();
    }

    /// <summary>Raised after <see cref="Define"/> and <see cref="SetOverrides"/> have rebuilt <see cref="Resolved"/> and <see cref="Conflicts"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>Registers an action, or replaces the registered action with the same id (so a feature can add or amend its defaults after construction). An existing override for the id keeps applying.</summary>
    /// <param name="definition">The action and its default chords.</param>
    /// <exception cref="ArgumentException">The id is null, empty or whitespace.</exception>
    public void Define(KeybindingDefinition definition)
    {
        Store(definition);
        Rebuild();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces the whole set of user overrides. An id's override replaces all of its defaults, an empty list leaves it unbound, and an id without an override keeps its defaults. Ids no definition
    /// carries are kept (a later <see cref="Define"/> may add them) but never reported as conflicts.</summary>
    /// <param name="overrides">Chords by action id; copied.</param>
    public void SetOverrides(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var copy = new Dictionary<string, KeyChord[]>(overrides.Count);
        foreach (var (id, chords) in overrides) copy[id] = [.. chords ?? throw new ArgumentException($"The override for '{id}' is null.", nameof(overrides))];
        _overrides = copy;
        Rebuild();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether <paramref name="e"/> is one of the keys bound to <paramref name="id"/>; false for an unknown or unbound id. A release never matches (see <see cref="KeyChord.Matches"/>).</summary>
    /// <param name="e">The event to test.</param>
    /// <param name="id">The action id.</param>
    public bool Matches(KeyEvent e, string id)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(id);
        if (!_resolved.TryGetValue(id, out var keys)) return false;
        foreach (var chord in keys)
            if (chord.Matches(e)) return true;
        return false;
    }

    /// <summary>The chords currently bound to <paramref name="id"/>, in declaration order without duplicates; empty for an unknown or disabled id.</summary>
    /// <param name="id">The action id.</param>
    public IReadOnlyList<KeyChord> GetKeys(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _resolved.TryGetValue(id, out var keys) ? keys : [];
    }

    /// <summary>The chords bound to every defined action id, overrides applied. A snapshot: it does not change when the registry does.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> Resolved => _resolved;

    /// <summary>Chords that two or more defined actions claim in the overrides, as pi reports them. Defaults are never compared, so an action that reuses another's default key is not a conflict, and both keep it.</summary>
    public IReadOnlyList<KeybindingConflict> Conflicts => _conflicts;

    private void Store(KeybindingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Id)) throw new ArgumentException("A keybinding definition needs an id.", nameof(definition));
        _definitions[definition.Id] = definition;
    }

    private void Rebuild()
    {
        var claims = new Dictionary<string, (KeyChord Chord, List<string> Ids)>();
        foreach (var (id, chords) in _overrides)
        {
            if (!_definitions.ContainsKey(id)) continue;
            foreach (var chord in Distinct(chords))
            {
                var key = chord.ToString();
                if (!claims.TryGetValue(key, out var claim)) claims[key] = claim = (chord, []);
                claim.Ids.Add(id);
            }
        }
        _conflicts = [.. claims.Values.Where(static c => c.Ids.Count > 1).Select(static c => new KeybindingConflict(c.Chord, c.Ids.ToArray()))];

        var resolved = new Dictionary<string, IReadOnlyList<KeyChord>>(_definitions.Count);
        foreach (var (id, definition) in _definitions)
            resolved[id] = Distinct(_overrides.TryGetValue(id, out var overridden) ? overridden : definition.DefaultKeys);
        _resolved = resolved;
    }

    private static KeyChord[] Distinct(IEnumerable<KeyChord> chords)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<KeyChord>();
        foreach (var chord in chords)
            if (seen.Add(chord.ToString())) result.Add(chord);
        return [.. result];
    }
}
