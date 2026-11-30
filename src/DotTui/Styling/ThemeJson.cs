// SPDX-License-Identifier: MIT

using System.Text.Json;

namespace DotTui.Styling;

/// <summary>Thrown when a theme JSON file is malformed. The failing property's line is reported so an editor can jump to it.</summary>
public sealed class ThemeFormatException : FormatException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">A stable classification: <c>unknown-property</c>, <c>invalid-color</c>, <c>invalid-kind</c> or <c>invalid-json</c>.</param>
    /// <param name="message">A human-readable description.</param>
    /// <param name="lineNumber">The 1-based line the problem was found on.</param>
    public ThemeFormatException(string code, string message, long lineNumber) : base($"{message} (line {lineNumber})")
    {
        Code = code;
        LineNumber = lineNumber;
    }
    /// <summary>A stable classification: <c>unknown-property</c>, <c>invalid-color</c>, <c>invalid-kind</c> or <c>invalid-json</c>.</summary>
    public string Code { get; }
    /// <summary>The 1-based line the problem was found on.</summary>
    public long LineNumber { get; }
}

public sealed partial class Theme
{
    private static readonly string[] AnsiNames = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"];

    /// <summary>Loads a theme from a UTF-8 JSON document. The format is data, not a stylesheet:
    /// <c>{"name": "...", "kind": "dark|light|highContrast", "base": "dark|light|highContrast", "tokens": {"textMuted": {"fg": "#888888", "bold": true, ...}}}</c>.
    /// A colour is <c>"#rrggbb"</c>, <c>"default"</c>, an integer 0-255, or an ANSI name (<c>red</c>, <c>brightBlue</c>, ...). A token entry may set
    /// <c>fg</c>, <c>bg</c>, <c>bold</c>, <c>dim</c>, <c>italic</c>, <c>reverse</c>, <c>strike</c> and <c>underline</c> (<c>none|single|double|curly|dotted|dashed</c>).
    /// Tokens start from the <c>base</c> built-in (default: the one matching <c>kind</c>) and each token in the file replaces the base's entry; unknown token names become custom tokens.</summary>
    /// <param name="utf8">The JSON document.</param>
    /// <returns>The loaded theme.</returns>
    /// <exception cref="ThemeFormatException">The document is not valid JSON, has an unknown property, or has an invalid colour or kind.</exception>
    public static Theme LoadJson(ReadOnlySpan<byte> utf8)
    {
        try { return ParseJson(utf8); }
        catch (JsonException e) { throw new ThemeFormatException("invalid-json", e.Message, (e.LineNumber ?? 0) + 1); }
    }

