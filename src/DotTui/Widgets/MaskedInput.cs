// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>A single-row field that only accepts text fitting a <see cref="Mask"/>. Each mask character is either a slot the user fills or a literal that is always shown: <c>0</c> a required digit, <c>9</c> an optional digit, <c>L</c> a required letter, <c>?</c> an optional letter, <c>A</c> a required letter or digit, <c>a</c> an optional letter or digit, <c>\</c> makes the next mask character a literal, and any other character is a literal. Empty slots show <see cref="PromptChar"/>. The cursor moves from slot to slot and so never rests on a literal; typing overwrites the slot at the cursor and moves on, keys that do not fit the slot are ignored, Backspace clears the previous slot and Delete the current one, and pasting (Ctrl+V) fills slots in order from the cursor, discarding characters that do not fit. Digits are the ASCII digits 0 to 9; letters are any Unicode letter.</summary>
public sealed class MaskedInput : Control
{
    private readonly record struct Element(char Literal, char Spec)
    {
        public bool IsSlot => Spec != '\0';
        public bool IsRequired => Spec is '0' or 'L' or 'A';
    }

    private Element[] _elements = [];
    private char[] _entered = [];
    private int[] _slotElements = [];
    private string _mask = string.Empty;
    private char _prompt = '_';
    private int _cursor;

    /// <summary>Creates a field with an empty mask (nothing to edit); set <see cref="Mask"/> before use.</summary>
    public MaskedInput()
    {
        Focusable = true;
        Accessibility = new AccessibilityInfo { Role = "textbox" };
    }

