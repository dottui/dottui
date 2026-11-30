// SPDX-License-Identifier: MIT

using System.Buffers;
using DotTui.Documents;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:editor-highlighting")]
public sealed class TextEditorHighlightingTests
{
    private sealed class CountingHighlighter(ISyntaxHighlighter inner) : ISyntaxHighlighter
    {
        public int Calls { get; set; }
        public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output) { Calls++; return inner.HighlightLine(line, previous, output); }
    }

    private static async Task SettleAsync(TestApplication app)
    {
        await app.PumpUntilIdleAsync();
        app.Advance(TimeSpan.FromMilliseconds(100));
        await app.PumpUntilIdleAsync();
    }

    private static async Task RedrawAsync(TestApplication app)
    {
        app.Application.Invalidate();
        await SettleAsync(app);
    }

    private static async Task<(TestApplication App, TextEditor Editor)> StartAsync(string text, ISyntaxHighlighter highlighter, int height = 6)
    {
        var editor = new TextEditor(new EditorState(new TextDocument(text))) { Highlighter = highlighter };
        var app = new TestApplication(editor, new Size(40, height));
        await SettleAsync(app);
        return (app, editor);
    }

    private static Style StyleAt(TestApplication app, int x, int y) => app.CaptureFrame()[x, y].Style;

    [TestMethod]
    public async Task KeywordsAreColouredAndPlainTextIsNot()
    {
        var (app, _) = await StartAsync("int x = 1;\n// note", new CSharpHighlighter());
        await using var _ = app;
        var keyword = StyleAt(app, 0, 0);
        var plain = StyleAt(app, 4, 0);
        Assert.AreNotEqual(plain.Foreground, keyword.Foreground, "'int' is a keyword, 'x' is an identifier");
        Assert.AreNotEqual(plain.Foreground, StyleAt(app, 0, 1).Foreground, "the comment is coloured");
    }

    [TestMethod]
    public async Task OpeningABlockCommentRecolourssTheFollowingLinesAndClosingRestoresThem()
    {
        var (app, editor) = await StartAsync("int a;\nint b;\nint c;", new CSharpHighlighter(), height: 5);
        await using var _ = app;
        var keyword = StyleAt(app, 0, 2);

        editor.State.Apply(new InsertText("/*"));
        await RedrawAsync(app);
        var comment = StyleAt(app, 0, 2);
        Assert.AreNotEqual(keyword.Foreground, comment.Foreground, "line 3 is now inside the comment");
        Assert.AreEqual(StyleAt(app, 0, 0).Foreground, comment.Foreground);

        editor.State.Apply(new Delete(DeleteDirection.Backward));
        editor.State.Apply(new Delete(DeleteDirection.Backward));
        await RedrawAsync(app);
        Assert.AreEqual(keyword.Foreground, StyleAt(app, 0, 2).Foreground, "removing the opener restores the keyword colour on later lines");
    }

    [TestMethod]
    public async Task AnEditThatChangesNoLaterStateReLexesOnlyTheEditedLineAndTheVisibleOnes()
    {
        var lines = Enumerable.Range(0, 2000).Select(i => $"int v{i} = {i};");
        var counting = new CountingHighlighter(new CSharpHighlighter());
        var (app, editor) = await StartAsync(string.Join('\n', lines), counting, height: 10);
        await using var _ = app;
        counting.Calls = 0;

        editor.State.Apply(new InsertText("x"));
        await RedrawAsync(app);
        Assert.IsTrue(counting.Calls < 40, $"re-lexing after a one-character edit took {counting.Calls} HighlightLine calls");
    }

    [TestMethod]
    public async Task StartStatesComeFromTheLinesAboveTheViewport()
    {
        var text = "/* open\n" + string.Join('\n', Enumerable.Range(0, 30).Select(i => $"int x{i};"));
        var (app, editor) = await StartAsync(text, new CSharpHighlighter(), height: 4);
        await using var _ = app;
        var commentColour = StyleAt(app, 0, 0).Foreground;

        for (var i = 0; i < 20; i++) editor.State.Apply(new Move(MoveDirection.Down));
        await RedrawAsync(app);
        Assert.AreEqual(commentColour, StyleAt(app, 0, 0).Foreground, "a viewport far below an unterminated comment is still comment-coloured");
    }

    [TestMethod]
    public async Task SelectionAndCaretStylesWinOverHighlighting()
    {
        var (app, editor) = await StartAsync("int x;", new CSharpHighlighter());
        await using var _ = app;
        app.Application.SetFocus(editor);
        editor.State.Apply(new SelectAll());
        await RedrawAsync(app);
        Assert.IsTrue(StyleAt(app, 1, 0).Decorations.HasFlag(TextDecorations.Reverse), "selected text is drawn with the selection style over the highlight colour");
    }
}
