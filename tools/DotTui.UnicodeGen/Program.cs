// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Generates pinned, offline Unicode 17.0.0 lookup tables for grapheme-cluster boundaries (UAX #29),
// East Asian width (UAX #11) and the Extended_Pictographic property (UTS #51 emoji-data), consumed by
// src/DotTui/Unicode/UnicodeTables.cs, plus the UAX #9 Bidi_Class, Bidi_Mirroring_Glyph and
// Bidi_Paired_Bracket(_Type) properties consumed by src/DotTui/Unicode/Bidi.cs. Source .txt files must already be present under
// data/unicode/17.0.0/ (fetched once from unicode.org/Public/17.0.0/ucd/, checked in as offline fixtures
// together with the matching official conformance files).
// Never uses OS ICU/StringInfo: every range below is parsed directly from the pinned source files.

var root = "data/unicode/17.0.0";
Directory.CreateDirectory(root);

var graphemeSource = Path.Combine(root, "GraphemeBreakProperty.txt");
var widthSource = Path.Combine(root, "EastAsianWidth.txt");
var emojiSource = Path.Combine(root, "emoji-data.txt");
var incbSource = Path.Combine(root, "DerivedCoreProperties.txt");
var graphemeTestSource = Path.Combine(root, "GraphemeBreakTest.txt");
var bidiClassSource = Path.Combine(root, "DerivedBidiClass.txt");
var bidiMirroringSource = Path.Combine(root, "BidiMirroring.txt");
var bidiBracketsSource = Path.Combine(root, "BidiBrackets.txt");
var bidiTestSource = Path.Combine(root, "BidiTest.txt");
var bidiCharacterTestSource = Path.Combine(root, "BidiCharacterTest.txt");
foreach (var bidiSource in new[] { bidiClassSource, bidiMirroringSource, bidiBracketsSource, bidiTestSource, bidiCharacterTestSource }) RequireSource(bidiSource);
RequireSource(graphemeSource);
RequireSource(widthSource);
RequireSource(emojiSource);
RequireSource(incbSource);
RequireSource(graphemeTestSource);

var graphemeRanges = ParseCategoryRanges(graphemeSource, GraphemeCategoryCode);
var widthRanges = ParseCategoryRanges(widthSource, WidthCategoryCode);
var pictographicRanges = ParseSingleProperty(emojiSource, "Extended_Pictographic");
var incbRanges = ParseIndicConjunctBreakRanges(incbSource);
var bidiClassRanges = ParseBidiClassRanges(bidiClassSource);
var mirroring = ParseMapping(bidiMirroringSource, _ => 1);
var brackets = ParseMapping(bidiBracketsSource, type => type == "o" ? (byte)1 : type == "c" ? (byte)2 : throw new InvalidDataException($"unknown Bidi_Paired_Bracket_Type '{type}'"));

WriteTable(Path.Combine(root, "GraphemeBreakProperty.dat"), graphemeRanges);
WriteTable(Path.Combine(root, "EastAsianWidth.dat"), widthRanges);
WriteTable(Path.Combine(root, "ExtendedPictographic.dat"), pictographicRanges.Select(r => (r.Start, r.End, (byte)1)).ToList());
WriteTable(Path.Combine(root, "IndicConjunctBreak.dat"), incbRanges);
WriteTable(Path.Combine(root, "BidiClass.dat"), bidiClassRanges);
WriteMapping(Path.Combine(root, "BidiMirroring.dat"), mirroring);
WriteMapping(Path.Combine(root, "BidiBrackets.dat"), brackets);

