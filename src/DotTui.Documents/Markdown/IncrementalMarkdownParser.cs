// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Documents;

/// <summary>Parses Markdown that arrives in pieces, re-parsing only the end of the text instead of all of it on every piece.</summary>
/// <remarks>
/// <para>After each parse the parser remembers where the last top-level block starts. The next parse starts there: the blocks before it are reused, the text from it
/// to the end is parsed again with the link reference definitions of the reused part already known, and the two are joined. The start moves back to the start of
/// an earlier block while that block is a list or a block quote (either may take in the text that follows), or when no blank line separates it from the block after it.
/// <see cref="ReparsedFromOffset"/> is the offset the last parse started from.</para>
/// <para>A link reference definition can change how an earlier block reads, so when the definitions of the whole text are not the same as before the parser parses
/// everything again. Apart from that, <see cref="Document"/> is the document a one-shot parse of <see cref="Source"/> would give, and <see cref="Complete"/> makes it
/// so unconditionally with one full parse.</para>
/// <para>Parsing happens when <see cref="Document"/> or <see cref="ReparsedFromOffset"/> is read, not in <see cref="Append"/>, so many chunks that arrive between two
/// frames cost one re-parse. Not thread-safe.</para>
/// </remarks>
public sealed class IncrementalMarkdownParser
{
    private readonly MarkdownParseOptions _options;
    private readonly StringBuilder _text = new();
    private string? _source;
    private MarkdownDocument? _document;
    private bool _dirty = true;
    private int _cut;
    private IReadOnlyDictionary<string, LinkReference> _baseReferences = new Dictionary<string, LinkReference>();

    /// <summary>Creates a parser with no text.</summary>
    /// <param name="options">Parse limits and extensions; null for <see cref="MarkdownParseOptions.Default"/>.</param>
    public IncrementalMarkdownParser(MarkdownParseOptions? options = null) => _options = options ?? MarkdownParseOptions.Default;

    /// <summary>All the text appended so far.</summary>
    public string Source => _source ??= _text.ToString();

    /// <summary>The document for <see cref="Source"/>, parsed on demand. Its <see cref="MarkdownDocument.BlockSpans"/> index <see cref="Source"/>.</summary>
    /// <exception cref="MarkdownLimitException">The text, or the part being parsed again, exceeds a limit in the parse options.</exception>
    public MarkdownDocument Document
    {
        get
        {
            Refresh();
            return _document!;
        }
    }

    /// <summary>The offset in <see cref="Source"/> the most recent parse started from: 0 for a full parse, otherwise the start of the first block that was parsed again.</summary>
    public int ReparsedFromOffset
    {
        get
        {
            Refresh();
            return _cut;
        }
    }

    /// <summary>Adds text to the end of <see cref="Source"/>.</summary>
    /// <param name="chunk">The text to add; it may end anywhere, even inside a word or a fence.</param>
    public void Append(ReadOnlySpan<char> chunk)
    {
        if (chunk.IsEmpty) return;
        _text.Append(chunk);
        _source = null;
        _dirty = true;
    }

    /// <summary>Parses all of <see cref="Source"/> from the start, so <see cref="Document"/> is exactly the one-shot result; call it when the text is complete.</summary>
    /// <exception cref="MarkdownLimitException">The text exceeds a limit in the parse options.</exception>
    public void Complete() => FullParse();

    private void Refresh()
    {
        if (!_dirty && _document is not null) return;
        if (_document is null || _document.Blocks.Count == 0 || _document.BlockSpans.Count != _document.Blocks.Count)
        {
            FullParse();
            return;
        }

        var source = Source;
        var cut = ChooseCut(_document, source);
        var baseReferences = cut == _cut ? _baseReferences
            : cut > _cut ? CommonMarkParser.Parse(source[_cut..cut], _options, _baseReferences).References
            : CommonMarkParser.Parse(source[..cut], _options, null).References;
        var tail = CommonMarkParser.Parse(source[cut..], _options, baseReferences);
        if (!SameReferences(tail.References, _document.References))
        {
            FullParse();
            return;
        }

        var kept = 0;
        while (kept < _document.Blocks.Count && _document.BlockSpans[kept].Start < cut) kept++;
        var blocks = new List<MarkdownBlock>(kept + tail.Blocks.Count);
        var spans = new List<MarkdownSourceSpan>(kept + tail.Blocks.Count);
        for (var i = 0; i < kept; i++)
        {
            blocks.Add(_document.Blocks[i]);
            spans.Add(_document.BlockSpans[i]);
        }
        blocks.AddRange(tail.Blocks);
        foreach (var span in tail.BlockSpans) spans.Add(new MarkdownSourceSpan(span.Start + cut, span.Length));

        _document = new MarkdownDocument(blocks, tail.References) { BlockSpans = spans };
        _baseReferences = baseReferences;
        _cut = cut;
        _dirty = false;
    }

    private void FullParse()
    {
        var document = CommonMarkParser.Parse(Source, _options, null);
        _document = document;
        _baseReferences = new Dictionary<string, LinkReference>();
        _cut = 0;
        _dirty = false;
    }

    /// <summary>The start of the first block that has to be parsed again.</summary>
    private static int ChooseCut(MarkdownDocument previous, string source)
    {
        var spans = previous.BlockSpans;
        var i = previous.Blocks.Count - 1;
        while (i > 0 && (previous.Blocks[i - 1] is MarkdownList or MarkdownBlockQuote || !BlankLineBetween(source, spans[i - 1].End, spans[i].Start))) i--;
        return spans[i].Start;
    }

    private static bool BlankLineBetween(string source, int from, int to)
    {
        var newlines = 0;
        for (var i = from; i < to && i < source.Length; i++)
        {
            var isLineBreak = source[i] == '\n' || (source[i] == '\r' && (i + 1 >= source.Length || source[i + 1] != '\n'));
            if (isLineBreak && ++newlines == 2) return true;
        }
        return false;
    }

    private static bool SameReferences(IReadOnlyDictionary<string, LinkReference> a, IReadOnlyDictionary<string, LinkReference> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (label, reference) in a)
        {
            if (!b.TryGetValue(label, out var other) || other != reference) return false;
        }
        return true;
    }
}
