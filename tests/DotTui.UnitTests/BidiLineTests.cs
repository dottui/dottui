// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Editing;

namespace DotTui.UnitTests;

/// <summary>The bidi-caret acceptance row: Arabic/Hebrew with numbers and brackets in <see cref="BidiMode.Visual"/>
/// produce the UAX #9 display order with mirroring, and the logical/visual caret map round-trips exactly.
/// Right-to-left letters are written as escapes so the expected strings read unambiguously in any editor.</summary>
[TestClass]
[TestCategory("acceptance:bidi-caret")]
public sealed class BidiLineTests
{
    private const string Alef = "א", Bet = "ב", Gimel = "ג";

    [TestMethod]
    public void HebrewWithNumbersInALeftToRightParagraphKeepsTheNumberLeftToRight()
    {
        var line = BidiLine.Create($"abc {Alef}{Bet}{Gimel} 123", BidiMode.Visual);

        Assert.AreEqual(0, line.ParagraphLevel);
        Assert.AreEqual($"abc 123 {Gimel}{Bet}{Alef}", line.VisualText);
    }

    [TestMethod]
    public void ArabicInBracketsWithANumberResolvesRightToLeftAndMirrorsTheBrackets()
    {
        // (مرحبا) 42 - the first strong letter is Arabic, so the paragraph is right-to-left; 42 after Arabic
        // letters is an Arabic number (W2), the brackets pair around R content (N0) and so mirror (L4).
        var line = BidiLine.Create("(مرحبا) 42", BidiMode.Visual);

        Assert.AreEqual(1, line.ParagraphLevel);
        Assert.AreEqual("42 (ابحرم)", line.VisualText);
    }

    [TestMethod]
    public void BracketsAroundRightToLeftTextInALeftToRightContextStayLeftToRightAndUnmirrored()
    {
        var line = BidiLine.Create($"a ({Alef}{Bet}) b", BidiMode.Visual);

        Assert.AreEqual($"a ({Bet}{Alef}) b", line.VisualText);
    }

    [TestMethod]
    public void LeftToRightTextInBracketsInsideARightToLeftParagraphMirrorsTheBrackets()
    {
        var line = BidiLine.Create($"{Alef} (b) {Bet}", BidiMode.Visual);

        Assert.AreEqual(1, line.ParagraphLevel);
        Assert.AreEqual($"{Bet} (b) {Alef}", line.VisualText);
    }

    [TestMethod]
    public void AnExplicitDirectionOverridesTheFirstStrongCharacter()
    {
        var line = BidiLine.Create($"abc {Alef}{Bet}", BidiMode.Visual, BidiDirection.RightToLeft);

        Assert.AreEqual(1, line.ParagraphLevel);
        Assert.AreEqual($"{Bet}{Alef} abc", line.VisualText);
    }

    [TestMethod]
    public void AppliedDirectionalFormattingCharactersAreNotSentToTheTerminal()
    {
        var line = BidiLine.Create($"a⁧{Alef}{Bet}⁩‏z", BidiMode.Visual);

        Assert.AreEqual($"a{Bet}{Alef}z", line.VisualText);
        Assert.AreEqual(4, line.Width);
    }

    [TestMethod]
    public void LogicalModePassesTextThroughUnchanged()
    {
        var text = $"({Alef}{Bet}) 12";
        var line = BidiLine.Create(text, BidiMode.Logical);

        Assert.AreEqual(text, line.VisualText);
        Assert.AreEqual(0, line.ParagraphLevel);
        for (var offset = 0; offset <= text.Length; offset++)
            Assert.AreEqual(offset, line.GetVisualStop(new TextCaret(new TextPosition(offset))));
    }

    [TestMethod]
    public void AtADirectionBoundaryAffinityChoosesTheAdjacentVisualRun()
    {
        // Visual: a b c | ג ב א. Offset 3 is both the end of "abc" and the start of the Hebrew run.
        var line = BidiLine.Create($"abc{Alef}{Bet}{Gimel}", BidiMode.Visual);

        Assert.AreEqual(3, line.GetVisualStop(new TextCaret(new TextPosition(3), CaretAffinity.Upstream)), "Upstream binds to 'c', drawn after it.");
        Assert.AreEqual(6, line.GetVisualStop(new TextCaret(new TextPosition(3), CaretAffinity.Downstream)), "Downstream binds to alef, drawn at its right edge.");
    }

    [TestMethod]
    public void VisualArrowMovementVisitsEveryStopInScreenOrder()
    {
        var line = BidiLine.Create($"x {Alef}{Bet} 12 ({Gimel}) y", BidiMode.Visual);
        var caret = line.GetLogicalCaret(0);
        for (var stop = 1; stop < line.StopCount; stop++)
        {
            caret = line.MoveVisually(caret, 1);
            Assert.AreEqual(stop, line.GetVisualStop(caret));
        }
        Assert.AreEqual(line.StopCount - 1, line.GetVisualStop(line.MoveVisually(caret, 5)), "movement clamps at the line end");
    }

    [TestMethod]
    public void CaretMapRoundTripsExactlyForEveryStopAndEveryLogicalCaret()
    {
        string[] samples =
        [
            $"abc {Alef}{Bet}{Gimel} 123",
            "(مرحبا) 42",
            $"{Alef} (b) {Bet} 3.14 [c{Gimel}]",
            $"é {Alef}ָ \U0001F468‍\U0001F469‍\U0001F467 {Bet}",
            $"a⁧{Alef} 12 b⁩{Gimel}",
            "",
        ];
        foreach (var text in samples)
            foreach (var direction in new[] { BidiDirection.Auto, BidiDirection.LeftToRight, BidiDirection.RightToLeft })
            {
                var line = BidiLine.Create(text, BidiMode.Visual, direction);
                for (var stop = 0; stop < line.StopCount; stop++)
                    Assert.AreEqual(stop, line.GetVisualStop(line.GetLogicalCaret(stop)), $"stop {stop} of '{text}' ({direction})");

                var reached = new HashSet<int>();
                foreach (var cluster in line.VisualClusters.Select(c => c.Range).Append(TextRange.FromOffsets(text.Length, text.Length)))
                    foreach (var offset in new[] { cluster.Start.Offset, cluster.End.Offset })
                        foreach (var affinity in new[] { CaretAffinity.Upstream, CaretAffinity.Downstream })
                        {
                            var stop = line.GetVisualStop(new TextCaret(new TextPosition(offset), affinity));
                            reached.Add(stop);
                            var back = line.GetLogicalCaret(stop);
                            Assert.AreEqual(stop, line.GetVisualStop(back), $"caret ({offset}, {affinity}) of '{text}' ({direction})");
                        }
                Assert.AreEqual(line.StopCount, reached.Count, $"every visual stop of '{text}' ({direction}) is reachable from a logical caret");
            }
    }

    [TestMethod]
    public void ColumnsAndHitTestingAgreeWithStops()
    {
        var line = BidiLine.Create($"中{Alef}{Bet} x", BidiMode.Visual);
        for (var stop = 0; stop < line.StopCount; stop++)
            Assert.AreEqual(stop, line.GetVisualStopAtColumn(line.GetColumn(stop)));
        Assert.AreEqual(line.Width, line.GetColumn(line.StopCount - 1));
    }

    [TestMethod]
    public void ACaretInsideAGraphemeClusterIsRejected()
    {
        var line = BidiLine.Create("é", BidiMode.Visual);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => line.GetVisualStop(new TextCaret(new TextPosition(1))));
        Assert.ThrowsExactly<ArgumentException>(() => BidiLine.Create("a\nb", BidiMode.Visual));
    }
}
