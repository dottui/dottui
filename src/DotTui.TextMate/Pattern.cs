// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace DotTui.TextMate;

/// <summary>One grammar regular expression: the Oniguruma source plus its lazily built .NET variants.</summary>
/// <remarks>
/// <c>\A</c> and <c>\G</c> only match in some scan positions, so a pattern that uses them keeps up to four compiled variants
/// (each anchor either live or replaced by a never-matching group). The variant with every anchor live is built eagerly so
/// a bad pattern is reported when the grammar loads, not while highlighting.
/// </remarks>
internal sealed class Pattern
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly ConcurrentDictionary<string, Pattern> s_dynamic = new(StringComparer.Ordinal);
    private const int DynamicCacheLimit = 4096;

    private readonly Regex?[] _variants = new Regex?[4];
    private readonly bool _usesA;
    private readonly bool _usesG;

    /// <summary>The Oniguruma source.</summary>
    internal string Source { get; }

    /// <summary>Why the pattern could not be compiled, or null when it can.</summary>
    internal string? Error { get; }

    /// <summary>True when the source uses <c>\G</c>, so a match depends on the scan position and cannot be cached.</summary>
    internal bool UsesSearchAnchor => _usesG;

    /// <summary>True when the source contains numeric back-references (only meaningful for end and while patterns).</summary>
    internal bool HasBackReferences { get; }

    /// <summary>Translates and compiles <paramref name="source"/>; failures are captured in <see cref="Error"/> rather than thrown.</summary>
    /// <param name="source">The Oniguruma source.</param>
    /// <param name="deferBackReferences">When true the pattern holds back-references to be substituted later: it is only validated, with the references replaced by a placeholder.</param>
    internal Pattern(string source, bool deferBackReferences = false)
    {
        Source = source;
        HasBackReferences = OnigTranslator.HasBackReferences(source);
        var probe = deferBackReferences && HasBackReferences ? OnigTranslator.SubstituteBackReferences(source, static _ => "x") : source;
        try
        {
            var result = OnigTranslator.Translate(probe);
            _usesA = result.UsesStartAnchor;
            _usesG = result.UsesSearchAnchor;
            var regex = new Regex(result.Pattern, Options, MatchTimeout);
            if (!(deferBackReferences && HasBackReferences)) _variants[Index(allowA: true, allowG: true)] = regex;
        }
        catch (NotSupportedException ex)
        {
            Error = ex.Message;
        }
        catch (ArgumentException ex)
        {
            Error = ex.Message;
        }
    }

    /// <summary>Returns the pattern for an end or while source after back-reference substitution, sharing compiled instances across calls.</summary>
    internal static Pattern Dynamic(string source)
    {
        if (s_dynamic.TryGetValue(source, out var cached)) return cached;
        if (s_dynamic.Count >= DynamicCacheLimit) s_dynamic.Clear();
        return s_dynamic.GetOrAdd(source, static s => new Pattern(s));
    }

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Multiline;

    private int Index(bool allowA, bool allowG) => (_usesA && allowA ? 1 : 0) | (_usesG && allowG ? 2 : 0);

    /// <summary>Returns the compiled regex for the given anchor availability, or null when the pattern is unusable.</summary>
    /// <param name="allowStartAnchor">Whether <c>\A</c> may match (first line of the document).</param>
    /// <param name="allowSearchAnchor">Whether <c>\G</c> may match (the scan is at the anchor position).</param>
    internal Regex? GetRegex(bool allowStartAnchor, bool allowSearchAnchor)
    {
        if (Error is not null) return null;
        var index = Index(allowStartAnchor, allowSearchAnchor);
        var regex = Volatile.Read(ref _variants[index]);
        if (regex is not null) return regex;
        try
        {
            var result = OnigTranslator.Translate(Source, allowStartAnchor, allowSearchAnchor);
            regex = new Regex(result.Pattern, Options, MatchTimeout);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            return null;
        }
        Volatile.Write(ref _variants[index], regex);
        return regex;
    }
}
