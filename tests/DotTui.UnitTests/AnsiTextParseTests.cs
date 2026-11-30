// SPDX-License-Identifier: MIT

using static DotTui.UnitTests.StyledTextTestHelpers;

namespace DotTui.UnitTests;

// pi-tui has no ANSI-to-runs parser (its helpers work on ANSI strings), so these are new tests. Where they reuse an input from pi's
// wrap-ansi.test.ts the case says so; the expected values are the styled runs instead of re-emitted escape codes.
[TestClass]
[TestCategory("acceptance:ansi-text-parse")]
public sealed class AnsiTextParseTests
{
    private const string Esc = "\u001b";
    private const string Bel = "\u0007";
    private const string St = "\u001b\\";

    private static Style Fg(byte index) => new(Color.Indexed(index), Color.Default);

    private static Style Bg(byte index) => new(Color.Default, Color.Indexed(index));

    private static Style Deco(TextDecorations decorations) => new(Color.Default, Color.Default, decorations);

    private static StyledText Parse(string text, Style baseStyle = default) => AnsiText.Parse(text, baseStyle);

    // ---- SGR variants ----------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void PlainTextIsOneRunInTheBaseStyle()
    {
        AssertRuns(Parse("hello world"), ("hello world", Plain));
        AssertRuns(Parse("hello", Red), ("hello", Red));
    }

    [TestMethod]
    public void EmptyTextParsesToNoRuns()
    {
        Assert.IsEmpty(Parse(string.Empty));
        Assert.IsEmpty(Parse($"{Esc}[31m"));
    }

