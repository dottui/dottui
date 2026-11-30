// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Text.RegularExpressions;
using DotTui.Editing;
using DotTui.Styling;

namespace DotTui.TextMate;

/// <summary>
/// An <see cref="ISyntaxHighlighter"/> driven by a TextMate grammar. Scopes are mapped to the <c>Syntax*</c> tokens of a
/// <see cref="Theme"/> by longest dotted-prefix match, innermost scope first (<c>comment</c> to <see cref="ThemeToken.SyntaxComment"/>,
/// <c>keyword.operator</c> to <see cref="ThemeToken.SyntaxOperator"/>, <c>keyword</c> and <c>storage</c> to <see cref="ThemeToken.SyntaxKeyword"/>,
/// <c>string</c>, <c>constant.numeric</c>, <c>constant</c>, types, functions, <c>variable</c>, <c>punctuation</c>, tags and attribute names);
/// text with no mapped scope is left unstyled.
/// </summary>
/// <remarks>
/// The state returned for each line carries the rule stack in <see cref="SyntaxState.Data"/> with value equality, so an editor
/// that re-highlights from an edit and stops once a line's start state matches the cached one gets exactly the same result as
/// highlighting the whole document. Highlighting never throws: a regular expression that exceeds its 50 ms budget leaves the
/// rest of that line unstyled. An instance is immutable after construction and may be shared between threads.
/// </remarks>
public sealed class TextMateHighlighter : ISyntaxHighlighter
{
    private readonly RuleStack _initial;
    private readonly RuleResolver _resolver;
    private readonly Style[] _styles;

    /// <summary>Creates a highlighter for <paramref name="grammar"/>.</summary>
    /// <param name="grammar">The grammar to highlight with.</param>
    /// <param name="registry">Resolves <c>include</c>s of other grammars; includes of unregistered scopes are ignored.</param>
    /// <param name="theme">The theme whose <c>Syntax*</c> tokens style the scopes.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public TextMateHighlighter(TextMateGrammar grammar, TextMateRegistry registry, Theme theme)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(theme);
        Grammar = grammar;
        _resolver = new RuleResolver(grammar, registry);
        _initial = RuleStack.CreateRoot(grammar);
        _styles = new Style[Enum.GetValues<SyntaxKind>().Length];
        foreach (var kind in Enum.GetValues<SyntaxKind>())
        {
            ThemeToken? token = kind switch
            {
                SyntaxKind.Comment => ThemeToken.SyntaxComment,
                SyntaxKind.Operator => ThemeToken.SyntaxOperator,
                SyntaxKind.Keyword => ThemeToken.SyntaxKeyword,
                SyntaxKind.String => ThemeToken.SyntaxString,
                SyntaxKind.Number => ThemeToken.SyntaxNumber,
                SyntaxKind.Constant => ThemeToken.SyntaxConstant,
                SyntaxKind.Type => ThemeToken.SyntaxType,
                SyntaxKind.Function => ThemeToken.SyntaxFunction,
                SyntaxKind.Variable => ThemeToken.SyntaxVariable,
                SyntaxKind.Punctuation => ThemeToken.SyntaxPunctuation,
                SyntaxKind.Tag => ThemeToken.SyntaxTag,
                SyntaxKind.Attribute => ThemeToken.SyntaxAttribute,
                _ => null,
            };
            _styles[(int)kind] = token is { } t ? theme.Resolve(t) : Style.Default;
        }
    }

    /// <summary>The grammar this highlighter applies.</summary>
    public TextMateGrammar Grammar { get; }

    /// <inheritdoc/>
    public SyntaxState HighlightLine(ReadOnlySpan<char> line, SyntaxState previous, IBufferWriter<HighlightSpan> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var isFirstLine = previous.Data is null;
        var stack = previous.Data is RuleStack carried && ReferenceEquals(carried.Origin, Grammar) ? carried : _initial;
        var text = string.Concat(line, "\n");
        var tokenizer = LineTokenizer.Rent();
        try
        {
            stack = tokenizer.Tokenize(_resolver, _styles, output, text, line.Length, isFirstLine, stack);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A pathological pattern (or a regex timeout): keep the last consistent stack and leave the rest of the line unstyled.
            stack = tokenizer.Current;
        }
        finally
        {
            tokenizer.Return();
        }
        return new SyntaxState(0, null, stack);
    }
}
