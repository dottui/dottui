// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;

namespace DotTui.TextMate;

/// <summary>Translates the Oniguruma regular-expression dialect used by TextMate grammars into .NET regex syntax.</summary>
/// <remarks>
/// Anything the translator cannot express throws <see cref="NotSupportedException"/> with a message naming the construct; the
/// caller records that as a grammar diagnostic and disables the rule. The result is meant to be compiled with
/// <see cref="System.Text.RegularExpressions.RegexOptions.Multiline"/> because Oniguruma's <c>^</c> and <c>$</c> are always line anchors.
/// Oniguruma as embedded by TextMate hosts numbers named and plain groups together, left to right; the translator therefore turns
/// named groups into plain groups and rewrites <c>\k&lt;name&gt;</c> to a numbered back-reference.
/// </remarks>
internal static class OnigTranslator
{
    /// <summary>How many times one group may be expanded inside itself when a subexpression call is recursive.</summary>
    private const int MaxCallDepth = 2;

    /// <summary>Upper bound on the translated pattern, so mutually recursive calls cannot explode.</summary>
    private const int MaxPatternLength = 600_000;

    /// <summary>The outcome of one translation.</summary>
    /// <param name="Pattern">The .NET pattern.</param>
    /// <param name="UsesStartAnchor">Whether the source contained <c>\A</c>.</param>
    /// <param name="UsesSearchAnchor">Whether the source contained <c>\G</c>.</param>
    internal readonly record struct Result(string Pattern, bool UsesStartAnchor, bool UsesSearchAnchor);

    /// <summary>Translates <paramref name="onigurumaPattern"/>.</summary>
    /// <param name="onigurumaPattern">The Oniguruma source.</param>
    /// <param name="allowStartAnchor">When false, <c>\A</c> becomes a construct that never matches (the line is not the first of the document).</param>
    /// <param name="allowSearchAnchor">When false, <c>\G</c> becomes a construct that never matches (the scan is not at the anchor position).</param>
    /// <exception cref="NotSupportedException">The pattern uses a construct with no .NET equivalent.</exception>
    internal static Result Translate(string onigurumaPattern, bool allowStartAnchor = true, bool allowSearchAnchor = true)
    {
        ArgumentNullException.ThrowIfNull(onigurumaPattern);
        var groups = new GroupTable();
        // Calls and named references need the group layout first; a plain pattern is translated in one pass.
        if (onigurumaPattern.Contains("\\g", StringComparison.Ordinal) || onigurumaPattern.Contains("\\k", StringComparison.Ordinal) || onigurumaPattern.Contains("(?(", StringComparison.Ordinal))
            new Translator(onigurumaPattern, 0, onigurumaPattern.Length, allowStartAnchor, allowSearchAnchor, groups, collect: true, capture: true, [], false).Run();
        return new Translator(onigurumaPattern, 0, onigurumaPattern.Length, allowStartAnchor, allowSearchAnchor, groups, collect: false, capture: true, [], false).Run();
    }

    /// <summary>True when <paramref name="source"/> contains a numeric back-reference (<c>\1</c> to <c>\9</c>).</summary>
    internal static bool HasBackReferences(string source)
    {
        for (var i = 0; i < source.Length - 1; i++)
        {
            if (source[i] != '\\') continue;
            if (source[i + 1] is >= '1' and <= '9') return true;
            i++;
        }
        return false;
    }

