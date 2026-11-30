// SPDX-License-Identifier: MIT

namespace DotTui;

/// <summary>Accumulates text and styled text and builds one <see cref="StyledText"/>, merging neighbouring runs that share a
/// <see cref="Style"/> (hyperlink included). Not thread-safe.</summary>
public sealed class StyledTextBuilder
{
    private readonly List<TextRun> _runs = [];

    /// <summary>Appends <paramref name="text"/> in <paramref name="style"/>. Empty text is ignored.</summary>
    /// <param name="text">The text to append.</param>
    /// <param name="style">The style of the text; the default value is <see cref="Style.Default"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public StyledTextBuilder Append(string text, Style style = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        StyledText.AppendMerged(_runs, text, style);
        return this;
    }

    /// <summary>Appends every run of <paramref name="text"/>, keeping each run's style.</summary>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public StyledTextBuilder Append(StyledText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var run in text) StyledText.AppendMerged(_runs, run.Text, run.Style);
        return this;
    }

    /// <summary>Returns a <see cref="StyledText"/> of everything appended so far. Later appends do not change it.</summary>
    public StyledText Build() => new(_runs);
}
