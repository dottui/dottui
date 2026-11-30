// SPDX-License-Identifier: MIT

using DotTui.Input;

namespace DotTui.Editing;

/// <summary>The action ids of a text editor and their default keys, registered with a <see cref="KeybindingRegistry"/> by <see cref="Define(KeybindingRegistry)"/>. An application that wants to rebind editor keys (or share one set of
/// bindings between several editors) calls <see cref="Define(KeybindingRegistry)"/> on its registry, applies the user's overrides, and gives the registry to each <see cref="TextEditor"/> through an <see cref="EditorKeymap"/>.
/// A movement id also matches with Shift held, which extends the selection; <see cref="NewLine"/>, <see cref="DeleteCharBackward"/> and <see cref="DeleteCharForward"/> also match with Shift held (and ignore it).</summary>
public static class EditorKeybindings
{
    /// <summary><c>editor.cursorLeft</c>: one grapheme left. Default <c>left</c>.</summary>
    public const string CursorLeft = "editor.cursorLeft";
    /// <summary><c>editor.cursorRight</c>: one grapheme right. Default <c>right</c>.</summary>
    public const string CursorRight = "editor.cursorRight";
    /// <summary><c>editor.cursorUp</c>: one visual row up. Default <c>up</c>.</summary>
    public const string CursorUp = "editor.cursorUp";
    /// <summary><c>editor.cursorDown</c>: one visual row down. Default <c>down</c>.</summary>
    public const string CursorDown = "editor.cursorDown";
    /// <summary><c>editor.cursorWordLeft</c>: to the start of the previous word. Default <c>ctrl+left</c>, <c>alt+left</c>.</summary>
    public const string CursorWordLeft = "editor.cursorWordLeft";
    /// <summary><c>editor.cursorWordRight</c>: to the end of the next word. Default <c>ctrl+right</c>, <c>alt+right</c>.</summary>
    public const string CursorWordRight = "editor.cursorWordRight";
    /// <summary><c>editor.cursorLineStart</c>: to the start of the logical line. Default <c>home</c>.</summary>
    public const string CursorLineStart = "editor.cursorLineStart";
    /// <summary><c>editor.cursorLineEnd</c>: to the end of the logical line. Default <c>end</c>.</summary>
    public const string CursorLineEnd = "editor.cursorLineEnd";
    /// <summary><c>editor.pageUp</c>: one page of rows up. Default <c>pageUp</c>.</summary>
    public const string PageUp = "editor.pageUp";
    /// <summary><c>editor.pageDown</c>: one page of rows down. Default <c>pageDown</c>.</summary>
    public const string PageDown = "editor.pageDown";
    /// <summary><c>editor.documentStart</c>: to the start of the document. Default <c>ctrl+home</c>.</summary>
    public const string DocumentStart = "editor.documentStart";
    /// <summary><c>editor.documentEnd</c>: to the end of the document. Default <c>ctrl+end</c>.</summary>
    public const string DocumentEnd = "editor.documentEnd";
    /// <summary><c>editor.deleteCharBackward</c>: delete the grapheme before the caret. Default <c>backspace</c>.</summary>
    public const string DeleteCharBackward = "editor.deleteCharBackward";
    /// <summary><c>editor.deleteCharForward</c>: delete the grapheme after the caret. Default <c>delete</c>.</summary>
    public const string DeleteCharForward = "editor.deleteCharForward";
    /// <summary><c>editor.deleteWordBackward</c>: kill the word before the caret. Default <c>ctrl+backspace</c>, <c>alt+backspace</c>, <c>ctrl+w</c>.</summary>
    public const string DeleteWordBackward = "editor.deleteWordBackward";
    /// <summary><c>editor.deleteWordForward</c>: kill the word after the caret. Default <c>ctrl+delete</c>, <c>alt+d</c>.</summary>
    public const string DeleteWordForward = "editor.deleteWordForward";
    /// <summary><c>editor.deleteToLineStart</c>: kill from the start of the line to the caret. Default <c>ctrl+u</c>.</summary>
    public const string DeleteToLineStart = "editor.deleteToLineStart";
    /// <summary><c>editor.deleteToLineEnd</c>: kill from the caret to the end of the line. Default <c>ctrl+k</c>.</summary>
    public const string DeleteToLineEnd = "editor.deleteToLineEnd";
    /// <summary><c>editor.yank</c>: insert the newest kill ring entry. Default <c>ctrl+y</c>.</summary>
    public const string Yank = "editor.yank";
    /// <summary><c>editor.yankPop</c>: replace the yanked text with the next older entry. Default <c>alt+y</c>.</summary>
    public const string YankPop = "editor.yankPop";
    /// <summary><c>editor.undo</c>: undo the last edit. Default <c>ctrl+z</c>.</summary>
    public const string Undo = "editor.undo";
    /// <summary><c>editor.redo</c>: redo the last undone edit. Default <c>ctrl+shift+z</c>.</summary>
    public const string Redo = "editor.redo";
    /// <summary><c>editor.selectAll</c>: select the whole document. Default <c>ctrl+a</c>.</summary>
    public const string SelectAll = "editor.selectAll";
    /// <summary><c>editor.copy</c>: copy the selection to the clipboard (only while text is selected). Default <c>ctrl+c</c>.</summary>
    public const string Copy = "editor.copy";
    /// <summary><c>editor.cut</c>: cut the selection to the clipboard (only while text is selected). Default <c>ctrl+x</c>.</summary>
    public const string Cut = "editor.cut";
    /// <summary><c>editor.paste</c>: paste from the clipboard. Default <c>ctrl+v</c>.</summary>
    public const string Paste = "editor.paste";
    /// <summary><c>editor.newLine</c>: break the line. Default <c>enter</c>.</summary>
    public const string NewLine = "editor.newLine";
    /// <summary><c>editor.find</c>: open the find bar. Default <c>ctrl+f</c>.</summary>
    public const string Find = "editor.find";
    /// <summary><c>editor.replace</c>: open the find and replace bar. Default <c>ctrl+h</c>.</summary>
    public const string Replace = "editor.replace";

