// SPDX-License-Identifier: MIT

using System.Globalization;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>Picks a <see cref="Color"/> three ways at once: a 2 by 8 grid of the 16 ANSI swatches (arrows move, Enter, Space or a click picks), red, green and blue <see cref="Slider"/>s (0 to 255; Left/Right step by 1, PageUp/PageDown by 16, Home/End jump to the ends, a click or drag sets the value) and a hex field accepting <c>#rrggbb</c>. Picking a swatch gives <see cref="Color.Indexed(byte)"/>, so the colour follows the terminal's palette; moving a slider or entering a valid hex gives <see cref="Color.Rgb(byte, byte, byte)"/>. Whichever way the value changes, the other controls follow it. Hex text that is not a colour is drawn with the <see cref="ThemeToken.Error"/> style and leaves <see cref="Value"/> as it was.</summary>
public sealed class ColorPicker : Control
{
    private const int GridWidth = 24, DesiredWidth = 30, DesiredHeight = 6, HexWidth = 8;
    private static readonly (byte R, byte G, byte B)[] s_ansi16 =
    [
        (0, 0, 0), (205, 0, 0), (0, 205, 0), (205, 205, 0), (0, 0, 238), (205, 0, 205), (0, 205, 205), (229, 229, 229),
        (127, 127, 127), (255, 0, 0), (0, 255, 0), (255, 255, 0), (92, 92, 255), (255, 0, 255), (0, 255, 255), (255, 255, 255),
    ];

    private readonly SwatchGrid _grid;
    private readonly ChannelSlider _red, _green, _blue;
    private readonly HexInput _hex;
    private Color _value = Color.Default;
    private bool _hexValid = true;

    /// <summary>Creates a picker whose value is <see cref="Color.Default"/>.</summary>
    public ColorPicker()
    {
        _grid = new SwatchGrid(this) { Accessibility = new AccessibilityInfo { Role = "grid", AccessibleName = "ANSI colours" } };
        _red = new ChannelSlider(this) { Minimum = 0, Maximum = 255, Step = 1, Accessibility = new AccessibilityInfo { Role = "slider", AccessibleName = "Red" } };
        _green = new ChannelSlider(this) { Minimum = 0, Maximum = 255, Step = 1, Accessibility = new AccessibilityInfo { Role = "slider", AccessibleName = "Green" } };
        _blue = new ChannelSlider(this) { Minimum = 0, Maximum = 255, Step = 1, Accessibility = new AccessibilityInfo { Role = "slider", AccessibleName = "Blue" } };
        _hex = new HexInput(this) { Accessibility = new AccessibilityInfo { Role = "textbox", AccessibleName = "Hex colour" } };
        Add(_grid);
        Add(_red);
        Add(_green);
        Add(_blue);
        Add(_hex);
        Accessibility = new AccessibilityInfo { Role = "colorpicker" };
    }

    /// <summary>The chosen colour. Setting it moves the sliders and rewrites the hex field (an indexed colour shows the RGB value of the standard xterm palette) and raises <see cref="ValueChanged"/> when it differs.</summary>
    public Color Value
    {
        get => _value;
        set => SetValue(value, source: null);
    }

    /// <summary>True unless the hex field holds text that is not <c>#rrggbb</c> (the leading <c>#</c> is optional).</summary>
    public bool IsHexValid => _hexValid;

    /// <summary>Raised when <see cref="Value"/> changes, with the new colour.</summary>
    public event Action<Color>? ValueChanged;
    /// <summary>Binds <see cref="Value"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly TwoWayBindableProperty<ColorPicker, Color> ValueProperty = new(static (c, v) => c.Value = v, static c => c.Value, static (c, h) => c.ValueChanged += h, static (c, h) => c.ValueChanged -= h);

