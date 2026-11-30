// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Text.RegularExpressions;
using DotTui.Editing;

namespace DotTui.TextMate;

/// <summary>
/// Tokenizes one line with the standard TextMate algorithm (as implemented by vscode-textmate): at each position the
/// earliest match among the current rule's end pattern and child rules wins, ties go to the earlier rule, and the rule stack
/// grows and shrinks as begin and end patterns match. The line is scanned with a trailing <c>\n</c> so patterns can match the
/// line break, and the output is clipped back to the real line length.
/// </summary>
/// <remarks>One instance per thread is reused between lines, so a line costs a handful of allocations (the line string, regex matches and any new rule frames).</remarks>
internal sealed class LineTokenizer
{
    private static long s_serial;

    [ThreadStatic]
    private static LineTokenizer? t_cached;

    private readonly Dictionary<Regex, CachedMatch> _cache = new();
    private RuleResolver _resolver = null!;
    private Style[] _styles = null!;
    private IBufferWriter<HighlightSpan> _output = null!;
    private string _lineText = string.Empty;
    private int _visibleLength;
    private int _lastEnd;
    private long _serial;
    private int _pendingStart = -1;
    private int _pendingEnd;
    private SyntaxKind _pendingKind;

    private readonly record struct CachedMatch(int SearchPosition, Match? Match);

    private readonly record struct ScanResult(Rule? Rule, bool IsEnd, Match? Match);

    /// <summary>The stack at the start of the scan step in progress; on a failure this is the last consistent state.</summary>
    internal RuleStack Current { get; private set; } = null!;

    internal static LineTokenizer Rent()
    {
        var tokenizer = t_cached ?? new LineTokenizer();
        t_cached = null;
        return tokenizer;
    }

    internal void Return()
    {
        _output = null!;
        _resolver = null!;
        _styles = null!;
        _lineText = string.Empty;
        _cache.Clear();
        t_cached = this;
    }

    /// <summary>Tokenizes <paramref name="text"/> (the line plus its trailing newline) starting from <paramref name="stack"/>.</summary>
    /// <returns>The stack to carry to the next line.</returns>
    internal RuleStack Tokenize(RuleResolver resolver, Style[] styles, IBufferWriter<HighlightSpan> output, string text, int visibleLength, bool isFirstLine, RuleStack stack)
    {
        _resolver = resolver;
        _styles = styles;
        _output = output;
        _lineText = text;
        _visibleLength = visibleLength;
        _lastEnd = 0;
        _pendingStart = -1;
        _serial = Interlocked.Increment(ref s_serial);
        _cache.Clear();
        Current = stack;
        try
        {
            return Run(text, isFirstLine, 0, stack, checkWhile: true, top: true);
        }
        finally
        {
            FlushPending();
        }
    }