    /// <summary>The mask, in the language described on the type. Setting it discards whatever was entered.</summary>
    public string Mask
    {
        get => _mask;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var before = RawValue;
            _mask = value;
            Parse(value);
            _cursor = 0;
            Invalidate();
            RaiseIfChanged(before);
        }
    }

    /// <summary>The character shown in an empty slot. Defaults to <c>_</c>.</summary>
    public char PromptChar
    {
        get => _prompt;
        set { _prompt = value; Invalidate(); }
    }

    /// <summary>The field as displayed: literals, entered characters and <see cref="PromptChar"/> for each empty slot.</summary>
    public string Text
    {
        get
        {
            var builder = new StringBuilder(_elements.Length);
            for (var i = 0; i < _elements.Length; i++) builder.Append(Display(i));
            return builder.ToString();
        }
    }

    /// <summary>Raised when <see cref="RawValue"/> changes, with the new value; not raised for cursor movement or for edits that leave the entered characters as they were.</summary>
    public event Action<string>? RawValueChanged;
    /// <summary>Binds <see cref="RawValue"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<MaskedInput, string> RawValueProperty = new(static (c, v) => c.RawValue = v, static c => c.RawValue, static (c, h) => c.RawValueChanged += h, static (c, h) => c.RawValueChanged -= h);

    /// <summary>Only the entered characters, in order, without literals or prompts (an empty slot contributes nothing). Setting it clears the field and fills slots in order from the first, discarding characters that do not fit, and puts the cursor after the last slot filled.</summary>
    public string RawValue
    {
        get
        {
            var builder = new StringBuilder();
            foreach (var index in _slotElements)
                if (_entered[index] != '\0') builder.Append(_entered[index]);
            return builder.ToString();
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var before = RawValue;
            Array.Clear(_entered);
            _cursor = Fill(value, 0);
            Invalidate();
            RaiseIfChanged(before);
        }
    }

    /// <summary>True when every required slot (<c>0</c>, <c>L</c>, <c>A</c>) holds a character.</summary>
    public bool IsComplete
    {
        get
        {
            foreach (var index in _slotElements)
                if (_elements[index].IsRequired && _entered[index] == '\0') return false;
            return true;
        }
    }

    /// <summary>The slot the cursor is on, counting only slots (0 is the first); equal to the slot count when it is after the last one.</summary>
    public int CursorPosition => _cursor;

    private void RaiseIfChanged(string before)
    {
        var after = RawValue;
        if (!string.Equals(before, after, StringComparison.Ordinal)) RawValueChanged?.Invoke(after);
    }

    private char Display(int element) => !_elements[element].IsSlot ? _elements[element].Literal : _entered[element] != '\0' ? _entered[element] : _prompt;

    private void Parse(string mask)
    {
        var elements = new List<Element>(mask.Length);
        var slots = new List<int>();
        for (var i = 0; i < mask.Length; i++)
        {
            var c = mask[i];
            if (c == '\\' && i + 1 < mask.Length) { elements.Add(new Element(mask[++i], '\0')); continue; }
            if (c is '0' or '9' or 'L' or '?' or 'A' or 'a') { slots.Add(elements.Count); elements.Add(new Element('\0', c)); }
            else elements.Add(new Element(c, '\0'));
        }
        _elements = [.. elements];
        _slotElements = [.. slots];
        _entered = new char[_elements.Length];
    }

    private bool Accepts(int slot, char c) => _elements[_slotElements[slot]].Spec switch
    {
        '0' or '9' => char.IsAsciiDigit(c),
        'L' or '?' => char.IsLetter(c),
        _ => char.IsAsciiDigit(c) || char.IsLetter(c),
    };

    /// <summary>Fills slots from <paramref name="slot"/> in order with the characters of <paramref name="text"/> that fit, discarding the others, and returns the slot after the last one filled.</summary>
    private int Fill(string text, int slot)
    {
        foreach (var c in text)
        {
            if (slot >= _slotElements.Length) break;
            if (!Accepts(slot, c)) continue;
            _entered[_slotElements[slot++]] = c;
        }
        return slot;
    }

    private int LastFilledSlot()
    {
        for (var slot = _slotElements.Length - 1; slot >= 0; slot--)
            if (_entered[_slotElements[slot]] != '\0') return slot;
        return -1;
    }

    private int ColumnOfElement(int element)
    {
        var column = 0;
        for (var i = 0; i < element && i < _elements.Length; i++) column += Math.Max(1, new TextLayout(Display(i).ToString()).DisplayWidth);
        return column;
    }

    /// <summary>The width of the displayed text plus one column for the cursor after the last slot.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available)
    {
        var width = ColumnOfElement(_elements.Length) + 1;
        return new(Math.Min(available.MaxWidth ?? width, width), 1);
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        var text = ThemeStyle(ThemeToken.Text);
        var muted = ThemeStyle(ThemeToken.TextMuted);
        var x = Bounds.X;
        for (var i = 0; i < _elements.Length && x < Bounds.Right; i++)
        {
            var empty = _elements[i].IsSlot && _entered[i] == '\0';
            var glyph = Display(i).ToString();
            var width = Math.Max(1, new TextLayout(glyph).DisplayWidth);
            frame.Render(new Text(glyph, empty ? muted : text), new Rect(x, Bounds.Y, Math.Min(width, Bounds.Right - x), 1));
            x += width;
        }
        if (IsAttached && ReferenceEquals(Application.FocusedControl, this))
        {
            var element = _cursor < _slotElements.Length ? _slotElements[_cursor] : _elements.Length;
            frame.SetCursor(new Point(Math.Min(Bounds.X + ColumnOfElement(element), Math.Max(Bounds.X, Bounds.Right - 1)), Bounds.Y));
        }
    }

    /// <summary>Handles Left/Right/Home/End (End goes just after the last entered character), Backspace, Delete, typed text and Ctrl+V. Characters that do not fit the slot are swallowed. Ctrl+C and every other chord are left to the application.</summary>
    protected internal override bool OnKey(KeyEvent e)
    {
        if (e.Action != KeyAction.Press) return false;
        if (e.Key == Key.Character && e.Modifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Text?.ToLowerInvariant() != "v") return false;
            _ = PasteAsync();
            return true;
        }
        var before = RawValue;
        switch (e.Key)
        {
            case Key.Left: _cursor = Math.Max(0, _cursor - 1); break;
            case Key.Right: _cursor = Math.Min(_slotElements.Length, _cursor + 1); break;
            case Key.Home: _cursor = 0; break;
            case Key.End: _cursor = LastFilledSlot() + 1; break;
            case Key.Backspace:
                if (_cursor > 0) { _cursor--; _entered[_slotElements[_cursor]] = '\0'; }
                break;
            case Key.Delete:
                if (_cursor < _slotElements.Length) _entered[_slotElements[_cursor]] = '\0';
                break;
            case Key.Space:
                _cursor = Fill(" ", _cursor);
                break;
            case Key.Character when !string.IsNullOrEmpty(e.Text) && !e.Modifiers.HasFlag(KeyModifiers.Alt):
                _cursor = Fill(e.Text, _cursor);
                break;
            default:
                return false;
        }
        Invalidate();
        RaiseIfChanged(before);
        return true;
    }

    /// <summary>A left press focuses the field and puts the cursor on the slot under the pointer, or the next slot when it is on a literal.</summary>
    protected internal override bool OnMouse(MouseEvent e)
    {
        if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
        Application.SetFocus(this);
        var column = e.Position.X - Bounds.X;
        var x = 0;
        var element = 0;
        while (element < _elements.Length)
        {
            x += Math.Max(1, new TextLayout(Display(element).ToString()).DisplayWidth);
            if (column < x) break;
            element++;
        }
        var slot = 0;
        while (slot < _slotElements.Length && _slotElements[slot] < element) slot++;
        _cursor = slot;
        Invalidate();
        return true;
    }

    private async Task PasteAsync()
    {
        DotTui.Terminal.ClipboardResult result;
        try { result = await Application.Clipboard.ReadTextAsync(); }
        catch (ObjectDisposedException) { return; }
        if (result.Status != DotTui.Terminal.ClipboardStatus.Success || string.IsNullOrEmpty(result.Text)) return;
        var before = RawValue;
        _cursor = Fill(result.Text, _cursor);
        Invalidate();
        RaiseIfChanged(before);
    }
}
