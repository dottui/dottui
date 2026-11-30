// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;

namespace DotTui.TextMate;

/// <summary>
/// Flattens a rule's <c>patterns</c> into the list of rules the tokenizer scans for, following <c>include</c>s
/// (<c>$self</c>, <c>$base</c>, <c>#name</c>, scope names and <c>scope#name</c>). Includes that cannot be resolved are ignored.
/// </summary>
internal sealed class RuleResolver(TextMateGrammar baseGrammar, TextMateRegistry registry)
{
    private readonly ConcurrentDictionary<Rule, Rule[]> _children = new();

    /// <summary>Returns the match, begin/end and begin/while rules reachable from <paramref name="rule"/>'s patterns, in scan order.</summary>
    internal Rule[] ChildrenOf(Rule rule)
    {
        if (_children.TryGetValue(rule, out var cached)) return cached;
        var list = new List<Rule>();
        var seen = new HashSet<Rule>();
        foreach (var pattern in rule.Patterns) Collect(pattern, list, seen);
        return _children.GetOrAdd(rule, [.. list]);
    }

    private void Collect(Rule rule, List<Rule> output, HashSet<Rule> seen)
    {
        if (!seen.Add(rule)) return;
        switch (rule.Kind)
        {
            case RuleKind.Include:
                if (Resolve(rule) is { } target) Collect(target, output, seen);
                break;
            case RuleKind.Container:
                foreach (var child in rule.Patterns) Collect(child, output, seen);
                break;
            default:
                if (!rule.Disabled) output.Add(rule);
                break;
        }
    }

    private Rule? Resolve(Rule include)
    {
        var target = include.IncludeTarget!;
        if (target == "$self") return include.Grammar.Root;
        if (target == "$base") return baseGrammar.Root;
        if (target.StartsWith('#')) return LookupRepository(include, target[1..]);
        var hash = target.IndexOf('#');
        var scope = hash < 0 ? target : target[..hash];
        TextMateGrammar? grammar = scope == include.Grammar.ScopeName ? include.Grammar : null;
        if (grammar is null && !registry.TryGet(scope, out grammar)) return null;
        if (hash < 0) return grammar.Root;
        return grammar.Repository.GetValueOrDefault(target[(hash + 1)..]);
    }

    private static Rule? LookupRepository(Rule include, string name)
    {
        for (var rule = include.Parent; rule is not null; rule = rule.Parent)
            if (rule.Repository is { } local && local.TryGetValue(name, out var found)) return found;
        return include.Grammar.Repository.GetValueOrDefault(name);
    }
}
