// SPDX-License-Identifier: MIT

using DotTui.Unicode;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

/// <summary>Runs every vector of the official Unicode 17.0.0 UAX #9 conformance files (data/unicode/17.0.0/
/// BidiTest.txt and BidiCharacterTest.txt, fetched from unicode.org/Public/17.0.0/ucd/) through
/// <see cref="BidiAlgorithm"/> and asserts the resolved levels and visual order match exactly. This is the
/// official-vectors evidence behind the bidi-caret acceptance row's display-order claim.</summary>
[TestClass]
[TestCategory("acceptance:bidi-caret")]
public sealed class BidiConformanceTests
{
    private static string DataPath(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Could not locate repo root (DotTui.slnx) from " + AppContext.BaseDirectory), "data", "unicode", "17.0.0", file);
    }

    private static string Levels(byte[] levels) => string.Join(' ', levels.Select(l => l == BidiAlgorithm.RemovedLevel ? "x" : l.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    [TestMethod]
    public void BidiTestConformance()
    {
        string expectedLevels = "", expectedOrder = "";
        int cases = 0, failures = 0;
        var report = new List<string>();
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(DataPath("BidiTest.txt")))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("@Levels:", StringComparison.Ordinal)) { expectedLevels = line["@Levels:".Length..].Trim(); continue; }
            if (line.StartsWith("@Reorder:", StringComparison.Ordinal)) { expectedOrder = line["@Reorder:".Length..].Trim(); continue; }
            if (line[0] == '@') continue;

            var fields = line.Split(';');
            var classes = fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<BidiClass>).ToArray();
            var bitset = int.Parse(fields[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            // Bit 1: auto (P2-P3), bit 2: LTR, bit 4: RTL.
            foreach (var (bit, paragraphLevel) in new[] { (1, -1), (2, 0), (4, 1) })
            {
                if ((bitset & bit) == 0) continue;
                cases++;
                var resolution = BidiAlgorithm.Resolve(classes, paragraphLevel);
                var levels = Levels(resolution.Levels);
                var order = string.Join(' ', BidiAlgorithm.VisualOrder(resolution.Levels, resolution.ParagraphLevel, omitRemoved: true));
                if (levels == expectedLevels && order == expectedOrder) continue;
                failures++;
                if (report.Count < 15)
                    report.Add($"line {lineNumber} [{fields[0]}] para={paragraphLevel}: levels '{levels}' expected '{expectedLevels}'; order '{order}' expected '{expectedOrder}'");
            }
        }
        Assert.IsTrue(cases > 400_000, $"expected the full BidiTest.txt suite, ran {cases} cases");
        Assert.AreEqual(0, failures, $"{failures}/{cases} BidiTest.txt cases failed:\n{string.Join('\n', report)}");
    }

    [TestMethod]
    public void BidiCharacterTestConformance()
    {
        int cases = 0, failures = 0;
        var report = new List<string>();
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(DataPath("BidiCharacterTest.txt")))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var fields = line.Split(';');
            var codepoints = fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToInt32(h, 16)).ToArray();
            // Field 1: 0 = LTR, 1 = RTL, 2 = auto (P2-P3).
            var direction = int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture);
            var paragraphLevel = direction == 2 ? -1 : direction;
            cases++;
            var resolution = BidiAlgorithm.Resolve(codepoints, paragraphLevel);
            var levels = Levels(resolution.Levels);
            var order = string.Join(' ', BidiAlgorithm.VisualOrder(resolution.Levels, resolution.ParagraphLevel, omitRemoved: true));
            var expectedParagraph = fields[2].Trim();
            var expectedLevels = fields[3].Trim();
            var expectedOrder = fields[4].Trim();
            if (resolution.ParagraphLevel.ToString(System.Globalization.CultureInfo.InvariantCulture) == expectedParagraph && levels == expectedLevels && order == expectedOrder) continue;
            failures++;
            if (report.Count < 15)
                report.Add($"line {lineNumber} [{fields[0]}] dir={direction}: para {resolution.ParagraphLevel} expected {expectedParagraph}; levels '{levels}' expected '{expectedLevels}'; order '{order}' expected '{expectedOrder}'");
        }
        Assert.IsTrue(cases > 90_000, $"expected the full BidiCharacterTest.txt suite, ran {cases} cases");
        Assert.AreEqual(0, failures, $"{failures}/{cases} BidiCharacterTest.txt cases failed:\n{string.Join('\n', report)}");
    }
}
