// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using DotTui.Widgets;
using DotTui.Editing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:keyboard-protocol")]
public sealed class KittyKeyboardProtocolTests
{
    private const string Esc = "\x1b";

    private static IReadOnlyList<TerminalEvent> Parse(string sequence) => new InputParser().Parse(Encoding.UTF8.GetBytes(sequence));

    private static KeyEvent ParseKey(string sequence)
    {
        var events = Parse(sequence);
        Assert.HasCount(1, events, $"'{sequence.Replace(Esc, "ESC")}' must decode to exactly one event");
        return Assert.IsInstanceOfType<KeyEvent>(events[0]);
    }

    private static async Task<(TerminalSession Session, TestTerminal Terminal)> OpenAsync(TerminalOptions options)
    {
        var terminal = new TestTerminal(new Size(20, 5), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, options);
        terminal.TakeOutput();
        return (session, terminal);
    }

    private static async Task ReplyAsync(TerminalSession session, TestTerminal terminal, string reply)
    {
        terminal.FeedUtf8(Encoding.UTF8.GetBytes(reply));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.ReadEventAsync(cts.Token);
    }

    private static string Take(TestTerminal terminal) => Encoding.UTF8.GetString(terminal.TakeOutput().Span);

    private static void Paint(TerminalSession session, string text = "x") => session.Draw(f => f.Buffer.PutText(new Point(0, 0), text));

