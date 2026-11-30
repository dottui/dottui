// SPDX-License-Identifier: MIT

namespace DotTui.Input;

/// <summary>A chord that two or more actions claim in the user's overrides, reported by <see cref="KeybindingRegistry.Conflicts"/>.</summary>
/// <param name="Chord">The chord claimed more than once.</param>
/// <param name="Ids">The action ids that claim it, in the order the overrides list them.</param>
public sealed record KeybindingConflict(KeyChord Chord, IReadOnlyList<string> Ids);
