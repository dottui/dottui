// SPDX-License-Identifier: MIT

using System.Text.Json;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:fuzzy-match")]
public sealed class FuzzyTests
{
    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > empty query matches everything with score 0
    [TestMethod]
    public void EmptyQueryMatchesEverythingWithScore0()
    {
        var result = Fuzzy.Match("", "anything");
        Assert.IsTrue(result.IsMatch);
        Assert.AreEqual(0d, result.Score);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > query longer than text does not match
    [TestMethod]
    public void QueryLongerThanTextDoesNotMatch()
    {
        Assert.IsFalse(Fuzzy.Match("longquery", "short").IsMatch);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > exact match has good score
    [TestMethod]
    public void ExactMatchHasGoodScore()
    {
        var result = Fuzzy.Match("test", "test");
        Assert.IsTrue(result.IsMatch);
        Assert.IsLessThan(0d, result.Score, "negative due to the consecutive bonuses");
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > characters must appear in order
    [TestMethod]
    public void CharactersMustAppearInOrder()
    {
        Assert.IsTrue(Fuzzy.Match("abc", "aXbXc").IsMatch);
        Assert.IsFalse(Fuzzy.Match("abc", "cba").IsMatch);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > case insensitive matching
    [TestMethod]
    public void CaseInsensitiveMatching()
    {
        Assert.IsTrue(Fuzzy.Match("ABC", "abc").IsMatch);
        Assert.IsTrue(Fuzzy.Match("abc", "ABC").IsMatch);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > consecutive matches score better than scattered matches
    [TestMethod]
    public void ConsecutiveMatchesScoreBetterThanScatteredMatches()
    {
        var consecutive = Fuzzy.Match("foo", "foobar");
        var scattered = Fuzzy.Match("foo", "f_o_o_bar");

        Assert.IsTrue(consecutive.IsMatch);
        Assert.IsTrue(scattered.IsMatch);
        Assert.IsLessThan(scattered.Score, consecutive.Score);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > word boundary matches score better
    [TestMethod]
    public void WordBoundaryMatchesScoreBetter()
    {
        var atBoundary = Fuzzy.Match("fb", "foo-bar");
        var notAtBoundary = Fuzzy.Match("fb", "afbx");

        Assert.IsTrue(atBoundary.IsMatch);
        Assert.IsTrue(notAtBoundary.IsMatch);
        Assert.IsLessThan(notAtBoundary.Score, atBoundary.Score);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyMatch > matches swapped alpha numeric tokens
    [TestMethod]
    public void MatchesSwappedAlphaNumericTokens()
    {
        Assert.IsTrue(Fuzzy.Match("codex52", "gpt-5.2-codex").IsMatch);
    }

    [TestMethod]
    public void SwappedQueriesScorePlus5OverTheSwappedMatch()
    {
        // letters+digits "codex52" retries as digits+letters "52codex".
        var lettersDigits = Fuzzy.Match("codex52", "gpt-5.2-codex");
        Assert.IsTrue(lettersDigits.IsMatch);
        Assert.AreEqual(Fuzzy.Match("52codex", "gpt-5.2-codex").Score + 5, lettersDigits.Score, 1e-12);

        // digits+letters "5gpt" retries as letters+digits "gpt5".
        var digitsLetters = Fuzzy.Match("5gpt", "gpt-5");
        Assert.IsTrue(digitsLetters.IsMatch);
        Assert.AreEqual(Fuzzy.Match("gpt5", "gpt-5").Score + 5, digitsLetters.Score, 1e-12);
    }

    [TestMethod]
    public void QueryNotMatchingEitherOrderReturnsAZeroScoreNonMatch()
    {
        var result = Fuzzy.Match("zzz1", "abc");
        Assert.IsFalse(result.IsMatch);
        Assert.AreEqual(0d, result.Score);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > empty query returns all items unchanged
    [TestMethod]
    public void EmptyQueryReturnsAllItemsUnchanged()
    {
        string[] items = ["apple", "banana", "cherry"];
        CollectionAssert.AreEqual(items, Fuzzy.Filter(items, "", x => x).ToArray());
        CollectionAssert.AreEqual(items, Fuzzy.Filter(items, "  \t ", x => x).ToArray(), "a whitespace-only query is empty after trimming, as in pi.");
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > filters out non-matching items
    [TestMethod]
    public void FiltersOutNonMatchingItems()
    {
        string[] items = ["apple", "banana", "cherry"];
        var result = Fuzzy.Filter(items, "an", x => x);
        Assert.Contains("banana", result);
        Assert.DoesNotContain("apple", result);
        Assert.DoesNotContain("cherry", result);
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > sorts results by match quality
    [TestMethod]
    public void SortsResultsByMatchQuality()
    {
        string[] items = ["a_p_p", "app", "application"];
        var result = Fuzzy.Filter(items, "app", x => x);
        Assert.AreEqual("app", result[0], "'app' is the exact consecutive match at the start.");
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > prioritizes exact matches over longer prefix matches
    [TestMethod]
    public void PrioritizesExactMatchesOverLongerPrefixMatches()
    {
        string[] items = ["clone", "cl"];
        CollectionAssert.AreEqual(new[] { "cl", "clone" }, Fuzzy.Filter(items, "cl", x => x).ToArray());
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > works with custom getText function
    [TestMethod]
    public void WorksWithCustomGetTextFunction()
    {
        (string Name, int Id)[] items = [("foo", 1), ("bar", 2), ("foobar", 3)];
        var result = Fuzzy.Filter(items, "foo", item => item.Name);

        Assert.HasCount(2, result);
        Assert.Contains("foo", result.Select(r => r.Name).ToArray());
        Assert.Contains("foobar", result.Select(r => r.Name).ToArray());
    }

    // pi: packages/tui/test/fuzzy.test.ts > fuzzyFilter > matches slash-separated provider/model queries against reordered text
    [TestMethod]
    public void MatchesSlashSeparatedProviderModelQueriesAgainstReorderedText()
    {
        var item = (Id: "gpt-5.5", Provider: "openai-codex");
        var result = Fuzzy.Filter<(string Id, string Provider)>([item], "openai-codex/gpt-5.5", model => $"{model.Id} {model.Provider}");

        CollectionAssert.AreEqual(new[] { item }, result.ToArray());
    }

    [TestMethod]
    public void EveryTokenMustMatch()
    {
        string[] items = ["claude-sonnet", "gpt-sonnet", "claude-haiku"];
        CollectionAssert.AreEqual(new[] { "claude-sonnet" }, Fuzzy.Filter(items, "claude sonnet", x => x).ToArray());
    }

    [TestMethod]
    public void TiesKeepInputOrder()
    {
        string[] items = ["bx", "ax", "cx", "dx"];
        CollectionAssert.AreEqual(items, Fuzzy.Filter(items, "x", x => x).ToArray(), "every item scores the same, so a stable sort keeps the input order.");
    }

    [TestMethod]
    public void FilterReturnsTheInputListItselfForAnEmptyQuery()
    {
        IReadOnlyList<string> items = ["a", "b"];
        Assert.AreSame(items, Fuzzy.Filter(items, "", x => x));
    }

    [TestMethod]
    public void WorkedScoresFromTheGuide()
    {
        // "fb" in "foo-bar": 'f' at 0 opens a run (-5) at a word start (-10); 'b' at 4 skips 3 characters (+6), follows '-' (-10) and costs 0.4.
        Assert.AreEqual(-18.6, Fuzzy.Match("fb", "foo-bar").Score, 1e-9);
        // "test" in "test": 't' -5 and -10; then the run grows: -10, -15, -20; positions cost 0.1 + 0.2 + 0.3; an exact match earns -100.
        Assert.AreEqual(-159.4, Fuzzy.Match("test", "test").Score, 1e-9);
    }

    [TestMethod]
    public void NullArgumentsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => Fuzzy.Match(null!, "x"));
        Assert.ThrowsExactly<ArgumentNullException>(() => Fuzzy.Match("x", null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => Fuzzy.Filter<string>(null!, "x", s => s));
        Assert.ThrowsExactly<ArgumentNullException>(() => Fuzzy.Filter<string>(["x"], null!, s => s));
        Assert.ThrowsExactly<ArgumentNullException>(() => Fuzzy.Filter<string>(["x"], "x", null!));
    }

    [TestMethod]
    public void EveryRecordedPiScoreMatchesWithin1EMinus9()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fuzzy-scores.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var rows = doc.RootElement.EnumerateArray().ToArray();
        Assert.HasCount(200, rows);

        var matched = 0;
        foreach (var row in rows)
        {
            var query = row.GetProperty("query").GetString()!;
            var text = row.GetProperty("text").GetString()!;
            var expectedMatch = row.GetProperty("isMatch").GetBoolean();
            var expectedScore = row.GetProperty("score").GetDouble();

            var actual = Fuzzy.Match(query, text);
            Assert.AreEqual(expectedMatch, actual.IsMatch, $"isMatch for ({query}, {text})");
            Assert.AreEqual(expectedScore, actual.Score, 1e-9, $"score for ({query}, {text})");
            if (expectedMatch) matched++;
        }

        Assert.IsGreaterThan(20, matched, "the fixture must exercise real scores, not only misses.");
    }
}
