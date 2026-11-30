// SPDX-License-Identifier: MIT

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:parser-fragmentation")]
public sealed class ParserFragmentationTests
{
    private static IReadOnlyList<TerminalEvent> ParseWhole(byte[] bytes)
    {
        var parser = new InputParser();
        return parser.Parse(bytes);
    }

    private static IReadOnlyList<TerminalEvent> ParseSplitAt(byte[] bytes, int splitPoint)
    {
        var parser = new InputParser();
        var events = new List<TerminalEvent>();
        events.AddRange(parser.Parse(bytes.AsSpan(0, splitPoint)));
        events.AddRange(parser.Parse(bytes.AsSpan(splitPoint)));
        return events;
    }

    [TestMethod]
    public void EveryByteBoundarySplitOfAKeySequenceProducesIdenticalEvents()
    {
        // CSI-u encoded Ctrl+A: ESC [ 97 ; 5 u
        var bytes = "\x1b[97;5u"u8.ToArray();
        var whole = ParseWhole(bytes);
        Assert.HasCount(1, whole);
        var wholeKey = (KeyEvent)whole[0];

        for (var split = 1; split < bytes.Length; split++)
        {
            var fragmented = ParseSplitAt(bytes, split);
            Assert.HasCount(1, fragmented, $"split at byte {split} produced a different event count");
            var key = (KeyEvent)fragmented[0];
            Assert.AreEqual(wholeKey.Key, key.Key, $"split at byte {split}");
            Assert.AreEqual(wholeKey.Modifiers, key.Modifiers, $"split at byte {split}");
        }
    }

    [TestMethod]
    public void SplittingInsideAMultiByteCharacterStillProducesExactlyOneTextEvent()
    {
        // "e" only has one possible interior byte boundary (between its 2 UTF-8 bytes) - splitting the
        // Decoder's multi-byte sequence there must still reassemble into one TextInputEvent, not two
        // partial/garbled ones, matching the "one Kitty text event" fragmentation guarantee.
        var bytes = Encoding.UTF8.GetBytes("\u00e9");
        Assert.HasCount(2, bytes);
        var fragmented = ParseSplitAt(bytes, 1);
        Assert.HasCount(1, fragmented);
        Assert.AreEqual("\u00e9", ((TextInputEvent)fragmented[0]).Text);
    }

    [TestMethod]
    public void EveryByteBoundarySplitOfATextRunReconstructsIdenticalContent()
    {
        // A split between two already-complete characters legitimately yields two TextInputEvents (each
        // Parse call flushes its own decoded run) - the invariant fragmentation must uphold is that
        // concatenating whatever events arrive always reconstructs the exact original text, never drops,
        // duplicates or reorders a byte regardless of where the stream happened to be cut.
        var bytes = Encoding.UTF8.GetBytes("caf\u00e9");
        for (var split = 1; split < bytes.Length; split++)
        {
            var fragmented = ParseSplitAt(bytes, split);
            var text = string.Concat(fragmented.Cast<TextInputEvent>().Select(t => t.Text));
            Assert.AreEqual("caf\u00e9", text, $"split at byte {split}");
        }
    }
}

[TestClass]
[TestCategory("acceptance:parser-timeouts")]
public sealed class ParserTimeoutTests
{
    [TestMethod]
    public void LoneEscapeTimesOutDeterministicallyOnTheConfiguredClock()
    {
        var clock = new ManualTimeProvider();
        var parser = new InputParser { TimeProvider = clock, EscapeTimeout = TimeSpan.FromMilliseconds(35) };
        TerminalEvent? timedOut = null;
        parser.TimedOut += e => timedOut = e;

        Assert.IsEmpty(parser.Parse("\x1b"u8));
        Assert.IsNull(timedOut, "must not fire before the timeout elapses");
        clock.Advance(TimeSpan.FromMilliseconds(35));
        Assert.IsNotNull(timedOut);
        Assert.AreEqual(Key.Escape, ((KeyEvent)timedOut!).Key);
    }

