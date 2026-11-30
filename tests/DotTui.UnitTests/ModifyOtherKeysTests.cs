// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:modify-other-keys")]
public sealed class ModifyOtherKeysTests
{
    private const string Esc = "\x1b";
    private const string Da1Reply = "\x1b[?62;4;52c";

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

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static KeyEvent ParseKey(string sequence)
    {
        var events = new InputParser().Parse(Encoding.UTF8.GetBytes(sequence));
        Assert.HasCount(1, events, $"'{sequence.Replace(Esc, "ESC")}' must decode to exactly one event");
        return Assert.IsInstanceOfType<KeyEvent>(events[0]);
    }

    // ---- The request ----------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > queries Kitty mode before enabling modifyOtherKeys fallback
    [TestMethod]
    public async Task TheFallbackIsRequestedOnlyAfterTheSentinelAndWithTheNextFrame()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        Paint(session);
        Assert.DoesNotContain($"{Esc}[>4;2m", Take(terminal), "nothing may be asked before the terminal has answered");

        await ReplyAsync(session, terminal, $"{Esc}[?2026;2$y");
        Paint(session, "a");
        Assert.DoesNotContain($"{Esc}[>4;2m", Take(terminal), "a reply to another query is not the sentinel");

        await ReplyAsync(session, terminal, Da1Reply);
        Assert.AreEqual("", Take(terminal), "the request waits for a frame so it never interleaves mid-frame");
        Paint(session, "b");
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>4;2m", frame);
        Assert.AreEqual(1, Count(frame, $"{Esc}[>4;2m"));