    // Every definition, in the order the keymap tries them.
    private static readonly KeybindingDefinition[] Definitions =
    [
        Define(CursorLeft, "Move the caret one character left", "left"),
        Define(CursorRight, "Move the caret one character right", "right"),
        Define(CursorUp, "Move the caret up one row", "up"),
        Define(CursorDown, "Move the caret down one row", "down"),
        Define(CursorWordLeft, "Move the caret to the start of the previous word", "ctrl+left", "alt+left"),
        Define(CursorWordRight, "Move the caret to the end of the next word", "ctrl+right", "alt+right"),
        Define(CursorLineStart, "Move the caret to the start of the line", "home"),
        Define(CursorLineEnd, "Move the caret to the end of the line", "end"),
        Define(PageUp, "Move the caret up one page", "pageUp"),
        Define(PageDown, "Move the caret down one page", "pageDown"),
        Define(DocumentStart, "Move the caret to the start of the document", "ctrl+home"),
        Define(DocumentEnd, "Move the caret to the end of the document", "ctrl+end"),
        Define(DeleteCharBackward, "Delete the character before the caret", "backspace"),
        Define(DeleteCharForward, "Delete the character after the caret", "delete"),
        Define(DeleteWordBackward, "Delete the word before the caret", "ctrl+backspace", "alt+backspace", "ctrl+w"),
        Define(DeleteWordForward, "Delete the word after the caret", "ctrl+delete", "alt+d"),
        Define(DeleteToLineStart, "Delete to the start of the line", "ctrl+u"),
        Define(DeleteToLineEnd, "Delete to the end of the line", "ctrl+k"),
        Define(Yank, "Insert the most recently deleted text", "ctrl+y"),
        Define(YankPop, "Replace the yanked text with the previous deletion", "alt+y"),
        Define(Undo, "Undo", "ctrl+z"),
        Define(Redo, "Redo", "ctrl+shift+z"),
        Define(SelectAll, "Select all", "ctrl+a"),
        Define(Copy, "Copy the selection", "ctrl+c"),
        Define(Cut, "Cut the selection", "ctrl+x"),
        Define(Paste, "Paste", "ctrl+v"),
        Define(NewLine, "Insert a line break", "enter"),
        Define(Find, "Find", "ctrl+f"),
        Define(Replace, "Find and replace", "ctrl+h"),
    ];

    private static KeybindingDefinition Define(string id, string description, params string[] keys) =>
        new(id, keys.Select(KeyChord.Parse).ToArray(), description);

    /// <summary>Every editor action id, in the order a key event is tried against them.</summary>
    internal static IEnumerable<string> Ids => Definitions.Select(definition => definition.Id);

    /// <summary>Registers every editor action and its default keys with <paramref name="registry"/>, replacing earlier definitions of the same ids (an override set on the registry keeps applying).</summary>
    /// <param name="registry">The registry to define the ids in.</param>
    public static void Define(KeybindingRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var definition in Definitions) registry.Define(definition);
    }

    internal static KeybindingRegistry CreateRegistry()
    {
        var registry = new KeybindingRegistry([]);
        Define(registry);
        return registry;
    }
}

/// <summary>Turns a key event into the <see cref="EditorCommand"/> it stands for, through the action ids of <see cref="EditorKeybindings"/> in a <see cref="KeybindingRegistry"/>: it asks the registry which action
/// the key is bound to, so a rebound or disabled action changes what the editor does. Movement actions also match with Shift held and then extend the selection; the word and line deletes are <see cref="Kill"/>s.
/// Printable keys (typed characters and Space, with no Control, Alt, Super, Hyper or Meta held) become <see cref="InsertText"/> whatever the registry says, so rebinding never loses typing.</summary>
public sealed class EditorKeymap(KeybindingRegistry registry)
{
    private const KeyModifiers NonTextModifiers = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Super | KeyModifiers.Hyper | KeyModifiers.Meta;

