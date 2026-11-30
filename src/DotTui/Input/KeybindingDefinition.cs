// SPDX-License-Identifier: MIT

namespace DotTui.Input;

/// <summary>A named action and the keys that trigger it unless the user overrides them, as registered with a <see cref="KeybindingRegistry"/>.</summary>
/// <param name="Id">The action id, for example <c>editor.deleteWordBackward</c>.</param>
/// <param name="DefaultKeys">The chords bound by default; empty leaves the action unbound until an override binds it.</param>
/// <param name="Description">Optional text for a settings screen or help overlay.</param>
public sealed record KeybindingDefinition(string Id, IReadOnlyList<KeyChord> DefaultKeys, string? Description = null);