var manifest = new
{
    schemaVersion = 1,
    unicodeVersion = "17.0.0",
    sources = new[]
    {
        new { file = "GraphemeBreakProperty.txt", sha256 = Sha256Of(graphemeSource) },
        new { file = "EastAsianWidth.txt", sha256 = Sha256Of(widthSource) },
        new { file = "emoji-data.txt", sha256 = Sha256Of(emojiSource) },
        new { file = "DerivedCoreProperties.txt", sha256 = Sha256Of(incbSource) },
        new { file = "GraphemeBreakTest.txt", sha256 = Sha256Of(graphemeTestSource) },
        new { file = "DerivedBidiClass.txt", sha256 = Sha256Of(bidiClassSource) },
        new { file = "BidiMirroring.txt", sha256 = Sha256Of(bidiMirroringSource) },
        new { file = "BidiBrackets.txt", sha256 = Sha256Of(bidiBracketsSource) },
        new { file = "BidiTest.txt", sha256 = Sha256Of(bidiTestSource) },
        new { file = "BidiCharacterTest.txt", sha256 = Sha256Of(bidiCharacterTestSource) },
    },
    generated = new[]
    {
        new { file = "GraphemeBreakProperty.dat", sha256 = Sha256Of(Path.Combine(root, "GraphemeBreakProperty.dat")), ranges = graphemeRanges.Count },
        new { file = "EastAsianWidth.dat", sha256 = Sha256Of(Path.Combine(root, "EastAsianWidth.dat")), ranges = widthRanges.Count },
        new { file = "ExtendedPictographic.dat", sha256 = Sha256Of(Path.Combine(root, "ExtendedPictographic.dat")), ranges = pictographicRanges.Count },
        new { file = "IndicConjunctBreak.dat", sha256 = Sha256Of(Path.Combine(root, "IndicConjunctBreak.dat")), ranges = incbRanges.Count },
        new { file = "BidiClass.dat", sha256 = Sha256Of(Path.Combine(root, "BidiClass.dat")), ranges = bidiClassRanges.Count },
        new { file = "BidiMirroring.dat", sha256 = Sha256Of(Path.Combine(root, "BidiMirroring.dat")), ranges = mirroring.Count },
        new { file = "BidiBrackets.dat", sha256 = Sha256Of(Path.Combine(root, "BidiBrackets.dat")), ranges = brackets.Count },
    },
};
File.WriteAllText(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Generated {graphemeRanges.Count} grapheme-break ranges, {widthRanges.Count} width ranges, {pictographicRanges.Count} extended-pictographic ranges, {incbRanges.Count} indic-conjunct-break ranges, {bidiClassRanges.Count} bidi-class ranges, {mirroring.Count} mirroring pairs, {brackets.Count} bracket pairs.");

static void RequireSource(string path)
{
    if (!File.Exists(path)) throw new FileNotFoundException($"Pinned Unicode source file missing: {path}. Fetch it from https://www.unicode.org/Public/17.0.0/ucd/ and check it in before regenerating tables.", path);
}

static string Sha256Of(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

// Grapheme_Cluster_Break categories used by UAX #29's default rules.
static byte GraphemeCategoryCode(string name) => name switch
{
    "CR" => 1,
    "LF" => 2,
    "Control" => 3,
    "Extend" => 4,
    "ZWJ" => 5,
    "Regional_Indicator" => 6,
    "Prepend" => 7,
    "SpacingMark" => 8,
    "L" => 9,
    "V" => 10,
    "T" => 11,
    "LV" => 12,
    "LVT" => 13,
    _ => 0, // Other
};

static byte WidthCategoryCode(string name) => name switch
{
    "W" or "F" => 2, // Wide / Fullwidth
    "A" => 3,        // Ambiguous (configurable 1/2 by the consumer)
    _ => 1,          // Na / H / N narrow-or-default
};

// Indic_Conjunct_Break (InCB) property values used by UAX #29's GB9c, from DerivedCoreProperties.txt.
static byte IndicConjunctBreakCode(string name) => name switch
{
    "Consonant" => 1,
    "Linker" => 2,
    "Extend" => 3,
    _ => 0, // None
};

// Parses "<cp>[..<cp>]  ; <PropertyValue> # comment" lines, mapping each PropertyValue through `code`.
// Ranges with code 0 ("Other"/unmapped) are dropped: absence from the table already means "Other" to
// the consumer, keeping the generated table proportional to the interesting subset (~a few thousand
// ranges) instead of covering all 1.1M code points explicitly.
static List<(uint Start, uint End, byte Code)> ParseCategoryRanges(string path, Func<string, byte> code)
{
    var result = new List<(uint, uint, byte)>();
    foreach (var raw in File.ReadLines(path))
    {
        var line = StripComment(raw);
        if (line.Length == 0) continue;
        var parts = line.Split(';', 2);
        if (parts.Length != 2) continue;
        var (start, end) = ParseCodepointRange(parts[0].Trim());
        var propertyValue = parts[1].Trim();
        var c = code(propertyValue);
        if (c != 0) result.Add((start, end, c));
    }
    result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
    return result;
}

static List<(uint Start, uint End)> ParseSingleProperty(string path, string propertyName)
{
    var result = new List<(uint, uint)>();
    foreach (var raw in File.ReadLines(path))
    {
        var line = StripComment(raw);
        if (line.Length == 0) continue;
        var parts = line.Split(';', 2);
        if (parts.Length != 2) continue;
        if (parts[1].Trim() != propertyName) continue;
        result.Add(ParseCodepointRange(parts[0].Trim()));
    }
    result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
    return result;
}

// Parses "<cp>[..<cp>]  ; InCB; <Value> # comment" lines. DerivedCoreProperties.txt multiplexes many
// unrelated binary derived properties in one file, each using the single-field "<cp> ; PropertyName"
// form ParseCategoryRanges/ParseSingleProperty already handle; Indic_Conjunct_Break (InCB) is the one
// enumerated (non-binary) property in the file, and its lines carry a second semicolon-delimited value
// field instead, so only lines whose middle field is literally "InCB" are in scope here.
static List<(uint Start, uint End, byte Code)> ParseIndicConjunctBreakRanges(string path)
{
    var result = new List<(uint, uint, byte)>();
    foreach (var raw in File.ReadLines(path))
    {
        var line = StripComment(raw);
        if (line.Length == 0) continue;
        var parts = line.Split(';');
        if (parts.Length != 3) continue;
        if (parts[1].Trim() != "InCB") continue;
        var (start, end) = ParseCodepointRange(parts[0].Trim());
        var c = IndicConjunctBreakCode(parts[2].Trim());
        if (c != 0) result.Add((start, end, c));
    }
    result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
    return result;
}

// Bidi_Class codes, matching DotTui.Unicode.BidiClass. L is 0 so it is the implicit default of the
// table (absent code points read as L), mirroring the "@missing: 0000..10FFFF; Left_To_Right" rule.
static byte BidiClassCode(string name) => name switch
{
    "L" or "Left_To_Right" => 0,
    "R" or "Right_To_Left" => 1,
    "AL" or "Arabic_Letter" => 2,
    "EN" or "European_Number" => 3,
    "ES" or "European_Separator" => 4,
    "ET" or "European_Terminator" => 5,
    "AN" or "Arabic_Number" => 6,
    "CS" or "Common_Separator" => 7,
    "NSM" or "Nonspacing_Mark" => 8,
    "BN" or "Boundary_Neutral" => 9,
    "B" or "Paragraph_Separator" => 10,
    "S" or "Segment_Separator" => 11,
    "WS" or "White_Space" => 12,
    "ON" or "Other_Neutral" => 13,
    "LRE" or "Left_To_Right_Embedding" => 14,
    "LRO" or "Left_To_Right_Override" => 15,
    "RLE" or "Right_To_Left_Embedding" => 16,
    "RLO" or "Right_To_Left_Override" => 17,
    "PDF" or "Pop_Directional_Format" => 18,
    "LRI" or "Left_To_Right_Isolate" => 19,
    "RLI" or "Right_To_Left_Isolate" => 20,
    "FSI" or "First_Strong_Isolate" => 21,
    "PDI" or "Pop_Directional_Isolate" => 22,
    _ => throw new InvalidDataException($"unknown Bidi_Class '{name}'"),
};

// DerivedBidiClass.txt: "# @missing: <range>; <Long_Name>" lines give the defaults for unassigned code points
// (R/AL/ET blocks), applied in file order, then explicit "<range> ; <Short>" lines override them.
static List<(uint Start, uint End, byte Code)> ParseBidiClassRanges(string path)
{
    var classes = new byte[0x110000];
    var explicitLines = new List<(uint, uint, byte)>();
    foreach (var raw in File.ReadLines(path))
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("# @missing:", StringComparison.Ordinal))
        {
            var parts = trimmed["# @missing:".Length..].Split(';');
            var (s, e) = ParseCodepointRange(parts[0].Trim());
            var c = BidiClassCode(parts[1].Trim());
            for (var cp = s; cp <= e; cp++) classes[cp] = c;
            continue;
        }
        var line = StripComment(raw);
        if (line.Length == 0) continue;
        var fields = line.Split(';', 2);
        if (fields.Length != 2) continue;
        var (start, end) = ParseCodepointRange(fields[0].Trim());
        explicitLines.Add((start, end, BidiClassCode(fields[1].Trim())));
    }
    foreach (var (start, end, code) in explicitLines)
        for (var cp = start; cp <= end; cp++) classes[cp] = code;

    var result = new List<(uint, uint, byte)>();
    var runStart = 0u;
    for (var cp = 1u; cp <= 0x110000; cp++)
    {
        if (cp < 0x110000 && classes[cp] == classes[runStart]) continue;
        if (classes[runStart] != 0) result.Add((runStart, cp - 1, classes[runStart]));
        runStart = cp;
    }
    return result;
}

