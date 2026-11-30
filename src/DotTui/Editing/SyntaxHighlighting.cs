// SPDX-License-Identifier: MIT

using System.Buffers;

namespace DotTui.Editing;

/// <summary>One styled span within a highlighted line, as produced by an <see cref="ISyntaxHighlighter"/>.</summary>
/// <param name="Start">The zero-based character offset within the line where the span begins.</param>
/// <param name="Length">The number of characters the span covers.</param>
/// <param name="Style">The style applied to the span.</param>
public readonly record struct HighlightSpan(int Start, int Length, Style Style);

/// <summary>Opaque per-line state carried between successive <see cref="ISyntaxHighlighter.HighlightLine"/> calls, letting a highlighter track state that spans line boundaries (e.g. an open block comment).</summary>
/// <remarks>Two states are equal when <see cref="Token"/>, <see cref="Payload"/> and <see cref="Data"/> are all equal. <see cref="Data"/> is compared with <see cref="object.Equals(object?)"/>, so any object stored there must implement value equality: callers (for example an editor that re-highlights only until a line's start state converges with its cached one) rely on equal states meaning identical highlighting of the following lines.</remarks>
/// <param name="Token">A highlighter-defined token identifying the carried state.</param>
/// <param name="Payload">Optional highlighter-defined auxiliary data.</param>
/// <param name="Data">Optional highlighter-defined structured state. It MUST implement value equality (and a matching hash code) and SHOULD be immutable.</param>
public readonly record struct SyntaxState(int Token = 0, string? Payload = null, object? Data = null);

/// <summary>Contract implemented by line-based syntax highlighters, such as those that style source in a code view or a text editor.</summary>
public interface ISyntaxHighlighter
{
    /// <summary>Highlights one line, given the state carried from the previous line.</summary>
    /// <param name="line">The line's text.</param>
    /// <param name="previous">The state returned for the preceding line, or the default state for the first line.</param>
    /// <param name="output">Receives the highlighted spans found on this line.</param>
    /// <returns>The state to carry into the next line.</returns>
    SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output);
}

/// <summary>Resolves a language id, such as a Markdown fence info string, to a highlighter. Lets a renderer ask for "the highlighter for
/// <c>kotlin</c>" without referencing the package that supplies the grammar.</summary>
public interface ISyntaxHighlighterProvider
{
    /// <summary>Returns the highlighter for <paramref name="languageId"/>, or <see langword="null"/> when the provider has none (the caller renders plain text).</summary>
    /// <param name="languageId">A language id or alias, such as <c>csharp</c>, <c>cs</c> or <c>js</c>; matched case-insensitively.</param>
    /// <returns>A highlighter, or <see langword="null"/> for an unknown language.</returns>
    ISyntaxHighlighter? ForLanguage(string languageId);
}

/// <summary>A reusable <see cref="IBufferWriter{T}"/> that collects the spans one line produced.</summary>
internal sealed class HighlightSpanBuffer : IBufferWriter<HighlightSpan>
{
    private readonly List<HighlightSpan> _items = [];
    private HighlightSpan[] _scratch = new HighlightSpan[8];

    public IReadOnlyList<HighlightSpan> Items => _items;

    public void Clear() => _items.Clear();

    public void Advance(int count) { for (var i = 0; i < count; i++) _items.Add(_scratch[i]); }

    public Memory<HighlightSpan> GetMemory(int sizeHint = 0) { Ensure(sizeHint); return _scratch; }

    public Span<HighlightSpan> GetSpan(int sizeHint = 0) { Ensure(sizeHint); return _scratch; }

    private void Ensure(int sizeHint) { if (sizeHint > _scratch.Length) Array.Resize(ref _scratch, Math.Max(sizeHint, _scratch.Length * 2)); }
}
