// SPDX-License-Identifier: MIT

using DotTui.TextMate;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>TextMate gallery page: a <see cref="TextEditor"/> per bundled language, highlighted live by a <see cref="TextMateHighlighter"/>.
/// Type <c>/*</c> at the start of the C# sample and every following line becomes a comment; delete it and they recolour.</summary>
public sealed class TextMatePage : Component
{
    private static readonly (string Id, string Title, string Source)[] Samples =
    [
        ("csharp", "C#",
            "using System.Linq;\n\n/// <summary>Counts the long words.</summary>\npublic static int CountLong(IEnumerable<string> words)\n{\n    // anything over five letters\n    return words.Count(w => w.Length > 5);\n}\n\nvar greeting = $\"Hello, {Environment.UserName}!\";"),
        ("json", "JSON",
            "{\n  \"name\": \"dottui\",\n  \"version\": \"1.0.0\",\n  \"private\": true,\n  \"scripts\": { \"build\": \"dotnet build\" },\n  \"ratio\": 0.75,\n  \"tags\": [\"tui\", \"terminal\", null]\n}"),
        ("python", "Python",
            "import itertools\n\n\ndef pairs(items):\n    \"\"\"Yield every unordered pair.\n\n    The docstring spans lines.\n    \"\"\"\n    for a, b in itertools.combinations(items, 2):\n        yield f\"{a}-{b}\"  # an f-string"),
        ("javascript", "JavaScript",
            "/* A block comment\n   over two lines */\nconst total = (xs) => xs.reduce((a, b) => a + b, 0);\nconst note = `total is ${total([1, 2, 3])}`;\nexport default total;"),
        ("rust", "Rust",
            "/// Adds two numbers.\nfn add(a: i32, b: i32) -> i32 {\n    a + b\n}\n\nfn main() {\n    let label = \"sum\";\n    println!(\"{label}: {}\", add(2, 3));\n}"),
        ("go", "Go",
            "package main\n\nimport \"fmt\"\n\n// main prints a greeting.\nfunc main() {\n\tfor i := 0; i < 3; i++ {\n\t\tfmt.Println(\"hello\", i)\n\t}\n}"),
        ("shellscript", "Shell",
            "#!/usr/bin/env bash\nset -euo pipefail\n\nfor f in *.txt; do\n  echo \"processing ${f}\"\n  wc -l \"$f\" >> counts.log\ndone"),
        ("yaml", "YAML",
            "name: build\non: [push, pull_request]\njobs:\n  test:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: actions/checkout@v4\n      - run: |\n          dotnet build\n          dotnet test"),
        ("sql", "SQL",
            "-- orders over a threshold\nSELECT c.name, COUNT(*) AS orders, SUM(o.total) AS spent\nFROM customers c\nJOIN orders o ON o.customer_id = o.id\nWHERE o.total > 100\nGROUP BY c.name\nORDER BY spent DESC;"),
    ];

    protected override Control CreateContent()
    {
        var registry = TextMateGrammars.CreateBuiltinRegistry();
        var tabs = new Tabs { Titles = Samples.Select(s => s.Title).ToArray(), LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        foreach (var (id, _, source) in Samples)
        {
            ISyntaxHighlighter? highlighter = null;
            if (TextMateGrammars.TryGetGrammar(registry, id, out var grammar) && grammar is not null)
                highlighter = new TextMateHighlighter(grammar, registry, Application.Theme);
            tabs.Add(new TextEditor(new EditorState(Own(new TextDocument(source)))) { Highlighter = highlighter });
        }
        return new Column([new Card("TextMate grammars (Tab to the language strip, Left/Right to switch)", tabs) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }]);
    }
}
