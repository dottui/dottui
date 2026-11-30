// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class SqlHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) HighlightWithState(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    private static List<HighlightSpan> Highlight(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
        => HighlightWithState(highlighter, line, previous).Spans;

    [TestMethod]
    public void ClassifiesKeywordStringCommentAndNumberDistinctly()
    {
        var highlighter = new SqlHighlighter();
        const string line = "SELECT name FROM users WHERE age > 42 -- trailing note";
        var spans = Highlight(highlighter, line);

        var select = spans.Single(s => s.Start == 0 && s.Length == 6); // SELECT
        var from = spans.Single(s => s.Start == 12 && s.Length == 4); // FROM
        var where = spans.Single(s => s.Start == 23 && s.Length == 5); // WHERE
        var number = spans.Single(s => line.Substring(s.Start, s.Length) == "42");
        var comment = spans.Single(s => line.Substring(s.Start, s.Length) == "-- trailing note");

        Assert.AreEqual(select.Style, from.Style, "keywords share one style");
        Assert.AreEqual(from.Style, where.Style);
        Assert.AreNotEqual(select.Style, number.Style);
        Assert.AreNotEqual(number.Style, comment.Style);
        Assert.AreNotEqual(select.Style, comment.Style);

        // "name", "users", and "age" are plain identifiers: never classified as keywords.
        Assert.IsFalse(spans.Any(s => s.Start == 7 && s.Length == 4)); // name
        Assert.IsFalse(spans.Any(s => s.Start == 17 && s.Length == 5)); // users
    }

    [TestMethod]
    public void KeywordMatchingIsCaseInsensitive()
    {
        var highlighter = new SqlHighlighter();
        const string line = "select * from Orders where Id in (1, 2)";
        var spans = Highlight(highlighter, line);

        var select = spans.Single(s => s.Start == 0 && s.Length == 6);
        var from = spans.Single(s => s.Start == 9 && s.Length == 4);
        var where = spans.Single(s => s.Start == 21 && s.Length == 5);
        var inKeyword = spans.Single(s => s.Start == 30 && s.Length == 2);

        Assert.AreEqual(select.Style, from.Style);
        Assert.AreEqual(from.Style, where.Style);
        Assert.AreEqual(where.Style, inKeyword.Style);
    }

    [TestMethod]
    public void StringLiteralUsesDoubledQuoteEscapeNotBackslash()
    {
        var highlighter = new SqlHighlighter();
        // 'It''s a test\' - the doubled '' is an escaped quote, so the whole thing is ONE string
        // literal that runs through the trailing backslash (SQL has no backslash escape) to the
        // final closing quote.
        const string line = "SELECT 'It''s a test\\' AS msg";
        var spans = Highlight(highlighter, line);

        var stringSpan = spans.Single(s => line.Substring(s.Start, s.Length).StartsWith('\''));
        Assert.AreEqual(7, stringSpan.Start);
        Assert.AreEqual("'It''s a test\\'".Length, stringSpan.Length);

        var asKeyword = spans.Single(s => line.Substring(s.Start, s.Length).Equals("AS", StringComparison.Ordinal));
        Assert.AreNotEqual(stringSpan.Style, asKeyword.Style);
    }

    [TestMethod]
    public void QuotedIdentifiersUseDoubledQuoteEscapeAndAreStyledDistinctlyFromStrings()
    {
        var highlighter = new SqlHighlighter();
        const string line = "SELECT \"weird\"\"name\", `other col` FROM t";
        var spans = Highlight(highlighter, line);

        var doubleQuoted = spans.Single(s => s.Start == 7);
        Assert.AreEqual("\"weird\"\"name\"".Length, doubleQuoted.Length);

        var backtickQuoted = spans.Single(s => line[s.Start] == '`');
        Assert.AreEqual("`other col`".Length, backtickQuoted.Length);

        Assert.AreEqual(doubleQuoted.Style, backtickQuoted.Style);

        const string literalLine = "SELECT 'abc'";
        var literal = Highlight(highlighter, literalLine).Single(s => s.Length == 5);
        Assert.AreNotEqual(doubleQuoted.Style, literal.Style, "quoted identifiers must differ from string literals");
    }

    [TestMethod]
    public void ClassifiesNumberVariantsIncludingNegativeAndFloat()
    {
        var highlighter = new SqlHighlighter();
        const string line = "WHERE a = -1 AND b = 3.14 AND c = 2.5e-10 AND d = 0";
        var spans = Highlight(highlighter, line).Where(s => char.IsDigit(line[s.Start]) || line[s.Start] == '-').ToList();

        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "-1"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "3.14"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "2.5e-10"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "0"));
    }

    [TestMethod]
    public void LineCommentRunsToEndOfLine()
    {
        var highlighter = new SqlHighlighter();
        const string line = "  -- SELECT this is all a comment 42 'x'";
        var spans = Highlight(highlighter, line);
        var comment = spans.Single();
        Assert.AreEqual(2, comment.Start);
        Assert.AreEqual(line.Length - 2, comment.Length);
    }

    // The entire point of SyntaxState: a `/* ... */` block comment spanning 3+ lines. Line 1 opens
    // an unterminated comment; the SyntaxState returned by that call is threaded directly into the
    // next call as `previous`, and must cause line 2 (which contains text that looks exactly like a
    // keyword and a string literal) to render as comment content in its entirety, not as SQL tokens.
    // Line 3 closes the comment and resumes normal lexing for what follows it.
    [TestMethod]
    public void BlockCommentStateCarriesAcrossMultipleLines()
    {
        var highlighter = new SqlHighlighter();

        // Line 1: opens a block comment that is not closed on this line.
        var line1 = "SELECT 1 /* start of a long comment";
        var (spans1, afterLine1) = HighlightWithState(highlighter, line1, previous: default);
        var openingComment = spans1.Single(s => line1.Substring(s.Start, s.Length).StartsWith("/*", StringComparison.Ordinal));
        Assert.AreEqual(line1.IndexOf("/*", StringComparison.Ordinal), openingComment.Start);
        Assert.AreEqual(line1.Length - openingComment.Start, openingComment.Length);
        Assert.AreEqual(SqlHighlighter.InBlockComment, afterLine1.Token);

        // Line 2: looks exactly like a real SQL statement (keyword + string literal) but is still
        // fully inside the block comment opened on line 1 - it must render as ONE comment span
        // covering the whole line, not as keyword/string spans. `afterLine1` is exactly what
        // HighlightLine returned from the previous call, not a hand-constructed value.
        var line2 = "SELECT 'this looks like real SQL' FROM nowhere";
        var (spans2, afterLine2) = HighlightWithState(highlighter, line2, previous: afterLine1);
        var wholeLineAsComment = spans2.Single();
        Assert.AreEqual(0, wholeLineAsComment.Start);
        Assert.AreEqual(line2.Length, wholeLineAsComment.Length);
        Assert.AreEqual(SqlHighlighter.InBlockComment, afterLine2.Token); // still open, unchanged

        // Line 3: closes the comment partway through, then resumes normal lexing.
        var line3 = "end of comment */ SELECT real_column FROM real_table";
        var (spans3, afterLine3) = HighlightWithState(highlighter, line3, previous: afterLine2);
        var closeIdx = line3.IndexOf("*/", StringComparison.Ordinal);
        var closingComment = spans3.Single(s => s.Start == 0);
        Assert.AreEqual(closeIdx + 2, closingComment.Length);
        var selectAfterClose = spans3.Single(s => line3.Substring(s.Start, s.Length).Equals("SELECT", StringComparison.Ordinal));
        var fromAfterClose = spans3.Single(s => line3.Substring(s.Start, s.Length).Equals("FROM", StringComparison.Ordinal));
        Assert.AreEqual(selectAfterClose.Style, fromAfterClose.Style);
        Assert.AreNotEqual(closingComment.Style, selectAfterClose.Style);
        Assert.AreEqual(SqlHighlighter.NotInComment, afterLine3.Token);
    }

    [TestMethod]
    public void BlockCommentOpenedAndClosedOnSameLineDoesNotLeakStateForward()
    {
        var highlighter = new SqlHighlighter();
        var line1 = "SELECT /* inline note */ 1";
        var spans1 = Highlight(highlighter, line1);
        var comment = spans1.Single(s => line1.Substring(s.Start, s.Length).StartsWith("/*", StringComparison.Ordinal));
        Assert.AreEqual("/* inline note */".Length, comment.Length);

        // Fed with the default (not-in-comment) state, as the real driver would after a fully closed
        // comment: a following line must be lexed normally, not treated as still-in-comment.
        var line2 = "FROM t WHERE x = 1";
        var spans2 = Highlight(highlighter, line2, previous: default);
        var from = spans2.Single(s => s.Start == 0 && s.Length == 4);
        var where = spans2.Single(s => line2.Substring(s.Start, s.Length).Equals("WHERE", StringComparison.Ordinal));
        Assert.AreEqual(from.Style, where.Style);
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var highlighter = new SqlHighlighter();
        Assert.AreEqual(0, Highlight(highlighter, "").Count);
        Assert.AreEqual(0, Highlight(highlighter, "   ").Count);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new SqlHighlighter();
        string[] malformed =
        [
            "SELECT 'unterminated string with no closing quote",
            "SELECT \"unterminated identifier",
            "SELECT `unterminated backtick",
            "/* unterminated block comment opener with no close",
            "SELECT * FROM t WHERE x = -",
            "SELECT * FROM t WHERE x = 1.",
            "))) ((( ;;; ,,,",
            "'''",
            "--",
        ];
        foreach (var line in malformed)
        {
            var spans = Highlight(highlighter, line);
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0, $"negative start for input: {line}");
                Assert.IsTrue(span.Start + span.Length <= line.Length, $"span overruns line for input: {line}");
            }
        }

        // An unterminated block comment must still be safely resumable from the state HighlightLine
        // itself returned, even when that "next line" is itself empty or garbage.
        var (_, afterUnterminated) = HighlightWithState(highlighter, "/* unterminated block comment opener with no close", previous: default);
        Assert.AreEqual(SqlHighlighter.InBlockComment, afterUnterminated.Token);
        var resumedOnEmpty = Highlight(highlighter, "", previous: afterUnterminated);
        Assert.AreEqual(0, resumedOnEmpty.Count);
        var resumedOnGarbage = Highlight(highlighter, ")))###$$$", previous: afterUnterminated);
        foreach (var span in resumedOnGarbage)
        {
            Assert.IsTrue(span.Start >= 0);
            Assert.IsTrue(span.Start + span.Length <= "))]###$$$".Length + 1);
        }
    }

    private sealed class TestSpanWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private HighlightSpan[] _scratch = new HighlightSpan[4];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _scratch;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _scratch;
    }
}
