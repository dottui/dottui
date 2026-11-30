// SPDX-License-Identifier: MIT

using DotTui.Documents;
using DotTui.TextMate;
using DotTui.Editing;
using DotTui.Widgets;

namespace DotTui.Gallery.Pages;

/// <summary>A chat transcript built from the 0.4 pieces: a virtualised, follow-end <see cref="ScrollView"/> of <see cref="MarkdownContent"/> messages, a canned assistant reply streamed into the last message by an animation on the frame clock
/// (so it follows <see cref="Application.TimeProvider"/>), a <see cref="LoadingIndicator"/> row while it streams, and a soft-wrapping <see cref="TextEditor"/> whose <see cref="CompletionController"/> completes slash commands.
/// Enter sends; Shift+Enter or Alt+Enter adds a line. The first reply starts when the page is first shown.</summary>
public sealed class ChatTranscriptPage : Component
{
    private const string FirstPrompt = "Show me what dotTUI can render.";

    private static readonly TimeSpan ChunkInterval = TimeSpan.FromMilliseconds(30);
    private const int ChunkLength = 8;

    private const string Reply =
        "## What a transcript can hold\n\n" +
        "Each message is a **MarkdownContent** control inside a virtualised `ScrollView`. Only the messages near the viewport are laid out and drawn, so a long chat stays cheap.\n\n" +
        "### Lists and links\n\n" +
        "- Headings, *emphasis* and `inline code`\n" +
        "- Lists, quotes and [links](https://example.com/dot-tui)\n" +
        "- Fenced code highlighted by the bundled TextMate grammars\n\n" +
        "### C#\n\n" +
        "```csharp\n" +
        "var message = new MarkdownContent { IsStreaming = true };\n" +
        "transcript.Add(message);\n" +
        "foreach (var chunk in reply) message.Append(chunk); // only the end is parsed again\n" +
        "message.IsStreaming = false;\n" +
        "```\n\n" +
        "### Kotlin\n\n" +
        "```kotlin\n" +
        "fun greet(name: String): String {\n" +
        "    val greeting = \"Hello, $name!\"\n" +
        "    return greeting.uppercase()\n" +
        "}\n" +
        "```\n\n" +
        "### A table\n\n" +
        "| Feature | Control | Notes |\n" +
        "| :-- | :-- | --: |\n" +
        "| Follow end | `ScrollView` | stops when you scroll up |\n" +
        "| Streaming | `MarkdownContent` | `Append` per chunk |\n" +
        "| Commands | `CompletionController` | type `/` |\n\n" +
        "Scroll up to stop following, then click **↓ Jump to latest** to catch up again.\n";

    private static readonly CompletionItem[] Commands =
    [
        new("/help", "/help", "Show the keys"),
        new("/clear", "/clear", "Start a fresh transcript"),
        new("/model", "/model", "Choose the model"),
        new("/theme", "/theme", "Switch the colour theme"),
        new("/compact", "/compact", "Summarise the conversation"),
        new("/export", "/export", "Save the transcript"),
    ];

    private readonly ScrollView _transcript = new()
    {
        Axes = ScrollAxes.Vertical,
        Virtualize = true,
        Follow = FollowMode.End,
        IsPrimary = true,
        Scrollbar = ScrollbarVisibility.Auto,
        LayoutStyle = new LayoutStyle { FlexGrow = 1, Gap = 1 },
    };

    private readonly Row _status = new() { LayoutStyle = new LayoutStyle { Height = 1 } };

    private TextEditor? _editor;
    private CompletionController? _completion;
    private ISyntaxHighlighterProvider? _highlighters;
    private MarkdownContent? _streaming;
    private LoadingIndicator? _indicator;
    private ReplyStream? _animation;
    private int _position;
    private bool _started;

    protected override Control CreateContent()
    {
        _highlighters = new TextMateHighlighterProvider(TextMateGrammars.CreateBuiltinRegistry(), Application.Theme);

        _editor = new TextEditor(new EditorState(Own(new TextDocument()))) { Wrap = TextWrapMode.Word, LayoutStyle = new LayoutStyle { Height = 3 } };
        _completion = new CompletionController(_editor, new SlashCommandProvider()) { Presentation = CompletionPresentation.Overlay };

        var hint = new Caption("Enter sends · Shift+Enter or Alt+Enter adds a line · / opens the commands · Ctrl+K cuts to the end of the line, Ctrl+Y pastes it back · the wheel scrolls");
        return new Column([_transcript, _status, new Card("Message", _editor), hint]);
    }

    protected override void OnUnmounted()
    {
        CancelStream();
        base.OnUnmounted();
    }

    /// <summary>Nothing runs while the page is hidden (every page is mounted at start-up), so the first reply starts on the first frame the page is actually drawn.</summary>
    protected override void RenderCore(Frame frame)
    {
        if (_started) return;
        _started = true;
        var app = Application;
        _ = RunOnDispatcher(app, () => Send(FirstPrompt));
    }

