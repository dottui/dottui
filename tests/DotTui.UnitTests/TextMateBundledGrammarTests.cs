// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DotTui.TextMate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TextMateBundledGrammarTests
{
    private const string Prefix = "DotTui.TextMate.Grammars.";
    private static readonly Assembly s_assembly = typeof(TextMateGrammars).Assembly;
    private static readonly string[] s_allowedLicences = ["MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause"];

    // Every token gets its own colour so a span's style identifies the token it came from.
    private static readonly Theme s_theme = new("test", ThemeKind.Dark,
        new (ThemeToken Token, int Colour)[]
        {
            (ThemeToken.SyntaxComment, 1), (ThemeToken.SyntaxKeyword, 2), (ThemeToken.SyntaxString, 3), (ThemeToken.SyntaxNumber, 4),
            (ThemeToken.SyntaxConstant, 5), (ThemeToken.SyntaxType, 6), (ThemeToken.SyntaxFunction, 7), (ThemeToken.SyntaxVariable, 8),
            (ThemeToken.SyntaxOperator, 9), (ThemeToken.SyntaxPunctuation, 10), (ThemeToken.SyntaxTag, 11), (ThemeToken.SyntaxAttribute, 12),
        }.Select(t => KeyValuePair.Create(t.Token, new StylePatch(Foreground: Color.Indexed((byte)t.Colour)))));

    private static Color ColourOf(ThemeToken token) => s_theme.Resolve(token).Foreground;

    private static byte[] ReadResource(string name)
    {
        using var stream = s_assembly.GetManifestResourceStream(Prefix + name) ?? throw new AssertFailedException($"The embedded resource {name} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static JsonElement[] ManifestEntries(string array)
    {
        using var manifest = JsonDocument.Parse(ReadResource("manifest.json"));
        return [.. manifest.RootElement.GetProperty(array).EnumerateArray().Select(e => e.Clone())];
    }

    private static TextMateHighlighter Highlighter(string languageId)
    {
        var registry = TextMateGrammars.CreateBuiltinRegistry();
        Assert.IsTrue(TextMateGrammars.TryGetGrammar(registry, languageId, out var grammar), languageId);
        return new TextMateHighlighter(grammar!, registry, s_theme);
    }

    private sealed class ListWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private readonly HighlightSpan[] _buffer = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_buffer[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _buffer;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _buffer;
    }

    private static (List<(string Text, Color Colour)> Tokens, SyntaxState State) Highlight(TextMateHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var state = highlighter.HighlightLine(line, previous, new ListWriter(spans));
        return ([.. spans.Select(s => (line.Substring(s.Start, s.Length), s.Style.Foreground))], state);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void EveryBundledGrammarMatchesItsManifestSha256AndHasAnAllowedLicence()
    {
        var entries = ManifestEntries("grammars");
        Assert.IsGreaterThanOrEqualTo(14, entries.Length);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var file = entry.GetProperty("file").GetString()!;
            listed.Add(file);
            var actual = Convert.ToHexStringLower(SHA256.HashData(ReadResource(file)));
            Assert.AreEqual(entry.GetProperty("sha256").GetString(), actual, $"{file} no longer matches the vendored checksum.");
            CollectionAssert.Contains(s_allowedLicences, entry.GetProperty("licence").GetString(), $"{file} must stay under MIT, Apache-2.0 or BSD.");
            StringAssert.StartsWith(entry.GetProperty("origin").GetString(), "https://github.com/");
            if (entry.TryGetProperty("vscodeTag", out var vscodeTag))
            {
                // Provenance 1: a file from the Visual Studio Code release.
                Assert.AreEqual("1.140.0", vscodeTag.GetString());
                StringAssert.StartsWith(entry.GetProperty("upstreamPath").GetString(), "extensions/");
                Assert.IsFalse(entry.TryGetProperty("upstreamRepository", out _), $"{file} mixes the two provenance forms.");
            }
            else
            {
                // Provenance 2: a file from the grammar's own upstream repository at a pinned commit.
                StringAssert.StartsWith(entry.GetProperty("upstreamRepository").GetString(), "https://github.com/");
                StringAssert.Matches(entry.GetProperty("upstreamCommit").GetString(), new System.Text.RegularExpressions.Regex("^[0-9a-f]{40}$"));
                Assert.IsFalse(entry.TryGetProperty("upstreamPath", out _), $"{file} mixes the two provenance forms.");
            }
            Assert.AreEqual(64, entry.GetProperty("sha256").GetString()!.Length);
        }

        var embedded = s_assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(n => n[Prefix.Length..])
            .Where(n => n != "manifest.json")
            .ToHashSet(StringComparer.Ordinal);
        CollectionAssert.AreEquivalent(embedded.ToArray(), listed.ToArray(), "every embedded grammar must be listed in the manifest, and vice versa.");
    }

    /// <summary>Some MIT grammars were derived from a TextMate bundle and reproduce that bundle's own notice beside the MIT one. The manifest must say so for each,
    /// so that "MIT" alone is never the whole of what is recorded. The set is read from <c>LICENSES.md</c>, where the upstream notices are reproduced.</summary>
    [TestMethod]
    public void GrammarsDerivedFromATextMateBundleSaySoInTheManifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        Assert.IsNotNull(dir, "repository root not found");
        var licences = File.ReadAllText(Path.Combine(dir.FullName, "data", "textmate", "LICENSES.md")).ReplaceLineEndings("\n");
        var inLicences = System.Text.RegularExpressions.Regex.Matches(licences, @"derived from a TextMate bundle located at\n(https://github\.com/textmate/[a-z]+\.tmbundle)")
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.IsNotEmpty(inLicences, "LICENSES.md no longer holds a bundle notice in the form this test reads");

        var inManifest = ManifestEntries("grammars").Where(e => e.TryGetProperty("derivedFrom", out _)).ToArray();
        CollectionAssert.AreEqual(inLicences, inManifest.Select(e => e.GetProperty("derivedFrom").GetString()).Order(StringComparer.Ordinal).ToArray());
        foreach (var entry in inManifest)
        {
            Assert.AreEqual("TextMate Bundle License", entry.GetProperty("derivedFromLicence").GetString());
            Assert.AreEqual($"https://github.com/textmate/{entry.GetProperty("id").GetString()}.tmbundle", entry.GetProperty("derivedFrom").GetString());
        }
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void SkippedGrammarsAreRecordedWithAReasonAndNotShipped()
    {
        var skipped = ManifestEntries("skipped");
        CollectionAssert.AreEquivalent(new[] { "diff", "groovy", "html", "perl" }, skipped.Select(s => s.GetProperty("id").GetString()).ToArray());
        foreach (var entry in skipped)
        {
            var licence = entry.GetProperty("licence").GetString();
            CollectionAssert.DoesNotContain(s_allowedLicences, licence);
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.GetProperty("reason").GetString()));
            Assert.IsNull(s_assembly.GetManifestResourceStream(Prefix + entry.GetProperty("id").GetString() + ".tmLanguage.json"));
        }
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void EveryBundledGrammarLoadsWithZeroDiagnostics()
    {
        var registry = TextMateGrammars.CreateBuiltinRegistry();
        var entries = ManifestEntries("grammars");
        foreach (var entry in entries)
        {
            var scope = entry.GetProperty("scopeName").GetString()!;
            Assert.IsTrue(registry.TryGet(scope, out var grammar), scope);
            Assert.AreEqual(scope, grammar.ScopeName);
            var problems = string.Join(Environment.NewLine, grammar.Diagnostics.Select(d => $"{d.Message}: {d.Pattern}"));
            Assert.AreEqual(0, grammar.Diagnostics.Count, $"{entry.GetProperty("id").GetString()} has untranslatable patterns:{Environment.NewLine}{problems}");
        }
        CollectionAssert.AreEquivalent(entries.Select(e => e.GetProperty("scopeName").GetString()).ToArray(), registry.ScopeNames.ToArray());
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void BuiltinLanguageIdsListTheBundledLanguages()
    {
        CollectionAssert.AreEquivalent(
            new[]
            {
                "csharp", "javascript", "typescript", "json", "python", "rust", "go", "shellscript", "powershell", "yaml", "markdown", "css", "xml", "sql",
                "c", "cpp", "java", "kotlin", "ruby", "php", "lua", "swift", "scala", "dart", "nix",
            },
            TextMateGrammars.BuiltinLanguageIds.ToArray());

        var registry = TextMateGrammars.CreateBuiltinRegistry();
        Assert.IsTrue(TextMateGrammars.TryGetGrammar(registry, "CSharp", out var cs));
        Assert.AreEqual("source.cs", cs!.ScopeName);
        Assert.IsFalse(TextMateGrammars.TryGetGrammar(registry, "cobol", out _));
        Assert.IsFalse(TextMateGrammars.TryGetGrammar(registry, "yaml-1.2", out _), "dependency grammars are not language ids");
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void CSharpIsHighlightedFromItsScopes()
    {
        var highlighter = Highlighter("csharp");
        var (tokens, _) = Highlight(highlighter, "public string Hello(string name, int count = 3) => \"hi\" + name; // sum");

        CollectionAssert.Contains(tokens, ("public", ColourOf(ThemeToken.SyntaxKeyword)));
        CollectionAssert.Contains(tokens, ("string", ColourOf(ThemeToken.SyntaxKeyword)));
        CollectionAssert.Contains(tokens, ("Hello", ColourOf(ThemeToken.SyntaxFunction)));
        CollectionAssert.Contains(tokens, ("3", ColourOf(ThemeToken.SyntaxNumber)));
        CollectionAssert.Contains(tokens, ("=>", ColourOf(ThemeToken.SyntaxOperator)));
        CollectionAssert.Contains(tokens, ("hi", ColourOf(ThemeToken.SyntaxString)));
        CollectionAssert.Contains(tokens, ("name", ColourOf(ThemeToken.SyntaxVariable)));
        CollectionAssert.Contains(tokens, (" sum", ColourOf(ThemeToken.SyntaxComment)));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void CSharpGenericsUseTheUnrolledSubexpressionCalls()
    {
        var highlighter = Highlighter("csharp");
        var (tokens, _) = Highlight(highlighter, "    private readonly Dictionary<string, List<int>> _map = new();");

        CollectionAssert.Contains(tokens, ("private", ColourOf(ThemeToken.SyntaxKeyword)));
        CollectionAssert.Contains(tokens, ("Dictionary", ColourOf(ThemeToken.SyntaxType)));
        CollectionAssert.Contains(tokens, ("List", ColourOf(ThemeToken.SyntaxType)));
        CollectionAssert.Contains(tokens, ("int", ColourOf(ThemeToken.SyntaxKeyword)));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void CSharpMultiLineCommentStateRoundTripsAndConverges()
    {
        var highlighter = Highlighter("csharp");
        string[] original = ["int a;", "/* one", "two", "three */", "int b;"];
        // Closes the first comment and opens another: an edit whose start states converge on the very next line.
        string[] reopened = ["int a;", "/* one */ /* two", "two", "three */", "int b;"];
        // Closes the comment for good: the next lines now parse as plain code.
        string[] closed = ["int a;", "/* one */", "two", "three */", "int b;"];

        var states = RunStates(highlighter, original);

        var (inside, _) = Highlight(highlighter, original[2], states[1]);
        Assert.AreEqual(1, inside.Count(t => t.Colour == ColourOf(ThemeToken.SyntaxComment)));
        Assert.AreEqual(original[2], string.Concat(inside.Where(t => t.Colour == ColourOf(ThemeToken.SyntaxComment)).Select(t => t.Text)));
        Assert.AreNotEqual(states[0], states[1], "an open comment is not the top-level state");
        Assert.AreEqual(states[0], states[3], "closing the comment returns to the top-level state");

        // Re-highlighting a line from its cached start state reproduces its end state.
        for (var i = 1; i < original.Length; i++)
            Assert.AreEqual(states[i], Highlight(highlighter, original[i], states[i - 1]).State);
        CollectionAssert.AreEqual(states, RunStates(highlighter, original));

        var reopenedStates = RunStates(highlighter, reopened);
        for (var i = 1; i < original.Length; i++) Assert.AreEqual(states[i], reopenedStates[i], $"line {i} should converge");

        Assert.AreNotEqual(states[1], RunStates(highlighter, closed)[1]);
    }

    private static SyntaxState[] RunStates(TextMateHighlighter highlighter, string[] lines)
    {
        var states = new SyntaxState[lines.Length];
        var previous = default(SyntaxState);
        for (var i = 0; i < lines.Length; i++)
        {
            previous = Highlight(highlighter, lines[i], previous).State;
            states[i] = previous;
        }
        return states;
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void YamlUsesItsVersionedGrammarThroughTheRegistry()
    {
        var highlighter = Highlighter("yaml");
        var (tokens, _) = Highlight(highlighter, "answer: 42 # note");

        CollectionAssert.Contains(tokens, ("answer", ColourOf(ThemeToken.SyntaxTag)));
        CollectionAssert.Contains(tokens, ("42", ColourOf(ThemeToken.SyntaxNumber)));
        Assert.IsTrue(tokens.Any(t => t.Colour == ColourOf(ThemeToken.SyntaxComment) && t.Text.Contains("note", StringComparison.Ordinal)));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void MarkdownHighlightsEmbeddedCodeThroughOtherBundledGrammars()
    {
        var highlighter = Highlighter("markdown");
        var (_, open) = Highlight(highlighter, "```csharp");
        var (code, inside) = Highlight(highlighter, "var x = 1;", open);
        var (_, closed) = Highlight(highlighter, "```", inside);

        CollectionAssert.Contains(code, ("var", ColourOf(ThemeToken.SyntaxKeyword)));
        CollectionAssert.Contains(code, ("1", ColourOf(ThemeToken.SyntaxNumber)));
        Assert.AreNotEqual(open, closed);
        Assert.AreEqual(Highlight(highlighter, string.Empty).State, closed);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void EveryStarterLanguageHighlightsASampleLineWithoutThrowing()
    {
        var samples = new Dictionary<string, string>
        {
            ["csharp"] = "var total = items.Sum(i => i.Price); // totals",
            ["javascript"] = "const f = (a, b) => a + b; // add",
            ["typescript"] = "let x: Array<number> = [1, 2, 3];",
            ["json"] = "{ \"name\": \"dottui\", \"stars\": 5, \"ok\": true }",
            ["python"] = "def add(a, b):  # add",
            ["rust"] = "fn main() { let x: u32 = 5; println!(\"{}\", x); }",
            ["go"] = "func main() { fmt.Println(\"hi\", 42) }",
            ["shellscript"] = "if [ -f \"$HOME/.profile\" ]; then echo ok; fi # check",
            ["powershell"] = "Get-ChildItem -Path . | Where-Object { $_.Length -gt 10 }",
            ["yaml"] = "key: [1, 2, three]",
            ["markdown"] = "## Heading with `code` and **bold**",
            ["css"] = "a:hover > .nav { color: #fff; margin: 0 auto; }",
            ["xml"] = "<root attr=\"v\">text<!-- c --></root>",
            ["sql"] = "SELECT name, COUNT(*) FROM users WHERE age > 18 GROUP BY name;",
            ["c"] = "static int add(int a, int b) { return a + b; } // sum",
            ["java"] = "public static void main(String[] args) { System.out.println(\"hi\" + 42); }",
            ["ruby"] = "def greet(name) puts \"hi #{name}\" end # greet",
            ["php"] = "<?php function add($a, $b) { return $a + $b; } // sum",
            ["lua"] = "local function add(a, b) return a + b end -- sum",
            ["swift"] = "func add(_ a: Int, _ b: Int) -> Int { return a + b } // sum",
            ["dart"] = "int add(int a, int b) => a + b; // sum",
            ["cpp"] = "template <typename T> T add(T a, T b) { return a + b; } // sum",
            ["kotlin"] = "fun add(a: Int, b: Int): Int = a + b // sum",
            ["scala"] = "def add(a: Int, b: Int): Int = a + b // sum",
            ["nix"] = "let add = a: b: a + b; in add 1 2 # sum",
        };
        Assert.AreEqual(TextMateGrammars.BuiltinLanguageIds.Count, samples.Count);
        foreach (var (id, line) in samples)
        {
            var (tokens, _) = Highlight(Highlighter(id), line);
            Assert.IsTrue(tokens.Count > 0, $"{id} produced no styled spans for: {line}");
        }
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    [DataRow("c", "return \"x\"; // note")]
    [DataRow("java", "return \"x\"; // note")]
    [DataRow("ruby", "puts \"x\" if true # note")]
    [DataRow("php", "<?php return \"x\"; // note")]
    [DataRow("lua", "return \"x\" -- note")]
    [DataRow("swift", "return \"x\" // note")]
    [DataRow("dart", "return \"x\"; // note")]
    [DataRow("cpp", "return \"x\"; // note")]
    [DataRow("kotlin", "return \"x\" // note")]
    [DataRow("scala", "return \"x\" // note")]
    [DataRow("nix", "let a = \"x\"; in a # note")]
    public void EachAddedGrammarStylesAKeywordAStringAndAComment(string id, string line)
    {
        var (tokens, _) = Highlight(Highlighter(id), line);
        Assert.IsTrue(tokens.Any(t => t.Colour == ColourOf(ThemeToken.SyntaxKeyword)), $"{id}: no keyword span in {line}");
        Assert.IsTrue(tokens.Any(t => t.Colour == ColourOf(ThemeToken.SyntaxString) && t.Text.Contains('x', StringComparison.Ordinal)), $"{id}: no string span in {line}");
        Assert.IsTrue(tokens.Any(t => t.Colour == ColourOf(ThemeToken.SyntaxComment) && t.Text.Contains("note", StringComparison.Ordinal)), $"{id}: no comment span in {line}");
    }
}