// "<cp>; <target>[; <code>] # comment" lines (BidiMirroring.txt, BidiBrackets.txt).
static List<(uint Codepoint, uint Target, byte Code)> ParseMapping(string path, Func<string, byte> code)
{
    var result = new List<(uint, uint, byte)>();
    foreach (var raw in File.ReadLines(path))
    {
        var line = StripComment(raw);
        if (line.Length == 0) continue;
        var parts = line.Split(';');
        result.Add((Convert.ToUInt32(parts[0].Trim(), 16), Convert.ToUInt32(parts[1].Trim(), 16), code(parts.Length > 2 ? parts[2].Trim() : "")));
    }
    result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
    return result;
}

static string StripComment(string line)
{
    var hash = line.IndexOf('#');
    return (hash >= 0 ? line[..hash] : line).Trim();
}

static (uint Start, uint End) ParseCodepointRange(string field)
{
    var dots = field.IndexOf("..", StringComparison.Ordinal);
    if (dots < 0) { var v = Convert.ToUInt32(field, 16); return (v, v); }
    var start = Convert.ToUInt32(field[..dots], 16);
    var end = Convert.ToUInt32(field[(dots + 2)..], 16);
    return (start, end);
}

// Binary layout: 4 bytes little-endian entry count, then count * (u32 codepoint, u32 target, u8 code).
static void WriteMapping(string path, IReadOnlyList<(uint Codepoint, uint Target, byte Code)> entries)
{
    using var stream = File.Create(path);
    using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
    writer.Write(entries.Count);
    foreach (var (codepoint, target, code) in entries) { writer.Write(codepoint); writer.Write(target); writer.Write(code); }
}

// Binary layout: 4 bytes little-endian range count, then count * (u32 start, u32 end, u8 category).
static void WriteTable(string path, IReadOnlyList<(uint Start, uint End, byte Code)> ranges)
{
    using var stream = File.Create(path);
    using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
    writer.Write(ranges.Count);
    foreach (var (start, end, code) in ranges) { writer.Write(start); writer.Write(end); writer.Write(code); }
}