        Paint(session, "c");
        Assert.DoesNotContain(">4;2m", Take(terminal), "the request is written once");
        await session.DisposeAsync();
    }

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > falls back to modifyOtherKeys for device attributes without Kitty flags
    [TestMethod]
    public async Task TheFallbackIsOffByDefault()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions());
        await ReplyAsync(session, terminal, Da1Reply);
        Paint(session);
        Assert.DoesNotContain($"{Esc}[>4;", Take(terminal));
        await session.DisposeAsync();
        Assert.DoesNotContain($"{Esc}[>4;", Take(terminal));
    }

    // pi: packages/tui/test/terminal.test.ts > ProcessTerminal Kitty keyboard protocol negotiation > activates Kitty mode for non-zero negotiated flags
    [TestMethod]
    public async Task TheFallbackIsNeverUsedWhereKittyAnswered()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await ReplyAsync(session, terminal, $"{Esc}[?7u");
        await ReplyAsync(session, terminal, Da1Reply);
        Paint(session);
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>1u", frame);
        Assert.DoesNotContain(">4;", frame);
        await session.DisposeAsync();
        var dispose = Take(terminal);
        Assert.Contains($"{Esc}[<u", dispose);
        Assert.DoesNotContain(">4;", dispose);
    }

    [TestMethod]
    public async Task ALateKittyReplyReplacesTheFallbackInTheFrameThatPushesKitty()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true, KittyKeyboardFlags = KittyKeyboardFlags.DisambiguateEscapeCodes | KittyKeyboardFlags.ReportEventTypes });
        await ReplyAsync(session, terminal, Da1Reply);
        Paint(session);
        Assert.StartsWith($"{Esc}[>4;2m", Take(terminal));

        await ReplyAsync(session, terminal, $"{Esc}[?0u");
        Paint(session, "y");
        Assert.StartsWith($"{Esc}[>4;0m{Esc}[>3u", Take(terminal), "modifyOtherKeys is switched off in the same frame that pushes Kitty");

        await session.DisposeAsync();
        var dispose = Take(terminal);
        Assert.AreEqual(1, Count(dispose, $"{Esc}[<u"));
        Assert.DoesNotContain(">4;0m", dispose, "the fallback was already switched off");
    }

    [TestMethod]
    public async Task ALateKittyReplyBeforeTheFallbackFrameSkipsTheFallbackEntirely()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await ReplyAsync(session, terminal, Da1Reply);
        await ReplyAsync(session, terminal, $"{Esc}[?0u");
        Paint(session);
        var frame = Take(terminal);
        Assert.StartsWith($"{Esc}[>1u", frame);
        Assert.DoesNotContain(">4;", frame);
        await session.DisposeAsync();
    }

    // ---- Unwinding --------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task DisposalUnwindsTheFallbackAfterTheProbedModesThatCameBeforeIt()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await ReplyAsync(session, terminal, $"{Esc}[?2027;1$y");
        await ReplyAsync(session, terminal, Da1Reply);
        Paint(session);
        Assert.StartsWith($"{Esc}[>4;2m{Esc}[?2027h", Take(terminal));

        await session.DisposeAsync();
        Assert.StartsWith($"{Esc}[?2027l{Esc}[>4;0m{Esc}[?2004l", Take(terminal));
    }

    [TestMethod]
    public async Task SuspendUnwindsTheFallbackAndResumeRequestsItAgain()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await ReplyAsync(session, terminal, Da1Reply);
        Paint(session);
        Take(terminal);

        await session.SuspendAsync(_ => ValueTask.CompletedTask);
        var suspended = Take(terminal);
        Assert.AreEqual(1, Count(suspended, $"{Esc}[>4;0m"));
        Assert.DoesNotContain(">4;2m", suspended);

        Paint(session, "z");
        Assert.StartsWith($"{Esc}[>4;2m", Take(terminal));
        await session.DisposeAsync();
        Assert.Contains($"{Esc}[>4;0m", Take(terminal));
    }

    [TestMethod]
    public async Task ASessionThatNeverEnabledTheFallbackNeverUnwindsIt()
    {
        var (session, terminal) = await OpenAsync(new TerminalOptions { ModifyOtherKeysFallback = true });
        await session.DisposeAsync();
        Assert.DoesNotContain(">4;", Take(terminal));
    }

    // ---- Decoding ---------------------------------------------------------------------------------------------------------------

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Enter variants
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Tab variants
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Backspace variants
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Escape
    [TestMethod]
    [DataRow("[27;5;13~", Key.Enter, KeyModifiers.Control)]
    [DataRow("[27;2;13~", Key.Enter, KeyModifiers.Shift)]
    [DataRow("[27;3;13~", Key.Enter, KeyModifiers.Alt)]
    [DataRow("[27;2;9~", Key.Tab, KeyModifiers.Shift)]
    [DataRow("[27;5;9~", Key.Tab, KeyModifiers.Control)]
    [DataRow("[27;3;9~", Key.Tab, KeyModifiers.Alt)]
    [DataRow("[27;1;127~", Key.Backspace, KeyModifiers.None)]
    [DataRow("[27;5;127~", Key.Backspace, KeyModifiers.Control)]
    [DataRow("[27;3;127~", Key.Backspace, KeyModifiers.Alt)]
    [DataRow("[27;1;27~", Key.Escape, KeyModifiers.None)]
    [DataRow("[27;5;8~", Key.Backspace, KeyModifiers.Control)]
    public void FunctionalKeysDecodeLikeCsiU(string body, Key key, KeyModifiers modifiers)
    {
        var decoded = ParseKey(Esc + body);
        Assert.AreEqual(new KeyEvent(key, modifiers), decoded);
        Assert.AreEqual(ParseKey($"{Esc}[{body.Split(';')[2].TrimEnd('~')};{body.Split(';')[1]}u"), decoded, "the same key as the CSI-u form");
    }

    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Ctrl+c
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys symbol combos
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys digit combos
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys shifted uppercase letters
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match xterm modifyOtherKeys Space variants
    // pi: packages/tui/test/keys.test.ts > matchesKey > modifyOtherKeys matching > should match Ctrl+Alt+letter via xterm modifyOtherKeys
    [TestMethod]
    [DataRow("[27;5;99~", KeyModifiers.Control, "c")]
    [DataRow("[27;5;100~", KeyModifiers.Control, "d")]
    [DataRow("[27;5;122~", KeyModifiers.Control, "z")]
    [DataRow("[27;5;47~", KeyModifiers.Control, "/")]
    [DataRow("[27;5;49~", KeyModifiers.Control, "1")]
    [DataRow("[27;2;49~", KeyModifiers.Shift, "1")]
    [DataRow("[27;2;69~", KeyModifiers.Shift, "E")]
    [DataRow("[27;6;69~", KeyModifiers.Control | KeyModifiers.Shift, "E")]
    [DataRow("[27;1;32~", KeyModifiers.None, " ")]
    [DataRow("[27;5;32~", KeyModifiers.Control, " ")]
    [DataRow("[27;7;104~", KeyModifiers.Control | KeyModifiers.Alt, "h")]
    [DataRow("[27;2;196~", KeyModifiers.Shift, "Ä")]
    public void CharacterKeysDecodeWithTheirText(string body, KeyModifiers modifiers, string text)
    {
        var decoded = ParseKey(Esc + body);
        Assert.AreEqual(new KeyEvent(Key.Character, modifiers, KeyAction.Press, text), decoded);
        var csiU = $"{Esc}[{char.ConvertToUtf32(text, 0)};{body.Split(';')[1]}u";
        Assert.AreEqual(decoded, ParseKey(csiU), "the same key as the CSI-u form");
    }

    [TestMethod]
    public void AMalformedModifyOtherKeysFormIsRejectedNotMisread()
    {
        foreach (var sequence in new[] { $"{Esc}[27~", $"{Esc}[27;5~", $"{Esc}[27;5;99;1~", $"{Esc}[27;5;55296~" })
        {
            var events = new InputParser().Parse(Encoding.UTF8.GetBytes(sequence));
            Assert.HasCount(1, events);
            Assert.IsInstanceOfType<InputRejectedEvent>(events[0], sequence.Replace(Esc, "ESC"));
        }
    }

    [TestMethod]
    public void EncodeModifyOtherKeysRoundTripsThroughTheParser()
    {
        KeyEvent[] keys =
        [
            new(Key.Enter, KeyModifiers.Shift),
            new(Key.Enter, KeyModifiers.Alt),
            new(Key.Tab, KeyModifiers.Shift),
            new(Key.Escape),
            new(Key.Backspace, KeyModifiers.Control),
            new(Key.Character, KeyModifiers.Control, KeyAction.Press, "c"),
            new(Key.Character, KeyModifiers.Shift, KeyAction.Press, "E"),
            new(Key.Character, KeyModifiers.Control | KeyModifiers.Alt, KeyAction.Press, "h"),
            new(Key.Character, KeyModifiers.None, KeyAction.Press, " "),
        ];
        foreach (var key in keys)
            Assert.AreEqual(key, ParseKey(Encoding.ASCII.GetString(InputEncoder.EncodeModifyOtherKeys(key))), $"{key}");
        Assert.AreEqual($"{Esc}[27;2;13~", Encoding.ASCII.GetString(InputEncoder.EncodeModifyOtherKeys(new KeyEvent(Key.Enter, KeyModifiers.Shift))));
        Assert.ThrowsExactly<NotSupportedException>(() => InputEncoder.EncodeModifyOtherKeys(new KeyEvent(Key.Up)));
        Assert.ThrowsExactly<NotSupportedException>(() => InputEncoder.EncodeModifyOtherKeys(new KeyEvent(Key.Enter, KeyModifiers.None, KeyAction.Release)));
        Assert.ThrowsExactly<ArgumentNullException>(() => InputEncoder.EncodeModifyOtherKeys(null!));
    }
}
