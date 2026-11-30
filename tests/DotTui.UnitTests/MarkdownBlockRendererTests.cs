// SPDX-License-Identifier: MIT

using DotTui.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Styling;

namespace DotTui.UnitTests;

/// <summary>pi's <c>markdown.test.ts</c> (everything but the tables, which <c>MarkdownTableLayoutTests</c> carries, and the LaTeX maths, which dotpi keeps)
/// run through <see cref="MarkdownLayout.Pi"/>, plus the default layout. pi asserts on ANSI strings; here the same facts are asserted on the runs' styles.</summary>
[TestClass]
[TestCategory("acceptance:markdown-render")]
public sealed class MarkdownBlockRendererTests
{
    private static readonly MarkdownStyles s_styles = MarkdownStyles.FromTheme(Theme.Dark);
    private static readonly MarkdownRendererOptions s_strict = new() { Parse = new MarkdownParseOptions { StrictStrikethrough = true } };

    internal static MarkdownBlockRenderer Pi(MarkdownLayout? layout = null, MarkdownRendererOptions? options = null, Style? baseStyle = null)
        => new(s_styles, layout ?? MarkdownLayout.Pi, null, options ?? s_strict) { BaseStyle = baseStyle ?? Style.Default };

    internal static string[] Plain(IReadOnlyList<StyledText> lines) => [.. lines.Select(l => l.ToString().TrimEnd())];

    private static string[] PiLines(string markdown, int width = 80, MarkdownLayout? layout = null) => Plain(Pi(layout).Render(markdown, width));

    private static string[] DefaultLines(string markdown, int width = 80) => Plain(new MarkdownBlockRenderer(s_styles).Render(markdown, width));

    private static IEnumerable<TextRun> Runs(IReadOnlyList<StyledText> lines) => lines.SelectMany(l => l);

    private static TextRun RunContaining(IReadOnlyList<StyledText> lines, string text) => Runs(lines).First(r => r.Text.Contains(text, StringComparison.Ordinal));

    // ---- Transforms --------------------------------------------------------------------------------

    private sealed class RecordingTransformer : IMarkdownTransformer
    {
        public List<(string Source, int AvailableWidth, bool IsStreaming, object? Tag)> Calls { get; } = [];

        public string Transform(string markdown, MarkdownTransformContext context)
        {
            Calls.Add((markdown, context.AvailableWidth, context.IsStreaming, context.Tag));
            return $"{markdown} {context.AvailableWidth}";
        }
    }

    [TestMethod]
    public void CachesTransformedMarkdownBySourceAndAvailableWidth()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Transforms > caches transformed Markdown by source and available width
        // differs from pi: the renderer is immutable, so there is no setText or invalidate; a new source is a new cache key and a theme change is a new renderer.
        var transformer = new RecordingTransformer();
        var renderer = new MarkdownBlockRenderer(s_styles, MarkdownLayout.Pi, null, new MarkdownRendererOptions { Transformers = [transformer] }) { Tag = "message-7" };

        CollectionAssert.AreEqual(new[] { "source 76" }, Plain(renderer.Render("source", 76)));
        renderer.Render("source", 76);
        CollectionAssert.AreEqual(new[] { "source 56" }, Plain(renderer.Render("source", 56)));
        CollectionAssert.AreEqual(new[] { "updated 56" }, Plain(renderer.Render("updated", 56)));
        renderer.Render("updated", 56);

