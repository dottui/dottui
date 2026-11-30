# Text editing

`DotTui`'s editor types live in the `DotTui.Editing` namespace of the core package: a versioned,
snapshot-isolated `TextDocument` backed by a persistent piece tree, plus the `EditorState`/
`TextArea`/`TextEditor` layer that turns it into an immediate-mode widget or a retained-mode
control. None of this depends on `DotTui.Documents` - syntax highlighting and diffing (see
[Documents and syntax highlighting](documents-and-syntax.md)) are built on top of a document's
snapshots, not the other way round.

## `TextDocument`: an owned, versioned document

```csharp
public sealed class TextDocument : IDisposable
{
    public TextDocument(string text = "");
    public long Version { get; }
    public int Length { get; }
    public int LineCount { get; }
    public TextSnapshot Snapshot();
    public TextLine GetLine(int line);
    public long Replace(TextRange range, ReadOnlySpan<char> text, long expectedVersion);
    public long ApplyEdits(ReadOnlySpan<TextEdit> edits, long expectedVersion);
    public void Dispose();
}
```

`TextDocument` owns the document's storage and its edit history. `Version` increments once per
successful `Replace`/`ApplyEdits` call; every mutating call is version-checked and returns the new
version. `Length` and `LineCount` are read directly off the current tree in O(1) - they never
rescan the text. `GetLine(int)` is a convenience that takes a throwaway `Snapshot()` and calls
`TextSnapshot.GetLine` on it; prefer taking one `Snapshot()` yourself when you need more than one
line, so you're reading a consistent view instead of one snapshot per line.

### Storage: a persistent, path-copying AVL piece tree

Internally, `TextDocument` does not hold a flat string. It holds an immutable, persistent
(path-copying) AVL-balanced *piece tree* over one immutable "original" buffer plus one immutable
buffer per inserted-text edit - the same family of data structure used by VS Code's editor core.
Every edit produces a new tree root via an O(log n) split-and-concatenate; the previous root, if
still retained by a live `TextSnapshot` lease, is never mutated. Each node caches its subtree's
UTF-16 length and newline count, so line lookups are O(log n) tree descents rather than O(document
length) scans, and no edit ever copies the whole document. This is what makes a 10 MiB document
editable and renderable without an allocate-and-copy per keystroke, and it's what makes
`Snapshot()` cheap enough to take on every render frame.

### `Replace` and `ApplyEdits`

```csharp
public long Replace(TextRange range, ReadOnlySpan<char> text, long expectedVersion);
public long ApplyEdits(ReadOnlySpan<TextEdit> edits, long expectedVersion);
```

`Replace` is `ApplyEdits` for a single edit. Both take an `expectedVersion`: the version the
caller last observed (typically from a `TextSnapshot` or from `Document.Version` itself). Before
touching anything, the document:

1. Checks `expectedVersion` against the current `Version`. A mismatch throws
   `DocumentVersionMismatchException` - the caller was working from a stale view (another edit
   landed in between) and must re-read and retry rather than write at a now-incorrect position.
2. Validates every edit's range: sorted and non-overlapping, in bounds, and with both endpoints on
   grapheme boundaries. Any violation throws `EditValidationException` naming the offending edit's
   index and range, before any mutation happens.

Only after both checks pass does the batch apply, atomically, against the current tree, and the
version increments exactly once for the whole batch - not once per edit.

```csharp
public readonly record struct TextEdit(TextRange Range, string Replacement)
{
    public TextEdit(TextRange range, ReadOnlySpan<char> replacement) : this(range, replacement.ToString()) { }
}
```

`TextEdit` pairs a `TextRange` to delete with a replacement string; an empty `Replacement` is a
pure deletion, and a zero-length `Range` is a pure insertion.

### `Snapshot()`: an immutable, disposable lease

```csharp
public TextSnapshot Snapshot();
```

`Snapshot()` hands back a `TextSnapshot` wrapping the document's *current* tree root and version,
frozen at that instant. Because the tree is persistent, this is not a copy - it's a reference to
an immutable root that further edits on the owning `TextDocument` will never mutate in place; they
build new roots alongside it. That's the "lease" model: a live snapshot keeps its root (and the
buffers it points into) alive and internally consistent no matter how many edits the document
takes afterwards, so a background reader (search, a syntax highlighter, a render pass) can walk a
`TextSnapshot` safely while the document keeps editing on another thread.

A snapshot's `Dispose()` releases that lease. Document compaction is free to reclaim storage
segments only once every outstanding snapshot (and undo transaction) referencing them has been
disposed - so a snapshot you forget to dispose is a real, if bounded, memory leak, not just a
style nit. Take snapshots with `using`:

```csharp
using var snapshot = document.Snapshot();
var firstLine = snapshot.GetLine(0);
```

## `TextSnapshot`: reading a frozen view

```csharp
public sealed class TextSnapshot : IDisposable
{
    public long Version { get; }
    public int Length { get; }
    public TextLine GetLine(int line);
    public void CopyTo(TextRange range, Span<char> destination);
    public SearchResults Search(SearchQuery query);
    public void Dispose();
}
```

`Version` and `Length` reflect the document as it was at the moment `Snapshot()` was called, not
whatever the document is now. `GetLine(int)` returns a `TextLine` describing one line's extent;
`CopyTo(TextRange, Span<char>)` copies an arbitrary range's characters into a caller-supplied
buffer, throwing `ArgumentOutOfRangeException` if the range runs past `Length` or the destination
is too small. Once you have a snapshot in hand, none of its reads mutate anything, and they never
observe edits applied to the document after the snapshot was taken.

### `TextLine`

```csharp
public readonly record struct TextLine(int Number, long Start, int Length, bool HasTerminatingNewline)
{
    public void CopyTo(Span<char> destination);
}
```

`TextLine` is owned metadata plus a `CopyTo(Span<char>)` - it never exposes the underlying tree
storage. `Start` is a `long` (offsets can exceed `int.MaxValue` for very large documents even
though a single line's `Length` fits in `int`); `HasTerminatingNewline` is `false` only for the
document's final line when the document doesn't end in `\n`.

### `Search`

```csharp
public readonly record struct SearchQuery(string Pattern, bool Regex = false, bool CaseSensitive = false,
    bool WholeWord = false, TimeSpan Timeout = default);
public readonly record struct SearchMatch(TextRange Range);
public readonly record struct SearchError(string Code, string Message, TimeSpan Elapsed);
public sealed class SearchResults
{
    public IReadOnlyList<SearchMatch> Matches { get; }
    public SearchError? Error { get; }
}
```

`TextSnapshot.Search(SearchQuery)` runs entirely against that one frozen snapshot - it never
touches document or undo-history state. `Regex: true` runs the pattern through `System.Text
.RegularExpressions.Regex` with an explicit timeout (`Timeout`, defaulting to 100 ms if left
unset); a `Regex` timeout is reported back as a `SearchError` on the result rather than throwing
or hanging the caller. `CaseSensitive` and `WholeWord` apply to both literal and regex modes.

A match is only included if both of its endpoints land on grapheme boundaries - a candidate match
that would split a grapheme cluster is silently excluded rather than expanded or truncated to fit.

## Positions, ranges, edits and the caret

```csharp
public readonly record struct TextPosition(int Offset) : IComparable<TextPosition>;

public readonly record struct TextRange
{
    public TextPosition Start { get; }
    public TextPosition End { get; }
    public TextRange(TextPosition start, TextPosition end); // throws ArgumentOutOfRangeException if start.Offset < 0 or end < start
    public int Length => End.Offset - Start.Offset;
    public static TextRange FromOffsets(int start, int end) => new(new(start), new(end));
}

public enum CaretAffinity { Upstream, Downstream }
public readonly record struct TextCaret(TextPosition Position, CaretAffinity Affinity = CaretAffinity.Downstream);
```

`TextPosition` is a UTF-16 offset, constrained by convention (and enforced by `ApplyEdits`'s
validation) to grapheme-cluster boundaries - never the interior of a surrogate pair or a combining
sequence. `TextRange` is a half-open logical range with `Start ≤ End`; its constructor throws
`ArgumentOutOfRangeException` for a negative start or an inverted range. `TextCaret` pairs a
position with a `CaretAffinity`: at an ambiguous boundary (a soft-wrap point, a bidi run boundary)
`Upstream` resolves to the end of the preceding visual position and `Downstream` to the start of
the following one, which is why caret placement round-trips predictably across reflow.

## `DocumentVersionMismatchException` and `EditValidationException`

```csharp
public sealed class DocumentVersionMismatchException : InvalidOperationException
{
    public long Expected { get; }
    public long Actual { get; }
}

public sealed class EditValidationException : ArgumentException
{
    public int EditIndex { get; }
    public TextRange Range { get; }
}
```

Both exceptions are declared alongside the rest of the framework's typed exceptions in
`CorePrimitives.cs`, not in `Editing.cs` itself. `DocumentVersionMismatchException` is what a
stale editing session hits when a concurrent edit (from another input source, another thread, an
undo/redo) has landed since it last read `Version` - `Expected` is the version the caller supplied
and `Actual` is the document's real current version, so the caller can re-snapshot and decide how
to reconcile rather than silently writing at the wrong offsets. `EditValidationException` (an
`ArgumentException`) is thrown for a structurally invalid batch - out-of-order or overlapping
ranges, an out-of-bounds range, or a range endpoint that isn't a grapheme boundary - and always
carries the failing edit's index within the batch plus its range, before any part of the batch has
mutated the document.

## `EditorState`, `TextArea` and `TextEditor`

`EditorState` is the mutable, in-process editing session built on top of one `TextDocument`: it
owns the document, the current `TextCaret`, an optional selection, insert/overwrite mode and an
`UndoHistory`. Input is expressed as typed `EditorCommand` records: `InsertText`, `Move`, `Delete`, `Kill`,
`Yank`, `YankPop`, `SetCaret`, `SelectAll`, `ReplaceRanges`, `SetInsertMode`, `Undo` and `Redo`, applied
through one shared entry point:

```csharp
public sealed record Move(MoveDirection Direction, bool ExtendSelection = false, int PageSize = 1);
public EditorActionResult Apply(EditorCommand command);
```

`EditorActionResult` reports whether the command was handled, an `InvalidationKind` (`Paint`,
`Arrange`, `Measure`, or `All`, combined as flags) describing how much of the view needs
re-rendering, and an optional `EditorEffect` - `CopyTextEffect`, `CutTextEffect`,
`ScrollIntoViewEffect`, and so on - for the host to act on outside of rendering. Effects are
immutable, ordered records rather than direct side effects, so a host can log, filter or replay
them without `EditorState` reaching back into terminal or clipboard APIs itself. Every mutating
command (`InsertText`, `Delete`, `Kill`, `Yank`, `YankPop`, `ReplaceRanges`, `Undo`, `Redo`) round-trips through `Document.Replace`, so it's
subject to the same version and validation rules as any other write.

`TextArea` (an `IWidget`) and `TextEditor` (a `Control`) are the immediate- and retained-mode
faces of the same `EditorState`. Both take a snapshot of the document and render as many lines as
fit, scrolled vertically and horizontally just far enough to keep the caret inside the area (lines
are not wrapped unless `Wrap` is set, see [Soft wrap](#soft-wrap)). The caret is the cell at the caret's offset drawn in reverse video - a blank
cell at the end of a line - so the character under it stays readable. `TextEditor` also handles the
keyboard: typed characters and Space insert, Enter breaks the line, Backspace/Delete remove a
character, and the arrows, Home and End move the caret. Vertical and page movement preserve the
preferred display column across short lines. `Move.PageSize` sets the number of visual rows (logical lines without wrapping) for
PageUp/PageDown (clamped to at least one); a headless `EditorState` command defaults to one row,
while `TextEditor` supplies its arranged content height. Shift extends selection for mapped
movement keys. Tab is left alone so focus traversal keeps working. See
[Rendering model](../concepts/rendering-model.md) for how `IWidget`/`Control` render into a
borrowed frame, [Retained-mode controls](../widgets/retained-controls.md) for where
`TextEditor` sits alongside the rest of the control catalog, and [Transcripts](../widgets/transcripts.md) for an editor docked under a growing message list.

### Selection, clipboard and the mouse

`TextArea` paints `State.Selection` with `TextArea.SelectionStyle` (a `StylePatch` applied over each selected cell, reverse video by default) and keeps its scroll position (`TopLine`, `HorizontalOffset`) between renders, so a widget you keep scrolls only when the caret leaves the view; a fresh widget starts from the top. `TextEditor` supplies the theme's `Selection` (or `SelectionInactive` without focus) and `Focus` tokens.

- **Keys:** `Ctrl+A` selects all. `Ctrl+C` copies the selection, `Ctrl+X` cuts it and `Ctrl+V` pastes, all through `Application.Clipboard`. `Ctrl+C` and `Ctrl+X` are handled only when something is selected, so an application `Ctrl+C` fallback still works otherwise. A read-only editor copies but never cuts or pastes. They are expressed as the editor's `CopyTextEffect`, `CutTextEffect` and `PasteTextEffect`, which the control executes.
- **Mouse:** a press focuses the editor and places the caret; dragging extends the selection and keeps doing so outside the control (the editor captures the pointer). A drag event above or below the editor moves the selection end one line, which scrolls the view. A double click selects the word (letters, digits and underscores; a simplification of UAX #29) and a triple click selects the line including its line break.

### Find and replace

`TextEditor.ShowFind(bool replace)` (bound to `Ctrl+F` for find and `Ctrl+H` for replace) opens a `FindReplaceBar` as a non-modal [overlay](../concepts/application-model.md#overlays) at the top right of the editor and returns it. A terminal that sends `Ctrl+H` as Backspace (most, unless the Kitty keyboard protocol or the opt-in modifyOtherKeys fallback is active, see [Keyboard protocol](../concepts/keyboard-and-keybindings.md#keyboard-protocol)) cannot deliver that chord; call `ShowFind(true)` from your own binding instead. A single-line selection pre-fills the search.

- The bar searches with `TextSnapshot.Search(SearchQuery)`, marks every match (`TextArea.Highlights`, drawn with the theme's `SearchMatch` token) and the current one (`TextArea.ActiveHighlight`, `SearchMatchActive`), selects the current match so the view scrolls to it, and shows "n of m". It re-searches when the document changes. An invalid regular expression, or one that times out, shows its message under the field.
- `Enter` or `F3` go to the next match, `Shift+Enter` or `Shift+F3` to the previous (both wrap). `Alt+C`, `Alt+W` and `Alt+R` toggle case-sensitive, whole-word and regular-expression matching (also by clicking `Aa`, `W`, `.*`). `Tab` moves between the find and replace fields. `Escape` closes the bar, clears the marks and returns focus to the editor.
- In the replace field `Enter` (or clicking "Replace") replaces the current match with the literal text and moves to the next; `Alt+A` (or "All") replaces every match. Replace-all is one `ReplaceRanges` command: a single document version and a single undo (and redo) step. A read-only editor can search but never replace.

`ReplaceRanges(IReadOnlyList<TextEdit>)` is a public `EditorCommand` for any caller that needs several edits as one undo step; the edits must be sorted ascending, non-overlapping and grapheme aligned.

### Word boundaries

`Move(MoveDirection.WordLeft)` and `WordRight`, and `Delete(DeleteDirection.WordBackward)` and `WordForward`, work on a word boundary the way pi's editor does. From the caret the movement skips whitespace and then crosses either one word or one run of punctuation, so `foo.bar` takes three steps (`foo`, `.`, `bar`), `path/to/file` five, and `foo...bar` three (the dots are one run). At the start of a line a word move goes to the end of the previous line, at the end of a line to the start of the next one, and a word delete there removes the line break. An active selection is deleted instead, as with `Backspace`.

Words are found with an approximation of UAX #29 on grapheme clusters, because the pinned Unicode data has no word-break tables: letters, digits and underscores form a word; an apostrophe or middle dot between two letters (`don’t`, `l·l`) keeps the word together, while the ASCII `.`, `:`, `'`, `,` and `;` always split it; every other punctuation mark, symbol or emoji is its own unit. CJK text has no spaces and dotTUI carries no dictionary, so a run of Han characters is cut into two-character units (the usual length of a Chinese word), each hiragana character is a unit and a katakana run is one. Intl.Segmenter in pi cuts Chinese by dictionary, so the boundaries inside a Chinese phrase can differ from pi's.

### Kill ring

A kill is a delete that keeps the text. `Kill(DeleteDirection)` takes the same directions as `Delete` and puts the removed text in `EditorState.KillRing`; `Yank` inserts the newest entry at the caret and `YankPop` swaps it for the next older one.

```csharp
public sealed record Kill(DeleteDirection Direction) : EditorCommand;
public sealed record Yank : EditorCommand;
public sealed record YankPop : EditorCommand;
public enum DeleteDirection { Backward, Forward, WordBackward, WordForward, Selection, ToLineStart, ToLineEnd }
public sealed class KillRing { Add(string, bool prepend, bool accumulate); string? Current; string? Rotate(); int Count; int Capacity /* init, 60 */; }
```

- **Line deletes.** `ToLineStart` removes from the start of the caret's logical line to the caret and `ToLineEnd` from the caret to the end of the line. At the start of a line `ToLineStart` removes the line break before it (joining the line to the previous one) and at the end of a line `ToLineEnd` removes the line break after it, as in pi, so repeating the command eats a whole text line by line. They also work as a plain `Delete`, which leaves the ring alone.
- **Accumulation.** Kills in a row are one ring entry: a backward kill (`Backward`, `WordBackward`, `ToLineStart`) is put in front of the entry and a forward kill after it, so `Ctrl+W` three times over `one two three` leaves `one two three` to yank. Any other command, including a caret move, ends the sequence, and the next kill starts a new entry. A kill that has nothing to remove (the caret is at the document edge) changes nothing and does not end the sequence. An active selection is killed instead of the direction's text.
- **Yank and yank-pop.** `Yank` inserts at the caret (replacing a selection) as one undo step and does nothing when the ring is empty. `YankPop` only works directly after a `Yank` or another `YankPop`, while the document is untouched, and when the ring holds two or more entries; it replaces the text just inserted with the entry that comes next, rotating the ring so the rotation persists, and it is one undo step too.
- **Capacity and sharing.** The ring keeps `Capacity` entries (60 by default) and drops the oldest. Pass one `KillRing` to several editors through `EditorState.KillRing` to share it, so a kill in one can be yanked in another.
- **Undo.** With the default timed grouping a kill groups with the delete before it like `Backspace` does; see [Undo grouping](#undo-grouping) for the per-word mode in which every kill is its own step.

### Undo grouping

`EditorState.Coalescing` (`init`) chooses how edits are grouped into undo steps.

```csharp
public enum UndoCoalescing { Timed, PerWord }
```

- **`Timed`** (the default): typing, or a run of `Backspace` or `Delete`, is one step while each edit follows the last within 750 ms and starts where the last one left the caret. Kills group like deletes.
- **`PerWord`** (pi's behaviour, used by editors that want it, such as a chat prompt): the clock is ignored. Typed characters form one step until whitespace is typed; every whitespace character starts a step of its own and the letters typed after it join that step. Typing `hello world` undoes as `hello world` → `hello` → empty, and typing `hello` and two spaces undoes one space at a time. A line break typed with `InsertText("\n")` is its own step and the next word starts a new one. Any other command ends the run, so text typed after a caret move is a separate step even when the caret came back to where it was. Each `Backspace` and `Delete`, each kill (even when consecutive kills accumulate into one kill ring entry), each yank and yank-pop, a paste (`InsertKind.Paste`), typing over a selection and `ReplaceRanges` are steps of their own. A command that changes nothing, such as a kill at the document edge, does not add a step.

`TextEditor` and `EditorState` use `Timed` unless told otherwise. `TextInput` always edits with `PerWord` (see [`TextInput` editing keys](../widgets/retained-controls.md#textinput-editing-keys)), and a chat prompt built on `TextEditor` can opt in with `new EditorState(document) { Coalescing = UndoCoalescing.PerWord }`.

### Atomic ranges

An application can mark spans of the text as units: a paste marker such as `[paste #1 +20 lines]` that stands for a large paste, an attachment placeholder, a mention. `EditorState.AtomicRanges` holds them.

```csharp
public sealed class AtomicRangeSet
{
    public AtomicRange Add(TextRange range, object? tag = null);   // throws if empty, out of bounds, misaligned or overlapping
    public bool Remove(AtomicRange range);
    public IReadOnlyList<AtomicRange> Ranges { get; }               // live, in document order
}
public sealed class AtomicRange { public TextRange Range { get; } public object? Tag { get; } public bool IsActive { get; } }
```

The editor does not know what a marker looks like: the application inserts the text (an `InsertText` with `InsertKind.Paste`, usually) and then adds a range over it, with whatever it needs to expand the marker later as the `Tag`.

- **Following edits.** An edit made through `EditorState.Apply` before a range, or ending where it starts, moves it. An edit that begins where a range ends, or comes later, leaves it alone, so typing next to a marker never changes it. An edit that touches the inside of a range (typing in the middle, deleting or replacing part of it, a selection that cuts it) takes it out of the set (`IsActive` becomes false) and leaves the text as plain text. Changes made to `EditorState.Document` directly are not tracked.
- **The caret.** `Left`, `Right`, `WordLeft`, `WordRight`, `Home`, `End` and the vertical moves never leave the caret inside a range: a move that would land inside goes to the far edge in the direction of travel, so one arrow key crosses the whole marker, and Shift extends the selection over all of it. Up and Down (and the page moves) that land inside go to the start of the range, as in pi, and the remembered column survives. `SetCaret` is exact, so a mouse click can still put the caret inside a range; the next edit there removes it from the set.
- **Deleting.** Backspace at the end of a range, Delete at its start, and the word and line deletes and kills (`Delete` and `Kill` with any direction) widen to take in any range they would cut, so the marker goes in one step (and into the kill ring whole). A selection is deleted as it is.
- **Undo and redo.** Undoing an edit puts back, with the same `AtomicRange` object and `Tag`, the ranges that edit removed, and redo removes them again. A range added over text an edit inserted is dropped by undoing that edit and comes back when it is redone.

### Soft wrap

`TextArea.Wrap` and `TextEditor.Wrap` (`init`) take a `TextWrapMode`: `None` (the default) never wraps and scrolls horizontally, `Word` breaks lines as pi's editor does and `Grapheme` breaks wherever a row runs out of width.

```csharp
public enum TextWrapMode { None, Word, Grapheme }
var editor = new TextEditor(state) { Wrap = TextWrapMode.Word };
// TextArea: Wrap, TopLine, TopRow, PreferredColumn, VisualRowCount
// EditorState: WrapWidth, WrapMode, PreferredColumn;  MoveDirection.VisualLineStart / VisualLineEnd
```

- **Where a row breaks.** A row is as wide as the area less one column, kept free so the caret can sit after the last character. `Word` breaks after the last space (or tab) that lets the next word fit on the new row, so the whitespace stays at the end of the row it follows and a row never starts with the space that separated two words. A space that would itself overflow counts, so `hello world test` in 11 columns is `hello ` and `world test`, not `hello world`. Between two CJK characters (Han, Hiragana, Katakana, Hangul, Bopomofo) a row may break anywhere. A word wider than a row is cut at a grapheme boundary, a wide character that would straddle the edge moves to the next row, and a grapheme wider than the whole row sits alone on one. Tabs advance to four-column stops counted from the start of the row. Atomic ranges wrap as one unit; one wider than a row is cut by grapheme, and the caret still never rests inside it.
- **Rows, not lines, in the view.** The widget scrolls in rows, keeping `TopLine` and the new `TopRow` (the row of that line shown first) between renders, so it only scrolls when the caret row leaves the view. `VisualRowCount` is how many rows the document takes at the width last rendered (it lays out every line, so ask when the text changes). Selection, search matches and highlights are painted on the rows they fall on, and the mouse maps to the row under the pointer; on a row that wraps on, a click past its end puts the caret before its last character, because the end of the row is the start of the next one.
- **Moving by rows.** Each render sets `EditorState.WrapWidth` (and `WrapMode`) on the state, so `Up`, `Down`, `PageUp` and `PageDown` go by the rows shown, and a headless editor can set `WrapWidth` itself (0, the default, is no wrapping: the rows are the lines). A caret at a wrap point belongs to the row that starts there; only the last row of a line owns the end of the line. `Home` and `End` stay on the logical line; `VisualLineStart` and `VisualLineEnd` move to the edges of the current row (the end of a row that wraps on is its last grapheme).
- **Sticky column.** Vertical moves keep the column the caret is heading for, in display columns of the row, with pi's rules: a caret that was clamped to the end of a short row returns to its column on the next long enough row, a caret in the middle of a row keeps its own column, and when the width changes under a remembered column the caret's current column wins where the row was wrapped differently. `EditorState.PreferredColumn` (and `TextArea.PreferredColumn`) is the remembered column, or null. Any command that is not a vertical move, and any edit, forgets it; pressing Right at the very end of the text sets it, as in pi. A move that cannot go further (Up on the first row) leaves the caret where it is.
- **Cost.** Wrapping lays out the lines in and around the viewport on every render and, for `VisualRowCount`, the whole document; it is meant for prompt- and message-sized text, not a 10 MiB file.

### Key bindings

`TextEditor` does not hard-code its keys. `EditorKeybindings` names the actions (`editor.cursorLeft`, `editor.deleteWordBackward`, `editor.undo`, ...) and registers their default chords with a [`KeybindingRegistry`](../concepts/keyboard-and-keybindings.md#keybinding-registry); `EditorKeymap` reads the registry and turns a `KeyEvent` into the `EditorCommand` it stands for:

```csharp
public static class EditorKeybindings { public static void Define(KeybindingRegistry registry); /* const string ids */ }
public sealed class EditorKeymap(KeybindingRegistry registry)
{
    public KeybindingRegistry Registry { get; }
    public string? ActionFor(KeyEvent e, out bool extendSelection);
    public EditorCommand? Map(KeyEvent e, EditorState state, int pageSize);
}
// TextEditor.Keymap { get; init; }: every editor gets a private registry with the defaults unless you pass one
var keys = new KeybindingRegistry([]);
EditorKeybindings.Define(keys);                      // an application defines its other ids on the same registry
keys.SetOverrides(new Dictionary<string, IReadOnlyList<KeyChord>> { [EditorKeybindings.DeleteToLineEnd] = [KeyChord.Parse("ctrl+shift+k")] });
var editor = new TextEditor(state) { Keymap = new EditorKeymap(keys) };
```

| Action id | Default keys | Command |
|---|---|---|
| `editor.cursorLeft` / `cursorRight` | `left` / `right` | `Move(Left / Right)` |
| `editor.cursorUp` / `cursorDown` | `up` / `down` | `Move(Up / Down)` |
| `editor.cursorWordLeft` / `cursorWordRight` | `ctrl+left`, `alt+left` / `ctrl+right`, `alt+right` | `Move(WordLeft / WordRight)` |
| `editor.cursorLineStart` / `cursorLineEnd` | `home` / `end` | `Move(Home / End)` |
| `editor.pageUp` / `pageDown` | `pageUp` / `pageDown` | `Move(PageUp / PageDown)` by the editor's height |
| `editor.documentStart` / `documentEnd` | `ctrl+home` / `ctrl+end` | `Move(DocumentStart / DocumentEnd)` |
| `editor.deleteCharBackward` / `deleteCharForward` | `backspace` / `delete` | `Delete(Backward / Forward)` |
| `editor.deleteWordBackward` | `ctrl+backspace`, `alt+backspace`, `ctrl+w` | `Kill(WordBackward)` |
| `editor.deleteWordForward` | `ctrl+delete`, `alt+d` | `Kill(WordForward)` |
| `editor.deleteToLineStart` / `deleteToLineEnd` | `ctrl+u` / `ctrl+k` | `Kill(ToLineStart / ToLineEnd)` |
| `editor.yank` / `yankPop` | `ctrl+y` / `alt+y` | `Yank` / `YankPop` |
| `editor.undo` / `redo` | `ctrl+z` / `ctrl+shift+z` | `Undo` / `Redo` |
| `editor.selectAll` | `ctrl+a` | `SelectAll` |
| `editor.newLine` | `enter` | `InsertText("\n")` |
| `editor.copy` / `cut` / `paste` | `ctrl+c` / `ctrl+x` / `ctrl+v` | the clipboard effects, run by the control (copy and cut only while text is selected) |
| `editor.find` / `replace` | `ctrl+f` / `ctrl+h` | opens the find bar |

- **Shift.** Every movement id also matches with Shift held and then extends the selection (`shift+left`, `ctrl+shift+right`, `shift+pageDown`). `editor.newLine`, `deleteCharBackward` and `deleteCharForward` also match with Shift held and ignore it, so Shift+Enter still breaks the line. An exact chord always wins over the Shift-less reading, so `shift+enter` can be bound to something else.
- **Rebinding.** An override replaces all the defaults of its id and an empty list disables the action: its key is then not consumed and reaches the application. `Registry.Conflicts` reports chords that two overrides claim. The registry is read on every key, so overrides set later (a settings screen) apply to editors already on screen, and one registry can drive several editors.
- **Typed text.** A character key, or Space, with no Control, Alt, Super, Hyper or Meta held becomes `InsertText` whatever the registry says, so no binding can swallow typing; a sequence with one of those modifiers and no binding (`CSI 99;9u`, Super+C) inserts nothing. The terminal's reading of the key is what counts: a Kitty report such as `CSI 69;2u` or modifyOtherKeys `CSI 27;2;69~` is Shift+E and types `E`, and a base-layout key (`CSI 1092::97;5u`, Ctrl+ф) is the chord of its Latin twin, here `ctrl+a`.
- **Repeat and release.** Only movements repeat; a held Backspace or typed key is not repeated by the editor, and releases are ignored.
- **What `Map` reads.** `EditorKeymap.Map` returns null for the clipboard, find and replace ids (they need the host; `ActionFor` names them) and for unbound keys. The default mapping does not read the `EditorState` it is given.

### Completion

A `TextEditor` offers autocomplete when it has a `CompletionController`. The controller asks an `ICompletionProvider` for suggestions, shows them in a [`CompletionPopup`](../widgets/lists-and-completion.md#completionpopup) (built on [`SelectList<T>`](../widgets/lists-and-completion.md#selectlistt), whose fuzzy matcher a provider can reuse through [`Fuzzy.Filter`](../widgets/lists-and-completion.md#fuzzyfilter)) and applies the one the user picks, as pi's editor does for slash commands, `@` file references and Tab completion. It is plain C#: no timers or tasks to manage.

```csharp
namespace DotTui.Editing;

public sealed record CompletionItem(string Value, string Label, string? Description = null, object? Tag = null);
public sealed record CompletionRequest(TextSnapshot Snapshot, TextPosition Caret, bool Force, CompletionTrigger Trigger);
public sealed record CompletionResult(IReadOnlyList<CompletionItem> Items, TextRange ReplaceRange);
public enum CompletionTrigger { Typed, Forced, Refresh }

public interface ICompletionProvider
{
    IReadOnlyList<char> TriggerCharacters { get; }
    ValueTask<CompletionResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken);
    EditorCommand Apply(CompletionItem item, CompletionResult result, EditorState state);   // default: replace ReplaceRange with Value
}

public sealed class CompletionController
{
    public CompletionController(TextEditor editor, ICompletionProvider provider, KeybindingRegistry? keys = null);
    public TimeSpan Debounce { get; init; }                   // 20 ms
    public int MaxVisible { get; set; }                       // 5
    public CompletionPresentation Presentation { get; init; } // Inline (default) or Overlay
    public SelectListStyles Styles { get; init; }
    public bool IsOpen { get; }
    public IReadOnlyList<CompletionItem> Items { get; }
    public CompletionItem? SelectedItem { get; }
    public void Open(bool force);
    public void Close();
    public bool Accept();
}
```

Creating the controller attaches it as `TextEditor.Completion`; an editor has at most one. A provider decides everything about the text: where a completion applies (it returns null elsewhere), what the suggestions are, which span of the document each replaces (`ReplaceRange`, usually the word before the caret) and, optionally through `Apply`, what accepting one does:

```csharp
sealed class SlashCommands(string[] commands) : ICompletionProvider
{
    public IReadOnlyList<char> TriggerCharacters { get; } = ['/'];

    public ValueTask<CompletionResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        var text = new char[request.Caret.Offset];
        request.Snapshot.CopyTo(TextRange.FromOffsets(0, text.Length), text);
        var typed = new string(text);
        if (!typed.StartsWith('/') || typed.Contains(' ')) return new((CompletionResult?)null);   // only at the start of a message
        var items = commands.Where(c => c.StartsWith(typed, StringComparison.Ordinal)).Select(c => new CompletionItem(c, c)).ToArray();
        return new(new CompletionResult(items, TextRange.FromOffsets(0, text.Length)));
    }
}

var editor = new TextEditor(new EditorState(new TextDocument("")));
_ = new CompletionController(editor, new SlashCommands(["/model", "/compact", "/theme"])) { MaxVisible = 8 };
```

#### When it asks

- **Typing a trigger character** (one of `TriggerCharacters`) asks after `Debounce`, measured on the application's `TimeProvider`. Every further change restarts the wait and cancels a request that is still running, so a burst of keys makes one call, for the final text.
- **Tab with no popup open** (`Open(force: true)`) asks at once with `Force = true` and `Trigger = Forced`, so the provider may answer where it would not volunteer (file names after plain text). If that answer holds a single suggestion it is applied without showing the popup, as in pi. A read-only editor never opens.
- **While the popup is open** (or waiting for its first answer) every change to the text or the caret (typing, deleting, moving, undo, a paste, a click, an edit made from code followed by a redraw) asks again with `Trigger = Refresh`, keeping the `Force` mode the popup was opened with. A null or empty answer closes the popup.
- `OpenCompletionEffect` (an `EditorEffect` a command can request) runs `Open(force: false)`.

Answers are checked before use. The request carries the document it was made against; if the document or the caret changed while the provider worked, or a newer request has been made, the answer is dropped (the newer request is on its way). `CompletionRequest.Snapshot` is disposed when the provider's task completes, so a provider must not keep it. A provider that throws closes the popup; the exception is not reported.

#### Choosing and applying

The selection starts on the suggestion whose `Value` equals the text being replaced, otherwise on the first whose `Value` starts with it (pi's rule), otherwise on the first. The keys are the actions of `CompletionKeybindings`, offered to the controller before the editor sees them:

| Id | Default | Does |
|---|---|---|
| `completion.up` | `up` | Previous suggestion, wrapping |
| `completion.down` | `down` | Next suggestion, wrapping |
| `completion.accept` | `tab`, `enter` | Apply the selected suggestion |
| `completion.cancel` | `escape` | Close without applying |

They act only while the popup is open, with one exception: when `completion.accept` includes `tab`, Tab opens the popup if none is. Pass a shared `KeybindingRegistry` (on which `CompletionKeybindings.Define` has been called) as the controller's third argument to let users rebind them, as for the [editor's own keys](#key-bindings). Accepting calls the provider's `Apply`, whose default replaces `ReplaceRange` with `Value` and leaves the caret after it; override it to add a space, place the caret inside brackets or run a command. The command is applied to the `EditorState` as one undo step, so Ctrl+Z restores the text before the completion.

If a key that accepts arrives while the popup still shows suggestions for text that has since changed (before the refresh has landed), the popup closes and the key then does what it does with no popup: Enter inserts its newline and Tab asks afresh. Clicking a suggestion applies it, and the editor keeps the keyboard focus throughout.

#### Inline and overlay

`Presentation` chooses where the popup is drawn. `Inline` (the default, and where pi draws it) puts the rows below the text inside the editor's own bounds: the editor measures itself taller by the popup's rows when its parent allows, and otherwise gives the popup the bottom rows of its bounds, always keeping one row of text; give the editor a taller slot to show more. `Overlay` shows the popup as a non-modal [overlay](../concepts/application-model.md#overlays) anchored below the caret cell (`OverlayPlacement.Anchored`), flipped above the caret when there is no room below, moving with the caret as you type; a click outside it, or Escape, closes it. Both show at most `MaxVisible` rows and a `(3/12)` line when there are more.

`CompletionController.Popup` is the control on show (null when closed).
