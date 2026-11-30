// SPDX-License-Identifier: MIT

using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.Editing;

/// <summary>The find and replace bar a <see cref="TextEditor"/> opens with <see cref="TextEditor.ShowFind"/>: a non-modal overlay at the top right of the editor. It searches with
/// <see cref="TextSnapshot.Search"/>, marks every match in the editor, selects the current one and counts them ("2 of 7").
/// Keys: Enter or F3 go to the next match and Shift+Enter or Shift+F3 to the previous; Alt+C, Alt+W and Alt+R toggle case-sensitive, whole-word and regular-expression matching;
/// Tab moves between the find and replace fields; in the replace field Enter replaces the current match and Alt+A replaces them all (one undo step); Escape closes the bar and returns focus to the editor.
/// A replacement is the literal text (no <c>$1</c> expansion).</summary>
public sealed class FindReplaceBar : Control
{
    private const int LabelWidth = 5;
    private const int SuffixWidth = 18;
    private const int MaxWidth = 56;

    private readonly TextEditor _editor;
    private readonly BarInput _find;
    private readonly BarInput _replace;
    private bool _replaceMode;
    private bool _case, _word, _regex;
    private IReadOnlyList<TextRange> _matches = [];
    private int _active = -1;
    private string? _error;
    private long _syncedVersion = -1;
    private OverlayHandle? _handle;

    internal FindReplaceBar(TextEditor editor, bool replace)
    {
        _editor = editor;
        _find = new BarInput(this);
        _replace = new BarInput(this);
        _replaceMode = replace;
        _replace.IsVisible = replace;
        Add(_find);
        Add(_replace);
        Accessibility = new AccessibilityInfo { Role = "search", AccessibleName = "Find and replace" };
    }

