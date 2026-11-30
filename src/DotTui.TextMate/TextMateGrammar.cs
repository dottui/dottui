// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;

namespace DotTui.TextMate;

/// <summary>A problem found while loading a grammar. The affected rule is disabled; the grammar still loads.</summary>
/// <param name="Scope">The scope name of the grammar the pattern belongs to.</param>
/// <param name="Pattern">The Oniguruma pattern that could not be used.</param>
/// <param name="Message">Why it could not be used.</param>
public sealed record TextMateDiagnostic(string Scope, string Pattern, string Message);

/// <summary>A TextMate grammar parsed from <c>.tmLanguage.json</c>: a rule tree plus a repository of named rules.</summary>
/// <remarks>
/// Patterns are translated from Oniguruma to .NET regular expressions when the grammar loads. A pattern that cannot be
/// translated or compiled disables its rule and is listed in <see cref="Diagnostics"/>; highlighting never throws because of it.
/// Injection grammars (<c>injections</c>/<c>injectionSelector</c>) are not supported and are ignored.
/// </remarks>
public sealed class TextMateGrammar
{
    private readonly List<TextMateDiagnostic> _diagnostics = [];

    private TextMateGrammar(string scopeName, string? name)
    {
        ScopeName = scopeName;
        Name = name;
        RootScope = ScopeNode.CreateRoot(scopeName);
        Root = new Rule(this, null, RuleKind.Container);
        Repository = new Dictionary<string, Rule>(StringComparer.Ordinal);
    }

    /// <summary>The grammar's root scope name, such as <c>source.cs</c>.</summary>
    public string ScopeName { get; }

    /// <summary>The grammar's display name, or null when it declares none.</summary>
    public string? Name { get; }

    /// <summary>Patterns that were disabled while loading, with the reason for each.</summary>
    public IReadOnlyList<TextMateDiagnostic> Diagnostics => _diagnostics;

    internal Rule Root { get; }

    internal Dictionary<string, Rule> Repository { get; }

    internal ScopeNode RootScope { get; }

    /// <summary>Parses a grammar from UTF-8 <c>.tmLanguage.json</c> text. Comments and trailing commas are tolerated.</summary>
    /// <param name="utf8Json">The grammar file contents.</param>
    /// <returns>The loaded grammar.</returns>
    /// <exception cref="FormatException">The text is not a JSON object with a string <c>scopeName</c>.</exception>
    public static TextMateGrammar Load(ReadOnlySpan<byte> utf8Json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new FormatException("The TextMate grammar is not valid JSON: " + ex.Message, ex);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new FormatException("A TextMate grammar must be a JSON object.");
            if (!root.TryGetProperty("scopeName", out var scope) || scope.ValueKind != JsonValueKind.String)
                throw new FormatException("A TextMate grammar must declare a string 'scopeName'.");
            var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var grammar = new TextMateGrammar(scope.GetString()!, name);
            grammar.Parse(root);
            return grammar;
        }
    }

    private void Parse(JsonElement root)
    {
        if (root.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.Object)
            foreach (var entry in repository.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object) Repository[entry.Name] = ParseRule(entry.Value, null);
        Root.Patterns = ParsePatterns(root, Root);
    }

    private Rule[] ParsePatterns(JsonElement owner, Rule parent)
    {
        if (!owner.TryGetProperty("patterns", out var patterns) || patterns.ValueKind != JsonValueKind.Array) return [];
        var list = new List<Rule>(patterns.GetArrayLength());
        foreach (var p in patterns.EnumerateArray())
            if (p.ValueKind == JsonValueKind.Object) list.Add(ParseRule(p, parent));
        return [.. list];
    }

    private Rule ParseRule(JsonElement e, Rule? parent)
    {
        var include = Str(e, "include");
        if (include is not null)
            return new Rule(this, parent, RuleKind.Include) { IncludeTarget = include };

        Rule rule;
        var match = Str(e, "match");
        if (match is not null)
        {
            rule = new Rule(this, parent, RuleKind.Match);
            rule.Match = Compile(rule, match);
            rule.Captures = ParseCaptures(e, "captures", rule);
        }
        else if (Str(e, "begin") is { } begin)
        {
            var hasWhile = Str(e, "while") is not null;
            rule = new Rule(this, parent, hasWhile ? RuleKind.BeginWhile : RuleKind.BeginEnd);
            rule.Begin = Compile(rule, begin);
            var captures = ParseCaptures(e, "captures", rule);
            rule.BeginCaptures = ParseCaptures(e, "beginCaptures", rule) ?? captures;
            if (hasWhile)
            {
                rule.While = Compile(rule, Str(e, "while")!, deferBackReferences: true);
                rule.WhileCaptures = ParseCaptures(e, "whileCaptures", rule) ?? captures;
            }
            else
            {
                // A missing end never matches, as in vscode-textmate (it substitutes U+FFFF).
                rule.End = Compile(rule, Str(e, "end") ?? "\uFFFF", deferBackReferences: true);
                rule.EndCaptures = ParseCaptures(e, "endCaptures", rule) ?? captures;
                rule.ApplyEndPatternLast = e.TryGetProperty("applyEndPatternLast", out var last)
                    && (last.ValueKind == JsonValueKind.True || (last.ValueKind == JsonValueKind.Number && last.TryGetInt32(out var flag) && flag != 0));
            }
            rule.ContentName = Str(e, "contentName");
            rule.Patterns = ParsePatterns(e, rule);
        }
        else
        {
            rule = new Rule(this, parent, RuleKind.Container);
            rule.Patterns = ParsePatterns(e, rule);
        }
        rule.Name = Str(e, "name");
        if (e.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.Object)
        {
            rule.Repository = new Dictionary<string, Rule>(StringComparer.Ordinal);
            foreach (var entry in repository.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object) rule.Repository[entry.Name] = ParseRule(entry.Value, rule);
        }
        return rule;
    }

    private Capture?[]? ParseCaptures(JsonElement e, string property, Rule owner)
    {
        if (!e.TryGetProperty(property, out var captures) || captures.ValueKind != JsonValueKind.Object) return null;
        var parsed = new List<(int Index, Capture Capture)>();
        var max = -1;
        foreach (var entry in captures.EnumerateObject())
        {
            if (!int.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || entry.Value.ValueKind != JsonValueKind.Object) continue;
            Rule? nested = null;
            if (entry.Value.TryGetProperty("patterns", out _))
            {
                nested = new Rule(this, owner, RuleKind.Container);
                nested.Patterns = ParsePatterns(entry.Value, nested);
            }
            parsed.Add((index, new Capture { Name = Str(entry.Value, "name"), Patterns = nested }));
            if (index > max) max = index;
        }
        if (max < 0) return null;
        var result = new Capture?[max + 1];
        foreach (var (index, capture) in parsed) result[index] = capture;
        return result;
    }

    private Pattern Compile(Rule rule, string source, bool deferBackReferences = false)
    {
        var pattern = new Pattern(source, deferBackReferences);
        if (pattern.Error is not null)
        {
            _diagnostics.Add(new TextMateDiagnostic(ScopeName, source, pattern.Error));
            rule.Disabled = true;
        }
        return pattern;
    }

    private static string? Str(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