    [TestMethod]
    public void LateIncompleteSequenceIsRejectedNotSilentlyDropped()
    {
        var clock = new ManualTimeProvider();
        var parser = new InputParser { TimeProvider = clock, SequenceTimeout = TimeSpan.FromMilliseconds(250) };
        TerminalEvent? timedOut = null;
        parser.TimedOut += e => timedOut = e;

        Assert.IsEmpty(parser.Parse("\x1b[1;"u8)); // incomplete CSI, no final byte
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.IsNotNull(timedOut);
        Assert.IsInstanceOfType<InputRejectedEvent>(timedOut);
        Assert.AreEqual(InputRejectionReason.Timeout, ((InputRejectedEvent)timedOut!).Reason);
    }

    [TestMethod]
    public void OversizedPasteIsRejectedWithATypedReasonNotAnUnboundedBuffer()
    {
        var parser = new InputParser();
        var events = new List<TerminalEvent>();
        events.AddRange(parser.Parse("\x1b[200~"u8));
        var oversized = new byte[TerminalLimits.MaxPasteBytes + 1024];
        Array.Fill(oversized, (byte)'a');
        events.AddRange(parser.Parse(oversized));
        events.AddRange(parser.Parse("\x1b[201~"u8));

        Assert.IsTrue(events.Any(e => e is InputRejectedEvent r && r.Reason == InputRejectionReason.PasteTooLong));
    }

    [TestMethod]
    public void InvalidUtf8DoesNotThrowOrHang()
    {
        var parser = new InputParser();
        // A lone continuation byte (0x80) with no leading byte is invalid UTF-8.
        var events = parser.Parse([0x80, 0x80, (byte)'x']);
        Assert.IsNotNull(events); // must return, not throw or hang
    }
}

[TestClass]
[TestCategory("acceptance:capability-interleave")]
public sealed class CapabilityInterleaveTests
{
    [TestMethod]
    public void RecognizedReplyUpdatesCapabilitiesAndSurroundingTextIsNotLost()
    {
        var parser = new InputParser();
        var negotiator = new CapabilityNegotiator();
        parser.CapabilityReplyReceived += r => negotiator.OnReply(r);

        // "hi" typed, then a Kitty keyboard flags query reply arrives mid-stream, then "bye" typed -
        // all delivered as one interleaved byte stream, as a real terminal session would receive it.
        var stream = new List<byte>();
        stream.AddRange("hi"u8.ToArray());
        stream.AddRange("\x1b[?1u"u8.ToArray()); // CSI ? <flags> u : Kitty keyboard flags reply
        stream.AddRange("bye"u8.ToArray());

        var events = parser.Parse(stream.ToArray());

        Assert.AreEqual(CapabilityState.Supported, negotiator.Capabilities.KittyKeyboard);
        var text = string.Concat(events.OfType<TextInputEvent>().Select(t => t.Text));
        Assert.AreEqual("hibye", text);
    }

    [TestMethod]
    public void CellPixelSizeComesFromTheCellSizeReplyNeverTheTextAreaReply()
    {
        var parser = new InputParser();
        var negotiator = new CapabilityNegotiator();
        parser.CapabilityReplyReceived += r => negotiator.OnReply(r);

        // CSI 4 ; h ; w t reports the whole text area in pixels (xterm's reply to CSI 14 t). Treating it
        // as a cell size makes every pixel layer window-sized per cell, so it must leave the size unknown.
        parser.Parse("\x1b[4;900;1600t"u8);
        Assert.AreEqual((0, 0), (negotiator.Capabilities.CellPixelWidth, negotiator.Capabilities.CellPixelHeight));

        // CSI 6 ; h ; w t is the cell size in pixels (the reply to CSI 16 t).
        parser.Parse("\x1b[6;20;10t"u8);
        Assert.AreEqual((10, 20), (negotiator.Capabilities.CellPixelWidth, negotiator.Capabilities.CellPixelHeight));
        Assert.IsTrue(CapabilityNegotiator.BuildQueries().Any(q => q.AsSpan().SequenceEqual("\x1b[16t"u8)), "the negotiator must ask for the cell size");
    }
}

