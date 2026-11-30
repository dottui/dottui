# Transcripts

A transcript is a long, growing list of messages that stays at its newest line while text streams in, lets the user scroll back without being dragged forward, and keeps an editor docked under it. `ScrollView` has the pieces: a vertical layout that measures messages at the viewport's width, virtualisation so ten thousand messages cost what is on screen, follow-end, a jump-to-latest label, a scrollbar and a primary-view hook for paging from the keyboard.

## A follow-end transcript with a dock

```csharp
var transcript = new ScrollView
{
    Axes = ScrollAxes.Vertical,          // children are measured at the viewport width, so text wraps
    Virtualize = true,                   // only the messages near the viewport are laid out and drawn
    Follow = FollowMode.End,             // stay at the newest message until the user scrolls up
    Scrollbar = ScrollbarVisibility.Auto,
    IsPrimary = true,                    // ScrollPrimary and the wheel over the dock reach it
    LayoutStyle = new LayoutStyle { FlexGrow = 1, Gap = 1 },
};

var editor = new TextInput { Focusable = true };
var dock = new Column([new Label("Enter sends, PageUp/PageDown scroll"), editor]);
var root = new Column([transcript, dock]);   // the dock keeps its height; the transcript takes the rest
```

Add a message as a child; because the view is following, the new end scrolls into view on the next frame:

```csharp
var message = new MarkdownContent { IsStreaming = true };   // using DotTui.Documents; see the Markdown chapter
transcript.Add(message);
foreach (var chunk in reply) message.Append(chunk);          // Append invalidates, so only this message is re-measured
message.IsStreaming = false;
```

`MarkdownContent` is the retained Markdown control, described under [`MarkdownContent`: Markdown in the retained tree](../text/documents-and-syntax.md#markdowncontent-markdown-in-the-retained-tree). It parses what `Append` adds incrementally, so a long reply does not reparse its earlier text on every chunk. The dock can hold a `TextEditor` instead of the `TextInput` for a multi-line prompt; a `CompletionController` created for that editor adds autocomplete (see [Completion](../text/text-editing.md#completion) and [Lists and completion](lists-and-completion.md)).

A message that changes size must call `Invalidate` when it does; `MarkdownContent.Append` and every control that redraws itself already do. That is what lets the virtualised view re-measure exactly the message that grew.

## What the user can do

- **Wheel** over the transcript scrolls it by `WheelLines` rows. Scrolling up stops following, so a streaming reply no longer moves the view, and a `↓ Jump to latest` label appears on the last row. A click on it, or scrolling back to the end, follows again.
- **Wheel over the dock** is offered to the primary view, so the transcript scrolls while the editor keeps focus.
- **Scrollbar**: press on the thumb to drag it, press on the track to jump there and keep dragging.
- **Keys**: dotTUI binds none globally. Bind the ones you want to a command that calls `Application.ScrollPrimary`, so they work whichever control has focus (key ids and the registry that lets users rebind them are in [Keyboard and keybindings](../concepts/keyboard-and-keybindings.md)):

```csharp
app.Keymap.Bind(
    new Command("transcript.pageUp", _ => { app.ScrollPrimary(ScrollAction.PageUp); return ValueTask.CompletedTask; }),
    (Key.PageUp, KeyModifiers.None));
```

`PageUp` and `PageDown` keep four rows of overlap (`PageOverlap`); `HalfPageUp`, `HalfPageDown`, `LineUp`, `LineDown`, `Top` and `Bottom` are the other actions. `Bottom` always follows again.

## Nested scrolling

A `ScrollView` inside another (a code block with its own scrolling inside the transcript) uses `Overscroll.Chain`, so a wheel notch the inner view cannot use at its end passes to the transcript; the default `Contain` swallows it.

## Notes

- Measuring happens at the width the view offers, less its padding and the scrollbar column, so the first frame measures every message once. After that a frame costs the messages on screen plus one pass over cached heights.
- `IsAtEndChanged` tells the application when to show or hide its own "new messages" cue; it can fire from inside layout, so do not change the tree in the handler.
- `ScrollIntoView(child)` reveals a message, for example the one a search found.

See [Layout](../concepts/layout.md) for the measuring rules, [Retained-mode controls](retained-controls.md#scrollview) for every member and [Rendering model](../concepts/rendering-model.md) for the clipped frame the view draws through.

The Gallery's "Chat Transcript" page (`samples/DotTui.Gallery/Pages/ChatTranscriptPage.cs`) puts all of this together: it streams a canned Markdown reply into the last message from an `Animation` on the frame clock (so it follows `Application.TimeProvider`, and a test application's manual clock can drive it), shows a `LoadingIndicator` while it does, and docks a soft-wrapping `TextEditor` with a slash-command `CompletionController`.