    /// <summary>Loads a theme from a JSON file; see <see cref="LoadJson"/>.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The loaded theme.</returns>
    /// <exception cref="ThemeFormatException">The file is not a valid theme document.</exception>
    public static Theme LoadJsonFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return LoadJson(File.ReadAllBytes(path));
    }

    private static Theme ParseJson(ReadOnlySpan<byte> data)
    {
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw Fail("invalid-json", "A theme must be a JSON object.", data, 0);
        string? name = null;
        ThemeKind? kind = null;
        ThemeKind? baseKind = null;
        List<KeyValuePair<ThemeToken, StylePatch>> tokens = [];
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var property = reader.GetString()!;
            var propertyStart = reader.TokenStartIndex;
            reader.Read();
            switch (property)
            {
                case "name": name = ReadString(ref reader, data, "name"); break;
                case "kind": kind = ParseKind(ReadString(ref reader, data, "kind"), data, reader.TokenStartIndex); break;
                case "base": baseKind = ParseKind(ReadString(ref reader, data, "base"), data, reader.TokenStartIndex); break;
                case "tokens": ReadTokens(ref reader, data, tokens); break;
                default: throw Fail("unknown-property", $"Unknown theme property '{property}'.", data, propertyStart);
            }
        }
        if (name is null) throw Fail("invalid-json", "A theme needs a \"name\".", data, 0);
        var effectiveKind = kind ?? baseKind ?? ThemeKind.Dark;
        var seed = BuiltIn(baseKind ?? effectiveKind);
        var merged = new Dictionary<ThemeToken, StylePatch>(seed.Tokens);
        foreach (var (token, patch) in tokens) merged[token] = patch;
        return new Theme(name, effectiveKind, merged);
    }

    private static Theme BuiltIn(ThemeKind kind) => kind switch { ThemeKind.Light => Light, ThemeKind.HighContrast => HighContrast, _ => Dark };

    private static string ReadString(ref Utf8JsonReader reader, ReadOnlySpan<byte> data, string property)
    {
        if (reader.TokenType != JsonTokenType.String) throw Fail("invalid-json", $"\"{property}\" must be a string.", data, reader.TokenStartIndex);
        return reader.GetString()!;
    }

    private static ThemeKind ParseKind(string text, ReadOnlySpan<byte> data, long index) => text.ToLowerInvariant() switch
    {
        "dark" => ThemeKind.Dark,
        "light" => ThemeKind.Light,
        "highcontrast" => ThemeKind.HighContrast,
        _ => throw Fail("invalid-kind", $"Unknown theme kind '{text}'; expected dark, light or highContrast.", data, index),
    };

    private static void ReadTokens(ref Utf8JsonReader reader, ReadOnlySpan<byte> data, List<KeyValuePair<ThemeToken, StylePatch>> into)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw Fail("invalid-json", "\"tokens\" must be an object.", data, reader.TokenStartIndex);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var token = new ThemeToken(reader.GetString()!);
            reader.Read();
            into.Add(KeyValuePair.Create(token, ReadPatch(ref reader, data)));
        }
    }

    private static StylePatch ReadPatch(ref Utf8JsonReader reader, ReadOnlySpan<byte> data)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw Fail("invalid-json", "A token style must be an object.", data, reader.TokenStartIndex);
        Color? fg = null, bg = null;
        TextDecorations decorations = TextDecorations.None;
        var anyDecoration = false;
        UnderlineStyle? underline = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var property = reader.GetString()!;
            var propertyStart = reader.TokenStartIndex;
            reader.Read();
            switch (property)
            {
                case "fg": fg = ReadColor(ref reader, data); break;
                case "bg": bg = ReadColor(ref reader, data); break;
                case "bold": anyDecoration |= ReadFlag(ref reader, data, property, TextDecorations.Bold, ref decorations); break;
                case "dim": anyDecoration |= ReadFlag(ref reader, data, property, TextDecorations.Dim, ref decorations); break;
                case "italic": anyDecoration |= ReadFlag(ref reader, data, property, TextDecorations.Italic, ref decorations); break;
                case "reverse": anyDecoration |= ReadFlag(ref reader, data, property, TextDecorations.Reverse, ref decorations); break;
                case "strike": anyDecoration |= ReadFlag(ref reader, data, property, TextDecorations.Strike, ref decorations); break;
                case "underline":
                    {
                        var text = ReadString(ref reader, data, property);
                        UnderlineStyle? style = text switch
                        {
                            "none" => null,
                            "single" => UnderlineStyle.Single,
                            "double" => UnderlineStyle.Double,
                            "curly" => UnderlineStyle.Curly,
                            "dotted" => UnderlineStyle.Dotted,
                            "dashed" => UnderlineStyle.Dashed,
                            _ => throw Fail("invalid-json", $"Unknown underline style '{text}'.", data, propertyStart),
                        };
                        anyDecoration = true;
                        if (style is { } s) { decorations |= TextDecorations.Underline; underline = s; }
                        break;
                    }
                default: throw Fail("unknown-property", $"Unknown token style property '{property}'.", data, propertyStart);
            }
        }
        return new StylePatch(fg, bg, anyDecoration ? decorations : null, underline);
    }

    private static bool ReadFlag(ref Utf8JsonReader reader, ReadOnlySpan<byte> data, string property, TextDecorations flag, ref TextDecorations decorations)
    {
        if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw Fail("invalid-json", $"\"{property}\" must be true or false.", data, reader.TokenStartIndex);
        if (reader.GetBoolean()) decorations |= flag;
        return true;
    }

    private static Color ReadColor(ref Utf8JsonReader reader, ReadOnlySpan<byte> data)
    {
        var index = reader.TokenStartIndex;
        if (reader.TokenType == JsonTokenType.Number)
        {
            if (reader.TryGetInt32(out var n) && n is >= 0 and <= 255) return Color.Indexed((byte)n);
            throw Fail("invalid-color", "A numeric colour must be an integer from 0 to 255.", data, index);
        }
        if (reader.TokenType != JsonTokenType.String) throw Fail("invalid-color", "A colour must be a string or an integer.", data, index);
        var text = reader.GetString()!;
        if (text.Equals("default", StringComparison.OrdinalIgnoreCase)) return Color.Default;
        if (text.Length == 7 && text[0] == '#' && int.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var rgb))
            return Color.Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var bright = text.StartsWith("bright", StringComparison.OrdinalIgnoreCase);
        var ansi = Array.IndexOf(AnsiNames, (bright ? text[6..] : text).ToLowerInvariant());
        if (ansi >= 0) return Color.Indexed((byte)(ansi + (bright ? 8 : 0)));
        throw Fail("invalid-color", $"Unknown colour '{text}'; use #rrggbb, default, 0-255 or an ANSI name.", data, index);
    }

    private static ThemeFormatException Fail(string code, string message, ReadOnlySpan<byte> data, long index)
    {
        long line = 1;
        for (var i = 0; i < index && i < data.Length; i++) if (data[i] == (byte)'\n') line++;
        return new ThemeFormatException(code, message, line);
    }
}
