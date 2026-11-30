// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using DotTui.Editing;
using DotTui.Styling;
using DotTui.Input;

namespace DotTui.Widgets;

/// <summary>A container that stacks its children vertically; see <see cref="FlexArrange"/> for the distribution rules.</summary>
public sealed class Column : Control
{
    /// <summary>Creates an empty column.</summary>
    public Column() { }
    /// <summary>Creates a column and adds each of <paramref name="children"/> in order.</summary>
    /// <param name="children">Children to add via <see cref="Control.Add(Control)"/>.</param>
    public Column(IEnumerable<Control> children) { foreach (var child in children) Add(child); }
    /// <summary>Measures the vertical stack via <see cref="FlexArrange.Measure"/>.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The column's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => FlexArrange.Measure(this, Axis.Vertical, available);
    /// <summary>Distributes <paramref name="bounds"/> among children top-to-bottom via <see cref="FlexArrange.Arrange"/>.</summary>
    /// <param name="bounds">The rectangle this column occupies.</param>
    protected override void ArrangeCore(Rect bounds) => FlexArrange.Arrange(this, bounds, Axis.Vertical);
}

/// <summary>A container that lays out its children horizontally; see <see cref="FlexArrange"/> for the distribution rules.</summary>
public sealed class Row : Control
{
    /// <summary>Creates an empty row.</summary>
    public Row() { }
    /// <summary>Creates a row and adds each of <paramref name="children"/> in order.</summary>
    /// <param name="children">Children to add via <see cref="Control.Add(Control)"/>.</param>
    public Row(IEnumerable<Control> children) { foreach (var child in children) Add(child); }
    /// <summary>Measures the horizontal row via <see cref="FlexArrange.Measure"/>.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The row's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => FlexArrange.Measure(this, Axis.Horizontal, available);
    /// <summary>Distributes <paramref name="bounds"/> among children left-to-right via <see cref="FlexArrange.Arrange"/>.</summary>
    /// <param name="bounds">The rectangle this row occupies.</param>
    protected override void ArrangeCore(Rect bounds) => FlexArrange.Arrange(this, bounds, Axis.Horizontal);
}

/// <summary>A single-line static text display; renders through the immediate-mode <see cref="DotTui.Widgets.Text"/> widget.</summary>
public class Label : Control
{
    /// <summary>The text drawn by this label.</summary>
    public string Text { get; set; } = string.Empty;
    /// <summary>Binds <see cref="Text"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly BindableProperty<Label, string> TextProperty = new(static (c, v) => c.Text = v);
    /// <summary>Creates an empty label.</summary>
    public Label() { }
    /// <summary>Creates a label with initial text.</summary>
    /// <param name="text">The text to display.</param>
    public Label(string text) => Text = text;
    /// <summary>Requests exactly the display width of <see cref="Text"/>, one row tall.</summary>
    /// <param name="a">The space the parent can offer (unused; a label never wraps or truncates on measure).</param>
    /// <returns>The label's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(new TextLayout(Text).DisplayWidth, 1);
    /// <summary>Draws <see cref="Text"/> via the <see cref="DotTui.Widgets.Text"/> widget.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame) => frame.Render(new Text(Text, ThemeStyle(ThemeToken.Text)), Bounds);
}

