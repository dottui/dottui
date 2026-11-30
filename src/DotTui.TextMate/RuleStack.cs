// SPDX-License-Identifier: MIT

using DotTui.Editing;

namespace DotTui.TextMate;

/// <summary>
/// The immutable stack of open rules carried from one line to the next (stored in <see cref="SyntaxState.Data"/>).
/// </summary>
/// <remarks>
/// Equality is structural: two stacks are equal when they have the same rules, the same resolved end patterns, the same
/// scopes and the same begin-captured-end-of-line flags all the way down, which is exactly when the following lines
/// highlight identically. The enter and anchor positions are scratch values that only matter while the line that pushed the
/// frame is being tokenized, so they are tagged with that line's serial number and ignored by equality.
/// </remarks>
internal sealed class RuleStack : IEquatable<RuleStack>
{
    private readonly int _hash;
    private readonly int _enterPos;
    private readonly int _anchorPos;
    private readonly long _serial;

    private RuleStack(RuleStack? parent, Rule rule, string? endSource, ScopeNode nameScopes, ScopeNode contentScopes, bool beginCapturedEol, int enterPos, int anchorPos, long serial)
    {
        Parent = parent;
        Rule = rule;
        EndSource = endSource;
        NameScopes = nameScopes;
        ContentScopes = contentScopes;
        BeginCapturedEol = beginCapturedEol;
        Depth = parent is null ? 1 : parent.Depth + 1;
        Origin = parent?.Origin ?? rule.Grammar;
        _enterPos = enterPos;
        _anchorPos = anchorPos;
        _serial = serial;
        var hash = new HashCode();
        hash.Add(parent?._hash ?? 0);
        hash.Add(rule.Id);
        hash.Add(endSource, StringComparer.Ordinal);
        hash.Add(contentScopes);
        hash.Add(nameScopes);
        hash.Add(beginCapturedEol);
        _hash = hash.ToHashCode();
    }

    /// <summary>The enclosing frame, or null for the bottom frame.</summary>
    internal RuleStack? Parent { get; }

    internal Rule Rule { get; }

    /// <summary>The end (or while) source after back-reference substitution, or null when the rule's own pattern applies.</summary>
    internal string? EndSource { get; }

    /// <summary>The scopes including the frame's own <c>name</c>.</summary>
    internal ScopeNode NameScopes { get; }

    /// <summary>The scopes including the frame's <c>name</c> and <c>contentName</c>.</summary>
    internal ScopeNode ContentScopes { get; }

    /// <summary>Whether the rule's begin match consumed up to the end of the line (so <c>\G</c> may match at the next line start).</summary>
    internal bool BeginCapturedEol { get; }

    internal int Depth { get; }

    /// <summary>The grammar whose root rule is at the bottom of the stack; a state from a different grammar is not reusable.</summary>
    internal TextMateGrammar Origin { get; }

    /// <summary>Creates the bottom frame for <paramref name="grammar"/>.</summary>
    internal static RuleStack CreateRoot(TextMateGrammar grammar) =>
        new(null, grammar.Root, null, grammar.RootScope, grammar.RootScope, false, -1, -1, 0);

    internal RuleStack Push(Rule rule, int enterPos, int anchorPos, bool beginCapturedEol, string? endSource, ScopeNode nameScopes, ScopeNode contentScopes, long serial) =>
        new(this, rule, endSource, nameScopes, contentScopes, beginCapturedEol, enterPos, anchorPos, serial);

    internal RuleStack WithContentScopes(ScopeNode contentScopes) =>
        ReferenceEquals(contentScopes, ContentScopes) ? this : new(Parent, Rule, EndSource, NameScopes, contentScopes, BeginCapturedEol, _enterPos, _anchorPos, _serial);

    internal RuleStack WithEndSource(string endSource) =>
        new(Parent, Rule, endSource, NameScopes, ContentScopes, BeginCapturedEol, _enterPos, _anchorPos, _serial);

    /// <summary>The position in the line being tokenized where this frame was pushed, or -1 when it was pushed on an earlier line.</summary>
    internal int EnterPosition(long serial) => _serial == serial ? _enterPos : -1;

    /// <summary>The <c>\G</c> anchor in force when this frame was pushed, or -1 when it was pushed on an earlier line.</summary>
    internal int AnchorPosition(long serial) => _serial == serial ? _anchorPos : -1;

    /// <summary>True when a frame pushed at the same position as <paramref name="other"/>, starting from this frame, is on the same rule: the grammar pushed a rule without advancing and would loop.</summary>
    internal bool HasSameRuleAs(RuleStack other, long serial)
    {
        var enter = other.EnterPosition(serial);
        for (var el = this; el is not null && el.EnterPosition(serial) == enter; el = el.Parent)
            if (ReferenceEquals(el.Rule, other.Rule)) return true;
        return false;
    }

    public bool Equals(RuleStack? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _hash != other._hash || Depth != other.Depth) return false;
        var a = this;
        var b = other;
        while (a is not null && b is not null)
        {
            if (ReferenceEquals(a, b)) return true;
            if (!ReferenceEquals(a.Rule, b.Rule)
                || a.BeginCapturedEol != b.BeginCapturedEol
                || !ReferenceEquals(a.NameScopes, b.NameScopes)
                || !ReferenceEquals(a.ContentScopes, b.ContentScopes)
                || !string.Equals(a.EndSource, b.EndSource, StringComparison.Ordinal)) return false;
            a = a.Parent;
            b = b.Parent;
        }
        return a is null && b is null;
    }

    public override bool Equals(object? obj) => Equals(obj as RuleStack);

    public override int GetHashCode() => _hash;
}