    /// <summary>Replaces each numeric back-reference in <paramref name="source"/> with the escaped text <paramref name="groupText"/> returns for it.</summary>
    internal static string SubstituteBackReferences(string source, Func<int, string> groupText)
    {
        var sb = new StringBuilder(source.Length + 16);
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c != '\\' || i + 1 >= source.Length) { sb.Append(c); continue; }
            var next = source[i + 1];
            if (next is >= '1' and <= '9')
            {
                var j = i + 1;
                var number = 0;
                while (j < source.Length && source[j] is >= '0' and <= '9' && number < 1000) { number = number * 10 + (source[j] - '0'); j++; }
                AppendEscapedLiteral(sb, groupText(number));
                i = j - 1;
                continue;
            }
            sb.Append(c).Append(next);
            i++;
        }
        return sb.ToString();
    }

    private static void AppendEscapedLiteral(StringBuilder sb, string text)
    {
        foreach (var ch in text)
        {
            if (ch is '\\' or '|' or '*' or '+' or '?' or '.' or '^' or '$' or '(' or ')' or '[' or ']' or '{' or '}' or '#' or '-' || char.IsWhiteSpace(ch)) sb.Append('\\');
            sb.Append(ch);
        }
    }

    private sealed class GroupDef(string? name, int number, int innerStart, bool extended)
    {
        internal string? Name { get; } = name;
        internal int Number { get; } = number;
        internal int InnerStart { get; } = innerStart;
        internal int InnerEnd { get; set; } = -1;

        /// <summary>Whether free-spacing mode was on inside the group's body, which a call must replay.</summary>
        internal bool Extended { get; } = extended;
    }

    private sealed class GroupTable
    {
        internal List<GroupDef> Defs { get; } = [];

        internal Dictionary<int, GroupDef> ByStart { get; } = [];

        internal GroupDef? Find(string name)
        {
            if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return number >= 1 && number <= Defs.Count ? Defs[number - 1] : null;
            foreach (var def in Defs) if (def.Name == name) return def;
            return null;
        }
    }

    private readonly record struct GroupFrame(int OutputStart, bool SavedExtended, GroupDef? Def, string? Closer);

    private readonly record struct ClassItem(int Lo, int Hi, string? Raw);

    private sealed class ClassOperand
    {
        internal List<ClassItem> Items { get; } = [];

        /// <summary>Nested classes that cannot be flattened into <see cref="Items"/>: negated ones, and ones with their own intersections.</summary>
        internal List<ClassExpr> Nested { get; } = [];
    }

    /// <summary>A bracket expression: one or more operands joined by <c>&amp;&amp;</c> (intersection), possibly negated.</summary>
    private sealed class ClassExpr
    {
        internal bool Negated { get; set; }

        internal List<ClassOperand> Operands { get; } = [new()];
    }

    private sealed class Translator(string src, int start, int end, bool allowA, bool allowG, GroupTable table, bool collect, bool capture, List<GroupDef> expanding, bool extended)
    {
        private readonly StringBuilder _sb = new(Math.Max(16, end - start + 16));
        private readonly Stack<GroupFrame> _groups = new();
        private int _i = start;
        private int _lastAtom = -1;
        private bool _usesA;
        private bool _usesG;
        private bool _extended = extended;

        internal Result Run()
        {
            while (_i < end)
            {
                var c = src[_i];
                if (_extended)
                {
                    if (c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v') { _i++; continue; }
                    if (c == '#')
                    {
                        while (_i < end && src[_i] != '\n') _i++;
                        continue;
                    }
                }
                switch (c)
                {
                    case '\\': Escape(); break;
                    case '[': { var at = _sb.Length; _sb.Append(ParseClass()); _lastAtom = at; break; }
                    case '(': OpenGroup(); break;
                    case ')': CloseGroup(); break;
                    case '*' or '+' or '?': Quantifier(c); break;
                    case '{': BraceQuantifier(); break;
                    case '|': _sb.Append('|'); _lastAtom = -1; _i++; break;
                    // Oniguruma's ^ does not match at the very end of the text after a trailing newline, but .NET's multiline ^ does. A scanned
                    // line has exactly one newline, at its end, so the only position where ^ may match is the start of the text.
                    case '^': _sb.Append("\\A"); _lastAtom = -1; _i++; break;
                    case '$': _sb.Append('$'); _lastAtom = -1; _i++; break;
                    case '.': _lastAtom = _sb.Length; _sb.Append('.'); _i++; break;
                    default: Literal(); break;
                }
                if (_sb.Length > MaxPatternLength) throw new NotSupportedException("pattern too large after expanding subexpression calls");
            }
            if (_groups.Count > 0) throw new NotSupportedException("unterminated group");
            return new Result(_sb.ToString(), _usesA, _usesG);
        }

        private void Literal()
        {
            var at = _sb.Length;
            var c = src[_i];
            if (char.IsHighSurrogate(c) && _i + 1 < end && char.IsLowSurrogate(src[_i + 1]))
            {
                _sb.Append("(?:").Append(c).Append(src[_i + 1]).Append(')');
                _i += 2;
            }
            else
            {
                _sb.Append(c);
                _i++;
            }
            _lastAtom = at;
        }

        private void Quantifier(char q)
        {
            if (_lastAtom < 0) throw new NotSupportedException("quantifier without a target");
            _i++;
            _sb.Append(q);
            if (_i < end && src[_i] == '?') { _sb.Append('?'); _i++; }
            else if (_i < end && src[_i] == '+') { _i++; WrapAtomic(); }
        }

        private void WrapAtomic()
        {
            _sb.Insert(_lastAtom, "(?>");
            _sb.Append(')');
        }

        private void BraceQuantifier()
        {
            var j = _i + 1;
            var lowStart = j;
            while (j < end && src[j] is >= '0' and <= '9') j++;
            var lowEnd = j;
            var comma = false;
            var upStart = -1;
            var upEnd = -1;
            if (j < end && src[j] == ',')
            {
                comma = true;
                j++;
                upStart = j;
                while (j < end && src[j] is >= '0' and <= '9') j++;
                upEnd = j;
            }
            var valid = j < end && src[j] == '}' && (lowEnd > lowStart || (comma && upEnd > upStart));
            if (!valid || _lastAtom < 0)
            {
                _sb.Append("\\{");
                _lastAtom = _sb.Length - 2;
                _i++;
                return;
            }
            var low = lowEnd > lowStart ? int.Parse(src.AsSpan(lowStart, lowEnd - lowStart), CultureInfo.InvariantCulture) : 0;
            var up = comma ? (upEnd > upStart ? int.Parse(src.AsSpan(upStart, upEnd - upStart), CultureInfo.InvariantCulture) : -1) : low;
            // Oniguruma reads {n,m} with n > m as {m,n} made possessive.
            var possessive = false;
            if (comma && up >= 0 && low > up) { (low, up) = (up, low); possessive = true; }
            _i = j + 1;
            _sb.Append('{').Append(low.ToString(CultureInfo.InvariantCulture));
            if (comma) _sb.Append(',').Append(up >= 0 ? up.ToString(CultureInfo.InvariantCulture) : string.Empty);
            _sb.Append('}');
            if (_i < end && src[_i] == '?') { _sb.Append('?'); _i++; }
            else if (_i < end && src[_i] == '+')
            {
                _i++;
                // In Oniguruma's default syntax {n,m}+ repeats the interval; it is not possessive.
                _sb.Insert(_lastAtom, "(?:");
                _sb.Append(")+");
            }
            if (possessive) WrapAtomic();
        }

        private void PushGroup(int outputStart, GroupDef? def, string? closer = null) =>
            _groups.Push(new GroupFrame(outputStart, _extended, def, closer));

        private void OpenGroup()
        {
            var at = _sb.Length;
            if (_i + 1 < end && src[_i + 1] == '?')
            {
                if (_i + 2 >= end) throw new NotSupportedException("truncated group");
                var d = src[_i + 2];
                switch (d)
                {
                    case '#':
                        {
                            var close = src.IndexOf(')', _i + 3);
                            if (close < 0 || close >= end) throw new NotSupportedException("unterminated comment group");
                            _i = close + 1;
                            return;
                        }
                    case ':' or '=' or '!' or '>':
                        _sb.Append("(?").Append(d);
                        _i += 3;
                        PushGroup(at, null);
                        return;
                    case '<':
                        if (_i + 3 < end && src[_i + 3] is '=' or '!')
                        {
                            _sb.Append("(?<").Append(src[_i + 3]);
                            _i += 4;
                            PushGroup(at, null);
                            return;
                        }
                        NamedGroup('>', at);
                        return;
                    case '\'':
                        NamedGroup('\'', at);
                        return;
                    case '~':
                        // The absence operator (?~X): the longest text that does not contain X.
                        _sb.Append("(?:(?!");
                        _i += 3;
                        PushGroup(at, null, "[\\s\\S])*");
                        return;
                    case '(':
                        ConditionalGroup(at);
                        return;
                    default:
                        Flags(at);
                        return;
                }
            }
            _i++;
            OpenCapturing(null, at);
        }

        // (?(1)yes|no) and (?(<name>)yes|no): .NET spells the condition as the group number.
        private void ConditionalGroup(int at)
        {
            var j = _i + 3;
            int number;
            if (j < end && char.IsAsciiDigit(src[j]))
            {
                var digitsStart = j;
                while (j < end && char.IsAsciiDigit(src[j])) j++;
                number = int.Parse(src.AsSpan(digitsStart, j - digitsStart), CultureInfo.InvariantCulture);
            }
            else if (j < end && src[j] is '<' or '\'')
            {
                var close = src[j] == '<' ? '>' : '\'';
                var nameEnd = src.IndexOf(close, j + 1);
                if (nameEnd < 0 || nameEnd >= end) throw new NotSupportedException("malformed conditional group");
                var name = src.Substring(j + 1, nameEnd - j - 1);
                number = collect ? 1 : (table.Find(name)?.Number ?? throw new NotSupportedException($"condition on undefined group '{name}'"));
                j = nameEnd + 1;
            }
            else
            {
                throw new NotSupportedException("conditional group with an expression condition");
            }
            if (j >= end || src[j] != ')') throw new NotSupportedException("malformed conditional group");
            _sb.Append("(?(").Append(number.ToString(CultureInfo.InvariantCulture)).Append(')');
            _i = j + 1;
            PushGroup(at, null);
        }

        private void NamedGroup(char close, int at)
        {
            var nameStart = _i + 3;
            var nameEnd = src.IndexOf(close, nameStart);
            if (nameEnd < 0 || nameEnd == nameStart || nameEnd >= end) throw new NotSupportedException("malformed group name");
            var name = src.Substring(nameStart, nameEnd - nameStart);
            _i = nameEnd + 1;
            OpenCapturing(name, at);
        }

        // _i is just after the group opener.
        private void OpenCapturing(string? name, int at)
        {
            GroupDef? def;
            if (collect)
            {
                def = new GroupDef(name, table.Defs.Count + 1, _i, _extended);
                table.Defs.Add(def);
                table.ByStart[_i] = def;
            }
            else
            {
                table.ByStart.TryGetValue(_i, out def);
            }
            _sb.Append(capture ? "(" : "(?:");
            PushGroup(at, def);
        }

        private void Flags(int at)
        {
            var j = _i + 2;
            var on = true;
            var outOn = new StringBuilder();
            var outOff = new StringBuilder();
            var extendedAfter = _extended;
            while (j < end && (char.IsAsciiLetter(src[j]) || src[j] == '-'))
            {
                var f = src[j];
                switch (f)
                {
                    case '-': on = false; break;
                    case 'x': extendedAfter = on; break;
                    case 'i': (on ? outOn : outOff).Append('i'); break;
                    case 'm' or 's': (on ? outOn : outOff).Append('s'); break;
                    default: throw new NotSupportedException($"inline option '{f}'");
                }
                j++;
            }
            if (j >= end || src[j] is not (':' or ')')) throw new NotSupportedException("malformed inline option group");
            var flags = outOn + (outOff.Length > 0 ? "-" + outOff : string.Empty);
            if (src[j] == ')')
            {
                if (flags.Length > 0) _sb.Append("(?").Append(flags).Append(')');
                _extended = extendedAfter;
                _i = j + 1;
                _lastAtom = -1;
                return;
            }
            _sb.Append("(?").Append(flags).Append(':');
            _i = j + 1;
            PushGroup(at, null);
            _extended = extendedAfter;
        }

        private void CloseGroup()
        {
            if (_groups.Count == 0) throw new NotSupportedException("unbalanced ')'");
            var frame = _groups.Pop();
            if (frame.Def is { } def && collect) def.InnerEnd = _i;
            _i++;
            _sb.Append(')');
            if (frame.Closer is not null) _sb.Append(frame.Closer);
            _extended = frame.SavedExtended;
            _lastAtom = frame.OutputStart;
        }

        private void Escape()
        {
            if (_i + 1 >= end) throw new NotSupportedException("trailing backslash");
            var e = src[_i + 1];
            var at = _sb.Length;
            _i += 2;
            switch (e)
            {
                case 'h': _sb.Append("[0-9A-Fa-f]"); _lastAtom = at; return;
                case 'H': _sb.Append("[^0-9A-Fa-f]"); _lastAtom = at; return;
                case 'A': _usesA = true; _sb.Append(allowA ? "\\A" : "(?!)"); _lastAtom = -1; return;
                case 'G': _usesG = true; _sb.Append(allowG ? "\\G" : "(?!)"); _lastAtom = -1; return;
                case 'z' or 'Z' or 'b' or 'B': _sb.Append('\\').Append(e); _lastAtom = -1; return;
                case 'd' or 'D' or 'w' or 'W' or 's' or 'S' or 'n' or 't' or 'r' or 'f' or 'v' or 'a' or 'e':
                    _sb.Append('\\').Append(e); _lastAtom = at; return;
                case 'R': _sb.Append("(?:\\r\\n|[\\n\\u000B\\f\\r\\u0085\\u2028\\u2029])"); _lastAtom = at; return;
                case 'X': _sb.Append("(?:\\P{M}\\p{M}*)"); _lastAtom = at; return;
                case 'N': _sb.Append("[^\\n]"); _lastAtom = at; return;
                case 'O': _sb.Append("[\\s\\S]"); _lastAtom = at; return;
                case 'x':
                    {
                        var codePoints = ReadHexList();
                        if (codePoints.Length > 1) _sb.Append("(?:");
                        foreach (var codePoint in codePoints)
                        {
                            if (codePoint <= 0xFFFF) _sb.Append("\\u").Append(codePoint.ToString("X4", CultureInfo.InvariantCulture));
                            else _sb.Append("(?:").Append(SurrogatePair(codePoint)).Append(')');
                        }
                        if (codePoints.Length > 1) _sb.Append(')');
                        _lastAtom = at;
                        return;
                    }
                case 'u':
                    _sb.Append("\\u").Append(ReadHex4().ToString("X4", CultureInfo.InvariantCulture));
                    _lastAtom = at;
                    return;
                case 'k':
                    {
                        var name = ReadReferenceName();
                        if (collect) _sb.Append("(?:)");
                        else
                        {
                            var def = table.Find(name) ?? throw new NotSupportedException($"reference to undefined group '{name}'");
                            _sb.Append("(?:\\").Append(def.Number.ToString(CultureInfo.InvariantCulture)).Append(')');
                        }
                        _lastAtom = at;
                        return;
                    }
                case 'g':
                    Call(at);
                    return;
                case 'K': throw new NotSupportedException("\\K keep");
                case 'Q' or 'E': throw new NotSupportedException("\\Q...\\E quoting");
                case 'p' or 'P':
                    {
                        var (fragment, single, negated) = ReadProperty(e == 'P');
                        if (single is not null) _sb.Append(negated ? "\\P{" : "\\p{").Append(single).Append('}');
                        else _sb.Append('[').Append(negated ? "^" : string.Empty).Append(fragment).Append(']');
                        _lastAtom = at;
                        return;
                    }
                case 'c':
                    {
                        if (_i >= end) throw new NotSupportedException("malformed \\c escape");
                        _sb.Append("\\c").Append(src[_i]);
                        _i++;
                        _lastAtom = at;
                        return;
                    }
                case >= '1' and <= '9':
                    {
                        _sb.Append('\\').Append(e);
                        while (_i < end && src[_i] is >= '0' and <= '9') { _sb.Append(src[_i]); _i++; }
                        _lastAtom = at;
                        return;
                    }
                case '0':
                    _sb.Append("\\0");
                    _lastAtom = at;
                    return;
                default:
                    if (char.IsAsciiLetter(e) || e == '_') _sb.Append(e);
                    else if (char.IsHighSurrogate(e) && _i < end && char.IsLowSurrogate(src[_i])) { _sb.Append("(?:").Append(e).Append(src[_i]).Append(')'); _i++; }
                    else if (e > 0x7F) _sb.Append(e);
                    else _sb.Append('\\').Append(e);
                    _lastAtom = at;
                    return;
            }
        }

        // \g<name> / \g'name' / \g<1> / \g<-1> / \g<+1>: expand the group's body in place as a non-capturing group.
        private void Call(int at)
        {
            var position = _i;
            var name = ReadReferenceName();
            if (collect)
            {
                _sb.Append("(?:)");
                _lastAtom = at;
                return;
            }
            if (name.Length > 1 && name[0] is '+' or '-' && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset > 0)
            {
                // A relative call counts capture groups from the call site: -1 is the nearest group opened before it (possibly one
                // still open around the call), +1 the next group opened after it.
                var opened = 0;
                foreach (var opener in table.Defs) if (opener.InnerStart < position) opened++;
                name = (name[0] == '-' ? opened - offset + 1 : opened + offset).ToString(CultureInfo.InvariantCulture);
            }
            if (name == "0") throw new NotSupportedException("whole-pattern subexpression call \\g<0>");
            var def = table.Find(name) ?? throw new NotSupportedException($"call of undefined group '{name}'");
            if (def.InnerEnd < 0) throw new NotSupportedException($"call of unterminated group '{name}'");
            var active = 0;
            foreach (var e in expanding) if (ReferenceEquals(e, def)) active++;
            foreach (var frame in _groups) if (ReferenceEquals(frame.Def, def)) active++;
            if (active >= MaxCallDepth)
            {
                // Recursion bottoms out: nesting deeper than the unrolled depth fails to match.
                _sb.Append("(?!)");
                _lastAtom = at;
                return;
            }
            List<GroupDef> chain = [.. expanding, def];
            var nested = new Translator(src, def.InnerStart, def.InnerEnd, allowA, allowG, table, collect: false, capture: false, chain, def.Extended).Run();
            _usesA |= nested.UsesStartAnchor;
            _usesG |= nested.UsesSearchAnchor;
            _sb.Append("(?:").Append(nested.Pattern).Append(')');
            _lastAtom = at;
        }

        // _i points just after "\k" or "\g"; reads <name> or 'name'.
        private string ReadReferenceName()
        {
            if (_i >= end || src[_i] is not ('<' or '\'')) throw new NotSupportedException("malformed group reference");
            var close = src[_i] == '<' ? '>' : '\'';
            var nameEnd = src.IndexOf(close, _i + 1);
            if (nameEnd < 0 || nameEnd >= end) throw new NotSupportedException("malformed group reference");
            var name = src.Substring(_i + 1, nameEnd - _i - 1);
            _i = nameEnd + 1;
            return name;
        }

        private static bool IsHex(ReadOnlySpan<char> s)
        {
            foreach (var ch in s) if (!char.IsAsciiHexDigit(ch)) return false;
            return s.Length > 0;
        }

        private int ReadHex4()
        {
            if (_i + 4 > end || !IsHex(src.AsSpan(_i, 4))) throw new NotSupportedException("malformed \\u escape");
            var value = int.Parse(src.AsSpan(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            _i += 4;
            return value;
        }

        // Handles \xHH, \x{H...} and Oniguruma's \x{H H ...} (several code points); _i points just after the 'x'.
        private int[] ReadHexList()
        {
            if (_i < end && src[_i] == '{')
            {
                var close = src.IndexOf('}', _i + 1);
                if (close < 0 || close >= end) throw new NotSupportedException("malformed \\x{...} escape");
                var list = new List<int>();
                foreach (var range in src.AsSpan(_i + 1, close - _i - 1).Split(' '))
                {
                    var part = src.AsSpan(_i + 1, close - _i - 1)[range];
                    if (part.IsEmpty) continue;
                    if (!IsHex(part) || !int.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var codePoint) || codePoint > 0x10FFFF)
                        throw new NotSupportedException("malformed or out-of-range \\x{...} escape");
                    list.Add(codePoint);
                }
                if (list.Count == 0) throw new NotSupportedException("empty \\x{} escape");
                _i = close + 1;
                return [.. list];
            }
            var count = 0;
            while (count < 2 && _i + count < end && char.IsAsciiHexDigit(src[_i + count])) count++;
            if (count == 0) throw new NotSupportedException("malformed \\x escape");
            var value = int.Parse(src.AsSpan(_i, count), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            _i += count;
            return [value];
        }

        private int ReadHex()
        {
            var list = ReadHexList();
            if (list.Length != 1) throw new NotSupportedException("a multi-code-point \\x{...} escape here");
            return list[0];
        }

        private static string SurrogatePair(int codePoint)
        {
            var s = char.ConvertFromUtf32(codePoint);
            return $"\\u{(int)s[0]:X4}\\u{(int)s[1]:X4}";
        }

        // _i points just after the 'p' / 'P'. Returns either a single .NET category name, or a class fragment for composites.
        private (string Fragment, string? Single, bool Negated) ReadProperty(bool negated)
        {
            if (_i >= end || src[_i] != '{') throw new NotSupportedException("malformed \\p escape");
            var close = src.IndexOf('}', _i + 1);
            if (close < 0 || close >= end) throw new NotSupportedException("malformed \\p escape");
            var name = src.Substring(_i + 1, close - _i - 1);
            _i = close + 1;
            if (name.StartsWith('^')) { negated = !negated; name = name[1..]; }
            var (fragment, single) = MapProperty(name);
            return (fragment, single, negated);
        }

        private static (string Fragment, string? Single) MapProperty(string name)
        {
            var key = new StringBuilder();
            foreach (var ch in name) if (ch is not ('_' or ' ' or '-')) key.Append(char.ToLowerInvariant(ch));
            switch (key.ToString())
            {
                case "alnum": return ("\\p{L}\\p{Nd}", null);
                case "alpha": case "alphabetic": return ("\\p{L}", "L");
                case "blank": return ("\\p{Zs}\\t", null);
                case "cntrl": case "control": return ("\\p{Cc}", "Cc");
                case "digit": return ("\\p{Nd}", "Nd");
                case "graph": return ("\\p{L}\\p{M}\\p{N}\\p{P}\\p{S}", null);
                case "lower": case "lowercase": return ("\\p{Ll}", "Ll");
                case "print": return ("\\p{L}\\p{M}\\p{N}\\p{P}\\p{S}\\p{Zs}", null);
                case "punct": return ("\\p{P}\\p{S}", null);
                case "space": return ("\\s", null);
                case "upper": case "uppercase": return ("\\p{Lu}", "Lu");
                case "xdigit": return ("0-9A-Fa-f", null);
                case "word": return ("\\w", null);
                case "ascii": return ("\\u0000-\\u007F", null);
                case "any": return ("\\s\\S", null);
                case "letter": return ("\\p{L}", "L");
                case "uppercaseletter": return ("\\p{Lu}", "Lu");
                case "lowercaseletter": return ("\\p{Ll}", "Ll");
                case "titlecaseletter": return ("\\p{Lt}", "Lt");
                case "modifierletter": return ("\\p{Lm}", "Lm");
                case "otherletter": return ("\\p{Lo}", "Lo");
                case "mark": return ("\\p{M}", "M");
                case "number": return ("\\p{N}", "N");
                case "decimalnumber": return ("\\p{Nd}", "Nd");
                case "letternumber": return ("\\p{Nl}", "Nl");
                case "othernumber": return ("\\p{No}", "No");
                case "punctuation": return ("\\p{P}", "P");
                case "symbol": return ("\\p{S}", "S");
                case "separator": return ("\\p{Z}", "Z");
                case "surrogate": return ("\\p{Cs}", "Cs");
                case "other": return ("\\p{C}", "C");
                case "han": return ("\\u2E80-\\u2FDF\\u3005\\u3007\\u3021-\\u3029\\u3038-\\u303B\\u3400-\\u4DBF\\u4E00-\\u9FFF\\uF900-\\uFAFF", null);
                case "hiragana": return ("\\u3041-\\u309F", null);
                case "katakana": return ("\\u30A0-\\u30FF\\u31F0-\\u31FF", null);
                case "latin": return ("A-Za-z\\u00AA\\u00BA\\u00C0-\\u00D6\\u00D8-\\u00F6\\u00F8-\\u02B8\\u1E00-\\u1EFF", null);
                case "greek": return ("\\u0370-\\u03FF\\u1F00-\\u1FFF", null);
                case "cyrillic": return ("\\u0400-\\u052F", null);
                case "arabic": return ("\\u0600-\\u06FF", null);
                case "hebrew": return ("\\u0590-\\u05FF", null);
                case "thai": return ("\\u0E00-\\u0E7F", null);
                case "hangul": return ("\\u1100-\\u11FF\\u3130-\\u318F\\uAC00-\\uD7AF", null);
            }
            // Short general categories (L, Lu, Nd, ...) are understood by .NET directly.
            if (name.Length is 1 or 2 && "LMNPSZC".Contains(char.ToUpperInvariant(name[0])) && (name.Length == 1 || char.IsAsciiLetter(name[1])))
            {
                var normalised = char.ToUpperInvariant(name[0]) + (name.Length == 2 ? char.ToLowerInvariant(name[1]).ToString() : string.Empty);
                return ($"\\p{{{normalised}}}", normalised);
            }
            throw new NotSupportedException($"character property '{name}'");
        }

        // ---- character classes -------------------------------------------------------------------------------------------

        private string ParseClass()
        {
            _i++; // '['
            var expr = new ClassExpr();
            if (_i < end && src[_i] == '^') { expr.Negated = true; _i++; }
            ClassBody(expr);
            return BuildClass(expr);
        }

        private bool NextIsClassAtom(int k)
        {
            if (k >= end) return false;
            if (src[k] == '[') return true;
            return src[k] == '\\' && k + 1 < end && "dDwWsShHpP".Contains(src[k + 1]);
        }

        // Parses up to and including the closing ']'. Operands are separated by "&&"; nested classes are unions inside an operand.
        private void ClassBody(ClassExpr expr)
        {
            var first = true;
            var operand = expr.Operands[0];
            while (_i < end)
            {
                var c = src[_i];
                var items = operand.Items;
                if (c == ']' && !first) { _i++; return; }
                var wasFirst = first;
                first = false;
                if (c == ']' && wasFirst)
                {
                    items.Add(new ClassItem(']', ']', null));
                    _i++;
                }
                else if (c == '[')
                {
                    if (_i + 1 < end && src[_i + 1] == ':' && TryPosix(items)) { }
                    else
                    {
                        _i++;
                        var nested = new ClassExpr();
                        if (_i < end && src[_i] == '^') { nested.Negated = true; _i++; }
                        ClassBody(nested);
                        if (!nested.Negated && nested.Operands.Count == 1 && nested.Operands[0].Nested.Count == 0) items.AddRange(nested.Operands[0].Items);
                        else operand.Nested.Add(nested);
                    }
                }
                else if (c == '&' && _i + 1 < end && src[_i + 1] == '&')
                {
                    _i += 2;
                    operand = new ClassOperand();
                    expr.Operands.Add(operand);
                    first = true;
                }
                else if (c == '-')
                {
                    var nextIsEnd = _i + 1 >= end || src[_i + 1] == ']';
                    _i++;
                    if (items.Count > 0 && items[^1] is { Raw: null } last && last.Lo == last.Hi && !nextIsEnd && !NextIsClassAtom(_i))
                    {
                        var upper = ReadClassChar();
                        if (upper < last.Lo) throw new NotSupportedException("reversed character class range");
                        items[^1] = new ClassItem(last.Lo, upper, null);
                    }
                    else
                    {
                        items.Add(new ClassItem('-', '-', null));
                    }
                }
                else if (c == '\\')
                {
                    ClassEscape(items);
                }
                else
                {
                    var cp = ReadClassChar();
                    items.Add(new ClassItem(cp, cp, null));
                }
            }
            throw new NotSupportedException("unterminated character class");
        }

        // Reads one literal character, or an escape that denotes one, and returns its code point.
        private int ReadClassChar()
        {
            var c = src[_i];
            if (c != '\\')
            {
                _i++;
                if (char.IsHighSurrogate(c) && _i < end && char.IsLowSurrogate(src[_i]))
                {
                    var cp = char.ConvertToUtf32(c, src[_i]);
                    _i++;
                    return cp;
                }
                return c;
            }
            if (_i + 1 >= end) throw new NotSupportedException("trailing backslash");
            var e = src[_i + 1];
            _i += 2;
            switch (e)
            {
                case 'x': return ReadHex();
                case 'u': return ReadHex4();
                case 'n': return '\n';
                case 't': return '\t';
                case 'r': return '\r';
                case 'f': return '\f';
                case 'v': return '\v';
                case 'a': return '\a';
                case 'e': return '\u001B';
                case 'b': return '\b';
                case 'c':
                    if (_i >= end) throw new NotSupportedException("malformed \\c escape");
                    return src[_i++] & 0x1F;
                case >= '0' and <= '7':
                    {
                        var value = e - '0';
                        var digits = 1;
                        while (digits < 3 && _i < end && src[_i] is >= '0' and <= '7') { value = value * 8 + (src[_i] - '0'); _i++; digits++; }
                        return value;
                    }
                default:
                    if (char.IsHighSurrogate(e) && _i < end && char.IsLowSurrogate(src[_i]))
                    {
                        var cp = char.ConvertToUtf32(e, src[_i]);
                        _i++;
                        return cp;
                    }
                    return e;
            }
        }

        private void ClassEscape(List<ClassItem> items)
        {
            if (_i + 1 >= end) throw new NotSupportedException("trailing backslash");
            var e = src[_i + 1];
            switch (e)
            {
                case 'h': _i += 2; items.Add(new ClassItem(0, -1, "0-9A-Fa-f")); return;
                case 'H': throw new NotSupportedException("\\H inside a character class");
                case 'd' or 'D' or 'w' or 'W' or 's' or 'S': _i += 2; items.Add(new ClassItem(0, -1, "\\" + e)); return;
                case 'p' or 'P':
                    {
                        _i += 2;
                        var (fragment, single, negated) = ReadProperty(e == 'P');
                        if (!negated) items.Add(new ClassItem(0, -1, fragment));
                        else if (single is not null) items.Add(new ClassItem(0, -1, "\\P{" + single + "}"));
                        else throw new NotSupportedException("negated composite property inside a character class");
                        return;
                    }
                case 'x':
                    {
                        _i += 2;
                        foreach (var codePoint in ReadHexList()) items.Add(new ClassItem(codePoint, codePoint, null));
                        return;
                    }
                default:
                    {
                        var cp = ReadClassChar();
                        items.Add(new ClassItem(cp, cp, null));
                        return;
                    }
            }
        }

        // _i points at '[' and src[_i + 1] is ':'.
        private bool TryPosix(List<ClassItem> items)
        {
            var j = _i + 2;
            var negated = false;
            if (j < end && src[j] == '^') { negated = true; j++; }
            var nameStart = j;
            while (j < end && char.IsAsciiLetterLower(src[j])) j++;
            if (j == nameStart || j + 1 >= end || src[j] != ':' || src[j + 1] != ']') return false;
            var name = src.Substring(nameStart, j - nameStart);
            _i = j + 2;
            string positive, complement;
            switch (name)
            {
                case "alpha": positive = "\\p{L}"; complement = "\\P{L}"; break;
                case "digit": positive = "\\p{Nd}"; complement = "\\P{Nd}"; break;
                case "alnum": positive = "\\p{L}\\p{Nd}"; complement = string.Empty; break;
                case "upper": positive = "\\p{Lu}"; complement = "\\P{Lu}"; break;
                case "lower": positive = "\\p{Ll}"; complement = "\\P{Ll}"; break;
                case "space": positive = "\\s"; complement = "\\S"; break;
                case "blank": positive = "\\p{Zs}\\t"; complement = string.Empty; break;
                case "punct": positive = "\\p{P}\\p{S}"; complement = string.Empty; break;
                case "cntrl": positive = "\\p{Cc}"; complement = "\\P{Cc}"; break;
                case "graph": positive = "\\p{L}\\p{M}\\p{N}\\p{P}\\p{S}"; complement = string.Empty; break;
                case "print": positive = "\\p{L}\\p{M}\\p{N}\\p{P}\\p{S}\\p{Zs}"; complement = string.Empty; break;
                case "xdigit": positive = "0-9A-Fa-f"; complement = string.Empty; break;
                case "word": positive = "\\w"; complement = "\\W"; break;
                case "ascii": positive = "\\u0000-\\u007F"; complement = string.Empty; break;
                default: throw new NotSupportedException($"POSIX bracket [:{name}:]");
            }
            if (!negated) { items.Add(new ClassItem(0, -1, positive)); return true; }
            if (complement.Length == 0) throw new NotSupportedException($"negated POSIX bracket [:^{name}:]");
            items.Add(new ClassItem(0, -1, complement));
            return true;
        }

        private static string BuildClass(ClassExpr expr)
        {
            // The common case: one operand of plain items.
            if (expr.Operands.Count == 1 && expr.Operands[0].Nested.Count == 0) return BuildItems(expr.Operands[0].Items, expr.Negated);

            string OperandAtom(ClassOperand operand)
            {
                var atoms = new List<string>();
                if (operand.Items.Count > 0) atoms.Add(BuildItems(operand.Items, negated: false));
                foreach (var nested in operand.Nested) atoms.Add(BuildClass(nested));
                if (atoms.Count == 0) throw new NotSupportedException("empty character class");
                return atoms.Count == 1 ? atoms[0] : "(?:" + string.Join('|', atoms) + ")";
            }

            // Intersection: every later operand is a lookahead on the character, the first operand consumes it.
            var positive = OperandAtom(expr.Operands[0]);
            if (expr.Operands.Count > 1)
            {
                var sb = new StringBuilder("(?:");
                for (var k = 1; k < expr.Operands.Count; k++) sb.Append("(?=").Append(OperandAtom(expr.Operands[k])).Append(')');
                positive = sb.Append(positive).Append(')').ToString();
            }
            return expr.Negated ? "(?:(?!" + positive + ")[\\s\\S])" : positive;
        }

        private static string BuildItems(List<ClassItem> items, bool negated)
        {
            if (items.Count == 0) throw new NotSupportedException("empty character class");
            var bmp = new StringBuilder();
            var astral = new List<(int Lo, int Hi)>();
            foreach (var item in items)
            {
                if (item.Raw is not null) { bmp.Append(item.Raw); continue; }
                var hi = Math.Min(item.Hi, 0xFFFF);
                if (item.Lo <= 0xFFFF)
                {
                    AppendClassChar(bmp, item.Lo);
                    if (hi > item.Lo) { bmp.Append('-'); AppendClassChar(bmp, hi); }
                }
                if (item.Hi > 0xFFFF) astral.Add((Math.Max(item.Lo, 0x10000), item.Hi));
            }
            if (astral.Count == 0) return "[" + (negated ? "^" : string.Empty) + bmp + "]";

            // .NET classes are made of UTF-16 code units, so code points beyond the BMP become alternations of surrogate pairs.
            astral.Sort();
            var merged = new List<(int Lo, int Hi)>();
            foreach (var range in astral)
            {
                if (merged.Count > 0 && range.Lo <= merged[^1].Hi + 1) merged[^1] = (merged[^1].Lo, Math.Max(merged[^1].Hi, range.Hi));
                else merged.Add(range);
            }
            var alternatives = new List<string>();
            if (!negated)
            {
                if (bmp.Length > 0) alternatives.Add("[" + bmp + "]");
            }
            else
            {
                alternatives.Add("[^" + bmp + "\\uD800-\\uDFFF]");
                var gapStart = 0x10000;
                var complement = new List<(int Lo, int Hi)>();
                foreach (var range in merged)
                {
                    if (range.Lo > gapStart) complement.Add((gapStart, range.Lo - 1));
                    gapStart = range.Hi + 1;
                }
                if (gapStart <= 0x10FFFF) complement.Add((gapStart, 0x10FFFF));
                merged = complement;
            }
            foreach (var (lo, hi) in merged) AppendSurrogateRange(alternatives, lo, hi);
            return "(?:" + string.Join('|', alternatives) + ")";
        }

        private static void AppendClassChar(StringBuilder sb, int c)
        {
            if (c < 0x80 && (char.IsAsciiLetterOrDigit((char)c) || c == '_')) sb.Append((char)c);
            else sb.Append("\\u").Append(c.ToString("X4", CultureInfo.InvariantCulture));
        }

        private static void AppendSurrogateRange(List<string> alternatives, int lo, int hi)
        {
            var (hiLo, loLo) = Split(lo);
            var (hiHi, loHi) = Split(hi);
            string Pair(int high, int fromLow, int toLow) =>
                $"\\u{high:X4}[\\u{fromLow:X4}-\\u{toLow:X4}]";
            if (hiLo == hiHi)
            {
                alternatives.Add(Pair(hiLo, loLo, loHi));
                return;
            }
            var firstFull = hiLo;
            var lastFull = hiHi;
            if (loLo != 0xDC00) { alternatives.Add(Pair(hiLo, loLo, 0xDFFF)); firstFull++; }
            string? tail = null;
            if (loHi != 0xDFFF) { tail = Pair(hiHi, 0xDC00, loHi); lastFull--; }
            if (firstFull <= lastFull) alternatives.Add($"[\\u{firstFull:X4}-\\u{lastFull:X4}][\\uDC00-\\uDFFF]");
            if (tail is not null) alternatives.Add(tail);

            static (int High, int Low) Split(int codePoint)
            {
                var s = char.ConvertFromUtf32(codePoint);
                return (s[0], s[1]);
            }
        }
    }
}
