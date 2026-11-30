// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Diagnostics;
using System.Text;
using DotTui.TextMate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.UnitTests;

[TestClass]
public sealed class TextMateHighlighterTests
{
    private const string TestGrammar = """
    {
      "scopeName": "source.test",
      "patterns": [
        { "include": "#comment" },
        { "include": "#heredoc" },
        { "include": "#quote" },
        { "include": "#assignment" },
        { "match": "\\b(?:let|fn)\\b", "name": "keyword.control.test" },
        { "match": "\\b\\d+\\b", "name": "constant.numeric.test" },
        { "begin": "\"", "end": "\"", "name": "string.quoted.double.test",
          "beginCaptures": { "0": { "name": "punctuation.definition.string.begin.test" } },
          "endCaptures": { "0": { "name": "punctuation.definition.string.end.test" } } }
      ],
      "repository": {
        "comment": { "begin": "/\\*", "end": "\\*/", "name": "comment.block.test" },
        "heredoc": { "begin": "<<(\\w+)$", "end": "^\\1$", "name": "string.unquoted.heredoc.test" },
        "quote": { "begin": "^>", "while": "^>", "name": "markup.quote.test", "contentName": "comment.line.quote.test" },
        "assignment": {
          "match": "(\\w+)\\s*(=)",
          "captures": {
            "1": { "name": "variable.other.test" },
            "2": { "name": "keyword.operator.assignment.test" }
          }
        }
      }
    }
    """;

    // Every token gets its own colour so a span's style identifies the token it came from.
    private static readonly Theme TestTheme = new("test", ThemeKind.Dark,
        new (ThemeToken Token, int Colour)[]
        {
            (ThemeToken.SyntaxComment, 1), (ThemeToken.SyntaxKeyword, 2), (ThemeToken.SyntaxString, 3), (ThemeToken.SyntaxNumber, 4),
            (ThemeToken.SyntaxConstant, 5), (ThemeToken.SyntaxType, 6), (ThemeToken.SyntaxFunction, 7), (ThemeToken.SyntaxVariable, 8),
            (ThemeToken.SyntaxOperator, 9), (ThemeToken.SyntaxPunctuation, 10), (ThemeToken.SyntaxTag, 11), (ThemeToken.SyntaxAttribute, 12),
        }.Select(t => KeyValuePair.Create(t.Token, new StylePatch(Foreground: Color.Indexed((byte)t.Colour)))));

    private static Color ColourOf(ThemeToken token) => TestTheme.Resolve(token).Foreground;

    private static TextMateGrammar Load(string json) => TextMateGrammar.Load(Encoding.UTF8.GetBytes(json));

    private static TextMateHighlighter Create(string json = TestGrammar, TextMateRegistry? registry = null, Theme? theme = null)
    {
        var grammar = Load(json);
        registry ??= new TextMateRegistry();
        registry.Add(grammar);
        return new TextMateHighlighter(grammar, registry, theme ?? TestTheme);
    }

    private static (List<HighlightSpan> Spans, SyntaxState State) Highlight(TextMateHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var state = highlighter.HighlightLine(line, previous, new ListWriter(spans));
        return (spans, state);
    }

    private static List<(string Text, Color Colour)> Tokens(string line, List<HighlightSpan> spans) =>
        [.. spans.Select(s => (line.Substring(s.Start, s.Length), s.Style.Foreground))];