    /// <summary>The text being searched for.</summary>
    public string FindText { get => _find.Text; set { _find.Text = value ?? string.Empty; _find.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_find.Text).Count; Refresh(jump: true); } }

    /// <summary>The replacement text.</summary>
    public string ReplaceText { get => _replace.Text; set { _replace.Text = value ?? string.Empty; _replace.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(_replace.Text).Count; Invalidate(); } }

    /// <summary>Whether the replace row is shown.</summary>
    public bool IsReplaceVisible => _replaceMode;

    /// <summary>Whether matching is case-sensitive (Alt+C). Off by default.</summary>
    public bool CaseSensitive { get => _case; set { _case = value; Refresh(jump: false); } }

    /// <summary>Whether a match must be bounded by non-word characters (Alt+W). Off by default.</summary>
    public bool WholeWord { get => _word; set { _word = value; Refresh(jump: false); } }

    /// <summary>Whether <see cref="FindText"/> is a regular expression (Alt+R). Off by default.</summary>
    public bool UseRegex { get => _regex; set { _regex = value; Refresh(jump: false); } }

    /// <summary>Every match of the current search, in document order.</summary>
    public IReadOnlyList<TextRange> Matches => _matches;

    /// <summary>The index of the current match in <see cref="Matches"/>, or -1 when there is none.</summary>
    public int ActiveIndex => _active;

    /// <summary>The text shown for a failed search (an invalid pattern, or a regular expression that timed out), or null.</summary>
    public string? Error => _error;

    internal void Attach(OverlayHandle handle) => _handle = handle;

    internal int DesiredWidth(int editorWidth) => Math.Min(MaxWidth, Math.Max(24, editorWidth));

    internal void SetMode(bool replace, bool focusReplace)
    {
        _replaceMode = replace;
        _replace.IsVisible = replace;
        Application.SetFocus(replace && focusReplace ? _replace : _find);
        Invalidate();
    }

    internal void Prefill(string text)
    {
        _find.Text = text;
        _find.CursorPosition = DotTui.Unicode.GraphemeBreaker.Segment(text).Count;
        _find.SelectionAnchor = 0;
        Refresh(jump: true);
    }

    /// <summary>Re-runs the search if the document changed since it last ran, without moving the selection. Called by the editor before it draws.</summary>
    internal void Sync()
    {
        if (_syncedVersion != _editor.State.Document.Version) Refresh(jump: false);
    }

    /// <summary>Closes the bar, clears the match marks and puts focus back in the editor.</summary>
    public void Close()
    {
        var handle = _handle;
        _handle = null;
        if (handle is null || !IsAttached) return;
        var app = Application;
        handle.Close();
        app.SetFocus(_editor);
    }

    /// <inheritdoc/>
    protected override void OnUnmounted()
    {
        _editor.SetSearch([], null);
        _editor.BarClosed(this);
    }

    private int Rows => 1 + (_replaceMode ? 1 : 0) + (_error is not null ? 1 : 0);

    /// <inheritdoc/>
    protected override DesiredSize MeasureCore(MeasureConstraint available) => new(DesiredWidth(available.MaxWidth is { } w ? (int)w : MaxWidth), Rows);

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds)
    {
        var inputWidth = Math.Max(4, bounds.Width - LabelWidth - SuffixWidth);
        _find.Arrange(new Rect(bounds.X + LabelWidth, bounds.Y, inputWidth, 1));
        _replace.Arrange(_replaceMode ? new Rect(bounds.X + LabelWidth, bounds.Y + 1, inputWidth, 1) : new Rect(bounds.X, bounds.Y, 0, 0));
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        var muted = ThemeStyle(ThemeToken.TextMuted);
        var normal = ThemeStyle(ThemeToken.Text);
        var on = ThemeStyle(ThemeToken.Accent);
        frame.Render(new Text(" Find ", muted), new Rect(Bounds.X, Bounds.Y, LabelWidth, 1));
        var right = Bounds.Right;
        var counter = _matches.Count > 0 ? $"{_active + 1} of {_matches.Count}" : _find.Text.Length > 0 && _error is null ? "No results" : string.Empty;
        frame.Render(new Text(counter.PadLeft(10), muted), new Rect(right - SuffixWidth, Bounds.Y, 10, 1));
        frame.Render(new Text("Aa", _case ? on : muted), new Rect(right - 7, Bounds.Y, 2, 1));
        frame.Render(new Text("W", _word ? on : muted), new Rect(right - 4, Bounds.Y, 1, 1));
        frame.Render(new Text(".*", _regex ? on : muted), new Rect(right - 2, Bounds.Y, 2, 1));
        var y = Bounds.Y + 1;
        if (_replaceMode)
        {
            frame.Render(new Text(" Repl ", muted), new Rect(Bounds.X, y, LabelWidth, 1));
            frame.Render(new Text("Replace", normal), new Rect(right - 11, y, 7, 1));
            frame.Render(new Text("All", normal), new Rect(right - 3, y, 3, 1));
            y++;
        }
        if (_error is not null) frame.Render(new Text(" " + _error, ThemeStyle(ThemeToken.Error)), new Rect(Bounds.X, y, Bounds.Width, 1));
    }

    /// <summary>A left press on a toggle, "Replace" or "All" acts on it.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        var right = Bounds.Right;
        var x = e.Position.X;
        if (e.Position.Y == Bounds.Y)
        {
            if (x >= right - 7 && x < right - 5) { CaseSensitive = !_case; return true; }
            if (x == right - 4) { WholeWord = !_word; return true; }
            if (x >= right - 2) { UseRegex = !_regex; return true; }
        }
        else if (_replaceMode && e.Position.Y == Bounds.Y + 1)
        {
            if (x >= right - 11 && x < right - 4) { ReplaceCurrent(); return true; }
            if (x >= right - 3) { ReplaceAll(); return true; }
        }
        return false;
    }

    /// <summary>Handles the bar's keys before the focused field sees them (Alt chords would otherwise be typed into it).</summary>
    protected internal override bool OnPreviewKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        var shift = e.Modifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape) { Close(); return true; }
        if (e.Key == Key.F3) { Step(shift ? -1 : 1); return true; }
        if (e.Key == Key.Enter)
        {
            if (ReferenceEquals(Application.FocusedControl, _replace) && _replaceMode) ReplaceCurrent(); else Step(shift ? -1 : 1);
            return true;
        }
        if (e.Key == Key.Tab && _replaceMode)
        {
            Application.SetFocus(ReferenceEquals(Application.FocusedControl, _find) ? _replace : _find);
            return true;
        }
        if (e.Key == Key.Character && e.Text is { Length: 1 } text)
        {
            var letter = char.ToLowerInvariant(text[0]);
            if (e.Modifiers.HasFlag(KeyModifiers.Alt))
            {
                switch (letter)
                {
                    case 'c': CaseSensitive = !_case; return true;
                    case 'w': WholeWord = !_word; return true;
                    case 'r': UseRegex = !_regex; return true;
                    case 'a': ReplaceAll(); return true;
                }
            }
            else if (e.Modifiers.HasFlag(KeyModifiers.Control))
            {
                if (letter == 'f') { SetMode(_replaceMode, focusReplace: false); return true; }
                if (letter == 'h') { SetMode(true, focusReplace: true); return true; }
            }
        }
        return false;
    }

    private void OnQueryChanged() => Refresh(jump: true);

    private void Refresh(bool jump)
    {
        var query = _find.Text;
        _error = null;
        var matches = new List<TextRange>();
        if (query.Length > 0)
        {
            try
            {
                using var snapshot = _editor.State.Document.Snapshot();
                var results = snapshot.Search(new SearchQuery(query, _regex, _case, _word));
                foreach (var match in results.Matches) if (match.Range.Length > 0) matches.Add(match.Range);
                if (results.Error is { } error) _error = error.Code == "timeout" ? "Search timed out" : error.Message;
            }
            catch (ArgumentException exception)
            {
                matches.Clear();
                _error = "Invalid pattern: " + exception.Message.Split('\n')[0];
            }
        }
        _syncedVersion = _editor.State.Document.Version;
        _matches = matches;
        var anchor = _editor.State.Selection?.Range.Start.Offset ?? _editor.State.Caret.Position.Offset;
        if (matches.Count == 0) _active = -1;
        else if (jump || _active < 0)
        {
            _active = matches.FindIndex(m => m.Start.Offset >= anchor);
            if (_active < 0) _active = 0;
        }
        else _active = Math.Min(_active, matches.Count - 1);
        _editor.SetSearch(matches, _active >= 0 ? matches[_active] : null);
        if (jump && _active >= 0) _editor.SelectRange(matches[_active]);
        Invalidate();
    }

    private void Step(int direction)
    {
        Sync();
        if (_matches.Count == 0) return;
        _active = _active < 0 ? 0 : (_active + direction + _matches.Count) % _matches.Count;
        _editor.SetSearch(_matches, _matches[_active]);
        _editor.SelectRange(_matches[_active]);
        Invalidate();
    }

    /// <summary>Replaces the current match with <see cref="ReplaceText"/> and moves to the next one. Does nothing when there is no match or the editor is read-only.</summary>
    public void ReplaceCurrent()
    {
        Sync();
        if (_active < 0 || _editor.State.ReadOnly) return;
        var range = _matches[_active];
        _editor.State.Apply(new ReplaceRanges([new TextEdit(range, _replace.Text)]));
        var resume = range.Start.Offset + _replace.Text.Length;
        Refresh(jump: false);
        _active = _matches.ToList().FindIndex(m => m.Start.Offset >= resume);
        if (_active < 0 && _matches.Count > 0) _active = 0;
        if (_active >= 0) { _editor.SetSearch(_matches, _matches[_active]); _editor.SelectRange(_matches[_active]); }
        Invalidate();
    }

    /// <summary>Replaces every match with <see cref="ReplaceText"/> in one undo step. Does nothing when there are no matches or the editor is read-only.</summary>
    public void ReplaceAll()
    {
        Sync();
        if (_matches.Count == 0 || _editor.State.ReadOnly) return;
        var replacement = _replace.Text;
        _editor.State.Apply(new ReplaceRanges(_matches.Select(m => new TextEdit(m, replacement)).ToArray()));
        Refresh(jump: false);
    }

    private sealed class BarInput(FindReplaceBar owner) : TextInput
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            var before = Text;
            var handled = base.OnKey(e);
            if (handled && !ReferenceEquals(Text, before) && Text != before && ReferenceEquals(this, owner._find)) owner.OnQueryChanged();
            return handled;
        }
    }
}