        CollectionAssert.AreEqual(
            new[] { ("source", 76, false, (object?)"message-7"), ("source", 56, false, "message-7"), ("updated", 56, false, "message-7") },
            transformer.Calls.ToArray());
    }

    [TestMethod]
    public void TransformersRunInOrderAndSeeTheStreamingFlag()
    {
        var first = new RecordingTransformer();
        var second = new RecordingTransformer();
        var renderer = new MarkdownBlockRenderer(s_styles, null, null, new MarkdownRendererOptions { Transformers = [first, second] });

        var lines = Plain(renderer.Render("x", 10, isStreaming: true));

        CollectionAssert.AreEqual(new[] { "x 10 10" }, lines);
        Assert.IsTrue(first.Calls.Single().IsStreaming);
        Assert.AreEqual("x 10", second.Calls.Single().Source);
    }

    [TestMethod]
    public void ATransformerExceptionPropagates()
    {
        var renderer = new MarkdownBlockRenderer(s_styles, null, null, new MarkdownRendererOptions { Transformers = [new ThrowingTransformer()] });

        Assert.Throws<InvalidOperationException>(() => renderer.Render("x", 10));
    }

    private sealed class ThrowingTransformer : IMarkdownTransformer
    {
        public string Transform(string markdown, MarkdownTransformContext context) => throw new InvalidOperationException("boom");
    }

    [TestMethod]
    public void TheCacheKeepsSixtyFourEntries()
    {
        var transformer = new RecordingTransformer();
        var renderer = new MarkdownBlockRenderer(s_styles, null, null, new MarkdownRendererOptions { Transformers = [transformer] });

        for (var i = 0; i < 64; i++) renderer.Render($"m{i}", 20);
        renderer.Render("m0", 20);
        Assert.HasCount(64, transformer.Calls, "the 64 most recent entries are all still cached");
        renderer.Render("m64", 20);
        renderer.Render("m1", 20);
        Assert.HasCount(66, transformer.Calls, "the least recently used entry (m1; m0 was just touched) was dropped");
        renderer.Render("m0", 20);
        Assert.HasCount(66, transformer.Calls);
    }

    [TestMethod]
    public void RenderingTheSameSourceTwiceReturnsTheCachedLines()
    {
        var renderer = Pi();

        Assert.AreSame(renderer.Render("# hi", 40), renderer.Render("# hi", 40));
        Assert.AreNotSame(renderer.Render("# hi", 40), renderer.Render("# hi", 41));
    }

    [TestMethod]
    public void BlankOrEmptyInputRendersNoLines()
    {
        Assert.IsEmpty(Pi().Render("", 40));
        Assert.IsEmpty(Pi().Render("  \n\n ", 40));
    }

    // ---- Lists -------------------------------------------------------------------------------------

    [TestMethod]
    public void ShouldRenderSimpleNestedList()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render simple nested list
        CollectionAssert.AreEqual(
            new[] { "- Item 1", "    - Nested 1.1", "    - Nested 1.2", "- Item 2" },
            PiLines("- Item 1\n  - Nested 1.1\n  - Nested 1.2\n- Item 2"));
    }

    [TestMethod]
    public void ShouldRenderDeeplyNestedList()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render deeply nested list
        CollectionAssert.AreEqual(
            new[] { "- Level 1", "    - Level 2", "        - Level 3", "            - Level 4" },
            PiLines("- Level 1\n  - Level 2\n    - Level 3\n      - Level 4"));
    }

    [TestMethod]
    public void ShouldRenderOrderedNestedList()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render ordered nested list
        CollectionAssert.AreEqual(
            new[] { "1. First", "    1. Nested first", "    2. Nested second", "2. Second" },
            PiLines("1. First\n   1. Nested first\n   2. Nested second\n2. Second"));
    }

    [TestMethod]
    public void ShouldNormalizeOrderedListMarkersByDefault()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should normalize ordered list markers by default
        CollectionAssert.AreEqual(new[] { "1. alpha", "2. beta", "3. gamma" }, PiLines("1. alpha\n1. beta\n1. gamma"));
    }

    [TestMethod]
    public void ShouldPreserveSourceListMarkersWhenConfigured()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should preserve source list markers when configured
        // differs from pi: the syntax tree keeps a list's first number only, so "4. forth, 3. third" renders 4 then 5 and "10) ten, 7) seven" renders 10 then 11.
        // The delimiter, the bullet character and the blank lines between lists are kept.
        var layout = MarkdownLayout.Pi with { PreserveOrderedListMarkers = true, Bullets = null };

        CollectionAssert.AreEqual(
            new[] { "4. forth", "5. third", "", "10) ten", "11) seven", "", "+ plus", "* star", "- minus", "+" },
            PiLines("  4. forth\n  3. third\n\n10) ten\n7) seven\n\n+ plus\n* star\n- minus\n+", 80, layout));
    }

    [TestMethod]
    public void ShouldRenderMixedOrderedAndUnorderedNestedLists()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render mixed ordered and unordered nested lists
        CollectionAssert.AreEqual(
            new[] { "1. Ordered item", "    - Unordered nested", "    - Another nested", "2. Second ordered", "    - More nested" },
            PiLines("1. Ordered item\n   - Unordered nested\n   - Another nested\n2. Second ordered\n   - More nested"));
    }

    [TestMethod]
    public void ShouldRenderBlankLinesBetweenLooseListItems()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render blank lines between loose list items
        var markdown = "1. Lorem ipsum dolor sit amet.\n\n   Ut enim ad minim veniam.\n\n2. Duis aute irure dolor.\n\n   Excepteur sint occaecat cupidatat.\n\n3. Beep boop";

        CollectionAssert.AreEqual(
            new[]
            {
                "1. Lorem ipsum dolor sit amet.", "", "   Ut enim ad minim veniam.", "",
                "2. Duis aute irure dolor.", "", "   Excepteur sint occaecat cupidatat.", "",
                "3. Beep boop",
            },
            PiLines(markdown));
    }

    [TestMethod]
    public void ShouldRenderTaskListMarkers()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render task list markers
        CollectionAssert.AreEqual(new[] { "- [ ] beep", "- [x] boop" }, PiLines("- [ ] beep\n- [x] boop"));
    }

    [TestMethod]
    public void ShouldMaintainNumberingWhenCodeBlocksAreNotIndented()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should maintain numbering when code blocks are not indented (LLM output)
        var markdown = "1. First item\n\n```typescript\n// code block\n```\n\n2. Second item\n\n```typescript\n// another code block\n```\n\n3. Third item";

        var numbered = PiLines(markdown).Where(l => l.Length > 0 && char.IsAsciiDigit(l[0])).ToArray();

        CollectionAssert.AreEqual(new[] { "1. First item", "2. Second item", "3. Third item" }, numbered);
    }

    [TestMethod]
    public void ShouldIndentWrappedUnorderedListLines()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should indent wrapped unordered list lines
        CollectionAssert.AreEqual(new[] { "- alpha beta gamma", "  delta epsilon" }, PiLines("- alpha beta gamma delta epsilon", 20));
    }

    [TestMethod]
    public void ShouldIndentWrappedOrderedListLines()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should indent wrapped ordered list lines
        CollectionAssert.AreEqual(new[] { "1. alpha beta gamma", "   delta epsilon" }, PiLines("1. alpha beta gamma delta epsilon", 20));
    }

    [TestMethod]
    public void ShouldIndentWrappedOrderedListLinesWithMultiDigitMarkers()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should indent wrapped ordered list lines with multi-digit markers
        CollectionAssert.AreEqual(new[] { "10. alpha beta gamma", "    delta epsilon" }, PiLines("10. alpha beta gamma delta epsilon", 21));
    }

    [TestMethod]
    public void ShouldIndentWrappedNestedListLines()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should indent wrapped nested list lines
        CollectionAssert.AreEqual(
            new[] { "- parent", "    - alpha beta gamma", "      delta epsilon" },
            PiLines("- parent\n  - alpha beta gamma delta epsilon", 24));
    }

    [TestMethod]
    public void ShouldIndentWrappedNestedListLinesUnderOrderedParents()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should indent wrapped nested list lines under ordered parents
        CollectionAssert.AreEqual(
            new[] { "1. parent", "    - alpha beta gamma", "      delta epsilon" },
            PiLines("1. parent\n   - alpha beta gamma delta epsilon", 24));
    }

    [TestMethod]
    public void ShouldRenderAndWrapBlockquotesInsideListItems()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render and wrap blockquotes inside list items
        CollectionAssert.AreEqual(
            new[] { "- │ alpha beta gamma", "  │ delta epsilon zeta" },
            PiLines("- > alpha beta gamma delta epsilon zeta", 24));
    }

    [TestMethod]
    public void ShouldRenderAndWrapCodeBlocksInsideListItems()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Lists > should render and wrap code blocks inside list items
        CollectionAssert.AreEqual(
            new[] { "- ```ts", "    alpha beta gamma", "  delta epsilon zeta", "  ```" },
            PiLines("- ```ts\n  alpha beta gamma delta epsilon zeta\n  ```", 24));
    }

    // ---- Backslash escapes -------------------------------------------------------------------------

    [TestMethod]
    public void ShouldNormalizeEscapedPunctuationByDefault()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Backslash escapes > should normalize escaped punctuation by default
        CollectionAssert.AreEqual(new[] { "\"\"" }, PiLines("\"\\\""));
    }

    [TestMethod]
    public void ShouldPreserveSourceBackslashEscapesWhenConfigured()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Backslash escapes > should preserve source backslash escapes when configured
        CollectionAssert.AreEqual(new[] { "\"\\\"" }, PiLines("\"\\\"", 80, MarkdownLayout.Pi with { PreserveBackslashEscapes = true }));
        CollectionAssert.AreEqual(new[] { "a \\* b \\\\ c" }, PiLines("a \\* b \\\\ c", 80, MarkdownLayout.Pi with { PreserveBackslashEscapes = true }));
    }

    // ---- Pre-styled text ---------------------------------------------------------------------------

    private static readonly Style s_gray = new(Color.Indexed(8), Color.Default, TextDecorations.Italic);

    [TestMethod]
    public void ShouldPreserveGrayItalicStylingAfterInlineCode()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Pre-styled text (thinking traces) > should preserve gray italic styling after inline code
        var lines = Pi(baseStyle: s_gray).Render("This is thinking with `inline code` and more text after", 80);

        var after = RunContaining(lines, "and more text after");
        Assert.AreEqual(Color.Indexed(8), after.Style.Foreground);
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Italic));
        var code = RunContaining(lines, "inline code");
        Assert.AreEqual(s_styles.Code.Background, code.Style.Background, "inline code takes the theme's code style");
        Assert.IsTrue(code.Style.Decorations.HasFlag(TextDecorations.Italic), "and keeps the surrounding italic");
    }

    [TestMethod]
    public void ShouldPreserveGrayItalicStylingAfterBoldText()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Pre-styled text (thinking traces) > should preserve gray italic styling after bold text
        var lines = Pi(baseStyle: s_gray).Render("This is thinking with **bold text** and more after", 80);

        var bold = RunContaining(lines, "bold text");
        Assert.IsTrue(bold.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(Color.Indexed(8), bold.Style.Foreground);
        var after = RunContaining(lines, "and more after");
        Assert.IsFalse(after.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(s_gray, after.Style with { Link = null });
    }

    // ---- Spacing -----------------------------------------------------------------------------------

    [TestMethod]
    public void ShouldHaveOnlyOneBlankLineBetweenCodeBlockAndFollowingParagraph()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after code blocks > should have only one blank line between code block and following paragraph
        var lines = PiLines("hello world\n\n```js\nconst hello = \"world\";\n```\n\nagain, hello world");

        var closing = Array.IndexOf(lines, "```", 1);
        Assert.AreEqual(1, Array.FindIndex(lines, closing + 1, l => l.Length > 0) - closing - 1);
    }

    [TestMethod]
    public void ShouldNormalizeParagraphAndCodeBlockSpacingToOneBlankLine()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after code blocks > should normalize paragraph and code block spacing to one blank line
        var expected = new[] { "hello this is text", "", "```", "  code block", "```", "", "more text" };

        CollectionAssert.AreEqual(expected, PiLines("hello this is text\n```\ncode block\n```\nmore text"));
        CollectionAssert.AreEqual(expected, PiLines("hello this is text\n\n```\ncode block\n```\n\nmore text"));
    }

    [TestMethod]
    [DataRow("```js\nconst hello = 'world';\n```")]
    [DataRow("hello world\n\n```js\nconst hello = 'world';\n```")]
    [DataRow("---")]
    [DataRow("# Hello")]
    [DataRow("> This is a quote")]
    public void ShouldNotAddATrailingBlankLineAfterTheLastBlock(string markdown)
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after code blocks > should not add a trailing blank line when code block is the last rendered block
        // pi: ... > Spacing after dividers > should not add a trailing blank line when divider is the last rendered block
        // pi: ... > Spacing after headings > should not add a trailing blank line when heading is the last rendered block
        // pi: ... > Spacing after blockquotes > should not add a trailing blank line when blockquote is the last rendered block
        Assert.AreNotEqual(string.Empty, PiLines(markdown)[^1]);
    }

    [TestMethod]
    public void ShouldHaveOnlyOneBlankLineBetweenDividerAndFollowingParagraph()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after dividers > should have only one blank line between divider and following paragraph
        CollectionAssert.AreEqual(
            new[] { "hello world", "", new string('─', 80), "", "again, hello world" },
            PiLines("hello world\n\n---\n\nagain, hello world", 100));
    }

    [TestMethod]
    public void ShouldHaveOnlyOneBlankLineBetweenHeadingAndFollowingParagraph()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after headings > should have only one blank line between heading and following paragraph
        CollectionAssert.AreEqual(new[] { "Hello", "", "This is a paragraph" }, PiLines("# Hello\n\nThis is a paragraph"));
    }

    [TestMethod]
    public void ShouldHaveOnlyOneBlankLineBetweenBlockquoteAndFollowingParagraph()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Spacing after blockquotes > should have only one blank line between blockquote and following paragraph
        CollectionAssert.AreEqual(
            new[] { "hello world", "", "│ This is a quote", "", "again, hello world" },
            PiLines("hello world\n\n> This is a quote\n\nagain, hello world"));
    }

    [TestMethod]
    public void AParagraphDirectlyBeforeAListGetsNoBlankLineUnlessTheSourceHasOne()
    {
        CollectionAssert.AreEqual(new[] { "Steps:", "- one" }, PiLines("Steps:\n- one"));
        CollectionAssert.AreEqual(new[] { "Steps:", "", "- one" }, PiLines("Steps:\n\n- one"));
        CollectionAssert.AreEqual(new[] { "- one", "", "After" }, PiLines("- one\n\nAfter"));
    }

    // ---- Block quotes ------------------------------------------------------------------------------

    private static readonly Style s_magenta = new(Color.Indexed(5), Color.Default);

    [TestMethod]
    public void ShouldApplyConsistentStylingToAllLinesInLazyContinuationBlockquote()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should apply consistent styling to all lines in lazy continuation blockquote
        var lines = Pi(baseStyle: s_magenta).Render(">Foo\nbar", 80);

        CollectionAssert.AreEqual(new[] { "│ Foo", "│ bar" }, Plain(lines));
        foreach (var word in new[] { "Foo", "bar" })
        {
            var run = RunContaining(lines, word);
            Assert.IsTrue(run.Style.Decorations.HasFlag(TextDecorations.Italic), word + " is italic");
            Assert.AreNotEqual(Color.Indexed(5), run.Style.Foreground, word + " does not take the message colour");
        }
    }

    [TestMethod]
    public void ShouldApplyConsistentStylingToExplicitMultilineBlockquote()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should apply consistent styling to explicit multiline blockquote
        var lines = Pi(baseStyle: s_magenta).Render(">Foo\n>bar", 80);

        CollectionAssert.AreEqual(new[] { "│ Foo", "│ bar" }, Plain(lines));
        Assert.IsTrue(RunContaining(lines, "bar").Style.Decorations.HasFlag(TextDecorations.Italic));
    }

    [TestMethod]
    public void ShouldRenderListContentInsideBlockquotes()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should render list content inside blockquotes
        var lines = PiLines("> 1. bla bla\n> - nested bullet");

        Assert.IsTrue(lines.All(l => l.StartsWith('│')));
        Assert.Contains("│ 1. bla bla", lines);
        Assert.Contains("│ - nested bullet", lines);
    }

    [TestMethod]
    public void ShouldWrapLongBlockquoteLinesAndAddBorderToEachWrappedLine()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should wrap long blockquote lines and add border to each wrapped line
        var lines = PiLines("> This is a very long blockquote line that should wrap to multiple lines when rendered", 30);

        Assert.IsGreaterThan(1, lines.Length);
        Assert.IsTrue(lines.All(l => l.StartsWith("│ ", StringComparison.Ordinal) && l.Length <= 30));
        var text = string.Join(" ", lines.Select(l => l[2..]));
        Assert.AreEqual("This is a very long blockquote line that should wrap to multiple lines when rendered", text);
    }

    [TestMethod]
    public void ShouldProperlyIndentWrappedBlockquoteLinesWithStyling()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should properly indent wrapped blockquote lines with styling
        var lines = Pi(baseStyle: new Style(Color.Indexed(3), Color.Default, TextDecorations.Italic)).Render("> This is styled text that is long enough to wrap", 25);

        Assert.IsTrue(Plain(lines).All(l => l.StartsWith("│ ", StringComparison.Ordinal)));
        Assert.IsTrue(Runs(lines).All(r => r.Style.Foreground != Color.Indexed(3)), "the message colour is not applied inside a quote");
        Assert.IsTrue(Runs(lines).Any(r => r.Style.Decorations.HasFlag(TextDecorations.Italic)));
    }

    [TestMethod]
    public void ShouldRenderInlineFormattingInsideBlockquotesAndKeepQuoteStyling()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Blockquotes with multiline content > should render inline formatting inside blockquotes and reapply quote styling after
        var lines = Pi().Render("> Quote with **bold** and `code` after", 80);

        CollectionAssert.AreEqual(new[] { "│ Quote with bold and code after" }, Plain(lines));
        Assert.IsTrue(RunContaining(lines, "bold").Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(s_styles.Code.Background, RunContaining(lines, "code").Style.Background);
        var after = RunContaining(lines, " after");
        Assert.IsFalse(after.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Italic), "the quote's italic comes back after the inline styles");
    }

    [TestMethod]
    public void AQuoteWithNoRoomBeyondItsBarRendersNothing()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), PiLines("> > > text", 2));
    }

    // ---- Headings ----------------------------------------------------------------------------------

    [TestMethod]
    public void ShouldPreserveHeadingStylingAfterInlineCode()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Heading with inline code > should preserve heading styling after inline code
        var lines = Pi().Render("### Why `sourceInfo` should not be optional", 80);

        CollectionAssert.AreEqual(new[] { "### Why sourceInfo should not be optional" }, Plain(lines));
        var after = RunContaining(lines, "should not be optional");
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(s_styles.Heading.Foreground, after.Style.Foreground);
        Assert.AreEqual(s_styles.Code.Background, RunContaining(lines, "sourceInfo").Style.Background);
    }

    [TestMethod]
    public void ShouldPreserveHeadingStylingAfterInlineCodeForH1()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Heading with inline code > should preserve heading styling after inline code for h1
        var lines = Pi().Render("# Title with `code` inside", 80);

        CollectionAssert.AreEqual(new[] { "Title with code inside" }, Plain(lines));
        var after = RunContaining(lines, "inside");
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Underline));
        Assert.AreEqual(s_styles.Heading.Foreground, after.Style.Foreground);
    }

    [TestMethod]
    public void ShouldNotLeakH1UnderlineIntoPaddingWhenInlineCodeIsTheLastToken()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Heading with inline code > should not leak h1 underline into padding when inline code is the last token
        // differs from pi: lines carry no padding; the last run is the code span and nothing styled follows it.
        var line = Pi().Render("# Important distinction from `open()`", 80).Single();

        Assert.AreEqual("open()", line[^1].Text);
        Assert.AreEqual("Important distinction from open()", line.ToString());
    }

    [TestMethod]
    public void ShouldPreserveHeadingStylingAfterBoldText()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Heading with inline code > should preserve heading styling after bold text
        var lines = Pi().Render("## Heading with **bold** and more", 80);

        var after = RunContaining(lines, "and more");
        Assert.IsTrue(after.Style.Decorations.HasFlag(TextDecorations.Bold));
        Assert.AreEqual(s_styles.Heading.Foreground, after.Style.Foreground);
    }

    // ---- Strikethrough -----------------------------------------------------------------------------

    [TestMethod]
    public void ShouldRenderTildePairsAsStrikethrough()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Strikethrough syntax > should render ~~text~~ as strikethrough
        var lines = Pi().Render("Use ~~strikethrough~~ here", 80);

        CollectionAssert.AreEqual(new[] { "Use strikethrough here" }, Plain(lines));
        Assert.IsTrue(RunContaining(lines, "strikethrough").Style.Decorations.HasFlag(TextDecorations.Strike));
    }

    [TestMethod]
    public void ShouldKeepSingleTildesAsPlainText()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Strikethrough syntax > should keep ~text~ as plain text
        var lines = Pi().Render("Use ~strikethrough~ literally", 80);

        CollectionAssert.AreEqual(new[] { "Use ~strikethrough~ literally" }, Plain(lines));
        Assert.IsFalse(Runs(lines).Any(r => r.Style.Decorations.HasFlag(TextDecorations.Strike)));
    }

    // ---- Links -------------------------------------------------------------------------------------

    private static MarkdownBlockRenderer Linking(LinkDisplay display) => Pi(MarkdownLayout.Pi with { Links = display });

    [TestMethod]
    public void ShouldNotDuplicateUrlForAutolinkedEmails()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should not duplicate URL for autolinked emails
        var lines = Plain(Linking(LinkDisplay.UrlAfterText).Render("Contact user@example.com for help", 80));

        CollectionAssert.AreEqual(new[] { "Contact user@example.com for help" }, lines);
    }

    [TestMethod]
    public void ShouldNotDuplicateUrlForAngleBracketEmailAutolinks()
    {
        CollectionAssert.AreEqual(new[] { "Contact user@example.com for help" }, Plain(Linking(LinkDisplay.UrlAfterText).Render("Contact <user@example.com> for help", 80)));
    }

    [TestMethod]
    public void ShouldNotDuplicateUrlForBareUrls()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should not duplicate URL for bare URLs
        CollectionAssert.AreEqual(new[] { "Visit https://example.com for more" }, Plain(Linking(LinkDisplay.UrlAfterText).Render("Visit https://example.com for more", 80)));
    }

    [TestMethod]
    public void ShouldShowUrlInParenthesesWhenHyperlinksAreNotUsed()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should show URL in parentheses when hyperlinks are not supported
        var lines = Linking(LinkDisplay.UrlAfterText).Render("[click here](https://example.com)", 80);

        CollectionAssert.AreEqual(new[] { "click here (https://example.com)" }, Plain(lines));
        Assert.IsNull(RunContaining(lines, "click here").Style.Link, "no hyperlink is attached");
        Assert.IsTrue(RunContaining(lines, "click here").Style.Decorations.HasFlag(TextDecorations.Underline));
        Assert.AreEqual(" (https://example.com)", lines.Single()[^1].Text);
    }

    [TestMethod]
    public void ShouldShowMailtoUrlInParenthesesWhenHyperlinksAreNotUsed()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should show mailto URL in parentheses when hyperlinks are not supported
        CollectionAssert.AreEqual(new[] { "Email me (mailto:test@example.com)" }, Plain(Linking(LinkDisplay.UrlAfterText).Render("[Email me](mailto:test@example.com)", 80)));
    }

    [TestMethod]
    public void ShouldEmitOsc8HyperlinkWhenTheLayoutUsesHyperlinks()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should emit OSC 8 hyperlink sequence when terminal supports hyperlinks
        var lines = Linking(LinkDisplay.Osc8).Render("[click here](https://example.com)", 80);

        CollectionAssert.AreEqual(new[] { "click here" }, Plain(lines));
        Assert.AreEqual("https://example.com", lines.Single().Single().Style.Link);
    }

    [TestMethod]
    public void ShouldUseOsc8ForMailtoLinks()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should use OSC 8 for mailto links when terminal supports hyperlinks
        Assert.AreEqual("mailto:test@example.com", Linking(LinkDisplay.Osc8).Render("[Email me](mailto:test@example.com)", 80).Single().Single().Style.Link);
    }

    [TestMethod]
    public void ShouldUseOsc8ForBareUrls()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Links > should use OSC 8 for bare URLs when terminal supports hyperlinks
        var lines = Linking(LinkDisplay.Osc8).Render("Visit https://example.com for more", 80);

        CollectionAssert.AreEqual(new[] { "Visit https://example.com for more" }, Plain(lines));
        Assert.AreEqual("https://example.com", RunContaining(lines, "https://example.com").Style.Link);
    }

    [TestMethod]
    public void AnEmailAutolinkLinksToItsMailtoAddress()
    {
        Assert.AreEqual("mailto:user@example.com", RunContaining(Linking(LinkDisplay.Osc8).Render("Contact <user@example.com>", 80), "user@example.com").Style.Link);
    }

    // ---- HTML-like tags ----------------------------------------------------------------------------

    [TestMethod]
    public void ShouldRenderContentWithHtmlLikeTagsAsText()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > HTML-like tags in text > should render content with HTML-like tags as text
        CollectionAssert.AreEqual(
            new[] { "This is text with <thinking>hidden content</thinking> that should be visible" },
            PiLines("This is text with <thinking>hidden content</thinking> that should be visible"));
    }

    [TestMethod]
    public void ShouldRenderHtmlTagsInCodeBlocksCorrectly()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > HTML-like tags in text > should render HTML tags in code blocks correctly
        CollectionAssert.AreEqual(new[] { "```html", "  <div>Some HTML</div>", "```" }, PiLines("```html\n<div>Some HTML</div>\n```"));
    }

    // ---- Streaming code fences ---------------------------------------------------------------------

    [TestMethod]
    [DataRow("```ts\nconst x = 1;\n``", new[] { "```ts", "  const x = 1;", "```" })]
    [DataRow("```md\nnot a closing fence:\n``\n```", new[] { "```md", "  not a closing fence:", "  ``", "```" })]
    [DataRow("```ts\n``", new[] { "```ts", "", "```" })]
    [DataRow("````\n```", new[] { "```", "", "```" })]
    [DataRow("~~~~~\n~~~~", new[] { "```", "", "```" })]
    [DataRow("```md\nnot a closing fence:\n``\n```\n\nafter", new[] { "```md", "  not a closing fence:", "  ``", "```", "", "after" })]
    public void StabilizesPartialClosingFenceRendering(string input, string[] expected)
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Streaming code fences > stabilizes partial closing fence rendering
        CollectionAssert.AreEqual(expected, PiLines(input));
    }

    [TestMethod]
    public void APartialClosingFenceRendersTheSameNumberOfLinesAsTheCompleteOne()
    {
        // pi: packages/tui/test/markdown.test.ts > Markdown component > Streaming code fences > stabilizes partial closing fence rendering (last assertion)
        Assert.HasCount(PiLines("```ts\nconst x = 1;\n```").Length, PiLines("```ts\nconst x = 1;\n``"));
    }

    [TestMethod]
    public void APartialClosingFenceInsideAListItemAndAQuoteIsStabilisedToo()
    {
        CollectionAssert.AreEqual(new[] { "- ```ts", "    const x = 1;", "  ```" }, PiLines("- ```ts\n  const x = 1;\n  ``"));
        CollectionAssert.AreEqual(new[] { "│ ```ts", "│   const x = 1;", "│ ```" }, PiLines("> ```ts\n> const x = 1;\n> ``"));
    }

    // ---- Default layout ----------------------------------------------------------------------------

    [TestMethod]
    public void TheDefaultLayoutPrefixesEveryHeadingLevelAndLeavesNoBlankLinesBetweenBlocks()
    {
        CollectionAssert.AreEqual(
            new[] { "# One", "text", "## Two", "- a", "- b", "more" },
            DefaultLines("# One\n\ntext\n\n## Two\n\n- a\n- b\n\nmore"));
    }

    [TestMethod]
    public void TheDefaultLayoutKeepsSourceMarkersAndNestsUnderTheParentText()
    {
        CollectionAssert.AreEqual(
            new[] { "* star", "  * child", "    - grandchild", "7) seven", "8) eight" },
            DefaultLines("* star\n  * child\n    - grandchild\n\n7) seven\n8) eight"));
    }

    [TestMethod]
    public void TheDefaultLayoutIndentsCodeWithoutFencesAndRendersRulesAtFullWidth()
    {
        CollectionAssert.AreEqual(new[] { "  var x = 1;", "  var y = 2;", new string('─', 30), "│ quoted" }, DefaultLines("```csharp\nvar x = 1;\nvar y = 2;\n```\n\n---\n\n> quoted", 30));
    }

    [TestMethod]
    public void TheDefaultLayoutReflowsSoftLineBreaksAndKeepsHardOnes()
    {
        CollectionAssert.AreEqual(new[] { "one two three" }, DefaultLines("one\ntwo\nthree"));
        CollectionAssert.AreEqual(new[] { "one", "two" }, DefaultLines("one\\\ntwo"));
    }

    [TestMethod]
    public void TheDefaultLayoutStylesHeadingsFromTheTheme()
    {
        var lines = new MarkdownBlockRenderer(s_styles).Render("## Title", 40);

        var run = lines.Single().First();
        Assert.AreEqual("## Title", run.Text);
        Assert.AreEqual(s_styles.Heading.Foreground, run.Style.Foreground);
        Assert.IsTrue(run.Style.Decorations.HasFlag(TextDecorations.Bold));
    }

    [TestMethod]
    public void ABaseStyleSitsUnderParagraphsButNotUnderCode()
    {
        var renderer = new MarkdownBlockRenderer(s_styles) { BaseStyle = new Style(Color.Indexed(8), Color.Indexed(17), TextDecorations.Dim) };

        var lines = renderer.Render("plain\n\n    code", 40);

        var plain = lines[0].Single();
        Assert.AreEqual(Color.Indexed(8), plain.Style.Foreground);
        Assert.IsTrue(plain.Style.Decorations.HasFlag(TextDecorations.Dim));
        var code = lines[1].Single();
        Assert.AreEqual(s_styles.CodeBlock.Background, code.Style.Background);
        Assert.IsFalse(code.Style.Decorations.HasFlag(TextDecorations.Dim));
    }

    [TestMethod]
    public void RenderingADocumentWithoutSourceStillSpacesBlocks()
    {
        var document = MarkdownDocument.Parse("- a\n\ntext");

        CollectionAssert.AreEqual(new[] { "- a", "", "text" }, Plain(Pi().Render(document, 40)));
        CollectionAssert.AreEqual(new[] { "- a", "text" }, Plain(new MarkdownBlockRenderer(s_styles).Render(document, 40)));
    }

    [TestMethod]
    public void AnImageShowsItsAltText()
    {
        CollectionAssert.AreEqual(new[] { "see a cat here" }, DefaultLines("see ![a cat](cat.png) here"));
    }

    [TestMethod]
    public void RendererRejectsNulls()
    {
        Assert.Throws<ArgumentNullException>(() => new MarkdownBlockRenderer(null!));
        Assert.Throws<ArgumentNullException>(() => Pi().Render((string)null!, 10));
        Assert.Throws<ArgumentNullException>(() => Pi().Render((MarkdownDocument)null!, 10));
    }
}
