// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Collections.Frozen;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.TextMate;

/// <summary>An <see cref="ISyntaxHighlighterProvider"/> over the bundled TextMate grammars: it resolves a language id or common alias
/// (a Markdown fence's first info word such as <c>cs</c>, <c>js</c>, <c>bash</c> or <c>c++</c>) to a <see cref="TextMateHighlighter"/>.</summary>
/// <remarks>Matching is case-insensitive and looks only at the first whitespace-delimited word, so a raw info string such as <c>cs title="x"</c> works.
/// An unknown language returns <see langword="null"/> (plain text). Highlighters are created on first use and cached per language id; a highlighter
/// is fixed to the <see cref="Theme"/> given to the provider, so create a new provider after a theme change. The provider is safe for concurrent use.</remarks>
/// <param name="registry">The registry that supplies the grammars, normally from <see cref="TextMateGrammars.CreateBuiltinRegistry"/>.</param>
/// <param name="theme">The theme whose <c>Syntax*</c> tokens style the highlighted code.</param>
public sealed class TextMateHighlighterProvider(TextMateRegistry registry, Theme theme) : ISyntaxHighlighterProvider
{
    private static readonly FrozenDictionary<string, string> s_aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["c#"] = "csharp",
        ["cs"] = "csharp",
        ["js"] = "javascript",
        ["mjs"] = "javascript",
        ["cjs"] = "javascript",
        ["ts"] = "typescript",
        ["sh"] = "shellscript",
        ["bash"] = "shellscript",
        ["zsh"] = "shellscript",
        ["shell"] = "shellscript",
        ["ps1"] = "powershell",
        ["pwsh"] = "powershell",
        ["yml"] = "yaml",
        ["md"] = "markdown",
        ["py"] = "python",
        ["rs"] = "rust",
        ["golang"] = "go",
        ["h"] = "c",
        ["c++"] = "cpp",
        ["cc"] = "cpp",
        ["cxx"] = "cpp",
        ["hpp"] = "cpp",
        ["hh"] = "cpp",
        ["hxx"] = "cpp",
        ["h++"] = "cpp",
        ["kt"] = "kotlin",
        ["kts"] = "kotlin",
        ["rb"] = "ruby",
        ["pl"] = "perl", // not bundled today (TextMate Bundle License): resolves to null until a permissively licensed Perl grammar ships
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private readonly TextMateRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly Theme _theme = theme ?? throw new ArgumentNullException(nameof(theme));
    private readonly ConcurrentDictionary<string, ISyntaxHighlighter?> _highlighters = new(StringComparer.Ordinal);

    /// <summary>Returns the highlighter for <paramref name="languageId"/>, or <see langword="null"/> when no bundled grammar matches.</summary>
    /// <param name="languageId">A bundled language id (see <see cref="TextMateGrammars.BuiltinLanguageIds"/>) or an alias, in any case.</param>
    /// <returns>A cached highlighter, or null for an unknown or empty language.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="languageId"/> is null.</exception>
    public ISyntaxHighlighter? ForLanguage(string languageId)
    {
        ArgumentNullException.ThrowIfNull(languageId);
        var word = languageId.AsSpan().Trim();
        var end = word.IndexOfAny(" \t");
        if (end >= 0) word = word[..end];
        if (word.IsEmpty) return null;
        var key = word.ToString().ToLowerInvariant();
        if (s_aliases.TryGetValue(key, out var id)) key = id;
        return _highlighters.GetOrAdd(key, Create);
    }

    private TextMateHighlighter? Create(string id)
        => TextMateGrammars.TryGetGrammar(_registry, id, out var grammar) && grammar is not null ? new TextMateHighlighter(grammar, _registry, _theme) : null;
}