    private sealed class ListWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private readonly HighlightSpan[] _buffer = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_buffer[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _buffer;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _buffer;
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void MatchRulesApplyCaptureScopes()
    {
        var highlighter = Create();
        const string line = "x = 12";
        var (spans, _) = Highlight(highlighter, line);

        CollectionAssert.AreEqual(
            new[] { ("x", ColourOf(ThemeToken.SyntaxVariable)), ("=", ColourOf(ThemeToken.SyntaxOperator)), ("12", ColourOf(ThemeToken.SyntaxNumber)) },
            Tokens(line, spans));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void BeginEndRulesSpanLinesAndInnermostScopeWins()
    {
        var highlighter = Create();
        const string line1 = "let a /* start";
        const string line2 = "still comment let 42";
        const string line3 = "end */ let";

        var (spans1, state1) = Highlight(highlighter, line1);
        Assert.AreNotEqual(default, state1);
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        var (spans3, state3) = Highlight(highlighter, line3, state2);

        CollectionAssert.AreEqual(
            new[] { ("let", ColourOf(ThemeToken.SyntaxKeyword)), ("/* start", ColourOf(ThemeToken.SyntaxComment)) },
            Tokens(line1, spans1).Where(t => t.Text != "a").ToList());
        CollectionAssert.AreEqual(new[] { (line2, ColourOf(ThemeToken.SyntaxComment)) }, Tokens(line2, spans2));
        CollectionAssert.AreEqual(
            new[] { ("end */", ColourOf(ThemeToken.SyntaxComment)), ("let", ColourOf(ThemeToken.SyntaxKeyword)) },
            Tokens(line3, spans3));

        var (_, initial) = Highlight(highlighter, string.Empty);
        Assert.AreEqual(initial, state3);
        Assert.AreNotEqual(initial, state1);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void PunctuationCapturesBeatTheEnclosingStringScope()
    {
        var highlighter = Create();
        const string line = "\"ab\"";
        var (spans, state) = Highlight(highlighter, line);

        CollectionAssert.AreEqual(
            new[] { ("\"", ColourOf(ThemeToken.SyntaxPunctuation)), ("ab", ColourOf(ThemeToken.SyntaxString)), ("\"", ColourOf(ThemeToken.SyntaxPunctuation)) },
            Tokens(line, spans));
        Assert.AreEqual(Highlight(highlighter, string.Empty).State, state);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void EndPatternBackReferencesAreResolvedFromTheBeginMatch()
    {
        var highlighter = Create();
        var (_, open) = Highlight(highlighter, "x <<EOT");
        var (bodySpans, body) = Highlight(highlighter, "EOTX is not the end", open);
        var (_, stillOpen) = Highlight(highlighter, "EOT ", body);
        var (closeSpans, closed) = Highlight(highlighter, "EOT", stillOpen);

        Assert.AreEqual(ColourOf(ThemeToken.SyntaxString), bodySpans.Single().Style.Foreground);
        Assert.AreEqual(open, body);
        Assert.AreEqual(open, stillOpen);
        Assert.AreEqual(ColourOf(ThemeToken.SyntaxString), closeSpans.Single().Style.Foreground);
        Assert.AreEqual(Highlight(highlighter, string.Empty).State, closed);

        // A different delimiter is a different state.
        var (_, other) = Highlight(highlighter, "x <<END");
        Assert.AreNotEqual(open, other);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void BeginWhileRulesContinueWhileTheWhilePatternMatches()
    {
        var highlighter = Create();
        const string line1 = "> quoted";
        const string line2 = "> more let";
        const string line3 = "plain let";

        var (spans1, state1) = Highlight(highlighter, line1);
        var (spans2, state2) = Highlight(highlighter, line2, state1);
        var (spans3, state3) = Highlight(highlighter, line3, state2);

        Assert.AreEqual((" quoted", ColourOf(ThemeToken.SyntaxComment)), Tokens(line1, spans1).Single());
        Assert.AreEqual(state1, state2);
        Assert.IsTrue(spans2.All(s => s.Style.Foreground == ColourOf(ThemeToken.SyntaxComment)), "keywords inside the quote stay comment-coloured");
        Assert.AreEqual(1, spans3.Count);
        Assert.AreEqual((line3.Substring(6, 3), ColourOf(ThemeToken.SyntaxKeyword)), Tokens(line3, spans3).Single());
        Assert.AreEqual(Highlight(highlighter, string.Empty).State, state3);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void StatesRoundTripAndConvergeAfterAnEdit()
    {
        var highlighter = Create();
        string[] original = ["let a = 1", "/* comment", "still comment", "*/ let", "fn 7"];
        string[] edited = ["let a = 1", "/* comment */", "still comment", "*/ let", "fn 7"];

        var originalStates = Run(highlighter, original);
        var editedStates = Run(highlighter, edited);

        // Independent runs over the same text produce structurally equal states.
        CollectionAssert.AreEqual(originalStates, Run(highlighter, original));

        // Re-highlighting a line from its cached start state reproduces its spans and end state.
        for (var i = 0; i < original.Length; i++)
        {
            var previous = i == 0 ? default : originalStates[i - 1];
            var (spans, state) = Highlight(highlighter, original[i], previous);
            var (again, stateAgain) = Highlight(highlighter, original[i], previous);
            CollectionAssert.AreEqual(spans, again);
            Assert.AreEqual(state, stateAgain);
            Assert.AreEqual(originalStates[i], state);
        }

        // Closing the comment on line 1 changes the next start state, but the states converge again after line 3.
        Assert.AreNotEqual(originalStates[1], editedStates[1]);
        Assert.AreNotEqual(originalStates[2], editedStates[2]);
        Assert.AreEqual(originalStates[3], editedStates[3]);
        Assert.AreEqual(originalStates[4], editedStates[4]);
    }

    private static SyntaxState[] Run(TextMateHighlighter highlighter, string[] lines)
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
    public void EndPatternWinsTiesUnlessApplyEndPatternLast()
    {
        string Grammar(bool endLast) => $$"""
        {
          "scopeName": "source.tie",
          "patterns": [ { "begin": "\\(", "end": "\\)", "name": "string.group", "applyEndPatternLast": {{(endLast ? "true" : "false")}},
            "patterns": [ { "match": "\\)", "name": "keyword.child" } ] } ]
        }
        """;
        var endFirst = Create(Grammar(false));
        var endLast = Create(Grammar(true));
        var first = Highlight(endFirst, "(a)");
        var last = Highlight(endLast, "(a)");

        // End first: the ")" closes the group (so the next line is back at the top level).
        Assert.AreEqual(Highlight(endFirst, string.Empty).State, first.State);
        // End last: the child rule claims the ")" and the group stays open.
        Assert.AreNotEqual(Highlight(endLast, string.Empty).State, last.State);
        Assert.AreEqual(ColourOf(ThemeToken.SyntaxKeyword), last.Spans.Last().Style.Foreground);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void CapturesWithPatternsRetokenizeTheCapturedText()
    {
        const string json = """
        {
          "scopeName": "source.nested",
          "patterns": [ { "match": "call\\((.*)\\)", "captures": { "1": { "patterns": [ { "match": "\\d+", "name": "constant.numeric" } ] } } } ]
        }
        """;
        const string line = "call(a 12 b)";
        var (spans, _) = Highlight(Create(json), line);

        CollectionAssert.AreEqual(new[] { ("12", ColourOf(ThemeToken.SyntaxNumber)) }, Tokens(line, spans));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void IncludesResolveSelfBaseRepositoryAndOtherGrammars()
    {
        const string outer = """
        {
          "scopeName": "source.outer",
          "patterns": [ { "include": "source.test#comment" }, { "include": "source.missing" }, { "include": "#local" }, { "include": "$self" } ],
          "repository": { "local": { "match": "\\bfn\\b", "name": "keyword.other" } }
        }
        """;
        var registry = new TextMateRegistry();
        registry.Add(Load(TestGrammar));
        var highlighter = Create(outer, registry);

        const string line = "fn /* c */ nope";
        var (spans, _) = Highlight(highlighter, line);

        CollectionAssert.AreEqual(
            new[] { ("fn", ColourOf(ThemeToken.SyntaxKeyword)), ("/* c */", ColourOf(ThemeToken.SyntaxComment)) },
            Tokens(line, spans));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void UntranslatablePatternsAreReportedAndDisableOnlyTheirRule()
    {
        const string json = """
        {
          "scopeName": "source.bad",
          "patterns": [
            { "match": "\\g<recursive>", "name": "keyword.bad" },
            { "match": "(unclosed", "name": "keyword.bad" },
            { "begin": "a", "end": "\\g<x>", "name": "keyword.bad" },
            { "match": "ok", "name": "keyword.good" }
          ]
        }
        """;
        var grammar = Load(json);
        Assert.AreEqual(3, grammar.Diagnostics.Count);
        Assert.IsTrue(grammar.Diagnostics.All(d => d.Scope == "source.bad" && d.Message.Length > 0));
        Assert.AreEqual(@"\g<recursive>", grammar.Diagnostics[0].Pattern);

        var registry = new TextMateRegistry();
        registry.Add(grammar);
        var (spans, _) = Highlight(new TextMateHighlighter(grammar, registry, TestTheme), "ok (unclosed a");
        Assert.AreEqual(1, spans.Count);
        Assert.AreEqual(0, spans[0].Start);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void ScopesMapToThemeTokensByLongestPrefixInnermostFirst()
    {
        Assert.AreEqual(SyntaxKind.Operator, ScopeKinds.Classify("keyword.operator.arithmetic.cs"));
        Assert.AreEqual(SyntaxKind.Keyword, ScopeKinds.Classify("keyword.control.flow"));
        Assert.AreEqual(SyntaxKind.Keyword, ScopeKinds.Classify("storage.type.cs"));
        Assert.AreEqual(SyntaxKind.Number, ScopeKinds.Classify("constant.numeric.decimal"));
        Assert.AreEqual(SyntaxKind.Constant, ScopeKinds.Classify("constant.language.null"));
        Assert.AreEqual(SyntaxKind.Type, ScopeKinds.Classify("entity.name.type.class"));
        Assert.AreEqual(SyntaxKind.Type, ScopeKinds.Classify("support.class.builtin"));
        Assert.AreEqual(SyntaxKind.Function, ScopeKinds.Classify("support.function.console"));
        Assert.AreEqual(SyntaxKind.Tag, ScopeKinds.Classify("entity.name.tag.html"));
        Assert.AreEqual(SyntaxKind.Attribute, ScopeKinds.Classify("entity.other.attribute-name.html"));
        Assert.AreEqual(SyntaxKind.None, ScopeKinds.Classify("meta.block.cs"));
        Assert.AreEqual(SyntaxKind.None, ScopeKinds.Classify("source.cs"));
        // "entity.name" alone, and a name that only shares a text prefix, must not match.
        Assert.AreEqual(SyntaxKind.None, ScopeKinds.Classify("entity.name.section"));
        Assert.AreEqual(SyntaxKind.None, ScopeKinds.Classify("commentary"));

        var root = ScopeNode.CreateRoot("source.x");
        var inner = root.Push("string.quoted meta.thing punctuation.definition.string");
        Assert.AreEqual(SyntaxKind.Punctuation, inner.Kind);
        Assert.AreEqual(SyntaxKind.String, root.Push("string.quoted meta.thing").Kind);
        Assert.AreSame(inner, root.Push("string.quoted meta.thing punctuation.definition.string"));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void StylesComeFromTheSuppliedTheme()
    {
        var dark = Highlight(Create(theme: Theme.Dark), "let").Spans.Single();
        var light = Highlight(Create(theme: Theme.Light), "let").Spans.Single();

        Assert.AreEqual(Theme.Dark.Resolve(ThemeToken.SyntaxKeyword), dark.Style);
        Assert.AreEqual(Theme.Light.Resolve(ThemeToken.SyntaxKeyword), light.Style);
        Assert.AreNotEqual(dark.Style, light.Style);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void ForeignOrMalformedStatesRestartAtTheTopLevel()
    {
        var highlighter = Create();
        var other = Create("""{ "scopeName": "source.other", "patterns": [ { "begin": "<", "end": ">", "name": "string.x" } ] }""");
        var (_, foreign) = Highlight(other, "< open");
        var (spans, _) = Highlight(highlighter, "let", foreign);
        Assert.AreEqual(ColourOf(ThemeToken.SyntaxKeyword), spans.Single().Style.Foreground);

        var (spansFromGarbage, _) = Highlight(highlighter, "let", new SyntaxState(7, "junk", "not a rule stack"));
        Assert.AreEqual(ColourOf(ThemeToken.SyntaxKeyword), spansFromGarbage.Single().Style.Foreground);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void CatastrophicPatternsTimeOutWithoutThrowing()
    {
        const string json = """
        {
          "scopeName": "source.slow",
          "patterns": [ { "match": "(a+)+b", "name": "keyword.slow" } ]
        }
        """;
        var highlighter = Create(json);
        var line = new string('a', 60) + "!";
        var clock = Stopwatch.StartNew();
        var (spans, state) = Highlight(highlighter, line);
        clock.Stop();

        Assert.AreEqual(0, spans.Count);
        Assert.AreNotEqual(default, state);
        Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(10), $"the 50 ms regex budget was not enforced ({clock.Elapsed})");
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void NonAdvancingRulesCannotLoopForever()
    {
        const string json = """
        {
          "scopeName": "source.loop",
          "patterns": [ { "match": "(?=x)", "name": "keyword.loop" }, { "begin": "(?=y)", "end": "(?=z)", "name": "string.loop" } ]
        }
        """;
        var highlighter = Create(json);
        var clock = Stopwatch.StartNew();
        Highlight(highlighter, "xxxx");
        Highlight(highlighter, "yyyy");
        Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void LoadAcceptsCommentsAndRejectsNonGrammars()
    {
        var withComments = "{ // note\n \"scopeName\": \"source.c\", /* x */ \"patterns\": [ { \"match\": \"a\", \"name\": \"keyword\", }, ] }";
        Assert.AreEqual("source.c", TextMateGrammar.Load(Encoding.UTF8.GetBytes(withComments)).ScopeName);
        Assert.ThrowsExactly<FormatException>(() => TextMateGrammar.Load("[]"u8));
        Assert.ThrowsExactly<FormatException>(() => TextMateGrammar.Load("{ \"patterns\": [] }"u8));
        Assert.ThrowsExactly<FormatException>(() => TextMateGrammar.Load("{ not json"u8));
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void RegistryResolvesRegisteredGrammarsOnly()
    {
        var registry = new TextMateRegistry();
        var grammar = Load(TestGrammar);
        registry.Add(grammar);
        Assert.IsTrue(registry.TryGet("source.test", out var found));
        Assert.AreSame(grammar, found);
        Assert.IsFalse(registry.TryGet("source.nope", out _));
        CollectionAssert.AreEqual(new[] { "source.test" }, registry.ScopeNames.ToArray());
    }
}
