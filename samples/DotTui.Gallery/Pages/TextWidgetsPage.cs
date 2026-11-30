// SPDX-License-Identifier: MIT

using DotTui;
using DotTui.Documents;
using DotTui.TextMate;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>Explores plain paragraphs and static Markdown (a <see cref="MarkdownView"/> over a <see cref="MarkdownBlockRenderer"/>), a multiline text editor, and immediate-mode text widgets.</summary>
public sealed class TextWidgetsPage : Component
{
    private const string MarkdownSource =
        "# Release notes\n\n" +
        "A **static MarkdownView** parses a complete document once.\n\n" +
        "Unicode cells: A界e\u0301👩‍💻\n\n" +
        "## Included\n\n" +
        "- Headings and lists\n" +
        "- Inline `code`\n\n" +
        "| Widget | Draws |\n| :-- | --: |\n| MarkdownView | a document |\n| MarkdownContent | a control |\n\n" +
        "```csharp\nvar ready = true; // highlighted by the TextMate grammar\n```\n";

    protected override Control CreateContent()
    {
        var editor = Own(new EditorState(new TextDocument(
            "TextEditor keeps a live document.\n" +
            "abcdef\n" +
            "xy\n" +
            "longer line\n" +
            "PageUp and PageDown move by the visible editor height.\n" +
            "A界e\u0301👩‍💻\n" +
            "The editor is unwrapped and has enough lines to page.\n" +
            "Another line for navigation.\n" +
            "Short\n" +
            "This long line restores the preferred column after short lines.\n" +
            "Finish the sample with one more line.")));
        var tabs = new Tabs
        {
            Titles = ["Paragraph", "Markdown", "Editor", "ButtonWidget"],
            Focusable = true,
            LayoutStyle = new LayoutStyle { FlexGrow = 1 },
        };
        tabs.Add(CreateParagraphPane());
        tabs.Add(new Column(new Control[]
        {
            new Caption("MarkdownView lays the document out with MarkdownBlockRenderer: themed headings, wrapped lists, a bordered table and highlighted code."),
            new StaticMarkdownPane(MarkdownDocument.Parse(MarkdownSource)) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        }));
        tabs.Add(CreateEditorPane(editor));
        tabs.Add(CreateButtonPane());

        return new Column(new Control[]
        {
            new Card("Text widgets", tabs) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        });
    }

    private static Control CreateParagraphPane()
    {
        var wordWrapped = new Paragraph("TextWrap.Word breaks at spaces, so a word is only split when it is wider than the box. This paragraph is centred.")
        {
            WrapMode = TextWrap.Word,
            Alignment = TextAlignment.Center,
        };
        var graphemeWrapped = new Paragraph("TextWrap.Grapheme breaks anywhere, filling each row to the edge. This paragraph is aligned to the end.")
        {
            WrapMode = TextWrap.Grapheme,
            Alignment = TextAlignment.End,
        };
        return new Column(new Control[]
        {
            new Caption("Paragraph is an immediate-mode widget: WrapMode and Alignment apply to every run."),
            new Card("Word / centred", new WidgetHost(wordWrapped)) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
            new Card("Grapheme / end", new WidgetHost(graphemeWrapped)) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        });
    }

    private static Control CreateEditorPane(EditorState state) => new Column(new Control[]
    {
        new Caption("TextEditor: type, Enter, arrows, Home/End, Backspace/Delete; PageUp/PageDown move by the visible height."),
        new Card("TextEditor", new TextEditor(state) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } }) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
        new Card("TextArea · the same state as an immediate widget", new WidgetHost(new TextArea(state)) { LayoutStyle = new LayoutStyle { Height = 3 } }) { LayoutStyle = new LayoutStyle { Height = 5 } },
    });

    private static Control CreateButtonPane() => new Column(new Control[]
    {
        new Caption("ButtonWidget is the immediate widget behind Button. Activate it with Enter, Space or a click."),
        new Card("ButtonWidget", new ButtonHost()) { LayoutStyle = new LayoutStyle { Height = 3 } },
    });
}

internal sealed class WidgetHost : Control
{
    private readonly IWidget _widget;

    public WidgetHost(IWidget widget) => _widget = widget;

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
            frame.Render(_widget, Bounds);
    }
}

internal sealed class StaticMarkdownPane : Control
{
    private readonly MarkdownView _view;

    public StaticMarkdownPane(MarkdownDocument document) => _view = new MarkdownView(document)
    {
        Renderer = new MarkdownBlockRenderer(MarkdownStyles.FromTheme(DotTui.Styling.Theme.Dark), null, new TextMateHighlighterProvider(TextMateGrammars.CreateBuiltinRegistry(), DotTui.Styling.Theme.Dark)),
    };

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
            frame.Render(_view, Bounds);
    }
}

internal sealed class ButtonHost : Control
{
    private readonly ButtonWidget _button = new("Activate");
    private string _message = "Not activated yet.";

    public ButtonHost() => Focusable = true;

    protected override void RenderCore(Frame frame)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        frame.Render(_button, new Rect(Bounds.X, Bounds.Y, Math.Min(Bounds.Width, 12), 1));
        frame.Render(new Text(_message), new Rect(Bounds.X + Math.Min(Bounds.Width, 14), Bounds.Y, Math.Max(0, Bounds.Width - 14), 1));
    }

    protected override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key is not (Key.Enter or Key.Space)) return false;
        Activate();
        return true;
    }

    protected override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Release || e.Button != MouseButton.Left) return false;
        Activate();
        return true;
    }

    private void Activate()
    {
        _message = _message == "Not activated yet." ? "ButtonWidget activated!" : "Activated again!";
        Invalidate();
    }
}