    private RuleStack Run(string text, bool isFirstLine, int linePos, RuleStack stack, bool checkWhile, bool top)
    {
        var lineLength = text.Length;
        var anchorPos = -1;
        if (checkWhile) (stack, linePos, anchorPos, isFirstLine) = CheckWhile(text, isFirstLine, linePos, stack);

        while (true)
        {
            if (top) Current = stack;
            var scan = Scan(stack, text, isFirstLine, linePos, anchorPos);
            if (scan.Match is not { } m)
            {
                Produce(stack.ContentScopes, lineLength);
                return stack;
            }
            var matchStart = m.Index;
            var matchEnd = m.Index + m.Length;
            var hasAdvanced = matchEnd > linePos;

            if (scan.IsEnd)
            {
                var poppedRule = stack.Rule;
                Produce(stack.ContentScopes, matchStart);
                stack = stack.WithContentScopes(stack.NameScopes);
                HandleCaptures(poppedRule.EndCaptures, m, text, isFirstLine, stack);
                Produce(stack.ContentScopes, matchEnd);
                var popped = stack;
                stack = stack.Parent!;
                anchorPos = popped.AnchorPosition(_serial);
                if (!hasAdvanced && popped.EnterPosition(_serial) == linePos)
                {
                    // The grammar pushed and popped a rule without advancing: stop rather than loop.
                    stack = popped;
                    Produce(stack.ContentScopes, lineLength);
                    return stack;
                }
            }
            else
            {
                var rule = scan.Rule!;
                Produce(stack.ContentScopes, matchStart);
                var beforePush = stack;
                var nameScopes = stack.ContentScopes.Push(rule.Name);
                stack = stack.Push(rule, linePos, anchorPos, matchEnd == lineLength, null, nameScopes, nameScopes, _serial);
                if (rule.Kind is RuleKind.BeginEnd or RuleKind.BeginWhile)
                {
                    HandleCaptures(rule.BeginCaptures, m, text, isFirstLine, stack);
                    Produce(stack.ContentScopes, matchEnd);
                    anchorPos = matchEnd;
                    stack = stack.WithContentScopes(nameScopes.Push(rule.ContentName));
                    var closing = rule.Kind == RuleKind.BeginEnd ? rule.End! : rule.While!;
                    if (closing.HasBackReferences)
                        stack = stack.WithEndSource(OnigTranslator.SubstituteBackReferences(closing.Source, group => GroupText(m, group)));
                    if (!hasAdvanced && beforePush.HasSameRuleAs(stack, _serial))
                    {
                        // The same rule was pushed again without advancing: pop it and give up on the line.
                        stack = stack.Parent!;
                        Produce(stack.ContentScopes, lineLength);
                        return stack;
                    }
                }
                else
                {
                    HandleCaptures(rule.Captures, m, text, isFirstLine, stack);
                    Produce(stack.ContentScopes, matchEnd);
                    stack = stack.Parent!;
                    if (!hasAdvanced)
                    {
                        // A match rule that neither advances nor pushes would loop forever.
                        stack = stack.Parent ?? stack;
                        Produce(stack.ContentScopes, lineLength);
                        return stack;
                    }
                }
            }

            if (matchEnd > linePos)
            {
                linePos = matchEnd;
                isFirstLine = false;
            }
        }
    }

    private (RuleStack Stack, int LinePos, int AnchorPos, bool IsFirstLine) CheckWhile(string text, bool isFirstLine, int linePos, RuleStack stack)
    {
        var anchorPos = stack.BeginCapturedEol ? 0 : -1;
        List<RuleStack>? whiles = null;
        for (var node = stack; node is not null; node = node.Parent)
            if (node.Rule.Kind == RuleKind.BeginWhile) (whiles ??= []).Add(node);
        if (whiles is null) return (stack, linePos, anchorPos, isFirstLine);

        // Outermost first: a while that stops matching ends its rule and everything nested inside it.
        for (var k = whiles.Count - 1; k >= 0; k--)
        {
            var frame = whiles[k];
            var pattern = frame.EndSource is null ? frame.Rule.While! : Pattern.Dynamic(frame.EndSource);
            var regex = pattern.GetRegex(isFirstLine, linePos == anchorPos);
            var match = regex?.Match(text, linePos);
            if (match is { Success: true })
            {
                var end = match.Index + match.Length;
                Produce(frame.ContentScopes, match.Index);
                HandleCaptures(frame.Rule.WhileCaptures, match, text, isFirstLine, frame);
                Produce(frame.ContentScopes, end);
                anchorPos = end;
                if (end > linePos)
                {
                    linePos = end;
                    isFirstLine = false;
                }
            }
            else
            {
                stack = frame.Parent!;
                break;
            }
        }
        return (stack, linePos, anchorPos, isFirstLine);
    }

    private ScanResult Scan(RuleStack stack, string text, bool allowStartAnchor, int linePos, int anchorPos)
    {
        var allowSearchAnchor = linePos == anchorPos;
        var rule = stack.Rule;
        Pattern? end = null;
        if (rule.Kind == RuleKind.BeginEnd) end = stack.EndSource is null ? rule.End : Pattern.Dynamic(stack.EndSource);
        var children = _resolver.ChildrenOf(rule);

        Match? best = null;
        Rule? bestRule = null;
        var bestIsEnd = false;
        var bestIndex = int.MaxValue;

        if (end is not null && !rule.ApplyEndPatternLast) Consider(end, null, true);
        foreach (var child in children)
        {
            if (bestIndex == linePos) break;
            Consider(child.Kind == RuleKind.Match ? child.Match! : child.Begin!, child, false);
        }
        if (end is not null && rule.ApplyEndPatternLast && bestIndex != linePos) Consider(end, null, true);
        return new ScanResult(bestRule, bestIsEnd, best);

        void Consider(Pattern pattern, Rule? candidate, bool isEnd)
        {
            var regex = pattern.GetRegex(allowStartAnchor, allowSearchAnchor);
            if (regex is null) return;
            var match = Find(regex, pattern.UsesSearchAnchor && allowSearchAnchor, text, linePos);
            if (match is null || match.Index >= bestIndex) return;
            best = match;
            bestIndex = match.Index;
            bestRule = candidate;
            bestIsEnd = isEnd;
        }
    }

