// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Unicode;

namespace DotTui.UnitTests;

/// <summary>Runs every code-point line of the official Unicode 17.0.0 grapheme cluster break test
/// vectors (data/unicode/17.0.0/GraphemeBreakTest.txt, fetched from unicode.org/Public/17.0.0/ucd/
/// auxiliary/GraphemeBreakTest.txt) through <see cref="GraphemeBreaker"/> and asserts every line's
/// break/no-break decisions match the standard exactly, including GB9c (Indic_Conjunct_Break). This is
/// the framework's official-vectors evidence for the unicode-width acceptance row's grapheme claim: the
/// hand-written case in CoreTests.cs is a smoke test, not a conformance report.</summary>
[TestClass]
public sealed class GraphemeBreakConformanceTests
{
    private sealed record TestCase(int LineNumber, string Description, List<int> Codepoints, List<bool> BreakBetween);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repo root (DotTui.slnx) from " + AppContext.BaseDirectory);
    }

    private static List<TestCase> LoadCases()
    {
        var path = Path.Combine(FindRepoRoot(), "data", "unicode", "17.0.0", "GraphemeBreakTest.txt");
        var cases = new List<TestCase>();
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNumber++;
            var hash = raw.IndexOf('#');
            var head = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (head.Length == 0) continue;
            var description = hash >= 0 ? raw[(hash + 1)..].Trim() : "";
            var tokens = head.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // Format: <marker> <cp> <marker> <cp> ... <cp> <marker>, alternating between the break markers
            // ('÷' = break, '×' = no break) and hex code points, starting with the sot marker and ending
            // with the eot marker (GB1/GB2 - never a meaningful interior boundary). An odd token count of
            // at least 3 (one marker-codepoint-marker triple) is therefore required for a well-formed line.
            if (tokens.Length < 3 || tokens.Length % 2 == 0) throw new InvalidOperationException($"GraphemeBreakTest.txt line {lineNumber}: malformed test line '{raw}'.");
            var codepoints = new List<int>();
            for (var i = 1; i < tokens.Length; i += 2) codepoints.Add(Convert.ToInt32(tokens[i], 16));
            var breakBetween = new List<bool>();
            for (var i = 2; i < tokens.Length - 1; i += 2) breakBetween.Add(tokens[i] == "÷");
            cases.Add(new TestCase(lineNumber, description, codepoints, breakBetween));
        }
        return cases;
    }

    [TestMethod]
    [TestCategory("acceptance:unicode-width")]
    public void GraphemeBreakTestConformance()
    {
        var cases = LoadCases();
        var failures = new List<string>();
        foreach (var tc in cases)
        {
            var text = string.Concat(tc.Codepoints.Select(char.ConvertFromUtf32));

            // Expected break offsets: the UTF-16 offset immediately after each interior code point whose
            // following marker is '÷'.
            var expectedBreaks = new HashSet<int>();
            var offset = 0;
            for (var i = 0; i < tc.Codepoints.Count - 1; i++)
            {
                offset += char.ConvertFromUtf32(tc.Codepoints[i]).Length;
                if (tc.BreakBetween[i]) expectedBreaks.Add(offset);
            }

            var segments = GraphemeBreaker.Segment(text);
            var actualBreaks = new HashSet<int>();
            var pos = 0;
            for (var i = 0; i < segments.Count - 1; i++)
            {
                pos += segments[i].Length;
                actualBreaks.Add(pos);
            }

            if (!expectedBreaks.SetEquals(actualBreaks))
                failures.Add($"line {tc.LineNumber}: expected breaks at [{string.Join(",", expectedBreaks.Order())}], got [{string.Join(",", actualBreaks.Order())}] for codepoints [{string.Join(" ", tc.Codepoints.Select(cp => cp.ToString("X4")))}] ({tc.Description})");
        }

        var passed = cases.Count - failures.Count;
        Console.WriteLine($"GraphemeBreakTest.txt conformance: {passed}/{cases.Count} passed.");
        if (failures.Count > 0)
        {
            Console.WriteLine("First 20 failures:");
            foreach (var failure in failures.Take(20)) Console.WriteLine("  " + failure);
        }
        Assert.HasCount(0, failures);
    }
}
