// SPDX-License-Identifier: MIT

using System.Reflection;
using System.Text.Json;

namespace DotTui.TextMate;

/// <summary>The TextMate grammars that ship inside <c>DotTui.TextMate</c>: the languages and support grammars listed in <c>data/textmate/manifest.json</c> (C#, JavaScript, TypeScript, JSON, Python, Rust, Go, C, C++, Java, Kotlin and more).</summary>
/// <remarks>
/// The grammars are unmodified files from a Visual Studio Code release or, where that release carries an unsuitable licence, from the grammar's own upstream repository at a pinned commit (see <c>data/textmate/manifest.json</c> for the
/// exact release tag or commit, upstream paths, origins and checksums, and <c>LICENSES.md</c> beside it for the licences). They are parsed the first time a registry is asked for them.
/// </remarks>
public static class TextMateGrammars
{
    private const string ResourcePrefix = "DotTui.TextMate.Grammars.";

    private static readonly Lazy<IReadOnlyList<BuiltinGrammar>> s_manifest = new(LoadManifest);

    private sealed record BuiltinGrammar(string Id, bool IsLanguage, string ScopeName, string File);

    /// <summary>The language ids of the bundled grammars, such as <c>csharp</c>, <c>typescript</c> and <c>shellscript</c>, in manifest order.</summary>
    public static IReadOnlyList<string> BuiltinLanguageIds { get; } = [.. s_manifest.Value.Where(g => g.IsLanguage).Select(g => g.Id)];

    /// <summary>Creates a registry holding every bundled grammar. Each grammar is loaded the first time it is requested, so creating the registry is cheap.</summary>
    /// <returns>A new registry; add your own grammars to it or build a separate one.</returns>
    public static TextMateRegistry CreateBuiltinRegistry()
    {
        var registry = new TextMateRegistry();
        foreach (var grammar in s_manifest.Value)
        {
            var file = grammar.File;
            registry.AddLazy(grammar.ScopeName, () => TextMateGrammar.Load(ReadResource(file)));
        }
        return registry;
    }

    /// <summary>Resolves a bundled language id to its grammar in <paramref name="registry"/>.</summary>
    /// <param name="registry">A registry created by <see cref="CreateBuiltinRegistry"/>.</param>
    /// <param name="languageId">One of <see cref="BuiltinLanguageIds"/>.</param>
    /// <param name="grammar">The grammar when the id is known and registered.</param>
    /// <returns>True when the grammar was found.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registry"/> or <paramref name="languageId"/> is null.</exception>
    public static bool TryGetGrammar(TextMateRegistry registry, string languageId, out TextMateGrammar? grammar)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(languageId);
        foreach (var entry in s_manifest.Value)
        {
            if (entry.IsLanguage && string.Equals(entry.Id, languageId, StringComparison.OrdinalIgnoreCase))
                return registry.TryGet(entry.ScopeName, out grammar);
        }
        grammar = null;
        return false;
    }

    private static byte[] ReadResource(string file)
    {
        using var stream = typeof(TextMateGrammars).Assembly.GetManifestResourceStream(ResourcePrefix + file)
            ?? throw new InvalidOperationException($"The embedded grammar resource {file} is missing.");
        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static IReadOnlyList<BuiltinGrammar> LoadManifest()
    {
        using var document = JsonDocument.Parse(ReadResource("manifest.json"));
        var list = new List<BuiltinGrammar>();
        foreach (var entry in document.RootElement.GetProperty("grammars").EnumerateArray())
        {
            list.Add(new BuiltinGrammar(
                entry.GetProperty("id").GetString()!,
                entry.GetProperty("language").GetBoolean(),
                entry.GetProperty("scopeName").GetString()!,
                entry.GetProperty("file").GetString()!));
        }
        return list;
    }
}
