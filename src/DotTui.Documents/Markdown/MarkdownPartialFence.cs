// SPDX-License-Identifier: MIT

namespace DotTui.Documents;

/// <summary>Keeps a streamed code block from flickering: while the closing fence is still arriving, its first characters (<c>``</c> of <c>```</c>) are the last line
/// of an unclosed block's content. pi trims them; so does the renderer.</summary>
internal static class MarkdownPartialFence
{
    /// <summary>Returns <paramref name="document"/>, or a re-parse of <paramref name="source"/> with the fence completed when <paramref name="source"/> ends in a partial closing fence.</summary>
    /// <param name="document">The document parsed from <paramref name="source"/>.</param>
    /// <param name="source">The source text; line endings must already be <c>\n</c>.</param>
    /// <param name="options">The options <paramref name="document"/> was parsed with.</param>
    public static MarkdownDocument Stabilize(MarkdownDocument document, string source, MarkdownParseOptions options)
    {
        var lastLine = source[(source.LastIndexOf('\n') + 1)..].TrimStart(' ', '\t', '>');
        if (lastLine.Length == 0 || lastLine[0] is not ('`' or '~')) return document;
        foreach (var c in lastLine) if (c != lastLine[0]) return document;

        if (LastCodeBlock(document.Blocks) is not { Fenced: true } partial || LastLine(partial.Code) != lastLine) return document;
        // Completing the last line into a fence longer than any opener closes an unclosed block and changes nothing else.
        var completed = CommonMarkParser.Parse(source + new string(lastLine[0], 64), options, null);
        if (LastCodeBlock(completed.Blocks) is not { Fenced: true } closed) return document;
        var expected = closed.Code.Length == 0 ? lastLine : StripNewline(closed.Code) + "\n" + lastLine;
        return StripNewline(partial.Code) == expected ? completed : document;
    }

    private static string StripNewline(string code) => code.EndsWith('\n') ? code[..^1] : code;

    private static string LastLine(string code)
    {
        var trimmed = StripNewline(code);
        return trimmed[(trimmed.LastIndexOf('\n') + 1)..];
    }

    private static MarkdownCodeBlock? LastCodeBlock(IReadOnlyList<MarkdownBlock> blocks)
    {
        for (var block = blocks.Count > 0 ? blocks[^1] : null; block is not null;)
        {
            switch (block)
            {
                case MarkdownCodeBlock code: return code;
                case MarkdownList { Items.Count: > 0 } list:
                    {
                        var children = list.Items[^1].Children;
                        block = children.Count > 0 ? children[^1] : null;
                        break;
                    }
                case MarkdownBlockQuote { Children.Count: > 0 } quote: block = quote.Children[^1]; break;
                default: return null;
            }
        }
        return null;
    }
}
