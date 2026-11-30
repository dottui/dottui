// SPDX-License-Identifier: MIT

namespace DotTui.TextMate;

internal enum RuleKind
{
    /// <summary>A single <c>match</c> pattern.</summary>
    Match,
    /// <summary>A <c>begin</c>/<c>end</c> region.</summary>
    BeginEnd,
    /// <summary>A <c>begin</c>/<c>while</c> region.</summary>
    BeginWhile,
    /// <summary>Only <c>patterns</c>: a grouping of child rules.</summary>
    Container,
    /// <summary>An <c>include</c> reference to another rule, a repository entry, or a grammar.</summary>
    Include,
}

/// <summary>What a capture group contributes: a scope name and/or a nested set of patterns to re-tokenize its text with.</summary>
internal sealed class Capture
{
    internal string? Name { get; init; }

    /// <summary>A container rule whose children re-tokenize the captured text, or null.</summary>
    internal Rule? Patterns { get; init; }
}

/// <summary>One parsed grammar rule. A single class with a <see cref="Kind"/> keeps the tokenizer's rule handling in one place.</summary>
internal sealed class Rule
{
    private static int s_nextId;

    internal Rule(TextMateGrammar grammar, Rule? parent, RuleKind kind)
    {
        Grammar = grammar;
        Parent = parent;
        Kind = kind;
        Id = Interlocked.Increment(ref s_nextId);
    }

    internal int Id { get; }

    internal RuleKind Kind { get; }

    internal TextMateGrammar Grammar { get; }

    /// <summary>The lexically enclosing rule, used to resolve <c>#name</c> against nested repositories.</summary>
    internal Rule? Parent { get; }

    internal string? Name { get; set; }

    internal string? ContentName { get; set; }

    /// <summary>The <c>include</c> target for <see cref="RuleKind.Include"/> rules.</summary>
    internal string? IncludeTarget { get; set; }

    internal Pattern? Match { get; set; }

    internal Pattern? Begin { get; set; }

    internal Pattern? End { get; set; }

    internal Pattern? While { get; set; }

    internal Capture?[]? Captures { get; set; }

    internal Capture?[]? BeginCaptures { get; set; }

    internal Capture?[]? EndCaptures { get; set; }

    internal Capture?[]? WhileCaptures { get; set; }

    internal Rule[] Patterns { get; set; } = [];

    internal bool ApplyEndPatternLast { get; set; }

    /// <summary>A repository declared on this rule (rare), or null.</summary>
    internal Dictionary<string, Rule>? Repository { get; set; }

    /// <summary>True when a pattern the rule needs failed to compile; the rule is then skipped.</summary>
    internal bool Disabled { get; set; }
}