[TestClass]
public sealed class LegacyControlKeyTests
{
    [TestMethod]
    public void LegacyC0CtrlLetterDecodesIdenticallyToItsKittyCsiUEncoding()
    {
        // Terminals without the kitty keyboard protocol send Ctrl+letter as a bare C0 byte (Ctrl+Q = 0x11);
        // handlers must see the same event either way or shortcuts silently die on those terminals.
        // Excludes h/i/j/m: their bytes are Backspace/Tab/Enter/Enter.
        foreach (var letter in "abcdefgklnopqrstuvwxyz")
        {
            var legacy = (KeyEvent)new InputParser().Parse([(byte)(letter - 'a' + 1)]).Single();
            var kitty = (KeyEvent)new InputParser().Parse(Encoding.ASCII.GetBytes($"\x1b[{(int)letter};5u")).Single();
            Assert.AreEqual(kitty.Key, legacy.Key, $"Ctrl+{letter}");
            Assert.AreEqual(kitty.Modifiers, legacy.Modifiers, $"Ctrl+{letter}");
            Assert.AreEqual(kitty.Text, legacy.Text, $"Ctrl+{letter}");
        }
    }

    [TestMethod]
    public void DelByteIsBackspaceNotATypedCharacterEvenInsideATextRun()
    {
        // 0x7f is what nearly every terminal sends for the Backspace key; it is above the C0 range, so it
        // must not be swallowed into the printable text run.
        var events = new InputParser().Parse([(byte)'a', 0x7f, (byte)'b']);

        Assert.AreEqual(3, events.Count);
        Assert.AreEqual("a", ((TextInputEvent)events[0]).Text);
        Assert.AreEqual(Key.Backspace, ((KeyEvent)events[1]).Key);
        Assert.AreEqual("b", ((TextInputEvent)events[2]).Text);
    }
}

[TestClass]
public sealed class MouseMotionTests
{
    [TestMethod]
    public void SgrNoButtonMotionIsMoveAndHeldButtonMotionIsDrag()
    {
        var parser = new InputParser();

        var move = (MouseEvent)parser.Parse("\x1b[<35;5;3M"u8).Single();
        Assert.AreEqual(MouseAction.Move, move.Action);
        Assert.AreEqual(MouseButton.None, move.Button);
        Assert.AreEqual(new Point(4, 2), move.Position);

        var drag = (MouseEvent)parser.Parse("\x1b[<32;5;3M"u8).Single();
        Assert.AreEqual(MouseAction.Drag, drag.Action);
        Assert.AreEqual(MouseButton.Left, drag.Button);
    }

    [TestMethod]
    public void MotionPreservesModifiersAndWheelAndReleaseClassification()
    {
        var parser = new InputParser();
        var move = (MouseEvent)parser.Parse("\x1b[<47;5;3M"u8).Single();
        Assert.AreEqual(MouseAction.Move, move.Action);
        Assert.AreEqual(KeyModifiers.Shift | KeyModifiers.Alt, move.Modifiers);

        var wheel = (MouseEvent)parser.Parse("\x1b[<65;5;3M"u8).Single();
        Assert.AreEqual(MouseAction.Wheel, wheel.Action);
        Assert.AreEqual(-1, wheel.WheelDelta);

        var release = (MouseEvent)parser.Parse("\x1b[<0;5;3m"u8).Single();
        Assert.AreEqual(MouseAction.Release, release.Action);
        Assert.AreEqual(MouseButton.Left, release.Button);
    }

    [TestMethod]
    public void X10MotionUsesMoveForNoButtonAndDragForHeldButton()
    {
        var parser = new InputParser();
        var move = (MouseEvent)parser.Parse([0x1b, (byte)'[', (byte)'M', 67, 37, 35]).Single();
        Assert.AreEqual(MouseAction.Move, move.Action);
        Assert.AreEqual(MouseButton.None, move.Button);
        Assert.AreEqual(new Point(4, 2), move.Position);

        var drag = (MouseEvent)parser.Parse([0x1b, (byte)'[', (byte)'M', 64, 37, 35]).Single();
        Assert.AreEqual(MouseAction.Drag, drag.Action);
        Assert.AreEqual(MouseButton.Left, drag.Button);
    }

}
