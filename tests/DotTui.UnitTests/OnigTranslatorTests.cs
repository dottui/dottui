// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;
using DotTui.TextMate;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class OnigTranslatorTests
{
    private static Match Match(string onig, string input)
    {
        var result = OnigTranslator.Translate(onig);
        return new Regex(result.Pattern, RegexOptions.CultureInvariant | RegexOptions.Multiline).Match(input);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void HexDigitEscapeMatchesOnlyHexDigits()
    {
        Assert.AreEqual("0xFf", Match(@"0x\h+", "0xFfz").Value);
        Assert.AreEqual("zz", Match(@"\H+", "zz09").Value);
        Assert.AreEqual("a1", Match(@"[\h]+", "a1g").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void PossessiveQuantifiersBecomeAtomicGroups()
    {
        Assert.AreEqual("(?>a*)", OnigTranslator.Translate("a*+").Pattern);
        Assert.AreEqual("(?>(ab)+)", OnigTranslator.Translate("(ab)++").Pattern);
        Assert.AreEqual("(?>[a-z]?)", OnigTranslator.Translate("[a-z]?+").Pattern);
        // A possessive "a++" swallows the final "a", so the overall match fails; a plain "a+" would succeed.
        Assert.IsFalse(Match("a++a", "aaa").Success);
        Assert.IsTrue(Match("a+a", "aaa").Success);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void IntervalQuantifierEdgeCases()
    {
        // {,n} means {0,n}.
        Assert.AreEqual("aa", Match("a{,2}", "aaa").Value);
        // In Oniguruma's default syntax {n,m}+ repeats the interval rather than being possessive.
        Assert.AreEqual("aaaa", Match("a{2}+", "aaaaa").Value);
        // {3,0} is read as the possessive {0,3}.
        Assert.AreEqual("aaa", Match("a{3,0}", "aaaa").Value);
        // A brace that is not a quantifier is a literal.
        Assert.AreEqual("{x}", Match("{x}", "{x}").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void PosixBracketsInsideClassesBecomeDotNetClasses()
    {
        Assert.AreEqual("ab12_", Match("[[:alpha:][:digit:]_]+", "ab12_-").Value);
        Assert.AreEqual("  ", Match("[[:space:]]+", "a  b").Value);
        Assert.AreEqual("ab", Match("[[:^digit:]]+", "ab12").Value);
        Assert.AreEqual("AF09", Match("[[:xdigit:]]+", "AF09g").Value);
        Assert.AreEqual("Ab", Match("[[:upper:]][[:lower:]]", "xAbz").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void HexCodePointEscapesBecomeUnicodeEscapes()
    {
        Assert.AreEqual("A", Match(@"\x{41}", "A").Value);
        Assert.AreEqual("é", Match(@"\x{E9}", "é").Value);
        Assert.AreEqual("\U0001F600", Match(@"\x{1F600}", "a\U0001F600").Value);
        Assert.AreEqual("\U0001F600+", Match(@"\x{1F600}\+", "\U0001F600+").Value);
        Assert.AreEqual("A", Match(@"\x41", "A").Value);
        Assert.AreEqual("\u00e9", Match(@"[\x{E9}]", "\u00e9").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void AnchorsAreFlaggedAndCanBeDisabled()
    {
        var both = OnigTranslator.Translate(@"\A(?:x)\G");
        Assert.IsTrue(both.UsesStartAnchor);
        Assert.IsTrue(both.UsesSearchAnchor);
        Assert.AreEqual(@"\A(?:x)\G", both.Pattern);

        var off = OnigTranslator.Translate(@"\A(?:x)\G", allowStartAnchor: false, allowSearchAnchor: false);
        Assert.AreEqual("(?!)(?:x)(?!)", off.Pattern);
        Assert.IsFalse(new Regex(off.Pattern).IsMatch("x"));

        var plain = OnigTranslator.Translate(@"\bx\z");
        Assert.IsFalse(plain.UsesStartAnchor);
        Assert.IsFalse(plain.UsesSearchAnchor);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void NamedAndPlainGroupsAreNumberedTogetherLeftToRight()
    {
        var match = Match(@"(?<word>\w+)-(\d+)", "abc-12");
        Assert.AreEqual("abc", match.Groups[1].Value);
        Assert.AreEqual("12", match.Groups[2].Value);
        Assert.AreEqual(3, match.Groups.Count);
        Assert.AreEqual("abab", Match(@"(?<x>ab)\k<x>", "abab").Value);
        Assert.AreEqual("ab-ab", Match(@"(\w+)-(?'again'\w+)\k'again'?", "ab-ab").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void SubexpressionCallsInlineTheCalledGroup()
    {
        // \g<n> repeats the group's pattern without capturing, and may appear before the definition.
        var match = Match(@"(?<n>\d+)-\g<n>-\g<n>", "12-345-6");
        Assert.AreEqual("12-345-6", match.Value);
        Assert.AreEqual(2, match.Groups.Count);
        Assert.AreEqual("a-b", Match(@"\g<w>-(?<w>[a-z])", "a-b").Value);

        // Recursive calls are unrolled to a fixed depth: balanced nesting works to that depth and no further.
        const string balanced = @"(?<p>\((?:[^()]|\g<p>)*\))";
        Assert.AreEqual("(a(b)c)", Match(balanced, "x(a(b)c)y").Value);
        Assert.AreEqual("(a(b(c)))", Match(balanced, "(a(b(c)))").Value);
        Assert.IsFalse(Match(@"^" + balanced + "$", "(((((((a)))))))").Success);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void RelativeSubexpressionCallsCountCaptureGroupsFromTheCallSite()
    {
        // \g<-1> is the nearest capture group opened before the call, including one still open around it (a recursive call).
        Assert.AreEqual("ab-ab", Match(@"(a)(b)-\g<-2>\g<-1>", "ab-ab").Value);
        Assert.AreEqual("(a(b)c)", Match(@"(\((?:[^()]|\g<-1>)*\))", "x(a(b)c)y").Value);
        // \g<+1> is the next group opened after the call.
        Assert.AreEqual("12-34", Match(@"\g<+1>-(\d+)", "12-34").Value);
        // A relative call that lands before the first group or after the last is undefined.
        foreach (var pattern in new[] { @"(a)\g<-2>", @"(a)\g<+1>" })
            Assert.ThrowsExactly<NotSupportedException>(() => OnigTranslator.Translate(pattern), pattern);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void FreeSpacingModeSkipsWhitespaceAndComments()
    {
        const string pattern = "(?x)\n  (a)   # first (group [not closed\n  \\s* (b) # ) stray paren\n  \\ c  # an escaped space then c\n";
        var match = Match(pattern, "a b c");
        Assert.IsTrue(match.Success);
        Assert.AreEqual("a", match.Groups[1].Value);
        Assert.AreEqual("b", match.Groups[2].Value);
        // The option ends with its enclosing group.
        Assert.IsTrue(Match("(?:(?x) a )b c", "a" + "b c").Success);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void AbsenceOperatorMatchesTextUpToTheForbiddenSequence()
    {
        Assert.IsTrue(Match(@"^(?=(?~\*/)$)", "no end marker here").Success);
        Assert.IsFalse(Match(@"^(?=(?~\*/)$)", "has */ inside").Success);
        Assert.AreEqual("ab", Match(@"(?~\*/)", "ab*/cd").Value[..2]);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void ClassesWithCodePointsBeyondTheBmpMatchSurrogatePairs()
    {
        var smile = "\U0001F600";
        Assert.AreEqual(smile, Match(@"[\x{10000}-\x{10FFFF}]", "a" + smile).Value);
        Assert.IsFalse(Match(@"^[\x{10000}-\x{10FFFF}]$", "a").Success);
        Assert.AreEqual("a" + smile, Match(@"[a\x{1F600}]+", "a" + smile + "b").Value);
        // A negated class excludes astral code points that are listed, and accepts the others.
        Assert.AreEqual("ab", Match(@"[^\x{1F600}\x{1FFFE}]+", "ab" + smile).Value);
        Assert.AreEqual("a\U0001F601", Match(@"[^\x{1F600}]+", "a\U0001F601" + smile).Value);
        Assert.AreEqual("xy", Match(@"[^\t -\x{10FFFF}]|xy", "xy").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void NamedGroupNumbersFollowThePatternWithManyGroups()
    {
        var match = Match(@"(a)(?<b>b)(c)\k<b>", "abcb");
        Assert.AreEqual("abcb", match.Value);
        Assert.AreEqual("b", match.Groups[2].Value);
        Assert.AreEqual("c", match.Groups[3].Value);
    }


    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void InlineOptionMIsDotAll()
    {
        Assert.IsTrue(Match("(?m)a.b", "a\nb").Success);
        Assert.IsFalse(Match("a.b", "a\nb").Success);
        Assert.IsTrue(Match("(?i)abc", "ABC").Success);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void HyphensNextToClassEscapesAreLiteral()
    {
        Assert.AreEqual("a-b.c", Match(@"[\w.-]+", "a-b.c ").Value);
        Assert.AreEqual("-x", Match(@"[\d-]?x", "-x").Value);
        Assert.AreEqual("a-", Match(@"[a-]+", "a-b").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void PropertiesMapToDotNetCategories()
    {
        Assert.AreEqual("Éa", Match(@"\p{Alpha}+", "Éa1").Value);
        Assert.AreEqual("12", Match(@"\p{Digit}+", "a12").Value);
        Assert.AreEqual("ab", Match(@"\p{^Digit}+", "ab1").Value);
        Assert.AreEqual("E", Match(@"\p{Lu}", "aEb").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void LookaroundAndBackReferencesPassThrough()
    {
        Assert.AreEqual("b", Match(@"(?<=a)b(?!c)", "abd").Value);
        Assert.IsFalse(Match(@"(?<=a)b(?!c)", "abc").Success);
        Assert.AreEqual("'x'", Match(@"(['""]).*?\1", "'x' y").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void UnknownLetterEscapesAreLiteralsAndUnderscoreEscapeIsAccepted()
    {
        Assert.AreEqual("y_", Match(@"\y\_", "y_").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void NestedClassesIntersectionsAndConditionalsAreTranslated()
    {
        // A negated nested class unions with the other members.
        Assert.AreEqual("xzx", Match(@"[x[^a-y]]+", "xzxy").Value);
        Assert.AreEqual("a", Match(@"[a[^b-z]]", "ba").Value);
        // && intersects: lowercase letters that are not vowels.
        Assert.AreEqual("bcd", Match(@"[a-z&&[^aeiou]]+", "abcde").Value);
        Assert.AreEqual("!xy", Match(@"[^a-z&&[^xy]]+", "ab!xy").Value);
        // Conditionals test a group by number or name.
        Assert.IsTrue(Match(@"(a)?(?(1)b|c)", "ab").Success);
        Assert.AreEqual("c", Match(@"(?<x>a)?(?(<x>)b|c)", "c").Value);
        // \x{...} accepts a list of code points, in or out of a class.
        Assert.AreEqual("AB", Match(@"\x{41 42}", "AB").Value);
        Assert.AreEqual("B", Match(@"[\x{41 42}]", "xB").Value);
        Assert.AreEqual("\uD800", Match(@"\p{Surrogate}", "\uD800").Value);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void UnsupportedConstructsThrowNotSupported()
    {
        foreach (var pattern in new[] { @"\g<undefined>", @"\g<0>", @"\g<-1>", @"\K", @"(?W)x", @"\k<missing>", @"(?(?=a)b|c)", @"(a)(?(<nope>)b)", @"[^a&&]", @"\p{Nope}" })
            Assert.ThrowsExactly<NotSupportedException>(() => OnigTranslator.Translate(pattern), pattern);
    }

    [TestMethod]
    [TestCategory("acceptance:textmate")]
    public void BackReferencesAreDetectedAndSubstitutedWithEscapedText()
    {
        Assert.IsTrue(OnigTranslator.HasBackReferences(@"^\1$"));
        Assert.IsFalse(OnigTranslator.HasBackReferences(@"^\\1$"));
        var substituted = OnigTranslator.SubstituteBackReferences(@"^\1\s*;$", n => n == 1 ? "a.b" : "?");
        Assert.AreEqual(@"^a\.b\s*;$", substituted);
        Assert.IsTrue(Match(substituted, "a.b ;").Success);
        Assert.IsFalse(Match(substituted, "axb ;").Success);
    }
}