    protected override bool OnPreviewKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press || e.Key != Key.Enter || !ReferenceEquals(Application.FocusedControl, _editor)) return false;
        var modifiers = e.Modifiers & ~(KeyModifiers.CapsLock | KeyModifiers.NumLock);
        if (modifiers == KeyModifiers.Alt)
        {
            // Terminals without the Kitty keyboard protocol cannot tell Shift+Enter from Enter, so Alt+Enter is the reliable way to add a line.
            _editor!.State.Apply(new InsertText("\n"));
            Invalidate();
            return true;
        }

        // Shift+Enter falls through to the editor's own new-line key; so does Enter while a completion is on show (it accepts the suggestion).
        if (modifiers != KeyModifiers.None || _completion!.IsOpen) return false;
        var text = EditorText().Trim();
        if (text.Length == 0) return true;
        _editor!.State.Apply(new SelectAll());
        _editor.State.Apply(new Delete(DeleteDirection.Selection));
        Send(text);
        return true;
    }

    private string EditorText()
    {
        using var snapshot = _editor!.State.Document.Snapshot();
        var buffer = new char[snapshot.Length];
        snapshot.CopyTo(TextRange.FromOffsets(0, snapshot.Length), buffer);
        return new string(buffer);
    }

    /// <summary>Adds the user's message and a new assistant message, and starts streaming the canned reply into it. A reply still streaming is finished at once first.</summary>
    private void Send(string text)
    {
        FinishStream();
        // A quote, with two trailing spaces so that each line the user typed stays a line (Markdown would otherwise join them).
        _transcript.Add(new MarkdownContent { Markdown = string.Join("  \n", text.Split('\n').Select(line => "> " + line)), CodeHighlighter = _highlighters });

        var reply = new MarkdownContent { IsStreaming = true, CodeHighlighter = _highlighters };
        _transcript.Add(reply);
        _streaming = reply;
        _position = 0;

        // The reply is revealed by an animation on the application's frame clock, as the loading indicator's glyphs are: it runs on the dispatcher, follows Application.TimeProvider and, with reduced motion, shows the whole reply at once.
        // It is registered before the indicator's own animation so that removing the indicator from inside its Completed handler cannot disturb the tick loop.
        var animation = new ReplyStream(this, Application.TimeProvider);
        _animation = animation;
        animation.Completed += FinishStream;
        Application.RegisterAnimation(animation);
        animation.Start();
        if (animation.State == AnimationState.Running)
        {
            _indicator = new LoadingIndicator { Message = new StyledText("Streaming reply…") };
            _status.Add(_indicator);
        }

        Invalidate();
    }

    /// <summary>Appends the part of the reply that has been revealed by <paramref name="position"/> into the streaming message.</summary>
    private void Reveal(TimeSpan position)
    {
        if (_streaming is not { } message) return;
        var target = (int)Math.Min(Reply.Length, position.Ticks / ChunkInterval.Ticks * ChunkLength);
        if (target <= _position) return;
        message.Append(Reply[_position..target]);
        _position = target;
    }

    /// <summary>Shows whatever is left of the reply, completes the message and removes the loading row. Safe to call when nothing is streaming.</summary>
    private void FinishStream()
    {
        if (_streaming is { } message)
        {
            if (_position < Reply.Length) message.Append(Reply[_position..]);
            message.IsStreaming = false;
        }

        CancelStream();
        Invalidate();
    }

    private void CancelStream()
    {
        _animation?.Cancel();
        _animation = null;
        _streaming = null;
        if (_indicator is { } indicator) { _status.Remove(indicator); _indicator = null; }
    }

    private static async ValueTask RunOnDispatcher(Application app, Action action)
    {
        try { await app.Dispatcher.PostAsync(action); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Reveals the reply in chunks of <see cref="ChunkLength"/> characters, one per <see cref="ChunkInterval"/>.</summary>
    private sealed class ReplyStream(ChatTranscriptPage page, TimeProvider clock) : Animation(clock)
    {
        public override TimeSpan Duration { get; } = ChunkInterval * ((Reply.Length + ChunkLength - 1) / ChunkLength);

        protected override void SeekCore(TimeSpan position) => page.Reveal(position);
    }

    /// <summary>Completes a slash command at the start of a line: the text from the line's first character to the caret must be a <c>/</c> and the letters after it.</summary>
    private sealed class SlashCommandProvider : ICompletionProvider
    {
        public IReadOnlyList<char> TriggerCharacters { get; } = ['/'];

        public ValueTask<CompletionResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
        {
            var buffer = new char[request.Caret.Offset];
            request.Snapshot.CopyTo(TextRange.FromOffsets(0, buffer.Length), buffer);
            var text = new string(buffer);
            var lineStart = text.LastIndexOf('\n') + 1;
            var word = text[lineStart..];
            if (word.Length == 0 || word[0] != '/' || word.Any(char.IsWhiteSpace)) return new((CompletionResult?)null);

            var matches = Fuzzy.Filter(Commands, word[1..], command => command.Value[1..]);
            return new(matches.Count == 0 ? null : new CompletionResult(matches, TextRange.FromOffsets(lineStart, request.Caret.Offset)));
        }
    }
}
