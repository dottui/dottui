# Input widgets

Single-purpose entry controls for dates, formatted text, colours and display lettering. The Gallery's **Input Widgets** page shows each of them live. For text, numbers and choices see `TextInput`, `Slider` and `ComboBox<T>` in [Retained-mode controls](retained-controls.md); `DatePicker`, `MaskedInput` and `ColorPicker` follow the same conventions (a `ValueChanged`-style event, a two-way bindable `...Property` descriptor and `Accessibility` metadata).

## `DatePicker`

```csharp
public sealed class DatePicker : Control
{
    public DateOnly? Value { get; set; }
    public string Format { get; set; }            // "yyyy-MM-dd"
    public CultureInfo Culture { get; set; }      // CurrentCulture
    public DateOnly? Minimum { get; set; }
    public DateOnly? Maximum { get; set; }
    public string Text { get; set; }
    public bool IsTextValid { get; }
    public bool IsCalendarOpen { get; }
    public event Action<DateOnly?>? ValueChanged;
}
```

A single-row field (an embedded `TextInput`, so it has the same [editing keys](retained-controls.md#textinput-editing-keys)) plus a drop arrow, with the existing [`Calendar`](retained-controls.md#status-navigation-and-dates) as an [overlay](../concepts/application-model.md#overlays) anchored below it. `DatePicker.ValueProperty` is a two-way bindable descriptor.

- **Typing.** The text is parsed on every edit with `DateOnly.TryParseExact` against `Format` and `Culture`, so the text must match the format exactly (`2026-03-14`, not `2026-3-14`). A date that parses and lies within `Minimum`..`Maximum` becomes `Value` and raises `ValueChanged`. Anything else leaves `Value` as it was and draws the field with `ThemeToken.Error`; `IsTextValid` is false until the text is fixed. Empty text clears `Value`.
- **Programmatic values.** Setting `Value` writes the text with `Format`/`Culture` and clamps into the range; narrowing `Minimum` or `Maximum` moves an existing value to the nearest bound.
- **Calendar.** Alt+Down or Enter opens it on `Value` (today when empty). Left/Right move a day, Up/Down a week, PageUp/PageDown a month, always within the range. Enter, Space or a click on a day picks it, writes the text and returns focus to the field. Escape or a click outside closes it without picking. Clicking the arrow column also opens it.
- `Calendar` itself always draws English month and weekday names; `Culture` affects the text field only.

`Accessibility` is set on the picker (role `datepicker`), the field (`textbox`, name `Date`) and the drop-down (`dialog`, with a `grid` calendar inside).

## `MaskedInput`

```csharp
public sealed class MaskedInput : Control
{
    public string Mask { get; set; }
    public char PromptChar { get; set; }   // '_'
    public string Text { get; }            // literals, entered characters and prompts
    public string RawValue { get; set; }   // entered characters only
    public bool IsComplete { get; }
    public int CursorPosition { get; }     // slot index
    public event Action<string>? RawValueChanged;
}
```

A single-row field that only takes text matching a mask. Each mask character is a slot to fill or a literal that is always shown:

| Mask character | Meaning |
|---|---|
| `0` | required digit (ASCII `0`-`9`) |
| `9` | optional digit |
| `L` | required letter (any Unicode letter) |
| `?` | optional letter |
| `A` | required letter or digit |
| `a` | optional letter or digit |
| `\` | the next mask character is a literal (`\0` shows a `0`) |
| anything else | a literal |

`(000) 000-0000` shows `(___) ___-____` until filled. Empty slots show `PromptChar`. `Text` is what is displayed, `RawValue` only what was entered (`5551234567`, with no literals or prompts), and `IsComplete` is true once every required slot holds a character; optional slots never block completion. Assigning `RawValue` clears the field and fills slots in order, discarding characters that do not fit.

- **Cursor.** It moves from slot to slot, so it never rests on a literal: Left/Right step one slot, Home goes to the first, End to just after the last entered character, and a click on a literal lands on the next slot.
- **Typing** overwrites the slot under the cursor and moves on. A key that does not fit the slot is ignored, and nothing is accepted after the last slot.
- **Backspace** clears the previous slot and moves back onto it, stepping over literals; **Delete** clears the current slot.
- **Paste** (Ctrl+V, or a terminal paste) fills slots in order from the cursor and discards characters that do not fit the slot they meet, so pasting `555-123-4567` into a phone mask drops the dashes.
- `RawValueChanged` carries the new `RawValue` and fires only when the entered characters change, not for cursor movement or ignored keys.
- Accessibility: role `textbox`; set `AccessibleName` to label it.
- `MaskedInput.RawValueProperty` is a two-way bindable descriptor for `RawValue`.

## `ColorPicker`

```csharp
public sealed class ColorPicker : Control
{
    public Color Value { get; set; }       // Color.Default until set
    public bool IsHexValid { get; }
    public event Action<Color>? ValueChanged;
}
```

A 30 by 6 control with three ways to choose the same colour; Tab moves between them.

- **Swatches.** A 2 by 8 grid of the 16 ANSI colours. The arrow keys move the bracketed cursor, Enter, Space or a click picks. A pick sets `Value` to `Color.Indexed(n)`, so the colour follows the terminal's palette. The picked swatch shows a dot.
- **Sliders.** Red, green and blue, 0 to 255. Left/Right step by 1, PageUp/PageDown by 16, Home/End jump to 0 and 255, and a click or drag on the track sets the value. A slider move sets `Value` to `Color.Rgb(r, g, b)`; the other two channels start from the current value, so moving red after picking swatch 2 keeps its green.
- **Hex field.** Accepts `#rrggbb` (the `#` is optional). A complete colour sets `Value` to `Color.Rgb`. Anything else leaves `Value` as it was, draws the field with `ThemeToken.Error` and sets `IsHexValid` to false.
- A preview bar beside the hex field shows `Value` as a background colour.

Setting `Value` (or any of the three controls changing it) updates the other two and raises `ValueChanged` once when the value differs. For sliders and the hex field an indexed colour is shown as its RGB value in the standard xterm palette (`Indexed(9)` is `#ff0000`, `Indexed(200)` is `#ff00d7`), though your terminal may display its own palette. `Color.Default` shows as black on the sliders and an empty hex field.

Accessibility: the picker has role `colorpicker`; the grid (`grid`, name "ANSI colours"), each slider (`slider`, names "Red", "Green", "Blue") and the hex field (`textbox`, name "Hex colour") carry their own.

`ColorPicker.ValueProperty` is a two-way bindable descriptor for `Value`.

## `BigText` and `BigTextView`

```csharp
public readonly struct BigText : IWidget
{
    public const int GlyphWidth = 5, GlyphHeight = 5, Spacing = 1;
    public BigText(string? text, Style style = default);
    public string Text { get; }
    public Style Style { get; }
    public int Width { get; }
    public static int MeasureWidth(string? text);
}

public sealed class BigTextView : Control
{
    public string Text { get; set; }
}
```

Large lettering in a built-in font five rows tall, drawn with full-block cells (`█`). `BigText` is the immediate-mode widget (pass it to `Frame.Render` with an area); `BigTextView` is the retained control around it.

- **Font.** Each glyph is 5 columns by 5 rows with 1 blank column between neighbours, so `MeasureWidth` is `6n - 1` columns for `n` characters (and 0 for none). It covers `A`-`Z`, `0`-`9`, space and `. , : ; ! ? - + / ( ) ' "`. Lower case is drawn as upper case. Any other character, including one outside the Basic Multilingual Plane, is drawn as `?`, once per character. There are no line breaks: a newline is an unknown character.
- **Drawing.** Only the block cells are written, in `Style`, so whatever is behind the gaps shows through. Anything past the area's right or bottom edge is clipped.
- **`BigTextView`.** Five rows tall and as wide as its text needs, shrunk to the space offered. It draws in the `ThemeToken.Title` style (override with `Control.StylePatch`). Because block letters carry no text of their own, setting `Text` also sets the control's `Accessibility` to role `heading` with the plain text as its name.
