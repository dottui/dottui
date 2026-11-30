// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Styling;

namespace DotTui.Widgets;

/// <summary>An immediate-mode widget that draws text as large block lettering: a built-in font five rows tall, made of full-block cells (<c>█</c>). Every glyph is 5 columns wide with 1 column of spacing between neighbours. The font covers A to Z (lower case is drawn as upper case), 0 to 9, space and <c>. , : ; ! ? - + / ( ) ' "</c>; any other character is drawn as <c>?</c>. Only the block cells are written, so whatever is behind the letters shows through the gaps. Text that does not fit the area is clipped, not wrapped.</summary>
public readonly struct BigText : IWidget
{
    /// <summary>The width of a glyph in columns.</summary>
    public const int GlyphWidth = 5;

    /// <summary>The height of every glyph, and so of the whole text, in rows.</summary>
    public const int GlyphHeight = 5;

    /// <summary>The blank columns between neighbouring glyphs.</summary>
    public const int Spacing = 1;

    private readonly string? _text;

    /// <summary>Creates a big text widget.</summary>
    /// <param name="text">The text to draw; null is treated as empty.</param>
    /// <param name="style">The style of the block cells; the default style when omitted.</param>
    public BigText(string? text, Style style = default)
    {
        _text = text;
        Style = style == default ? Style.Default : style;
    }

    /// <summary>The text drawn, as given (case is folded only when drawing).</summary>
    public string Text => _text ?? string.Empty;

    /// <summary>The style applied to every block cell.</summary>
    public Style Style { get; }

    /// <summary>The number of columns <see cref="Text"/> occupies: 5 per character and 1 between neighbours, with no trailing space. A character outside the Basic Multilingual Plane counts once, as <c>?</c>.</summary>
    public int Width => MeasureWidth(Text);

    /// <summary>The number of columns <paramref name="text"/> occupies when drawn; see <see cref="Width"/>.</summary>
    /// <param name="text">The text to measure; null is treated as empty.</param>
    public static int MeasureWidth(string? text)
    {
        var count = 0;
        if (text is not null) foreach (var _ in text.EnumerateRunes()) count++;
        return count == 0 ? 0 : count * (GlyphWidth + Spacing) - Spacing;
    }

    /// <summary>Draws the text from <paramref name="area"/>'s top-left cell, clipped to <paramref name="area"/>.</summary>
    public void Render(Rect area, scoped ref CellBuffer buffer)
    {
        if (area.IsEmpty) return;
        var cell = new Cell("\u2588", 1, Style);
        var x = area.X;
        foreach (var rune in Text.EnumerateRunes())
        {
            if (x >= area.Right) break;
            var glyph = BigTextFont.Glyph(rune);
            for (var row = 0; row < GlyphHeight && row < area.Height; row++)
            {
                var line = glyph[row];
                for (var column = 0; column < GlyphWidth && x + column < area.Right; column++)
                    if (line[column] == '#') buffer.SetCell(x + column, area.Y + row, cell);
            }
            x += GlyphWidth + Spacing;
        }
    }
}

/// <summary>A control that shows <see cref="Text"/> as <see cref="BigText"/>, in the <see cref="ThemeToken.Title"/> style (override it with <see cref="Control.StylePatch"/>). It is 5 rows tall and as wide as the text needs, and exposes the plain text to accessibility tooling as a heading, since the block letters carry no text of their own.</summary>
public sealed class BigTextView : Control
{
    private string _text = string.Empty;

    /// <summary>Creates an empty view.</summary>
    public BigTextView() => Accessibility = new AccessibilityInfo { Role = "heading", AccessibleName = string.Empty };

    /// <summary>The text to show; null is treated as empty.</summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value ?? string.Empty;
            Accessibility = new AccessibilityInfo { Role = "heading", AccessibleName = _text };
            Invalidate();
        }
    }

    /// <summary>The text's width by 5 rows, shrunk to the space offered.</summary>
    protected override DesiredSize MeasureCore(MeasureConstraint available) =>
        new(Math.Min(available.MaxWidth ?? int.MaxValue, BigText.MeasureWidth(_text)), Math.Min(available.MaxHeight ?? int.MaxValue, BigText.GlyphHeight));

    /// <inheritdoc/>
    protected override void RenderCore(Frame frame) => frame.Render(new BigText(_text, ThemeStyle(ThemeToken.Title)), Bounds);
}

/// <summary>The built-in 5 by 5 block font used by <see cref="BigText"/>. In each glyph row <c>#</c> is a filled cell and a space is empty.</summary>
internal static class BigTextFont
{
    private static readonly string[] s_unknown = [" ### ", "#   #", "  ## ", "     ", "  #  "];