/// <summary>A focusable push-button: activates <see cref="Command"/> on Enter/Space or a left-click release, and renders through the immediate-mode <see cref="ButtonWidget"/>.</summary>
public class Button : Control
{
    /// <summary>The button's label text.</summary>
    public string Text { get; set; } = "Button";
    /// <summary>Binds <see cref="Text"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly BindableProperty<Button, string> TextProperty = new(static (c, v) => c.Text = v);
    /// <summary>The command run by <see cref="ActivateAsync"/>; null means the button does nothing when activated.</summary>
    public Command? Command { get; set; }
    /// <summary>Creates a focusable button with the default label.</summary>
    public Button() => Focusable = true;
    /// <summary>Creates a focusable button.</summary>
    /// <param name="text">The label text.</param>
    /// <param name="command">The command to run on activation.</param>
    public Button(string text, Command? command = null) { Text = text; Command = command; Focusable = true; }
    /// <summary>Requests <see cref="Text"/>'s length plus 4 columns (for the surrounding brackets), one row tall.</summary>
    /// <param name="a">The space the parent can offer (unused; a button never wraps or truncates on measure).</param>
    /// <returns>The button's desired size.</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint a) => new(Text.Length + 4, 1);
    /// <summary>Draws the button via the <see cref="ButtonWidget"/> widget.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame) => frame.Render(new ButtonWidget(Text) { Style = ThemeStyle(IsAttached && ReferenceEquals(Application.FocusedControl, this) ? ThemeToken.Focus : ThemeToken.Text) }, Bounds);
    /// <summary>Runs <see cref="Command"/>, if any.</summary>
    /// <param name="token">Forwarded to <see cref="Command.TryExecuteAsync"/>.</param>
    /// <returns>True if a command ran; false if <see cref="Command"/> is null or declined to run.</returns>
    public ValueTask<bool> ActivateAsync(CancellationToken token = default) => Command?.TryExecuteAsync(token) ?? ValueTask.FromResult(false);
    /// <summary>Calls <see cref="ActivateAsync"/> on Enter/Space press.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True if the key was handled.</returns>
    protected internal override bool OnKey(KeyEvent e) { if (!IsActivationKey(e)) return false; _ = ActivateAsync(); Invalidate(); return true; }
    /// <summary>Calls <see cref="ActivateAsync"/> on a left-button release.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True if the event was handled.</returns>
    protected internal override bool OnMouse(MouseEvent e) { if (e.Action != MouseAction.Release || e.Button != MouseButton.Left) return false; _ = ActivateAsync(); Invalidate(); return true; }
}

/// <summary>A focusable single-line text field with grapheme-aware cursor movement and editing; see <see cref="CursorPosition"/> for the indexing contract.</summary>
public class TextInput : Control
{
    /// <summary>The field's current text; external mutation (e.g. via a binding) is reflected immediately. Raises <see cref="TextChanged"/> when it changes.</summary>
    public string Text { get => _text; set { if (string.Equals(_text, value, StringComparison.Ordinal)) return; _text = value; Invalidate(); TextChanged?.Invoke(value); } }
    private string _text = string.Empty;
    /// <summary>Raised when <see cref="Text"/> changes, with the new value.</summary>
    public event Action<string>? TextChanged;
    /// <summary>Binds <see cref="Text"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<TextInput, string> TextProperty = new(static (c, v) => c.Text = v, static c => c.Text, static (c, h) => c.TextChanged += h, static (c, h) => c.TextChanged -= h);
    /// <summary>When true, the displayed text is masked as one <c>*</c> per grapheme (not per UTF-16 char), and cursor placement uses that fixed width instead of each grapheme's real display width.</summary>
    public bool Password { get; init; }
    /// <summary>Blocks all edits while true; <see cref="OnKey"/> still moves the cursor.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>When true, Tab inserts a literal tab character; when false, Tab is left unhandled here so it reaches <see cref="DotTui.Application"/>'s focus-traversal fallback.</summary>
    public bool AcceptsTab { get; init; }