    // ---- Flags pushed to the terminal ------------------------------------------------------------------------------------------

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > activates Kitty mode for non-zero negotiated flags
    // differs from pi: pi pushes >7u before it knows the answer; dotTUI pushes the configured flags with the first frame after the terminal replies.
    [TestMethod]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes, "1")]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes, "3")]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes | KittyKeyboardFlags.ReportAlternateKeys, "7")]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes | KittyKeyboardFlags.ReportAlternateKeys | KittyKeyboardFlags.ReportAllKeysAsEscapeCodes, "15")]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes | KittyKeyboardFlags.ReportAlternateKeys | KittyKeyboardFlags.ReportAllKeysAsEscapeCodes | KittyKeyboardFlags.ReportAssociatedText, "31")]
    [DataRow(KittyKeyboardFlags.ReportAllKeysAsEscapeCodes, "8")]
    public async Task ConfiguredFlagsArePushedWithTheFirstFrameAfterTheReplyAndPoppedOnce(KittyKeyboardFlags flags, string expected)
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { KittyKeyboardFlags = flags });
        await ReplyAsync(session, terminal, $"{Esc}[?0u");
        Assert.AreEqual("", Take(terminal), "the push waits for a frame");

        Paint(session);
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>{expected}u", frame);
        Paint(session, "y");
        Assert.DoesNotContain(">", Take(terminal), "the push is written once");

        await session.DisposeAsync();
        var dispose = Take(terminal);
        Assert.AreEqual(1, Count(dispose, $"{Esc}[<u"));
        Assert.StartsWith($"{Esc}[<u", dispose);
    }

    [TestMethod]
    public void TheDefaultFlagsDisambiguateEscapeCodesOnly() =>
        Assert.AreEqual(KittyKeyboardFlags.DisambiguateEscapeCodes, new TerminalOptions().KittyKeyboardFlags);

    [TestMethod]
    [DataRow(KittyKeyboardFlags.DisambiguateEscapeCodes, 1)]
    [DataRow(KittyKeyboardFlags.ReportEventTypes, 2)]
    [DataRow(KittyKeyboardFlags.ReportAlternateKeys, 4)]
    [DataRow(KittyKeyboardFlags.ReportAllKeysAsEscapeCodes, 8)]
    [DataRow(KittyKeyboardFlags.ReportAssociatedText, 16)]
    public void FlagValuesAreTheProtocolBits(KittyKeyboardFlags flag, int bit) => Assert.AreEqual(bit, (int)flag);

    [TestMethod]
    public async Task NoFlagsNeverPushesOrPops()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { KittyKeyboardFlags = KittyKeyboardFlags.None });
        await ReplyAsync(session, terminal, $"{Esc}[?0u");
        Take(terminal);
        Paint(session);
        Assert.DoesNotContain($"{Esc}[>", Take(terminal));

        await session.DisposeAsync();
        Assert.DoesNotContain($"{Esc}[<u", Take(terminal));
    }

    // ---- Associated text -------------------------------------------------------------------------------------------------------

    // Kitty protocol, "Text as code points": shift+a -> CSI 97 ; 2 ; 65 u and alt+a -> CSI 0 ; ; 229 u.
    [TestMethod]
    public void TheTextFieldFillsKeyEventText()
    {
        var shiftA = ParseKey($"{Esc}[97;2;65u");
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.Shift, KeyAction.Press, "A"), shiftA);

        var altA = ParseKey($"{Esc}[0;;229u");
        Assert.AreEqual(Key.Character, altA.Key);
        Assert.AreEqual("å", altA.Text);
        Assert.AreEqual(KeyModifiers.None, altA.Modifiers);
    }

    [TestMethod]
    public void TheTextFieldMayHoldSeveralCodePoints()
    {
        var key = ParseKey($"{Esc}[101;;101:769u");
        Assert.AreEqual("e\u0301", key.Text);
        Assert.AreEqual(Key.Character, key.Key);
    }

    [TestMethod]
    public void AKeyWithoutATextFieldKeepsTheTextOfItsCodePoint()
    {
        Assert.AreEqual("a", ParseKey($"{Esc}[97u").Text);
        Assert.AreEqual("с", ParseKey($"{Esc}[1089::99;5u").Text, "the text is the key's own code point, never the base-layout key");
    }

    [TestMethod]
    public void AnUnusableTextFieldFallsBackToTheCodePointText()
    {
        Assert.AreEqual("a", ParseKey($"{Esc}[97;;13u").Text, "a control character in the text field is never delivered");
        Assert.AreEqual("a", ParseKey($"{Esc}[97;;55296u").Text, "a surrogate is not a code point");
        Assert.AreEqual("a", ParseKey($"{Esc}[97;;99999999999u").Text);
        Assert.AreEqual("a", ParseKey($"{Esc}[97;;u").Text);
    }

    [TestMethod]
    public void NonTextKeysDoNotCarryTheTextField()
    {
        var enter = ParseKey($"{Esc}[13;;13u");
        Assert.AreEqual(Key.Enter, enter.Key);
        Assert.IsNull(enter.Text);
    }

    [TestMethod]
    public void ACodeZeroKeyWithoutTextIsRejectedAndASurrogateCodeDoesNotThrow()
    {
        var zero = Parse($"{Esc}[0u");
        Assert.AreEqual(InputRejectionReason.UnknownProtocol, Assert.IsInstanceOfType<InputRejectedEvent>(Assert.ContainsSingle(zero)).Reason);
        var surrogate = Parse($"{Esc}[55296u");
        Assert.AreEqual(InputRejectionReason.UnknownProtocol, Assert.IsInstanceOfType<InputRejectedEvent>(Assert.ContainsSingle(surrogate)).Reason);
    }

    // ---- Event types -----------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Kitty Keyboard Protocol > should handle Kitty CSI u release events
    [TestMethod]
    public void EventTypesDecodeOnCsiU()
    {
        Assert.AreEqual(KeyAction.Press, ParseKey($"{Esc}[97u").Action);
        Assert.AreEqual(KeyAction.Press, ParseKey($"{Esc}[97;1:1u").Action);
        Assert.AreEqual(KeyAction.Repeat, ParseKey($"{Esc}[97;1:2u").Action);
        var release = ParseKey($"{Esc}[97;1:3u");
        Assert.AreEqual(KeyAction.Release, release.Action);
        Assert.AreEqual(KeyModifiers.None, release.Modifiers);
    }

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Kitty Keyboard Protocol > should handle Kitty arrow keys with event type
    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Kitty Keyboard Protocol > should handle Kitty functional keys with event type
    [TestMethod]
    [DataRow("[1;1:1A", Key.Up, KeyModifiers.None, KeyAction.Press)]
    [DataRow("[1;1:3A", Key.Up, KeyModifiers.None, KeyAction.Release)]
    [DataRow("[1;5:2C", Key.Right, KeyModifiers.Control, KeyAction.Repeat)]
    [DataRow("[1;1:3H", Key.Home, KeyModifiers.None, KeyAction.Release)]
    [DataRow("[3;1:3~", Key.Delete, KeyModifiers.None, KeyAction.Release)]
    [DataRow("[5;2:2~", Key.PageUp, KeyModifiers.Shift, KeyAction.Repeat)]
    [DataRow("[1;1:3P", Key.F1, KeyModifiers.None, KeyAction.Release)]
    [DataRow("[13;1:3~", Key.F3, KeyModifiers.None, KeyAction.Release)]
    [DataRow("[24;1:3~", Key.F12, KeyModifiers.None, KeyAction.Release)]
    public void EventTypesDecodeOnLegacyFunctionalKeys(string body, Key key, KeyModifiers modifiers, KeyAction action)
    {
        Assert.AreEqual(new KeyEvent(key, modifiers, action), ParseKey(Esc + body));
    }

    [TestMethod]
    public void EventTypesSurviveBatchedPressAndRelease()
    {
        // pi: stdin-buffer.test.ts > Kitty Keyboard Protocol > should handle batched Kitty press and release
        var events = Parse($"{Esc}[97u{Esc}[97;1:3u{Esc}[98u{Esc}[98;1:3u");
        CollectionAssert.AreEqual(
            new[] { KeyAction.Press, KeyAction.Release, KeyAction.Press, KeyAction.Release },
            events.Cast<KeyEvent>().Select(e => e.Action).ToArray());
    }

    // ---- Alternate keys --------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should handle full format with shifted key, base key, and event type
    [TestMethod]
    public void ShiftedAndBaseKeysAndEventTypeDecodeTogether()
    {
        var key = ParseKey($"{Esc}[1089:1057:99;6:2u");
        Assert.AreEqual(Key.Character, key.Key);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Shift, key.Modifiers);
        Assert.AreEqual(KeyAction.Repeat, key.Action);
        Assert.AreEqual(1057, key.KittyAlternateKey);
        Assert.AreEqual(99, key.KittyBaseKey);
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should match Ctrl+c when pressing Ctrl+С (Cyrillic) with base layout key
    [TestMethod]
    public void ABaseKeyWithoutAShiftedKeyDecodes()
    {
        var key = ParseKey($"{Esc}[1089::99;5u");
        Assert.IsNull(key.KittyAlternateKey);
        Assert.AreEqual(99, key.KittyBaseKey);
        Assert.AreEqual(KeyModifiers.Control, key.Modifiers);

        var dvorak = ParseKey($"{Esc}[107::118;5u");
        Assert.AreEqual(107, char.ConvertToUtf32(dvorak.Text!, 0), "the key's own code point wins over the base layout key");
        Assert.AreEqual(118, dvorak.KittyBaseKey);
    }

    // ---- Private-use functional keys -------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > decodeKittyPrintable > should decode Kitty keypad functional keys to printable characters
    [TestMethod]
    [DataRow(57399, "0")]
    [DataRow(57400, "1")]
    [DataRow(57401, "2")]
    [DataRow(57402, "3")]
    [DataRow(57403, "4")]
    [DataRow(57404, "5")]
    [DataRow(57405, "6")]
    [DataRow(57406, "7")]
    [DataRow(57407, "8")]
    [DataRow(57408, "9")]
    [DataRow(57409, ".")]
    [DataRow(57410, "/")]
    [DataRow(57411, "*")]
    [DataRow(57412, "-")]
    [DataRow(57413, "+")]
    [DataRow(57415, "=")]
    [DataRow(57416, ",")]
    public void KeypadKeysDecodeToTheirCharacter(int code, string text)
    {
        var key = ParseKey($"{Esc}[{code}u");
        Assert.AreEqual(Key.Character, key.Key);
        Assert.AreEqual(text, key.Text);
    }

    [TestMethod]
    public void KeypadKeysKeepTheirModifiersAndEventType()
    {
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.NumLock, KeyAction.Release, "5"), ParseKey($"{Esc}[57404;129:3u"));
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > Kitty protocol with alternate keys (non-Latin layouts) > should normalize Kitty keypad functional keys to logical digits, symbols, and navigation
    [TestMethod]
    [DataRow(57414, Key.Enter)]
    [DataRow(57417, Key.Left)]
    [DataRow(57418, Key.Right)]
    [DataRow(57419, Key.Up)]
    [DataRow(57420, Key.Down)]
    [DataRow(57421, Key.PageUp)]
    [DataRow(57422, Key.PageDown)]
    [DataRow(57423, Key.Home)]
    [DataRow(57424, Key.End)]
    [DataRow(57425, Key.Insert)]
    [DataRow(57426, Key.Delete)]
    public void KeypadEnterAndNavigationKeysDecodeToTheirKey(int code, Key expected)
    {
        var key = ParseKey($"{Esc}[{code}u");
        Assert.AreEqual(expected, key.Key);
        Assert.IsNull(key.Text);
    }

    [TestMethod]
    public void KpBeginMediaLockAndModifierKeysProduceNoEvent()
    {
        var consumed = new List<int> { 57427 };
        consumed.AddRange(Enumerable.Range(57428, 57440 - 57428 + 1)); // media keys
        consumed.AddRange(Enumerable.Range(57441, 57454 - 57441 + 1)); // lone modifiers
        consumed.AddRange(Enumerable.Range(57358, 57363 - 57358 + 1)); // caps, scroll, num lock, print screen, pause, menu
        consumed.AddRange(Enumerable.Range(57388, 57398 - 57388 + 1)); // F25-F35
        foreach (var code in consumed)
        {
            Assert.IsEmpty(Parse($"{Esc}[{code}u"), $"code {code} must be consumed without an event");
            Assert.IsEmpty(Parse($"{Esc}[{code};1:3u"), $"the release of code {code} must be consumed without an event");
        }
        Assert.IsEmpty(Parse($"{Esc}[57427~"), "KP_Begin also arrives as CSI 57427 ~");
        Assert.IsEmpty(Parse($"{Esc}[1;5E"), "KP_Begin also arrives as CSI 1 ; mods E");
        Assert.IsEmpty(Parse($"{Esc}[E"));
    }

    [TestMethod]
    public void PrivateUseFunctionKeysF13ToF24DecodeToTheirKey()
    {
        for (var i = 0; i < 12; i++)
            Assert.AreEqual(Key.F13 + i, ParseKey($"{Esc}[{57376 + i}u").Key);
    }

    [TestMethod]
    public void AConsumedPrivateUseKeyDoesNotSwallowTheNextKey()
    {
        var events = Parse($"{Esc}[57441;2u{Esc}[97u{Esc}[57441;1:3u");
        Assert.AreEqual("a", Assert.IsInstanceOfType<KeyEvent>(Assert.ContainsSingle(events)).Text);
    }

    [TestMethod]
    public void TheTildeFormsOfF1ToF4Decode()
    {
        Assert.AreEqual(Key.F1, ParseKey($"{Esc}[11~").Key);
        Assert.AreEqual(Key.F2, ParseKey($"{Esc}[12~").Key);
        Assert.AreEqual(Key.F3, ParseKey($"{Esc}[13~").Key);
        Assert.AreEqual(Key.F4, ParseKey($"{Esc}[14~").Key);
    }

    // ---- ESC ESC [ -------------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Kitty Keyboard Protocol > should split ESC+ESC+CSI into standalone ESC and the CSI sequence (WezTerm Escape key regression)
    [TestMethod]
    public void AnEscapePressFollowedByAKittyReleaseIsNotReadAsAltEscape()
    {
        var events = Parse($"{Esc}{Esc}[27;1:3u");
        Assert.HasCount(2, events);
        Assert.AreEqual(new KeyEvent(Key.Escape), events[0]);
        Assert.AreEqual(new KeyEvent(Key.Escape, KeyModifiers.None, KeyAction.Release), events[1]);
    }

    [TestMethod]
    public void AnEscapePressFollowedByOtherSequenceIntroducersIsSplit()
    {
        foreach (var introducer in new[] { "[A", "OA", "]0;t\a", "P>|x\x1b\\", "_Gx\x1b\\" })
        {
            var events = Parse(Esc + Esc + introducer);
            Assert.AreEqual(new KeyEvent(Key.Escape), events[0], $"ESC ESC {introducer.Replace(Esc, "ESC")}");
        }
        Assert.AreEqual(new KeyEvent(Key.Up), Parse($"{Esc}{Esc}[A")[1]);
    }

    // pi: packages/tui/test/stdin-buffer.test.ts > StdinBuffer > Kitty Keyboard Protocol > should still emit ESC+ESC as a single sequence when not followed by a new escape
    [TestMethod]
    public void EscEscNotFollowedByAnIntroducerStaysOneAltKey()
    {
        var events = Parse($"{Esc}{Esc}x");
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.Alt, Text: Esc), events[0]);
        Assert.AreEqual("x", Assert.IsInstanceOfType<TextInputEvent>(events[1]).Text);
        Assert.AreEqual(new KeyEvent(Key.Character, KeyModifiers.Alt, Text: Esc), Assert.ContainsSingle(Parse($"{Esc}{Esc}")));
    }

    // ---- Round trip with the test encoder ------------------------------------------------------------------------------------

    [TestMethod]
    public void EncodeKittyRoundTripsThroughTheParser()
    {
        KeyEvent[] keys =
        [
            new(Key.Character, KeyModifiers.None, KeyAction.Press, "a"),
            new(Key.Character, KeyModifiers.Shift, KeyAction.Press, "A"),
            new(Key.Character, KeyModifiers.Control, KeyAction.Release, "c"),
            new(Key.Character, KeyModifiers.Control | KeyModifiers.Shift, KeyAction.Repeat, "С", 1057, 99),
            new(Key.Character, KeyModifiers.None, KeyAction.Press, "e\u0301"),
            new(Key.Character, KeyModifiers.Alt, KeyAction.Press, "å"),
            new(Key.Character, KeyModifiers.None, KeyAction.Press, "😀"),
            new(Key.Enter, KeyModifiers.Shift),
            new(Key.Enter, KeyModifiers.None, KeyAction.Release),
            new(Key.Tab, KeyModifiers.Shift | KeyModifiers.Control),
            new(Key.Escape, KeyModifiers.None, KeyAction.Release),
            new(Key.Backspace, KeyModifiers.Alt),
            new(Key.Up, KeyModifiers.None, KeyAction.Release),
            new(Key.Left, KeyModifiers.Control | KeyModifiers.Alt, KeyAction.Repeat),
            new(Key.Home), new(Key.End, KeyModifiers.Shift),
            new(Key.Insert), new(Key.Delete, KeyModifiers.None, KeyAction.Release),
            new(Key.PageUp, KeyModifiers.Control), new(Key.PageDown),
            new(Key.F1), new(Key.F2, KeyModifiers.Shift), new(Key.F3, KeyModifiers.None, KeyAction.Release), new(Key.F4),
            new(Key.F5), new(Key.F12, KeyModifiers.Control), new(Key.F13), new(Key.F24, KeyModifiers.Shift, KeyAction.Release),
        ];
        foreach (var key in keys)
            Assert.AreEqual(key, ParseKey(Encoding.ASCII.GetString(InputEncoder.EncodeKitty(key))), $"{key}");
    }

    [TestMethod]
    public void EncodeKittyWritesTheDocumentedWireForms()
    {
        static string Wire(KeyEvent key) => Encoding.ASCII.GetString(InputEncoder.EncodeKitty(key)).Replace(Esc, "ESC");
        Assert.AreEqual("ESC[97;2;65u", Wire(new KeyEvent(Key.Character, KeyModifiers.Shift, KeyAction.Press, "A")));
        Assert.AreEqual("ESC[97;1:3u", Wire(new KeyEvent(Key.Character, KeyModifiers.None, KeyAction.Release, "a")));
        Assert.AreEqual("ESC[1089:1057:99;6:2u", Wire(new KeyEvent(Key.Character, KeyModifiers.Control | KeyModifiers.Shift, KeyAction.Repeat, "с", 1057, 99)));
        Assert.AreEqual("ESC[1089::99;5u", Wire(new KeyEvent(Key.Character, KeyModifiers.Control, KeyAction.Press, "с", null, 99)));
        Assert.AreEqual("ESC[A", Wire(new KeyEvent(Key.Up)));
        Assert.AreEqual("ESC[1;1:3A", Wire(new KeyEvent(Key.Up, KeyModifiers.None, KeyAction.Release)));
        Assert.AreEqual("ESC[3;1:3~", Wire(new KeyEvent(Key.Delete, KeyModifiers.None, KeyAction.Release)));
        Assert.AreEqual("ESC[13;2u", Wire(new KeyEvent(Key.Enter, KeyModifiers.Shift)));
        Assert.ThrowsExactly<NotSupportedException>(() => InputEncoder.EncodeKitty(new KeyEvent(Key.Unknown)));
        Assert.ThrowsExactly<ArgumentNullException>(() => InputEncoder.EncodeKitty(null!));
    }

    // ---- DA1 as the "no more replies" sentinel -----------------------------------------------------------------------------------

    [TestMethod]
    public void Da1IsTheLastAndOnlyDa1Query()
    {
        var queries = CapabilityNegotiator.BuildQueries().Select(q => Encoding.ASCII.GetString(q)).ToList();
        Assert.AreEqual($"{Esc}[c", queries[^1]);
        Assert.AreEqual(1, queries.Count(q => q == $"{Esc}[c"));
        Assert.IsLessThan(queries.Count - 1, queries.IndexOf($"{Esc}[?u"), "the Kitty query must precede the sentinel");
    }

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > falls back to modifyOtherKeys for device attributes without Kitty flags
    [TestMethod]
    public void Da1WithoutAKittyReplyResolvesKittyUnsupported()
    {
        var negotiator = new CapabilityNegotiator();
        Assert.AreEqual(CapabilityState.Unknown, negotiator.Capabilities.KittyKeyboard);
        Assert.IsTrue(negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PrimaryDeviceAttributes, "62;4;52")));
        Assert.AreEqual(CapabilityState.Unsupported, negotiator.Capabilities.KittyKeyboard);
        Assert.AreEqual(CapabilityState.Supported, negotiator.Capabilities.ModifyOtherKeys);
    }

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > activates Kitty mode for non-zero negotiated flags
    [TestMethod]
    public void Da1AfterAKittyReplyLeavesKittySupportedAndModifyOtherKeysUnsupported()
    {
        var negotiator = new CapabilityNegotiator();
        negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.KittyKeyboardFlags, "7"));
        negotiator.OnReply(new CapabilityReply(CapabilityReplyKind.PrimaryDeviceAttributes, "62;4;52"));
        Assert.AreEqual(CapabilityState.Supported, negotiator.Capabilities.KittyKeyboard);
        Assert.AreEqual(CapabilityState.Unsupported, negotiator.Capabilities.ModifyOtherKeys);
    }

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > falls back to modifyOtherKeys for zero Kitty flags
    // differs from pi: a zero-flags reply proves the terminal speaks the protocol, so it is supported (pi falls back to modifyOtherKeys); the push, not the reply, turns flags on.
    [TestMethod]
    public async Task AZeroFlagsReplyCountsAsKittySupport()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await ReplyAsync(session, terminal, $"{Esc}[?0u");
        await ReplyAsync(session, terminal, $"{Esc}[?62;4;52c");
        Assert.AreEqual(CapabilityState.Supported, session.Capabilities.KittyKeyboard);
        Assert.AreEqual(CapabilityState.Unsupported, session.Capabilities.ModifyOtherKeys);
        Paint(session);
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>1u", frame);
        Assert.DoesNotContain($"{Esc}[>4;2m", frame);
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task ADeviceAttributesReplySurfacesOnlyAsACapabilityChange()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions());
        terminal.FeedUtf8(Encoding.UTF8.GetBytes($"{Esc}[?62;4;52c"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var changed = Assert.IsInstanceOfType<CapabilitiesChangedEvent>(await session.ReadEventAsync(cts.Token));
        Assert.AreEqual(CapabilityState.Unsupported, changed.Capabilities.KittyKeyboard);
        Assert.AreEqual(CapabilityState.Supported, changed.Capabilities.ModifyOtherKeys);
        await session.DisposeAsync();
    }

    // ---- Release filtering through the Application ------------------------------------------------------------------------------

    private sealed class ReleaseProbe : Control
    {
        public ReleaseProbe() => Focusable = true;
        public List<(string Pass, KeyEvent Key)> Seen { get; } = [];
        public bool Consume { get; init; }
        protected internal override bool OnPreviewKey(KeyEvent e) { Seen.Add(("preview", e)); return false; }
        protected internal override bool OnKey(KeyEvent e) { Seen.Add(("bubble", e)); return Consume; }
        public int Count(KeyAction action) => Seen.Count(s => s.Key.Action == action);
    }

    private sealed class RecordingButton(string text, Command command) : Button(text, command)
    {
        public List<KeyAction> Seen { get; } = [];
        protected internal override bool OnKey(KeyEvent e) { Seen.Add(e.Action); return base.OnKey(e); }
    }

    private static async Task SettleAsync(TestApplication app) => await app.PumpUntilIdleAsync();

    [TestMethod]
    public async Task AControlThatDidNotAskNeverSeesARelease()
    {
        var probe = new ReleaseProbe();
        await using var app = new TestApplication(new Column([probe]), new Size(10, 3));
        app.Application.SetFocus(probe);

        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.None, KeyAction.Release, "a"));
        app.SendKey(new KeyEvent(Key.Down, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        Assert.IsEmpty(probe.Seen, "a release must not reach a control that did not set WantsKeyRelease");

        app.SendKey(new KeyEvent(Key.Down, KeyModifiers.None, KeyAction.Press));
        app.SendKey(new KeyEvent(Key.Down, KeyModifiers.None, KeyAction.Repeat));
        await SettleAsync(app);
        Assert.AreEqual(1, probe.Count(KeyAction.Press) / 2, "a press runs the preview and the bubble pass");
        Assert.AreEqual(2, probe.Count(KeyAction.Repeat), "a repeat is delivered exactly as before");
    }

    [TestMethod]
    public async Task AControlThatAsksSeesTheReleaseInBothPasses()
    {
        var probe = new ReleaseProbe { WantsKeyRelease = true };
        await using var app = new TestApplication(new Column([probe]), new Size(10, 3));
        app.Application.SetFocus(probe);

        var release = new KeyEvent(Key.Character, KeyModifiers.Control, KeyAction.Release, "k");
        app.SendKey(release);
        await SettleAsync(app);

        Assert.AreEqual(2, probe.Seen.Count);
        Assert.AreEqual("preview", probe.Seen[0].Pass);
        Assert.AreEqual("bubble", probe.Seen[1].Pass);
        Assert.AreEqual(release, probe.Seen[0].Key);
    }

    [TestMethod]
    public async Task AnAncestorThatAsksSeesTheReleaseWhileTheFocusedChildDoesNot()
    {
        var child = new ReleaseProbe();
        var parent = new ReleaseProbe { WantsKeyRelease = true };
        parent.Add(child);
        await using var app = new TestApplication(parent, new Size(10, 3));
        app.Application.SetFocus(child);

        app.SendKey(new KeyEvent(Key.Enter, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);

        Assert.IsEmpty(child.Seen);
        Assert.AreEqual(2, parent.Count(KeyAction.Release));
    }

    [TestMethod]
    public async Task AControlThatConsumesTheReleaseStopsItBubbling()
    {
        var child = new ReleaseProbe { WantsKeyRelease = true, Consume = true };
        var parent = new ReleaseProbe { WantsKeyRelease = true };
        parent.Add(child);
        await using var app = new TestApplication(parent, new Size(10, 3));
        app.Application.SetFocus(child);

        app.SendKey(new KeyEvent(Key.Enter, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);

        Assert.AreEqual(2, child.Count(KeyAction.Release));
        Assert.AreEqual(1, parent.Count(KeyAction.Release), "the parent's preview pass runs first; the bubble pass never reaches it");
        Assert.AreEqual("preview", parent.Seen.Single().Pass);
    }

    [TestMethod]
    public async Task ARealButtonAndEditorSeeNoReleaseAndTheirPressesStillWork()
    {
        var activated = 0;
        var button = new RecordingButton("Go", new Command("go", _ => { activated++; return ValueTask.CompletedTask; }));
        var editor = new TextEditor(new EditorState(new TextDocument("")));
        var parent = new ReleaseProbe { WantsKeyRelease = true };
        parent.Add(button);
        parent.Add(editor);
        await using var app = new TestApplication(parent, new Size(20, 6));
        await app.PumpUntilIdleAsync();

        app.Application.SetFocus(button);
        app.SendKey(new KeyEvent(Key.Enter, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        Assert.IsEmpty(button.Seen, "a button never sees a release");
        Assert.AreEqual(0, activated);
        Assert.AreEqual(2, parent.Count(KeyAction.Release), "the asking ancestor still does");

        app.SendKey(new KeyEvent(Key.Enter));
        await SettleAsync(app);
        Assert.AreEqual(1, activated);
        CollectionAssert.AreEqual(new[] { KeyAction.Press }, button.Seen);

        app.Application.SetFocus(editor);
        app.TypeText("ab");
        await SettleAsync(app);
        app.SendKey(new KeyEvent(Key.Backspace, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        using (var snapshot = editor.State.Document.Snapshot()) Assert.AreEqual("ab", snapshot.GetLine(0).Text.ToString(), "an editor ignores a backspace release");
    }

    [TestMethod]
    public async Task AReleaseNeverFiresTheKeymapMovesFocusOrClosesAnOverlay()
    {
        var a = new Button("A") { Id = "a" };
        var b = new Button("B") { Id = "b" };
        var fired = 0;
        await using var app = new TestApplication(new Column([a, b]), new Size(20, 4));
        app.Application.Keymap.Bind(new Command("f5", _ => { fired++; return ValueTask.CompletedTask; }), (Key.F5, KeyModifiers.None));
        app.Application.SetFocus(a);

        app.SendKey(new KeyEvent(Key.F5, KeyModifiers.None, KeyAction.Release));
        app.SendKey(new KeyEvent(Key.Tab, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        Assert.AreEqual(0, fired, "Keymap never fires on a release");
        Assert.AreSame(a, app.FocusedControl, "Tab traversal never runs on a release");

        OverlayHandle? overlay = null;
        await app.Application.Dispatcher.InvokeAsync(() => { overlay = app.Application.ShowOverlay(new Label("overlay"), OverlayPlacement.Centered()); return ValueTask.CompletedTask; });
        app.SendKey(new KeyEvent(Key.Escape, KeyModifiers.None, KeyAction.Release));
        await SettleAsync(app);
        Assert.IsFalse(overlay!.Closed.IsCompleted, "an Escape release does not close the overlay");

        app.SendKey(new KeyEvent(Key.Escape));
        await SettleAsync(app);
        Assert.IsTrue(overlay.Closed.IsCompleted, "the Escape press still does");

        app.SendKey(new KeyEvent(Key.F5));
        app.SendKey(new KeyEvent(Key.Tab));
        await SettleAsync(app);
        Assert.AreEqual(1, fired);
        Assert.AreSame(b, app.FocusedControl);
    }

    [TestMethod]
    public async Task ReleasesReachTheApplicationAsKittyReportsEndToEnd()
    {
        var probe = new ReleaseProbe { WantsKeyRelease = true };
        await using var app = new TestApplication(new Column([probe]), new Size(10, 3));
        app.Application.SetFocus(probe);
        app.SendKey(new KeyEvent(Key.Character, KeyModifiers.Shift, KeyAction.Release, "A", KittyAlternateKey: null, KittyBaseKey: 97));
        await SettleAsync(app);
        var seen = probe.Seen.First(s => s.Pass == "bubble").Key;
        Assert.AreEqual(KeyAction.Release, seen.Action);
        Assert.AreEqual(KeyModifiers.Shift, seen.Modifiers);
        Assert.AreEqual(97, seen.KittyBaseKey);
        Assert.AreEqual("A", seen.Text);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