    internal static readonly IReadOnlyDictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
    {
        ['A'] = [" ### ", "#   #", "#####", "#   #", "#   #"],
        ['B'] = ["#### ", "#   #", "#### ", "#   #", "#### "],
        ['C'] = [" ####", "#    ", "#    ", "#    ", " ####"],
        ['D'] = ["#### ", "#   #", "#   #", "#   #", "#### "],
        ['E'] = ["#####", "#    ", "#### ", "#    ", "#####"],
        ['F'] = ["#####", "#    ", "#### ", "#    ", "#    "],
        ['G'] = [" ####", "#    ", "#  ##", "#   #", " ####"],
        ['H'] = ["#   #", "#   #", "#####", "#   #", "#   #"],
        ['I'] = ["#####", "  #  ", "  #  ", "  #  ", "#####"],
        ['J'] = ["  ###", "   # ", "   # ", "#  # ", " ##  "],
        ['K'] = ["#   #", "#  # ", "###  ", "#  # ", "#   #"],
        ['L'] = ["#    ", "#    ", "#    ", "#    ", "#####"],
        ['M'] = ["#   #", "## ##", "# # #", "#   #", "#   #"],
        ['N'] = ["#   #", "##  #", "# # #", "#  ##", "#   #"],
        ['O'] = [" ### ", "#   #", "#   #", "#   #", " ### "],
        ['P'] = ["#### ", "#   #", "#### ", "#    ", "#    "],
        ['Q'] = [" ### ", "#   #", "# # #", "#  # ", " ## #"],
        ['R'] = ["#### ", "#   #", "#### ", "#  # ", "#   #"],
        ['S'] = [" ####", "#    ", " ### ", "    #", "#### "],
        ['T'] = ["#####", "  #  ", "  #  ", "  #  ", "  #  "],
        ['U'] = ["#   #", "#   #", "#   #", "#   #", " ### "],
        ['V'] = ["#   #", "#   #", "#   #", " # # ", "  #  "],
        ['W'] = ["#   #", "#   #", "# # #", "## ##", "#   #"],
        ['X'] = ["#   #", " # # ", "  #  ", " # # ", "#   #"],
        ['Y'] = ["#   #", " # # ", "  #  ", "  #  ", "  #  "],
        ['Z'] = ["#####", "   # ", "  #  ", " #   ", "#####"],
        ['0'] = [" ### ", "#  ##", "# # #", "##  #", " ### "],
        ['1'] = ["  #  ", " ##  ", "  #  ", "  #  ", " ### "],
        ['2'] = [" ### ", "#   #", "  ## ", " #   ", "#####"],
        ['3'] = ["#### ", "    #", " ### ", "    #", "#### "],
        ['4'] = ["#   #", "#   #", "#####", "    #", "    #"],
        ['5'] = ["#####", "#    ", "#### ", "    #", "#### "],
        ['6'] = [" ### ", "#    ", "#### ", "#   #", " ### "],
        ['7'] = ["#####", "   # ", "  #  ", " #   ", " #   "],
        ['8'] = [" ### ", "#   #", " ### ", "#   #", " ### "],
        ['9'] = [" ### ", "#   #", " ####", "    #", " ### "],
        [' '] = ["     ", "     ", "     ", "     ", "     "],
        ['.'] = ["     ", "     ", "     ", "     ", "  #  "],
        [','] = ["     ", "     ", "     ", "  #  ", " #   "],
        [':'] = ["     ", "  #  ", "     ", "  #  ", "     "],
        [';'] = ["     ", "  #  ", "     ", "  #  ", " #   "],
        ['!'] = ["  #  ", "  #  ", "  #  ", "     ", "  #  "],
        ['?'] = s_unknown,
        ['-'] = ["     ", "     ", "#####", "     ", "     "],
        ['+'] = ["     ", "  #  ", "#####", "  #  ", "     "],
        ['/'] = ["    #", "   # ", "  #  ", " #   ", "#    "],
        ['('] = ["  ## ", " #   ", " #   ", " #   ", "  ## "],
        [')'] = [" ##  ", "   # ", "   # ", "   # ", " ##  "],
        ['\''] = ["  #  ", "  #  ", "     ", "     ", "     "],
        ['"'] = [" # # ", " # # ", "     ", "     ", "     "],
    };

    /// <summary>The glyph rows for <paramref name="rune"/> (lower case folded to upper), or the <c>?</c> glyph when the font has none.</summary>
    internal static string[] Glyph(Rune rune)
    {
        if (!rune.IsBmp) return s_unknown;
        return Glyphs.TryGetValue(char.ToUpperInvariant((char)rune.Value), out var glyph) ? glyph : s_unknown;
    }
}