    private EditorKeymap? _keymap;
    /// <summary>Maps keys to editing commands through the <c>editor.*</c> actions of <see cref="EditorKeybindings"/>, as <see cref="TextEditor.Keymap"/> does for the multi-line editor: each field gets a private registry with
    /// the default keys unless you pass an <see cref="EditorKeymap"/> over a shared <see cref="KeybindingRegistry"/>. Up, Down, PageUp, PageDown, new line, find and replace mean nothing in a single line and are left unhandled.
    /// Must be set when the field is created.</summary>
    public EditorKeymap Keymap
    {
        get => _keymap ??= new EditorKeymap(EditorKeybindings.CreateRegistry());
        init => _keymap = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The ring that Ctrl+W, Ctrl+U, Ctrl+K and the other kills fill and Ctrl+Y reads; a new ring per field by default. Pass one <see cref="KillRing"/> to several fields (and editors) to share it. A password field
    /// never puts text in a ring: its kills are plain deletes and Ctrl+Y does nothing there.</summary>
    public KillRing KillRing { get; init; } = new();

    // The editing engine behind the field: a one-line document that mirrors Text (rebuilt, and its undo history dropped, whenever Text is changed from outside), with typing grouped per word as in pi.
    // CursorPosition and SelectionAnchor stay the public truth; they are pushed into the state before each command and read back after it.
    private EditorState? _state;
    private string _syncedText = string.Empty;

    /// <summary>Grapheme-cluster index into <see cref="Text"/> (never a UTF-16 char offset), clamped to
    /// <c>[0, grapheme count]</c> on every access so external mutation of <see cref="Text"/> can never
    /// leave it pointing mid-cluster or past the end.</summary>
    public int CursorPosition { get; set; }

    /// <summary>The grapheme index the current selection started from, or null for no selection. The selection spans this index and <see cref="CursorPosition"/>; it is empty when they are equal.</summary>
    public int? SelectionAnchor { get; set; }

    /// <summary>True when <see cref="SelectionAnchor"/> and <see cref="CursorPosition"/> differ.</summary>
    private bool HasSelection => SelectionAnchor is { } anchor && anchor != CursorPosition;

    /// <summary>The selected text, or an empty string when nothing is selected. Valid for password fields too, but they never copy or cut it.</summary>
    public string SelectedText
    {
        get
        {
            if (!HasSelection) return string.Empty;
            var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(Text);
            var from = Math.Clamp(Math.Min(SelectionAnchor!.Value, CursorPosition), 0, graphemes.Count);
            var to = Math.Clamp(Math.Max(SelectionAnchor!.Value, CursorPosition), 0, graphemes.Count);
            return string.Concat(graphemes.Skip(from).Take(to - from));
        }
    }

    /// <summary>Creates a focusable text field.</summary>
    public TextInput() => Focusable = true;

    /// <summary>Requests at least 1 column, or the offered width if wider.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The field's desired size (always 1 row tall).</returns>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(Math.Max(1, available.MaxWidth ?? 10), 1);

    /// <summary>Draws the (optionally masked) text and, when this field is the application's <see cref="Application.FocusedControl"/>, places the terminal cursor at <see cref="CursorPosition"/>'s on-screen column.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected override void RenderCore(Frame frame)
    {
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(Text);
        var displayText = Password ? new string('*', graphemes.Count) : Text;
        frame.Render(new Text(displayText, ThemeStyle(ThemeToken.Text)), Bounds);
        var focused = IsAttached && ReferenceEquals(Application.FocusedControl, this);
        if (SelectionAnchor is { } anchor)
        {
            var from = Math.Clamp(Math.Min(anchor, CursorPosition), 0, graphemes.Count);
            var to = Math.Clamp(Math.Max(anchor, CursorPosition), 0, graphemes.Count);
            if (to > from)
            {
                var startColumn = ColumnOf(graphemes, from);
                var width = Math.Min(ColumnOf(graphemes, to) - startColumn, Bounds.Width - startColumn);
                if (width > 0)
                {
                    var selected = Password ? new string('*', to - from) : string.Concat(graphemes.Skip(from).Take(to - from));
                    frame.Render(new Text(selected, ThemeStyle(focused ? ThemeToken.Selection : ThemeToken.SelectionInactive)), new Rect(Bounds.X + startColumn, Bounds.Y, width, 1));
                }
            }
        }
        if (focused) frame.SetCursor(new Point(Bounds.X + ColumnOf(graphemes, Math.Clamp(CursorPosition, 0, graphemes.Count)), Bounds.Y));
    }

    private int ColumnOf(IReadOnlyList<string> graphemes, int index)
    {
        var column = 0;
        for (var i = 0; i < index && i < graphemes.Count; i++) column += Password ? 1 : new TextLayout(graphemes[i]).DisplayWidth;
        return column;
    }

    private int IndexAtColumn(IReadOnlyList<string> graphemes, int column)
    {
        var x = 0;
        for (var i = 0; i < graphemes.Count; i++)
        {
            x += Password ? 1 : new TextLayout(graphemes[i]).DisplayWidth;
            if (column < x) return i;
        }
        return graphemes.Count;
    }

    /// <summary>Handles cursor movement (Left/Right/Home/End, the word moves and Ctrl+Home/End, extended into a selection with Shift), editing (Backspace/Delete, typed characters/Space, the word and line kills Ctrl+W/Ctrl+U/Ctrl+K/Alt+D, Ctrl+Y and Alt+Y yank, Ctrl+Z and Ctrl+Shift+Z undo and redo, typing undone a word at a time), the clipboard chords (Ctrl+A select all, Ctrl+C copy, Ctrl+X cut, Ctrl+V paste) and Tab when <see cref="AcceptsTab"/> allows it; the keys are those of <see cref="Keymap"/>. All editing is skipped while <see cref="ReadOnly"/>. Ctrl+C is handled only while text is selected, so the application's own Ctrl+C fallback still works otherwise. Password fields never copy, cut or kill into a ring. Only key-press actions are handled.</summary>
    /// <param name="e">The key event.</param>
    /// <returns>True if the key was handled.</returns>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(Text);
        CursorPosition = Math.Clamp(CursorPosition, 0, graphemes.Count);
        if (SelectionAnchor is { } a) SelectionAnchor = Math.Clamp(a, 0, graphemes.Count);
        if (e.Key == Key.Tab)
        {
            if (!AcceptsTab) return false;
            if (!ReadOnly) Edit(new InsertText("\t"));
            return true;
        }
        switch (Keymap.ActionFor(e, out _))
        {
            case EditorKeybindings.Copy: return CopySelection(cut: false);
            case EditorKeybindings.Cut: return CopySelection(cut: true);
            case EditorKeybindings.Paste: _ = PasteAsync(); return true;
            case EditorKeybindings.CursorUp or EditorKeybindings.CursorDown or EditorKeybindings.PageUp or EditorKeybindings.PageDown or EditorKeybindings.NewLine or EditorKeybindings.Find or EditorKeybindings.Replace:
                return false;
        }
        if (Keymap.Map(e, EnsureState(), 1) is not { } command) return false;
        if (Password)
        {
            if (command is Yank or YankPop) return false;
            if (command is Kill kill) command = new Delete(kill.Direction);
        }
        if (command is InsertText insert) command = insert with { Text = insert.Text.ReplaceLineEndings(" ") };
        if (command is Move { ExtendSelection: false, Direction: MoveDirection.Left or MoveDirection.Right } collapse && HasSelection)
        {
            var edge = collapse.Direction == MoveDirection.Left ? Math.Min(SelectionAnchor!.Value, CursorPosition) : Math.Max(SelectionAnchor!.Value, CursorPosition);
            command = new SetCaret(new TextCaret(new TextPosition(OffsetOf(graphemes, edge))));
        }
        Edit(command);
        return true;
    }

