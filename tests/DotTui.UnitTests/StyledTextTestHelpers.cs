// SPDX-License-Identifier: MIT

namespace DotTui.UnitTests;

/// <summary>Styles and assertions shared by the styled text layout and ANSI parsing tests.</summary>
internal static class StyledTextTestHelpers
{
    internal static readonly Style Plain = Style.Default;
    internal static readonly Style Red = new(Color.Indexed(1), Color.Default);
    internal static readonly Style Green = new(Color.Indexed(2), Color.Default);
    internal static readonly Style Magenta = new(Color.Indexed(5), Color.Default);
    internal static readonly Style OnBlue = new(Color.Default, Color.Indexed(4));
    internal static readonly Style OnRed = new(Color.Default, Color.Indexed(1));
    internal static readonly Style Underlined = new(Color.Default, Color.Default, TextDecorations.Underline);
    internal static readonly Style Bold = new(Color.Default, Color.Default, TextDecorations.Bold);

    internal static Style Linked(string url, Style? over = null) => (over ?? Plain) with { Link = url };

    internal static StyledText Text(params (string Text, Style Style)[] runs) => new(runs.Select(r => new TextRun(r.Text, r.Style)));

    internal static string[] Strings(IReadOnlyList<StyledText> lines) => lines.Select(l => l.ToString()).ToArray();

    /// <summary>Asserts the runs of <paramref name="actual"/> are exactly <paramref name="expected"/>, text and style, in order.</summary>
    internal static void AssertRuns(StyledText actual, params (string Text, Style Style)[] expected)
    {
        var runs = actual.Select(r => (r.Text, r.Style)).ToArray();
        Assert.AreEqual(expected.Length, runs.Length, $"run count: {Describe(actual)}");
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.AreEqual(expected[i].Text, runs[i].Text, $"run {i} text: {Describe(actual)}");
            Assert.AreEqual(expected[i].Style, runs[i].Style, $"run {i} style ({expected[i].Text}): {Describe(actual)}");
        }
    }

    internal static string Describe(StyledText text) => string.Join(" | ", text.Select(r => $"\"{r.Text}\" {r.Style}"));
}
