// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;

namespace DotTui.TextMate;

/// <summary>A set of grammars addressable by scope name, used to resolve <c>include</c>s that cross grammars (for example HTML embedding CSS).</summary>
/// <remarks>An <c>include</c> of a scope that is not registered is ignored by the highlighter. The registry is safe for concurrent use.</remarks>
public sealed class TextMateRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Lazy<TextMateGrammar>> _grammars = new(StringComparer.Ordinal);

    /// <summary>Registers <paramref name="grammar"/> under its <see cref="TextMateGrammar.ScopeName"/>, replacing any grammar with the same scope name.</summary>
    /// <param name="grammar">The grammar to register.</param>
    /// <exception cref="ArgumentNullException"><paramref name="grammar"/> is null.</exception>
    public void Add(TextMateGrammar grammar)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        lock (_gate) _grammars[grammar.ScopeName] = new Lazy<TextMateGrammar>(grammar);
    }

    /// <summary>Registers a grammar that is loaded the first time it is requested.</summary>
    internal void AddLazy(string scopeName, Func<TextMateGrammar> load)
    {
        lock (_gate) _grammars[scopeName] = new Lazy<TextMateGrammar>(load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Looks up a grammar by scope name.</summary>
    /// <param name="scopeName">The scope name, such as <c>source.cs</c>.</param>
    /// <param name="grammar">The grammar when found.</param>
    /// <returns>True when a grammar is registered under <paramref name="scopeName"/>.</returns>
    public bool TryGet(string scopeName, [NotNullWhen(true)] out TextMateGrammar? grammar)
    {
        Lazy<TextMateGrammar>? entry;
        lock (_gate) _grammars.TryGetValue(scopeName ?? string.Empty, out entry);
        grammar = entry?.Value;
        return grammar is not null;
    }

    /// <summary>The scope names of every registered grammar.</summary>
    public IReadOnlyCollection<string> ScopeNames
    {
        get { lock (_gate) return [.. _grammars.Keys]; }
    }
}