    private EditorState EnsureState()
    {
        if (_state is not null && string.Equals(_syncedText, Text, StringComparison.Ordinal)) return _state;
        _state?.Dispose();
        _syncedText = Text;
        return _state = new EditorState(new TextDocument(Text)) { ReadOnly = ReadOnly, Coalescing = UndoCoalescing.PerWord, KillRing = KillRing };
    }

    // Applies a command to the state (after pushing the caret and selection into it) and reads the text, caret and selection back into the public properties.
    private void Edit(EditorCommand command)
    {
        var state = EnsureState();
        SyncCaret(state, DotTui.Unicode.GraphemeBreaker.Segment(Text));
        state.Apply(command);
        var text = state.Document.GetText();
        if (!string.Equals(text, Text, StringComparison.Ordinal))
        {
            _syncedText = text;
            Text = text;
        }
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(text);
        CursorPosition = IndexOf(graphemes, state.Caret.Position.Offset);
        SelectionAnchor = state.Selection is { } selection && selection.Anchor != selection.Active ? IndexOf(graphemes, selection.Anchor.Offset) : null;
        Invalidate();
    }

    // The state's caret and selection are only touched when they differ from the properties, so a run of kills (or a yank then a yank-pop) is not broken by the sync itself.
    private void SyncCaret(EditorState state, IReadOnlyList<string> graphemes)
    {
        var caret = OffsetOf(graphemes, CursorPosition);
        int? anchor = HasSelection ? OffsetOf(graphemes, SelectionAnchor!.Value) : null;
        var current = state.Selection is { } s && s.Anchor != s.Active ? s : (TextSelection?)null;
        var inSync = state.Caret.Position.Offset == caret &&
            (anchor is null ? current is null : current is { } c && c.Anchor.Offset == anchor && c.Active.Offset == caret);
        if (inSync) return;
        state.Apply(new SetCaret(new TextCaret(new TextPosition(anchor ?? caret))));
        if (anchor is not null) state.Apply(new SetCaret(new TextCaret(new TextPosition(caret)), ExtendSelection: true));
    }

