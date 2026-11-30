// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Linq;
using DotTui;
using DotTui.Documents;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class ShellHighlighterTests
{
    private static (List<HighlightSpan> Spans, SyntaxState Next) Highlight(ISyntaxHighlighter highlighter, string line, SyntaxState previous = default)
    {
        var spans = new List<HighlightSpan>();
        var writer = new TestSpanWriter(spans);
        var next = highlighter.HighlightLine(line, previous, writer);
        return (spans, next);
    }

    [TestMethod]
    public void ClassifiesKeywordStringCommentAndVariableDistinctly()
    {
        var highlighter = new ShellHighlighter();
        const string line = "if [ \"$x\" = 'a' ]; then export y=5 # done";
        var (spans, _) = Highlight(highlighter, line);

        var ifKeyword = spans.Single(s => s.Start == 0 && s.Length == 2); // "if"
        var thenKeyword = spans.Single(s => line.Substring(s.Start, s.Length) == "then");
        var exportKeyword = spans.Single(s => line.Substring(s.Start, s.Length) == "export");
        var variable = spans.Single(s => line.Substring(s.Start, s.Length) == "$x");
        var singleQuoteString = spans.Single(s => line.Substring(s.Start, s.Length) == "'a'");
        var number = spans.Single(s => line.Substring(s.Start, s.Length) == "5");
        var comment = spans.Single(s => s.Start == line.IndexOf('#'));

        Assert.AreEqual(ifKeyword.Style, thenKeyword.Style);
        Assert.AreEqual(ifKeyword.Style, exportKeyword.Style);
        Assert.AreNotEqual(ifKeyword.Style, variable.Style);
        Assert.AreNotEqual(ifKeyword.Style, singleQuoteString.Style);
        Assert.AreNotEqual(ifKeyword.Style, comment.Style);
        Assert.AreNotEqual(variable.Style, singleQuoteString.Style);
        Assert.AreNotEqual(variable.Style, comment.Style);
        Assert.AreNotEqual(singleQuoteString.Style, comment.Style);
        Assert.AreNotEqual(number.Style, comment.Style);
        Assert.AreNotEqual(number.Style, ifKeyword.Style);
        Assert.AreEqual(comment.Length, line.Length - line.IndexOf('#'));
    }

    [TestMethod]
    public void HashInsideSingleQuotedStringIsNotACommentAndStringIsFullyLiteral()
    {
        var highlighter = new ShellHighlighter();
        const string line = "echo 'a # not a comment \\n'";
        var (spans, _) = Highlight(highlighter, line);

        // The whole '...' run, including the literal backslash-n (no escapes inside single quotes)
        // and the '#', must be one single String span - never a Comment span.
        var stringSpan = spans.Single(s => s.Start == line.IndexOf('\''));
        Assert.AreEqual(line.Length - line.IndexOf('\''), stringSpan.Length);
        Assert.IsFalse(spans.Any(s => s.Start == line.IndexOf('#')));
    }

    [TestMethod]
    public void DoubleQuotedStringHighlightsEscapesAndExpansionsDistinctlyFromLiteralText()
    {
        var highlighter = new ShellHighlighter();
        const string line = "echo \"hi $name and ${other} then \\\"esc\\\" and $(date) and `who`\"";
        var (spans, _) = Highlight(highlighter, line);

        var dollarVar = spans.Single(s => line.Substring(s.Start, s.Length) == "$name");
        var braceVar = spans.Single(s => line.Substring(s.Start, s.Length) == "${other}");
        var escape = spans.Single(s => line.Substring(s.Start, s.Length) == "\\\"" && s.Start == line.IndexOf("\\\"", StringComparison.Ordinal));
        var cmdSub = spans.Single(s => line.Substring(s.Start, s.Length) == "$(date)");
        var backtick = spans.Single(s => line.Substring(s.Start, s.Length) == "`who`");
        var literal = spans.Single(s => line.Substring(s.Start, s.Length) == "hi ");

        Assert.AreNotEqual(dollarVar.Style, literal.Style);
        Assert.AreNotEqual(escape.Style, literal.Style);
        Assert.AreNotEqual(cmdSub.Style, dollarVar.Style, "command substitution must be distinct from plain variable expansion");
        Assert.AreEqual(dollarVar.Style, braceVar.Style);
        Assert.AreEqual(cmdSub.Style, backtick.Style, "$(...) and legacy backticks are both command substitution");
        Assert.AreNotEqual(escape.Style, cmdSub.Style);
    }

    [TestMethod]
    public void BareVariableAndCommandSubstitutionOutsideStringsAreHighlighted()
    {
        var highlighter = new ShellHighlighter();
        const string line = "cp $SRC/${DIR}/$1 $(dirname $9) $@ $# $? $$";
        var (spans, _) = Highlight(highlighter, line);

        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "$SRC"));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length) == "${DIR}"));
        Assert.IsTrue(spans.Any(s => s.Start == line.IndexOf("$1", StringComparison.Ordinal) && s.Length == 2));
        Assert.IsTrue(spans.Any(s => line.Substring(s.Start, s.Length).StartsWith("$(dirname", StringComparison.Ordinal)));
        Assert.IsTrue(spans.Any(s => s.Start == line.IndexOf("$@", StringComparison.Ordinal) && s.Length == 2));
        Assert.IsTrue(spans.Any(s => s.Start == line.IndexOf("$#", StringComparison.Ordinal) && s.Length == 2));
        Assert.IsTrue(spans.Any(s => s.Start == line.IndexOf("$?", StringComparison.Ordinal) && s.Length == 2));
        Assert.IsTrue(spans.Any(s => s.Start == line.IndexOf("$$", StringComparison.Ordinal) && s.Length == 2));
    }

    // The entire point of SyntaxState: a heredoc opened on one line must keep every following line
    // classified as plain heredoc body - even a line that looks exactly like a comment or a keyword -
    // until the exact terminator line is seen, at which point normal shell parsing resumes.
    [TestMethod]
    public void HeredocBodySpansMultipleLinesAndSuppressesShellSyntaxUntilTerminator()
    {
        var highlighter = new ShellHighlighter();

        const string openLine = "cat <<EOF";
        var (openSpans, state1) = Highlight(highlighter, openLine);
        Assert.IsTrue(InHeredocToken(state1));
        Assert.IsTrue(openSpans.Any(s => openLine.Substring(s.Start, s.Length) == "<<EOF"));

        // Line 2: looks exactly like a shell comment, but must render as one plain heredoc-body span,
        // never split into a "# ..." Comment span the way it would be at top level.
        const string looksLikeComment = "# if this were real shell syntax it would be a comment";
        var (bodySpans1, state2) = Highlight(highlighter, looksLikeComment, state1);
        Assert.IsTrue(InHeredocToken(state2));
        Assert.AreEqual(1, bodySpans1.Count);
        Assert.AreEqual(0, bodySpans1[0].Start);
        Assert.AreEqual(looksLikeComment.Length, bodySpans1[0].Length);

        // Line 3: looks exactly like a shell keyword line, still just plain heredoc content - "if"
        // must NOT be classified as a keyword here.
        const string looksLikeKeyword = "if true; then echo hi; fi";
        var (bodySpans2, state3) = Highlight(highlighter, looksLikeKeyword, state2);
        Assert.IsTrue(InHeredocToken(state3));
        Assert.AreEqual(1, bodySpans2.Count);
        Assert.AreEqual(0, bodySpans2[0].Start);
        Assert.AreEqual(looksLikeKeyword.Length, bodySpans2[0].Length);

        // Line 4: the exact terminator - heredoc closes, state returns to normal.
        var (_, state4) = Highlight(highlighter, "EOF", state3);
        Assert.AreEqual(0, state4.Token);

        // Line 5: normal shell parsing resumes immediately after the terminator.
        var (afterSpans, _) = Highlight(highlighter, "if true; then echo hi; fi", state4);
        Assert.IsTrue(afterSpans.Any(s => s.Start == 0 && s.Length == 2)); // "if" recognized as a keyword again
    }

    [TestMethod]
    public void DashHeredocStripsLeadingTabsFromTerminatorLine()
    {
        var highlighter = new ShellHighlighter();
        var (_, state1) = Highlight(highlighter, "cat <<-EOF");
        Assert.IsTrue(InHeredocToken(state1));

        var (bodySpans, state2) = Highlight(highlighter, "\tindented body line", state1);
        Assert.IsTrue(InHeredocToken(state2));
        Assert.AreEqual(1, bodySpans.Count);

        // Terminator line prefixed with tabs must still be recognized as the close for <<-.
        var (_, state3) = Highlight(highlighter, "\t\tEOF", state2);
        Assert.AreEqual(0, state3.Token);
    }

    [TestMethod]
    public void QuotedHeredocDelimiterDisablesExpansionHighlightingInBody()
    {
        var highlighter = new ShellHighlighter();
        var (_, state1) = Highlight(highlighter, "cat <<'EOF'");
        Assert.IsTrue(InHeredocToken(state1));

        const string bodyLine = "literal $NOT_EXPANDED and `not run either`";
        var (bodySpans, state2) = Highlight(highlighter, bodyLine, state1);
        Assert.IsTrue(InHeredocToken(state2));
        // Quoted delimiter -> entire line is one plain heredoc-body span, no variable/substitution spans.
        Assert.AreEqual(1, bodySpans.Count);
        Assert.AreEqual(0, bodySpans[0].Start);
        Assert.AreEqual(bodyLine.Length, bodySpans[0].Length);

        var (_, state3) = Highlight(highlighter, "EOF", state2);
        Assert.AreEqual(0, state3.Token);
    }

    [TestMethod]
    public void UnquotedHeredocStillHighlightsExpansionsInsideBody()
    {
        var highlighter = new ShellHighlighter();
        var (_, state1) = Highlight(highlighter, "cat <<EOF");
        const string bodyLine = "value is $NAME and $(whoami)";
        var (bodySpans, _) = Highlight(highlighter, bodyLine, state1);

        Assert.IsTrue(bodySpans.Any(s => bodyLine.Substring(s.Start, s.Length) == "$NAME"));
        Assert.IsTrue(bodySpans.Any(s => bodyLine.Substring(s.Start, s.Length) == "$(whoami)"));
    }

    [TestMethod]
    public void EmptyLineProducesNoSpansAndDoesNotThrow()
    {
        var highlighter = new ShellHighlighter();
        var (spans, next) = Highlight(highlighter, "");
        Assert.AreEqual(0, spans.Count);
        Assert.AreEqual(0, next.Token);
    }

    [TestMethod]
    public void MalformedAndTruncatedInputNeverThrows()
    {
        var highlighter = new ShellHighlighter();
        string[] malformed =
        [
            "echo \"unterminated double quote",
            "echo 'unterminated single quote",
            "echo $(unterminated command sub",
            "echo ${unterminated brace",
            "echo `unterminated backtick",
            "echo \"trailing backslash\\",
            "<<",
            "<<-",
            "<<EOF",
            "$",
            "$$$$$$",
            "((()))]]]}}}{{{",
        ];
        foreach (var line in malformed)
        {
            var (spans, next) = Highlight(highlighter, line);
            foreach (var span in spans)
            {
                Assert.IsTrue(span.Start >= 0);
                Assert.IsTrue(span.Start + span.Length <= line.Length);
            }
            _ = next; // must not throw computing a continuation state either
        }

        // An unterminated heredoc that never sees its terminator by EOF must not throw and must
        // simply keep reporting "still inside the heredoc" forever.
        var (_, s1) = Highlight(highlighter, "cat <<EOF");
        var (_, s2) = Highlight(highlighter, "line one", s1);
        var (_, s3) = Highlight(highlighter, "line two, still no terminator", s2);
        Assert.IsTrue(InHeredocToken(s3));
    }

    private static bool InHeredocToken(SyntaxState state) => state.Token == 1;

    private sealed class TestSpanWriter(List<HighlightSpan> target) : IBufferWriter<HighlightSpan>
    {
        private HighlightSpan[] _scratch = new HighlightSpan[1];
        public void Advance(int count) { for (var i = 0; i < count; i++) target.Add(_scratch[i]); }
        public Memory<HighlightSpan> GetMemory(int sizeHint = 0) => _scratch;
        public Span<HighlightSpan> GetSpan(int sizeHint = 0) => _scratch;
    }
}