    private void SetValue(Color value, Control? source)
    {
        var changed = value != _value;
        _value = value;
        var (r, g, b) = ToRgb(value);
        _red.Value = r;
        _green.Value = g;
        _blue.Value = b;
        if (!ReferenceEquals(source, _hex))
        {
            var text = value.Kind == ColorKind.Default ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"#{r:x2}{g:x2}{b:x2}");
            _hex.Text = text;
            _hex.CursorPosition = text.Length;
            _hex.SelectionAnchor = null;
            _hexValid = true;
        }
        Invalidate();
        if (changed) ValueChanged?.Invoke(value);
    }

    private void PickSwatch(int index) => SetValue(Color.Indexed((byte)index), source: _grid);

    private void OnSliderChanged() => SetValue(Color.Rgb((byte)_red.Value, (byte)_green.Value, (byte)_blue.Value), source: null);

    private void SyncFromHex()
    {
        if (TryParseHex(_hex.Text, out var color))
        {
            _hexValid = true;
            SetValue(color, source: _hex);
        }
        else
        {
            _hexValid = false;
            Invalidate();
        }
    }

    private static bool TryParseHex(string text, out Color color)
    {
        color = default;
        var digits = text.AsSpan().Trim();
        if (digits.Length > 0 && digits[0] == '#') digits = digits[1..];
        if (digits.Length != 6) return false;
        foreach (var c in digits) if (!char.IsAsciiHexDigit(c)) return false;
        var rgb = int.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        color = Color.Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    /// <summary>Converts <paramref name="color"/> to RGB: indexed colours use the standard xterm palette (the terminal may display its own), and <see cref="Color.Default"/> counts as black.</summary>
    private static (byte R, byte G, byte B) ToRgb(Color color)
    {
        switch (color.Kind)
        {
            case ColorKind.Rgb:
                return (color.R, color.G, color.B);
            case ColorKind.Indexed:
                var index = color.Index;
                if (index < 16) return s_ansi16[index];
                if (index < 232)
                {
                    ReadOnlySpan<byte> levels = [0, 95, 135, 175, 215, 255];
                    var cube = index - 16;
                    return (levels[cube / 36], levels[cube / 6 % 6], levels[cube % 6]);
                }
                var grey = (byte)(8 + (index - 232) * 10);
                return (grey, grey, grey);
            default:
                return (0, 0, 0);
        }
    }

    /// <summary>A fixed 30 columns by 6 rows, shrunk to the space offered.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available) =>
        new(Math.Min(available.MaxWidth ?? DesiredWidth, DesiredWidth), Math.Min(available.MaxHeight ?? DesiredHeight, DesiredHeight));

    /// <inheritdoc/>
    protected override void ArrangeCore(Rect bounds)
    {
        _grid.Arrange(Row(bounds, 0, 0, GridWidth, 2));
        _red.Arrange(Row(bounds, 2, 2, bounds.Width - 6, 1));
        _green.Arrange(Row(bounds, 3, 2, bounds.Width - 6, 1));
        _blue.Arrange(Row(bounds, 4, 2, bounds.Width - 6, 1));
        _hex.Arrange(Row(bounds, 5, 4, HexWidth, 1));
    }

    private static Rect Row(Rect bounds, int row, int x, int width, int height)
    {
        var w = Math.Clamp(width, 0, Math.Max(0, bounds.Width - x));
        var h = Math.Clamp(height, 0, Math.Max(0, bounds.Height - row));
        return new Rect(bounds.X + x, bounds.Y + row, w, h);
    }

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame)
    {
        _hex.StylePatch = _hexValid ? default : ThemePatch(ThemeToken.Error);
        var label = ThemeStyle(ThemeToken.TextMuted);
        var text = ThemeStyle(ThemeToken.Text);
        string[] names = ["R", "G", "B"];
        ChannelSlider[] sliders = [_red, _green, _blue];
        for (var i = 0; i < 3 && 2 + i < Bounds.Height; i++)
        {
            var y = Bounds.Y + 2 + i;
            frame.Render(new Text(names[i], label), new Rect(Bounds.X, y, 1, 1));
            if (Bounds.Width >= 6) frame.Render(new Text(((int)sliders[i].Value).ToString(CultureInfo.InvariantCulture).PadLeft(3), text), new Rect(Bounds.Right - 4, y, 4, 1));
        }
        if (Bounds.Height > 5)
        {
            frame.Render(new Text("Hex", label), new Rect(Bounds.X, Bounds.Y + 5, Math.Min(3, Bounds.Width), 1));
            var previewX = Bounds.X + 4 + HexWidth + 1;
            var previewWidth = Math.Min(8, Bounds.Right - previewX);
            if (previewWidth > 0) frame.Render(new Text(new string(' ', previewWidth), new Style(Color.Default, _value)), new Rect(previewX, Bounds.Y + 5, previewWidth, 1));
        }
    }

    private sealed class SwatchGrid : Control
    {
        private readonly ColorPicker _owner;
        private int _active;

        public SwatchGrid(ColorPicker owner)
        {
            _owner = owner;
            Focusable = true;
        }

        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(GridWidth, 2);

        protected override void RenderCore(Frame frame)
        {
            var focused = IsAttached && ReferenceEquals(Application.FocusedControl, this);
            for (var i = 0; i < 16; i++)
            {
                var x = Bounds.X + i % 8 * 3;
                var y = Bounds.Y + i / 8;
                if (x + 3 > Bounds.Right || y >= Bounds.Bottom) continue;
                var chosen = _owner._value == Color.Indexed((byte)i);
                var active = focused && i == _active;
                var ink = Color.Indexed(IsLight(i) ? (byte)0 : (byte)15);
                var style = new Style(ink, Color.Indexed((byte)i), active || chosen ? TextDecorations.Bold : TextDecorations.None);
                var glyph = chosen ? "\u25cf" : " ";
                frame.Render(new Text(active ? "[" + glyph + "]" : " " + glyph + " ", style), new Rect(x, y, 3, 1));
            }
        }

        private static bool IsLight(int index) => index is 2 or 3 or 6 or 7 or 10 or 11 or 13 or 14 or 15;

        protected internal override bool OnKey(KeyEvent e)
        {
            if (IsActivationKey(e)) { _owner.PickSwatch(_active); return true; }
            if (e.Action != KeyAction.Press) return false;
            var column = _active % 8;
            var row = _active / 8;
            switch (e.Key)
            {
                case Key.Left when column > 0: _active--; break;
                case Key.Right when column < 7: _active++; break;
                case Key.Up when row > 0: _active -= 8; break;
                case Key.Down when row < 1: _active += 8; break;
                default: return false;
            }
            Invalidate();
            return true;
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Action != MouseAction.Press || e.Button != MouseButton.Left) return false;
            var column = (e.Position.X - Bounds.X) / 3;
            var row = e.Position.Y - Bounds.Y;
            Application.SetFocus(this);
            if (column is < 0 or > 7 || row is < 0 or > 1) return true;
            _active = row * 8 + column;
            _owner.PickSwatch(_active);
            return true;
        }
    }

    private sealed class ChannelSlider(ColorPicker owner) : Slider
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            var before = Value;
            var handled = e.Action == KeyAction.Press && e.Key switch
            {
                Key.PageUp => Set(Value + 16),
                Key.PageDown => Set(Value - 16),
                Key.Home => Set(Minimum),
                Key.End => Set(Maximum),
                _ => base.OnKey(e),
            };
            if (handled && Value != before) owner.OnSliderChanged();
            return handled;
        }

        protected internal override bool OnMouse(MouseEvent e)
        {
            if (e.Button != MouseButton.Left || e.Action is not (MouseAction.Press or MouseAction.Drag or MouseAction.Release)) return false;
            if (e.Action == MouseAction.Release) { ReleasePointer(); return true; }
            if (e.Action == MouseAction.Press) { Application.SetFocus(this); CapturePointer(); }
            var span = Math.Max(1, Bounds.Width - 1);
            var ratio = Math.Clamp((e.Position.X - Bounds.X) / (double)span, 0, 1);
            var before = Value;
            Set(Math.Round(Minimum + ratio * (Maximum - Minimum)));
            if (Value != before) owner.OnSliderChanged();
            return true;
        }

        private bool Set(double value)
        {
            Value = Math.Clamp(value, Minimum, Maximum);
            Invalidate();
            return true;
        }
    }

    private sealed class HexInput(ColorPicker owner) : TextInput
    {
        protected internal override bool OnKey(KeyEvent e)
        {
            var before = Text;
            var handled = base.OnKey(e);
            if (handled && Text != before) owner.SyncFromHex();
            return handled;
        }

        protected internal override void OnFocusLost()
        {
            if (owner.IsAttached) owner.SyncFromHex();
        }
    }
}