    /// <summary>The registry whose <c>editor.*</c> ids this keymap reads.</summary>
    public KeybindingRegistry Registry { get; } = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>Finds the editor action a key is bound to.</summary>
    /// <param name="e">The key event. A release never matches.</param>
    /// <param name="extendSelection">True when the key matched only after dropping Shift from a movement action, which then extends the selection.</param>
    /// <returns>The action id (one of the <see cref="EditorKeybindings"/> constants), or null when the key is bound to none of them.</returns>
    public string? ActionFor(KeyEvent e, out bool extendSelection)
    {
        ArgumentNullException.ThrowIfNull(e);
        extendSelection = false;
        foreach (var id in EditorKeybindings.Ids)
            if (Registry.Matches(e, id)) return id;
        if (!e.Modifiers.HasFlag(KeyModifiers.Shift)) return null;
        var unshifted = e with { Modifiers = e.Modifiers & ~KeyModifiers.Shift };
        foreach (var id in EditorKeybindings.Ids)
        {
            var movement = IsMovement(id);
            if ((movement || id is EditorKeybindings.NewLine or EditorKeybindings.DeleteCharBackward or EditorKeybindings.DeleteCharForward) && Registry.Matches(unshifted, id))
            {
                extendSelection = movement;
                return id;
            }
        }
        return null;
    }

    /// <summary>The command a key event stands for in <paramref name="state"/>.</summary>
    /// <param name="e">The key event.</param>
    /// <param name="state">The editor the key is for. The default mapping does not depend on it.</param>
    /// <param name="pageSize">How many rows PageUp and PageDown move (a <see cref="Move.PageSize"/>).</param>
    /// <returns>The command, or null when the key is not an editing key: the clipboard, find and replace actions (which need the host) and everything unbound.</returns>
    public EditorCommand? Map(KeyEvent e, EditorState state, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(state);
        if (e.Action == KeyAction.Release) return null;
        if (ActionFor(e, out var extend) is { } id)
            return Command(id, extend, pageSize);
        if ((e.Modifiers & NonTextModifiers) != 0) return null;
        return e.Key switch
        {
            Key.Space => new InsertText(" "),
            Key.Character when !string.IsNullOrEmpty(e.Text) => new InsertText(e.Text),
            _ => null,
        };
    }

    private static bool IsMovement(string id) => id is EditorKeybindings.CursorLeft or EditorKeybindings.CursorRight or EditorKeybindings.CursorUp or EditorKeybindings.CursorDown
        or EditorKeybindings.CursorWordLeft or EditorKeybindings.CursorWordRight or EditorKeybindings.CursorLineStart or EditorKeybindings.CursorLineEnd
        or EditorKeybindings.PageUp or EditorKeybindings.PageDown or EditorKeybindings.DocumentStart or EditorKeybindings.DocumentEnd;

    private static EditorCommand? Command(string id, bool extend, int pageSize) => id switch
    {
        EditorKeybindings.CursorLeft => new Move(MoveDirection.Left, extend),
        EditorKeybindings.CursorRight => new Move(MoveDirection.Right, extend),
        EditorKeybindings.CursorUp => new Move(MoveDirection.Up, extend),
        EditorKeybindings.CursorDown => new Move(MoveDirection.Down, extend),
        EditorKeybindings.CursorWordLeft => new Move(MoveDirection.WordLeft, extend),
        EditorKeybindings.CursorWordRight => new Move(MoveDirection.WordRight, extend),
        EditorKeybindings.CursorLineStart => new Move(MoveDirection.Home, extend),
        EditorKeybindings.CursorLineEnd => new Move(MoveDirection.End, extend),
        EditorKeybindings.PageUp => new Move(MoveDirection.PageUp, extend, Math.Max(1, pageSize)),
        EditorKeybindings.PageDown => new Move(MoveDirection.PageDown, extend, Math.Max(1, pageSize)),
        EditorKeybindings.DocumentStart => new Move(MoveDirection.DocumentStart, extend),
        EditorKeybindings.DocumentEnd => new Move(MoveDirection.DocumentEnd, extend),
        EditorKeybindings.DeleteCharBackward => new Delete(DeleteDirection.Backward),
        EditorKeybindings.DeleteCharForward => new Delete(DeleteDirection.Forward),
        EditorKeybindings.DeleteWordBackward => new Kill(DeleteDirection.WordBackward),
        EditorKeybindings.DeleteWordForward => new Kill(DeleteDirection.WordForward),
        EditorKeybindings.DeleteToLineStart => new Kill(DeleteDirection.ToLineStart),
        EditorKeybindings.DeleteToLineEnd => new Kill(DeleteDirection.ToLineEnd),
        EditorKeybindings.Yank => new Yank(),
        EditorKeybindings.YankPop => new YankPop(),
        EditorKeybindings.Undo => new Undo(),
        EditorKeybindings.Redo => new Redo(),
        EditorKeybindings.SelectAll => new SelectAll(),
        EditorKeybindings.NewLine => new InsertText("\n"),
        _ => null, // copy, cut, paste, find and replace need the host
    };
}