    // A pattern that found nothing from an earlier position still finds nothing from a later one, and a match found at or
    // after the current position is still the leftmost match; only \G-dependent patterns and nested (truncated) scans skip the cache.
    private Match? Find(Regex regex, bool positionDependent, string text, int linePos)
    {
        var cacheable = !positionDependent && ReferenceEquals(text, _lineText);
        if (cacheable && _cache.TryGetValue(regex, out var cached) && cached.SearchPosition <= linePos && (cached.Match is null || cached.Match.Index >= linePos))
            return cached.Match;
        var match = regex.Match(text, linePos);
        var result = match.Success ? match : null;
        if (cacheable) _cache[regex] = new CachedMatch(linePos, result);
        return result;
    }

    private static string GroupText(Match match, int group)
    {
        if (group >= match.Groups.Count) return string.Empty;
        var g = match.Groups[group];
        return g.Success ? g.Value : string.Empty;
    }

    private void HandleCaptures(Capture?[]? captures, Match match, string text, bool isFirstLine, RuleStack stack)
    {
        if (captures is null || captures.Length == 0) return;
        var maxEnd = match.Index + match.Length;
        List<(ScopeNode Scopes, int End)>? local = null;
        var count = Math.Min(captures.Length, match.Groups.Count);
        for (var i = 0; i < count; i++)
        {
            var capture = captures[i];
            if (capture is null) continue;
            var group = match.Groups[i];
            if (!group.Success || group.Length == 0) continue;
            var captureStart = group.Index;
            var captureEnd = group.Index + group.Length;
            if (captureStart > maxEnd) break;

            while (local is { Count: > 0 } && local[^1].End <= captureStart)
            {
                Produce(local[^1].Scopes, local[^1].End);
                local.RemoveAt(local.Count - 1);
            }
            Produce(local is { Count: > 0 } ? local[^1].Scopes : stack.ContentScopes, captureStart);

            if (capture.Patterns is not null)
            {
                var nameScopes = stack.ContentScopes.Push(capture.Name);
                var nested = stack.Push(capture.Patterns, captureStart, -1, false, null, nameScopes, nameScopes, _serial);
                Run(text.Substring(0, captureEnd), isFirstLine && captureStart == 0, captureStart, nested, checkWhile: false, top: false);
                continue;
            }
            if (capture.Name is not null)
            {
                var scopes = (local is { Count: > 0 } ? local[^1].Scopes : stack.ContentScopes).Push(capture.Name);
                (local ??= []).Add((scopes, captureEnd));
            }
        }
        while (local is { Count: > 0 })
        {
            Produce(local[^1].Scopes, local[^1].End);
            local.RemoveAt(local.Count - 1);
        }
    }

    private void Produce(ScopeNode scopes, int endIndex)
    {
        if (_lastEnd >= endIndex) return;
        var start = _lastEnd;
        _lastEnd = endIndex;
        var end = Math.Min(endIndex, _visibleLength);
        if (end <= start) return;
        var kind = scopes.Kind;
        if (_pendingStart >= 0 && _pendingKind == kind && _pendingEnd == start)
        {
            _pendingEnd = end;
            return;
        }
        FlushPending();
        if (kind == SyntaxKind.None) return;
        _pendingStart = start;
        _pendingEnd = end;
        _pendingKind = kind;
    }

    private void FlushPending()
    {
        if (_pendingStart < 0) return;
        var span = _output.GetSpan(1);
        span[0] = new HighlightSpan(_pendingStart, _pendingEnd - _pendingStart, _styles[(int)_pendingKind]);
        _output.Advance(1);
        _pendingStart = -1;
    }
}