    [TestMethod]
    public void SixteenColorForegroundAndBackgroundCodes()
    {
        AssertRuns(Parse($"{Esc}[31ma{Esc}[39mb"), ("a", Fg(1)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[97ma{Esc}[39m"), ("a", Fg(15)));
        AssertRuns(Parse($"{Esc}[90ma"), ("a", Fg(8)));
        AssertRuns(Parse($"{Esc}[44ma{Esc}[49mb"), ("a", Bg(4)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[107ma"), ("a", Bg(15)));
        AssertRuns(Parse($"{Esc}[100ma"), ("a", Bg(8)));
        AssertRuns(Parse($"{Esc}[30;47ma"), ("a", new Style(Color.Indexed(0), Color.Indexed(7))));
    }

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > measures styled ASCII without counting escape sequences
    [TestMethod]
    public void TwoHundredFiftySixColorsUseTheIndexedForm()
    {
        AssertRuns(Parse($"{Esc}[38;5;4mhello{Esc}[39m world"), ("hello", Fg(4)), (" world", Plain));
        AssertRuns(Parse($"{Esc}[48;5;200ma"), ("a", Bg(200)));
        AssertRuns(Parse($"{Esc}[38;5;255ma"), ("a", Fg(255)));
    }

    [TestMethod]
    public void TrueColorUsesTheRgbForm()
    {
        AssertRuns(Parse($"{Esc}[38;2;10;20;30ma"), ("a", new Style(Color.Rgb(10, 20, 30), Color.Default)));
        AssertRuns(Parse($"{Esc}[48;2;1;2;3ma"), ("a", new Style(Color.Default, Color.Rgb(1, 2, 3))));
        AssertRuns(Parse($"{Esc}[38;2;255;0;128;1ma"), ("a", new Style(Color.Rgb(255, 0, 128), Color.Default, TextDecorations.Bold)));
    }

    [TestMethod]
    public void ColonSeparatedColorsAreAccepted()
    {
        AssertRuns(Parse($"{Esc}[38:5:9ma"), ("a", Fg(9)));
        AssertRuns(Parse($"{Esc}[38:2:1:2:3ma"), ("a", new Style(Color.Rgb(1, 2, 3), Color.Default)));
        AssertRuns(Parse($"{Esc}[48:2::4:5:6ma"), ("a", new Style(Color.Default, Color.Rgb(4, 5, 6))));
        AssertRuns(Parse($"{Esc}[38:5:9;1ma"), ("a", new Style(Color.Indexed(9), Color.Default, TextDecorations.Bold)));
    }

    [TestMethod]
    public void AttributeCodes()
    {
        AssertRuns(Parse($"{Esc}[1ma"), ("a", Deco(TextDecorations.Bold)));
        AssertRuns(Parse($"{Esc}[2ma"), ("a", Deco(TextDecorations.Dim)));
        AssertRuns(Parse($"{Esc}[3ma"), ("a", Deco(TextDecorations.Italic)));
        AssertRuns(Parse($"{Esc}[4ma"), ("a", Deco(TextDecorations.Underline)));
        AssertRuns(Parse($"{Esc}[7ma"), ("a", Deco(TextDecorations.Reverse)));
        AssertRuns(Parse($"{Esc}[8ma"), ("a", Deco(TextDecorations.Hidden)));
        AssertRuns(Parse($"{Esc}[9ma"), ("a", Deco(TextDecorations.Strike)));
        AssertRuns(Parse($"{Esc}[53ma"), ("a", Deco(TextDecorations.Overline)));
        AssertRuns(Parse($"{Esc}[1;3;4ma"), ("a", Deco(TextDecorations.Bold | TextDecorations.Italic | TextDecorations.Underline)));
    }

    [TestMethod]
    public void UnderlineStyles()
    {
        AssertRuns(Parse($"{Esc}[21ma"), ("a", Deco(TextDecorations.Underline) with { Underline = UnderlineStyle.Double }));
        AssertRuns(Parse($"{Esc}[4:3ma"), ("a", Deco(TextDecorations.Underline) with { Underline = UnderlineStyle.Curly }));
        AssertRuns(Parse($"{Esc}[4:4ma"), ("a", Deco(TextDecorations.Underline) with { Underline = UnderlineStyle.Dotted }));
        AssertRuns(Parse($"{Esc}[4:5ma"), ("a", Deco(TextDecorations.Underline) with { Underline = UnderlineStyle.Dashed }));
        AssertRuns(Parse($"{Esc}[4:1ma"), ("a", Deco(TextDecorations.Underline)));
        AssertRuns(Parse($"{Esc}[4:0ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[21m{Esc}[4ma"), ("a", Deco(TextDecorations.Underline)));
    }

    [TestMethod]
    public void AttributeOffCodes()
    {
        AssertRuns(Parse($"{Esc}[1;2ma{Esc}[22mb"), ("a", Deco(TextDecorations.Bold | TextDecorations.Dim)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[3ma{Esc}[23mb"), ("a", Deco(TextDecorations.Italic)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[4ma{Esc}[24mb"), ("a", Deco(TextDecorations.Underline)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[7ma{Esc}[27mb"), ("a", Deco(TextDecorations.Reverse)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[8ma{Esc}[28mb"), ("a", Deco(TextDecorations.Hidden)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[9ma{Esc}[29mb"), ("a", Deco(TextDecorations.Strike)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[53ma{Esc}[55mb"), ("a", Deco(TextDecorations.Overline)), ("b", Plain));
    }

    [TestMethod]
    public void OneAttributeOffDoesNotTouchTheOthers()
    {
        AssertRuns(Parse($"{Esc}[1;3ma{Esc}[23mb"), ("a", Deco(TextDecorations.Bold | TextDecorations.Italic)), ("b", Deco(TextDecorations.Bold)));
    }

    [TestMethod]
    public void BlinkAndUnknownCodesAreIgnored()
    {
        AssertRuns(Parse($"{Esc}[5;6;25ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[999ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[1;999;3ma"), ("a", Deco(TextDecorations.Bold | TextDecorations.Italic)));
        AssertRuns(Parse($"{Esc}[59ma"), ("a", Plain));
    }

    [TestMethod]
    public void UnderlineColorIsParsedAndIgnoredWithoutDisturbingTheCodesAroundIt()
    {
        AssertRuns(Parse($"{Esc}[58;2;1;2;3;1ma"), ("a", Deco(TextDecorations.Bold)));
        AssertRuns(Parse($"{Esc}[58;5;1ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[58:2::1:2:3;3ma"), ("a", Deco(TextDecorations.Italic)));
        AssertRuns(Parse($"{Esc}[4;58;5;196;9ma"), ("a", Deco(TextDecorations.Underline | TextDecorations.Strike)));
    }

    [TestMethod]
    public void MalformedExtendedColorsConsumeTheirParametersWithoutAColor()
    {
        AssertRuns(Parse($"{Esc}[38;5;300;1ma"), ("a", Deco(TextDecorations.Bold)));
        AssertRuns(Parse($"{Esc}[38;2;1;2ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[38ma"), ("a", Plain));
        AssertRuns(Parse($"{Esc}[38;5ma"), ("a", Plain));
    }

    [TestMethod]
    public void AnEmptyParameterListAndEmptyParametersAreZero()
    {
        AssertRuns(Parse($"{Esc}[1ma{Esc}[mb"), ("a", Deco(TextDecorations.Bold)), ("b", Plain));
        AssertRuns(Parse($"{Esc}[1ma{Esc}[;3mb"), ("a", Deco(TextDecorations.Bold)), ("b", Deco(TextDecorations.Italic)));
    }

    // ---- reset semantics ------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ResetReturnsToTheBaseStyle()
    {
        AssertRuns(
            Parse($"a{Esc}[1;32mb{Esc}[0mc", Red),
            ("a", Red),
            ("b", Red with { Foreground = Color.Indexed(2), Decorations = TextDecorations.Bold }),
            ("c", Red));
    }

    [TestMethod]
    public void DefaultColorCodesReturnToTheBaseColors()
    {
        var baseStyle = new Style(Color.Indexed(7), Color.Indexed(4));

        AssertRuns(
            Parse($"{Esc}[31;41ma{Esc}[39mb{Esc}[49mc", baseStyle),
            ("a", new Style(Color.Indexed(1), Color.Indexed(1))),
            ("b", new Style(Color.Indexed(7), Color.Indexed(1))),
            ("c", baseStyle));
    }

    [TestMethod]
    public void ASequenceOfSetsAndResetsLeavesNoResidue()
    {
        AssertRuns(Parse($"{Esc}[1m{Esc}[31m{Esc}[0m{Esc}[0mx"), ("x", Plain));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > background color preservation > should preserve background color across wrapped lines without full reset
    [TestMethod]
    public void ParsedBackgroundSurvivesWrapping()
    {
        var wrapped = Parse($"{Esc}[44mhello world this is blue background text{Esc}[0m").Wrap(15);

        CollectionAssert.AreEqual(new[] { "hello world", "this is blue", "background text" }, Strings(wrapped));
        foreach (var line in wrapped) AssertRuns(line, (line.ToString(), OnBlue));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > underline styling > should not apply underline style before the styled text
    [TestMethod]
    public void ParsedUnderlineStartsWhereTheSequenceDoes()
    {
        var wrapped = Parse($"read this thread {Esc}[4mhttps://example.com/very/long/path/that/will/wrap{Esc}[24m").Wrap(40);

        AssertRuns(wrapped[0], ("read this thread", Plain));
        Assert.AreEqual(Underlined, wrapped[1][0].Style);
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should preserve color codes when wrapping CJK runs
    [TestMethod]
    public void ParsedColorSurvivesWrappingCjk()
    {
        var wrapped = Parse($"{Esc}[31mThis is an example 中文汉字测试段落内容中文汉字测试段落内容.{Esc}[0m").Wrap(40);

        Assert.AreEqual(2, wrapped.Count);
        AssertRuns(wrapped[0], ("This is an example 中文汉字测试段落内容", Red));
        AssertRuns(wrapped[1], ("中文汉字测试段落内容.", Red));
    }

    // ---- OSC 8 hyperlinks -------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void Osc8WithABelTerminatorOpensAndClosesALink()
    {
        var linked = Linked("https://example.com");

        AssertRuns(Parse($"before {Esc}]8;;https://example.com{Bel}link{Esc}]8;;{Bel} after"), ("before ", Plain), ("link", linked), (" after", Plain));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > does not emit OSC 8 sequences on lines that are outside the hyperlink
    [TestMethod]
    public void Osc8WithAStringTerminatorOpensAndClosesALink()
    {
        var linked = Linked("https://example.com");

        AssertRuns(Parse($"before {Esc}]8;;https://example.com{St}link{Esc}]8;;{St} after"), ("before ", Plain), ("link", linked), (" after", Plain));
    }

    [TestMethod]
    public void Osc8ParametersAreIgnoredAndTheUrlIsKept()
    {
        AssertRuns(Parse($"{Esc}]8;id=abc:foo=bar;https://example.com/a;b{St}x"), ("x", Linked("https://example.com/a;b")));
    }

    [TestMethod]
    public void ALinkSurvivesStyleChangesAndResets()
    {
        var linked = Linked("https://example.com");

        AssertRuns(
            Parse($"{Esc}]8;;https://example.com{St}a{Esc}[31mb{Esc}[0mc{Esc}]8;;{St}d"),
            ("a", linked),
            ("b", linked with { Foreground = Color.Indexed(1) }),
            ("c", linked),
            ("d", Plain));
    }

    [TestMethod]
    public void AnOsc8WithoutASecondSemicolonIsIgnored()
    {
        AssertRuns(Parse($"{Esc}]8;https://example.com{Bel}x"), ("x", Plain));
    }

    [TestMethod]
    public void ClosingALinkRestoresTheBaseStylesLink()
    {
        var baseLinked = Linked("https://base.example");

        AssertRuns(Parse($"a{Esc}]8;;https://example.com{Bel}b{Esc}]8;;{Bel}c", baseLinked), ("a", baseLinked), ("b", Linked("https://example.com")), ("c", baseLinked));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi with OSC 8 hyperlinks > re-emits OSC 8 open at the start of continuation lines
    [TestMethod]
    public void AParsedLinkContinuesOnEveryWrappedLine()
    {
        var linked = Linked("https://example.com");

        var lines = Parse($"{Esc}]8;;https://example.com{St}0123456789{Esc}]8;;{St}").Wrap(6);

        CollectionAssert.AreEqual(new[] { "012345", "6789" }, Strings(lines));
        foreach (var line in lines) AssertRuns(line, (line.ToString(), linked));
    }

    // ---- sequences that are not SGR or OSC 8 ------------------------------------------------------------------------------------

    [TestMethod]
    public void OtherCsiSequencesAreRemoved()
    {
        AssertRuns(Parse($"a{Esc}[2Kb{Esc}[1;1Hc{Esc}[?25ld{Esc}[3Je"), ("abcde", Plain));
    }

    [TestMethod]
    public void PrivateOrIntermediateSgrLookalikesAreNotSgr()
    {
        AssertRuns(Parse($"{Esc}[?1ma{Esc}[>4;2mb{Esc}[1 mc"), ("abc", Plain));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should ignore OSC 133 semantic markers in visible width
    [TestMethod]
    public void OscSemanticMarkersAreRemoved()
    {
        AssertRuns(Parse($"{Esc}]133;A{Bel}hello{Esc}]133;B{Bel}"), ("hello", Plain));
        AssertRuns(Parse($"{Esc}]133;A{St}hello{Esc}]133;B{St}"), ("hello", Plain));
        AssertRuns(Parse($"{Esc}]0;window title{Bel}x"), ("x", Plain));
    }

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > measures styled ASCII without counting escape sequences
    [TestMethod]
    public void ApcAndDcsSequencesAreRemoved()
    {
        AssertRuns(Parse($"{Esc}_pi:c{Bel}cursor"), ("cursor", Plain));
        AssertRuns(Parse($"{Esc}_pi:c{St}cursor"), ("cursor", Plain));
        AssertRuns(Parse($"{Esc}P1$r0m{St}x"), ("x", Plain));
        AssertRuns(Parse($"{Esc}^privacy{St}{Esc}Xstring{St}x"), ("x", Plain));
    }

    [TestMethod]
    public void TwoCharacterEscapesAreRemoved()
    {
        AssertRuns(Parse($"a{Esc}7b{Esc}8c{Esc}(Bd{Esc}c"), ("abcd", Plain));
    }

    // ---- malformed input is kept as text ------------------------------------------------------------------------------------------

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > treats unterminated escape sequences as zero-width control characters
    [TestMethod]
    public void AnUnterminatedCsiIsKeptAsText()
    {
        // The ESC is shown as U+241B so the text can never inject a sequence into the terminal it is drawn to.
        AssertRuns(Parse($"{Esc}[31"), ("\u241B[31", Plain));
        AssertRuns(Parse($"a{Esc}"), ("a\u241B", Plain));
        AssertRuns(Parse($"a{Esc}[1;"), ("a\u241B[1;", Plain));
    }

    [TestMethod]
    public void AnUnterminatedOscIsKeptAsTextAndTheTextAfterItSurvives()
    {
        AssertRuns(Parse($"abc{Esc}]0;never closed"), ("abc\u241B]0;never closed", Plain));
        AssertRuns(Parse($"{Esc}]8;;https://example.com link"), ("\u241B]8;;https://example.com link", Plain));
    }

    [TestMethod]
    public void AnEscapeInsideAStringControlEndsItAsMalformed()
    {
        AssertRuns(Parse($"{Esc}]0;title{Esc}[31mred{Bel}"), ("\u241B]0;title", Plain), ("red\a", Red));
    }

    [TestMethod]
    public void AnEscapeThatStartsNothingIsKeptAndTheNextSequenceStillParses()
    {
        AssertRuns(Parse($"{Esc}[3{Esc}[31mred"), ("\u241B[3", Plain), ("red", Red));
        AssertRuns(Parse($"{Esc}{Esc}[1mx"), ("\u241B", Plain), ("x", Deco(TextDecorations.Bold)));
    }

    // pi: packages/tui/test/truncate-to-width.test.ts > truncateToWidth > handles malformed ANSI escape prefixes without hanging
    [TestMethod]
    public void ManyUnterminatedSequencesDoNotHang()
    {
        var text = string.Concat(Enumerable.Repeat($"{Esc}]8;;x", 20_000));

        var parsed = Parse(text);

        Assert.AreEqual(20_000, parsed.ToString().Count(c => c == '\u241B'));
    }

    [TestMethod]
    public void ControlCharactersOtherThanEscapeAreKept()
    {
        AssertRuns(Parse($"a\tb{Bel}c"), ("a\tb\ac", Plain));
    }

    [TestMethod]
    public void NullTextThrows() => Assert.ThrowsExactly<ArgumentNullException>(() => AnsiText.Parse(null!));

    // ---- ParseLines -----------------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should preserve ANSI state across CRLF and CR line endings
    [TestMethod]
    public void ParseLinesCarriesStyleAcrossLfCrlfAndCr()
    {
        var lines = AnsiText.ParseLines($"{Esc}[31mfirst\r\nsecond\rthird{Esc}[0m\nfourth");

        Assert.AreEqual(4, lines.Count);
        AssertRuns(lines[0], ("first", Red));
        AssertRuns(lines[1], ("second", Red));
        AssertRuns(lines[2], ("third", Red));
        AssertRuns(lines[3], ("fourth", Plain));
    }

    // pi: packages/tui/test/wrap-ansi.test.ts > wrapTextWithAnsi > basic wrapping > should handle LF, CRLF, and CR line endings
    [TestMethod]
    public void ParseLinesSplitsOnEveryLineEnding()
    {
        CollectionAssert.AreEqual(new[] { "first", "second", "third", "fourth" }, Strings(AnsiText.ParseLines("first\nsecond\r\nthird\rfourth")));
    }

    [TestMethod]
    public void ParseLinesKeepsEmptyLinesAndTheTrailingOne()
    {
        CollectionAssert.AreEqual(new[] { "a", string.Empty, "b", string.Empty }, Strings(AnsiText.ParseLines("a\n\nb\n")));
        Assert.HasCount(1, AnsiText.ParseLines(string.Empty));
        Assert.IsEmpty(AnsiText.ParseLines(string.Empty)[0]);
    }

    [TestMethod]
    public void ParseLinesCarriesALinkAcrossLines()
    {
        var linked = Linked("https://example.com");

        var lines = AnsiText.ParseLines($"{Esc}]8;;https://example.com{St}one\ntwo{Esc}]8;;{St}\nthree");

        AssertRuns(lines[0], ("one", linked));
        AssertRuns(lines[1], ("two", linked));
        AssertRuns(lines[2], ("three", Plain));
    }

    [TestMethod]
    public void ParseLinesTreatsACrAndLfSplitByASequenceAsOneBreak()
    {
        Assert.HasCount(2, AnsiText.ParseLines($"a\r{Esc}[31m\nb"));
        AssertRuns(AnsiText.ParseLines($"a\r{Esc}[31m\nb")[1], ("b", Red));
    }

    [TestMethod]
    public void ParseLinesStartsEveryLineFromTheBaseStyleOnReset()
    {
        var lines = AnsiText.ParseLines($"{Esc}[1mbold\n{Esc}[0mplain", Red);

        AssertRuns(lines[0], ("bold", Red with { Decorations = TextDecorations.Bold }));
        AssertRuns(lines[1], ("plain", Red));
    }

    [TestMethod]
    public void ParseKeepsLineBreaksInsideTheText()
    {
        AssertRuns(Parse($"a\n{Esc}[31mb\r\nc"), ("a\n", Plain), ("b\r\nc", Red));
    }

    // ---- Strip ------------------------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/visible-width.test.ts > visibleWidth > measures styled ASCII without counting escape sequences
    [TestMethod]
    public void StripRemovesCsiOscDcsAndApc()
    {
        Assert.AreEqual("hello world", AnsiText.Strip($"{Esc}[38;5;4mhello{Esc}[39m world"));
        Assert.AreEqual("link", AnsiText.Strip($"{Esc}]8;;https://example.com{Bel}link{Esc}]8;;{Bel}"));
        Assert.AreEqual("prompt", AnsiText.Strip($"{Esc}]133;A{St}prompt"));
        Assert.AreEqual("cursor", AnsiText.Strip($"{Esc}_pi:c{Bel}cursor"));
        Assert.AreEqual("x", AnsiText.Strip($"{Esc}P1$r0m{St}x"));
        Assert.AreEqual("ab", AnsiText.Strip($"a{Esc}[2K{Esc}[1;1Hb"));
    }

    [TestMethod]
    public void StripLeavesTextWithoutEscapesAsItIs()
    {
        var text = "plain text\twith\nlines";

        Assert.AreSame(text, AnsiText.Strip(text));
        Assert.AreEqual(string.Empty, AnsiText.Strip(string.Empty));
    }

    [TestMethod]
    public void StripLeavesMalformedSequencesUntouched()
    {
        Assert.AreEqual($"{Esc}[31", AnsiText.Strip($"{Esc}[31"));
        Assert.AreEqual($"a{Esc}", AnsiText.Strip($"a{Esc}"));
        Assert.AreEqual($"{Esc}]0;open", AnsiText.Strip($"{Esc}]0;open"));
    }

    [TestMethod]
    public void StripAndParseAgreeOnTheVisibleText()
    {
        var input = $"{Esc}[1mbold{Esc}[0m {Esc}]8;;https://e.example{St}link{Esc}]8;;{St}{Esc}[2K tail";

        Assert.AreEqual(AnsiText.Strip(input), Parse(input).ToString());
    }

    [TestMethod]
    public void StripNullThrows() => Assert.ThrowsExactly<ArgumentNullException>(() => AnsiText.Strip(null!));
}
