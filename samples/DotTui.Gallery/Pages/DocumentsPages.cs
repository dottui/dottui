// SPDX-License-Identifier: MIT

using System;
using System.Text;
using DotTui;
using DotTui.Documents;
using DotTui.TextMate;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Multiline code editor backed by the real <see cref="TextDocument"/>/<see cref="EditorState"/>
/// piece-tree editing core, rendered with syntax highlighting via <see cref="CodeView"/> +
/// <see cref="CSharpHighlighter"/> and a matching <see cref="LineNumberGutter"/>.</summary>
public sealed class CodeEditorPage : Component
{
    private const string SeedSource =
        "public sealed class OrderProcessor\n" +
        "{\n" +
        "    private readonly List<Order> _pending = new();\n" +
        "\n" +
        "    public void Enqueue(Order order)\n" +
        "    {\n" +
        "        if (order is null) throw new ArgumentNullException(nameof(order));\n" +
        "        _pending.Add(order);\n" +
        "    }\n" +
        "\n" +
        "    public IReadOnlyList<Order> DrainReady()\n" +
        "    {\n" +
        "        var ready = _pending.Where(o => o.IsReady).ToList();\n" +
        "        foreach (var order in ready) _pending.Remove(order);\n" +
        "        return ready;\n" +
        "    }\n" +
        "\n" +
        "    public int PendingCount => _pending.Count;\n" +
        "}";

    protected override Control CreateContent()
    {
        var document = Own(new TextDocument(SeedSource));
        var editor = new CodeEditorControl(document) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        return new Column(new Control[]
        {
            new Card("OrderProcessor.cs", editor) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        });
    }
}

/// <summary>Hosts a <see cref="LineNumberGutter"/> + <see cref="CodeView"/> pair over a live
/// <see cref="EditorState"/>, translating key presses into real <see cref="EditorCommand"/>s.</summary>
internal sealed class CodeEditorControl : Control
{
    public EditorState State { get; }

    public CodeEditorControl(TextDocument document)
    {
        State = new EditorState(document);
        Focusable = true;
    }

    protected override void RenderCore(Frame frame)
    {
        var bounds = Bounds;
        int lineCount;
        string text;
        int[] lineStarts;
        int[] lineLengths;
        using (var snapshot = State.Document.Snapshot())
        {
            lineCount = State.Document.LineCount;
            lineStarts = new int[lineCount];
            lineLengths = new int[lineCount];
            var sb = new StringBuilder();
            var offset = 0;
            for (var i = 0; i < lineCount; i++)
            {
                var line = snapshot.GetLine(i);
                var chars = new char[line.Length];
                line.CopyTo(chars);
                lineStarts[i] = offset;
                lineLengths[i] = line.Length;
                offset += line.Length + (line.HasTerminatingNewline ? 1 : 0);
                if (i > 0) sb.Append('\n');
                sb.Append(chars);
            }
            text = sb.ToString();
        }

        var digitWidth = Math.Max(1, lineCount.ToString().Length);
        var gutterWidth = Math.Min(bounds.Width, digitWidth + 1);
        var gutterRect = new Rect(bounds.X, bounds.Y, gutterWidth, bounds.Height);
        var codeRect = new Rect(bounds.X + gutterWidth, bounds.Y, Math.Max(0, bounds.Width - gutterWidth), bounds.Height);

        frame.Render(new LineNumberGutter { FirstLine = 1, LineCount = lineCount }, gutterRect);
        var theme = Application.Theme;
        frame.Render(new CodeView(text, new CSharpHighlighter(theme)) { Theme = theme }, codeRect);

        var caretOffset = State.Caret.Position.Offset;
        var caretLine = 0;
        for (var i = 0; i < lineCount; i++)
        {
            if (lineStarts[i] <= caretOffset) caretLine = i; else break;
        }
        var caretCol = caretOffset - lineStarts[caretLine];
        var cursorRow = Math.Clamp(caretLine, 0, Math.Max(0, codeRect.Height - 1));
        var cursorCol = Math.Clamp(caretCol, 0, Math.Max(0, codeRect.Width - 1));
        frame.SetCursor(new Point(codeRect.X + cursorCol, codeRect.Y + cursorRow));
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action == KeyAction.Release) return false;
        switch (e.Key)
        {
            case Key.Up: State.Apply(new Move(MoveDirection.Up, e.Modifiers.HasFlag(KeyModifiers.Shift))); break;
            case Key.Down: State.Apply(new Move(MoveDirection.Down, e.Modifiers.HasFlag(KeyModifiers.Shift))); break;
            case Key.Enter: State.Apply(new InsertText("\n")); break;
            case Key.Backspace: State.Apply(new Delete(DeleteDirection.Backward)); break;
            case Key.Delete: State.Apply(new Delete(DeleteDirection.Forward)); break;
            case Key.Space: State.Apply(new InsertText(" ")); break;
            case Key.Character when !string.IsNullOrEmpty(e.Text): State.Apply(new InsertText(e.Text)); break;
            default: return false;
        }
        Invalidate();
        return true;
    }

}

/// <summary>Streaming Markdown (<see cref="StreamingMarkdownView"/>, fed incrementally across several
/// <see cref="StreamingMarkdownView.Append"/> calls) alongside a real computed diff
/// (<see cref="TextDiff.Compare"/> + <see cref="DiffView"/>) between two hardcoded text samples, switchable
/// via a <see cref="Tabs"/> control.</summary>
public sealed class MarkdownDiffPage : Component
{
    private const string OldSample =
        "public int Add(int a, int b)\n" +
        "{\n" +
        "    return a + b;\n" +
        "}\n";

    private const string NewSample =
        "public int Add(int a, int b, int c)\n" +
        "{\n" +
        "    // sum three operands instead of two\n" +
        "    return a + b + c;\n" +
        "}\n";

    protected override Control CreateContent()
    {
        var streaming = new StreamingMarkdownView
        {
            Renderer = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(DotTui.Styling.Theme.Dark), null, new TextMateHighlighterProvider(TextMateGrammars.CreateBuiltinRegistry(), DotTui.Styling.Theme.Dark)),
        };
        // Incremental append: three chunks arriving separately, exactly as a live stream would deliver them.
        streaming.Append("# dotTUI Gallery\n\nThis pane demonstrates **incremental** Markdown streaming: each `Append` call\nfeeds another chunk of source text, and the view re-parses only from the start of\nthe last block on the next render.\n\n");
        streaming.Append("## Features\n\n- Headings, paragraphs, and lists\n- Fenced code blocks\n- Inline [links](https://example.com/dot-tui)\n\n");
        streaming.Append("```csharp\nvar view = new StreamingMarkdownView();\nview.Append(\"# Hello\\n\");\n```\n");

        var hunks = TextDiff.Compare(OldSample, NewSample);
        var diffView = new DiffView(hunks);

        var tabs = new Tabs
        {
            Titles = ["Markdown", "Diff"],
            Focusable = true,
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(new MarkdownPane(streaming));
        tabs.Add(new DiffPane(diffView));

        return new Column(new Control[]
        {
            new Card("Markdown / diff", tabs) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        });
    }
}

internal sealed class MarkdownPane : Control
{
    private readonly StreamingMarkdownView _view;
    public MarkdownPane(StreamingMarkdownView view) => _view = view;
    protected override void RenderCore(Frame frame) => frame.Render(_view, Bounds);
}

internal sealed class DiffPane : Control
{
    private readonly DiffView _view;
    public DiffPane(DiffView view) => _view = view;
    protected override void RenderCore(Frame frame) => frame.Render(_view, Bounds);
}
