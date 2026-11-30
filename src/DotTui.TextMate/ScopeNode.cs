// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;

namespace DotTui.TextMate;

/// <summary>The theme-independent category a TextMate scope maps to; the highlighter turns each into a <c>ThemeToken</c> style.</summary>
internal enum SyntaxKind
{
    None = 0,
    Comment,
    Operator,
    Keyword,
    String,
    Number,
    Constant,
    Type,
    Function,
    Variable,
    Punctuation,
    Tag,
    Attribute,
}

/// <summary>Maps scope names to <see cref="SyntaxKind"/> by longest dotted prefix.</summary>
internal static class ScopeKinds
{
    private static readonly Dictionary<string, SyntaxKind> s_table = new(StringComparer.Ordinal)
    {
        ["comment"] = SyntaxKind.Comment,
        ["keyword.operator"] = SyntaxKind.Operator,
        ["keyword"] = SyntaxKind.Keyword,
        ["storage"] = SyntaxKind.Keyword,
        ["string"] = SyntaxKind.String,
        ["constant.numeric"] = SyntaxKind.Number,
        ["constant"] = SyntaxKind.Constant,
        ["entity.name.type"] = SyntaxKind.Type,
        ["support.type"] = SyntaxKind.Type,
        ["support.class"] = SyntaxKind.Type,
        ["entity.name.class"] = SyntaxKind.Type,
        ["entity.name.function"] = SyntaxKind.Function,
        ["support.function"] = SyntaxKind.Function,
        ["variable"] = SyntaxKind.Variable,
        ["punctuation"] = SyntaxKind.Punctuation,
        ["entity.name.tag"] = SyntaxKind.Tag,
        ["entity.other.attribute-name"] = SyntaxKind.Attribute,
    };

    private static readonly Dictionary<string, SyntaxKind>.AlternateLookup<ReadOnlySpan<char>> s_lookup = s_table.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Returns the kind of the longest table entry that is a dotted prefix of <paramref name="scope"/>, or <see cref="SyntaxKind.None"/>.</summary>
    internal static SyntaxKind Classify(ReadOnlySpan<char> scope)
    {
        while (true)
        {
            if (s_lookup.TryGetValue(scope, out var kind)) return kind;
            var dot = scope.LastIndexOf('.');
            if (dot < 0) return SyntaxKind.None;
            scope = scope[..dot];
        }
    }
}

/// <summary>An immutable linked list of the scopes active at a point in a line. Children are cached per parent, so equal lists built from the same root are the same object.</summary>
internal sealed class ScopeNode
{
    private ConcurrentDictionary<string, ScopeNode>? _children;

    internal ScopeNode? Parent { get; }

    internal string Name { get; }

    /// <summary>The kind of the innermost scope in the list that maps to one (own kind, else the nearest enclosing one).</summary>
    internal SyntaxKind Kind { get; }

    private ScopeNode(ScopeNode? parent, string name)
    {
        Parent = parent;
        Name = name;
        var own = ScopeKinds.Classify(name);
        Kind = own != SyntaxKind.None ? own : parent?.Kind ?? SyntaxKind.None;
    }

    /// <summary>Creates a root list holding <paramref name="scope"/> (the grammar's scope name).</summary>
    internal static ScopeNode CreateRoot(string scope) => new(null, scope);

    /// <summary>Pushes the space-separated scope names in <paramref name="names"/>; null or empty returns this list.</summary>
    internal ScopeNode Push(string? names)
    {
        if (string.IsNullOrEmpty(names)) return this;
        var children = _children ?? Interlocked.CompareExchange(ref _children, new ConcurrentDictionary<string, ScopeNode>(StringComparer.Ordinal), null) ?? _children;
        if (children.TryGetValue(names, out var cached)) return cached;
        var node = this;
        foreach (var range in names.AsSpan().Split(' '))
        {
            var part = names.AsSpan(range);
            if (part.IsEmpty) continue;
            node = node.Child(part.ToString());
        }
        return children.GetOrAdd(names, node);
    }

    private ScopeNode Child(string name)
    {
        var children = _children ?? Interlocked.CompareExchange(ref _children, new ConcurrentDictionary<string, ScopeNode>(StringComparer.Ordinal), null) ?? _children;
        return children.GetOrAdd(name, n => new ScopeNode(this, n));
    }
}