    private static int OffsetOf(IReadOnlyList<string> graphemes, int index)
    {
        var offset = 0;
        for (var i = 0; i < index && i < graphemes.Count; i++) offset += graphemes[i].Length;
        return offset;
    }

    private static int IndexOf(IReadOnlyList<string> graphemes, int offset)
    {
        var covered = 0;
        for (var i = 0; i < graphemes.Count; i++)
        {
            if (covered >= offset) return i;
            covered += graphemes[i].Length;
        }
        return graphemes.Count;
    }

    /// <summary>Selects with the mouse: a press places the cursor (focusing the field), dragging extends the selection even outside the field, a double click selects the word under the pointer and a triple click selects everything.</summary>
    /// <param name="e">The mouse event.</param>
    /// <returns>True if the event was handled.</returns>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Drag or MouseAction.Release)) return false;
        if (e.Action == MouseAction.Release) { ReleasePointer(); return true; }
        var graphemes = DotTui.Unicode.GraphemeBreaker.Segment(Text);
        var index = IndexAtColumn(graphemes, e.Position.X - Bounds.X);
        if (e.Action == MouseAction.Drag) { CursorPosition = index; Invalidate(); return true; }
        Application.SetFocus(this);
        CapturePointer();
        switch (e.ClickCount)
        {
            case 2 when graphemes.Count > 0:
                (SelectionAnchor, CursorPosition) = DotTui.Unicode.WordBoundaries.WordAt(graphemes, index);
                break;
            case >= 3:
                SelectionAnchor = 0; CursorPosition = graphemes.Count;
                break;
            default:
                if (e.Modifiers.HasFlag(KeyModifiers.Shift)) SelectionAnchor ??= CursorPosition; else SelectionAnchor = index;
                CursorPosition = index;
                break;
        }
        Invalidate();
        return true;
    }

    private bool CopySelection(bool cut)
    {
        if (Password || !HasSelection) return false;
        _ = WriteClipboardAsync(SelectedText);
        if (cut && !ReadOnly) Edit(new Delete(DeleteDirection.Selection));
        return true;
    }

    private async Task WriteClipboardAsync(string text)
    {
        try { await Application.Clipboard.WriteTextAsync(text); }
        catch (ObjectDisposedException) { }
    }

    private async Task PasteAsync()
    {
        DotTui.Terminal.ClipboardResult result;
        try { result = await Application.Clipboard.ReadTextAsync(); }
        catch (ObjectDisposedException) { return; }
        if (ReadOnly || result.Status != DotTui.Terminal.ClipboardStatus.Success || string.IsNullOrEmpty(result.Text)) return;
        Edit(new InsertText(result.Text.ReplaceLineEndings(" "), InsertKind.Paste));
    }
}
