// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:inline-viewport")]
public sealed class WriteAboveTests
{
    private const string Esc = "\x1b";

    private static TerminalOptions Inline(int height) => new() { ViewportMode = ViewportMode.Inline, InlineHeight = height, EnableMouse = false, EnableFocusEvents = false, EnableBracketedPaste = false, ColorMode = ColorMode.TrueColor };
    private static string Take(TestTerminal terminal) => Encoding.UTF8.GetString(terminal.TakeOutput().Span);

    [TestMethod]
    public async Task TwoLinesAreInsertedAboveTheRegionAndTheRegionIsReserved()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(2));
        Take(terminal);

        session.WriteAbove(new StyledText("one\ntwo"));

        Assert.AreEqual($"\r{Esc}[J{Esc}[?7h{Esc}[0mone\r\ntwo{Esc}[0m\r\n{Esc}[?7l\r\n{Esc}[1A", Take(terminal));
    }

    [TestMethod]
    public async Task TheRegionStartsFromItsParkedRowAndTheNextFrameIsAFullRedraw()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(2));
        void Paint(Frame f) { f.Buffer.PutText(new Point(0, 0), "ab"); f.SetCursor(new Point(1, 1)); }
        session.Draw(Paint);
        session.Draw(Paint);
        Take(terminal);

        session.WriteAbove(new StyledText("log"));
        Assert.StartsWith($"\r{Esc}[1A{Esc}[J", Take(terminal), "parked on row 1, the write first returns to the region top");

        session.Draw(Paint);
        var redraw = Take(terminal);
        Assert.Contains("ab", redraw);
        Assert.Contains("\r" + Esc + "[1B", redraw, "the second region row is repainted too");
    }

    [TestMethod]
    public async Task StyledRunsAreQuantizedAndControlCharactersAreDropped()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(1) with { ColorMode = ColorMode.Ansi16 });
        Take(terminal);

        session.WriteAbove(new StyledText([new TextRun("a\x1b[31mb\x07", Style.Default with { Foreground = Color.Rgb(255, 0, 0) })]));

        var written = Take(terminal);
        Assert.Contains($"{Esc}[31ma[31mb{Esc}[0m", written, "the run is Ansi16 red and the ESC/BEL bytes were removed");
    }

    [TestMethod]
    public async Task SynchronizedOutputWrapsTheWriteWhenSupported()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        await using var session = await TerminalSession.OpenAsync(terminal, Inline(1));
        terminal.FeedUtf8(Encoding.ASCII.GetBytes($"{Esc}[?2026;2$y"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.ReadEventAsync(cts.Token);
        Take(terminal);

        session.WriteAbove(new StyledText("x"));
        var written = Take(terminal);
        Assert.StartsWith($"{Esc}[?2026h", written);
        Assert.EndsWith($"{Esc}[?2026l", written);
    }

    [TestMethod]
    public async Task FullscreenReentrantAndClosedSessionsThrow()
    {
        var terminal = new TestTerminal(new Size(20, 10), new TerminalCapabilities());
        var session = await TerminalSession.OpenAsync(terminal, new TerminalOptions());
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => session.WriteAbove(new StyledText("x")));
        Assert.AreEqual("WriteAbove requires ViewportMode.Inline", ex.Message);
        await session.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => session.WriteAbove(new StyledText("x")));

        var inline = await TerminalSession.OpenAsync(new TestTerminal(new Size(20, 10), new TerminalCapabilities()), Inline(2));
        try { inline.Draw(_ => Assert.ThrowsExactly<InvalidOperationException>(() => inline.WriteAbove(new StyledText("x")))); }
        finally { await inline.DisposeAsync(); }
    }

    [TestMethod]
    public async Task PlainOutputWritesTextAndANewlineWithoutEscapes()
    {
        var transport = new CallLogTransport { IsInteractive = false };
        await using var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Writes.Clear();

        session.WriteAbove(new StyledText("hello"));

        CollectionAssert.AreEqual(new[] { "hello\n" }, transport.Writes);
    }
}
