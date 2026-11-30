// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal;
using DotTui.Testing;

namespace DotTui.UnitTests;

[TestClass]
public sealed class ManualTimeProviderTests
{
    [TestMethod]
    public void TimersCreatedOnAnotherThreadWhileTheClockAdvancesAllFireExactlyOnce()
    {
        // Regression: the application loop creates and re-arms timers on its own thread while the test thread
        // advances the clock. The timer queue was unsynchronised, so a concurrent enqueue and dequeue corrupted
        // it and Advance threw NullReferenceException or lost timers.
        var clock = new ManualTimeProvider();
        const int count = 50_000;
        var fired = 0;
        var creator = Task.Run(() =>
        {
            for (var i = 0; i < count; i++) clock.CreateTimer(_ => Interlocked.Increment(ref fired), null, TimeSpan.FromTicks(1), Timeout.InfiniteTimeSpan);
        });
        while (!creator.IsCompleted) clock.Advance(TimeSpan.FromTicks(1));
        creator.GetAwaiter().GetResult();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(count, fired);
    }

    [TestMethod]
    public void GetElapsedTimeMatchesTheAdvancedDurationExactly()
    {
        // Regression: TimestampFrequency must be overridden to match GetTimestamp()'s raw TimeSpan.Ticks
        // unit convention - left at the TimeProvider base default (Stopwatch.Frequency), every consumer of
        // GetElapsedTime (Application's frame-due check, Animation.Tick) silently computed elapsed
        // durations off by a large, platform-dependent factor instead of throwing or clearly failing.
        var clock = new ManualTimeProvider();
        var start = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.AreEqual(TimeSpan.FromMilliseconds(250), clock.GetElapsedTime(start));
    }

    [TestMethod]
    public void PeekNextDueReportsRemainingTimeUntilTheEarliestScheduledTimer()
    {
        var clock = new ManualTimeProvider();
        Assert.IsNull(clock.PeekNextDue());

        using var timer = clock.CreateTimer(_ => { }, null, TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), clock.PeekNextDue());

        clock.Advance(TimeSpan.FromMilliseconds(40));
        Assert.AreEqual(TimeSpan.FromMilliseconds(60), clock.PeekNextDue());

        clock.Advance(TimeSpan.FromMilliseconds(60));
        Assert.IsNull(clock.PeekNextDue());
    }
}

[TestClass]
public sealed class InputEncoderTests
{
    private static TerminalEvent[] RoundTrip(byte[] bytes) => new InputParser().Parse(bytes) is { Count: > 0 } events ? [.. events] : [];

    [TestMethod]
    public void PlainCharacterEncodesAsLiteralUtf8Text()
    {
        var events = RoundTrip(InputEncoder.Encode(new KeyEvent(Key.Character, Text: "é")));
        Assert.HasCount(1, events);
        var text = events[0] as TextInputEvent;
        Assert.IsNotNull(text);
        Assert.AreEqual("é", text!.Text);
    }

    [TestMethod]
    public void ArrowAndEditingKeysRoundTripThroughTheRealParser()
    {
        foreach (var key in new[] { Key.Up, Key.Down, Key.Left, Key.Right, Key.Home, Key.End, Key.Insert, Key.Delete, Key.PageUp, Key.PageDown, Key.F1, Key.F5, Key.F12 })
        {
            var events = RoundTrip(InputEncoder.Encode(new KeyEvent(key)));
            Assert.HasCount(1, events);
            var decoded = events[0] as KeyEvent;
            Assert.IsNotNull(decoded, $"{key} did not decode to a KeyEvent");
            Assert.AreEqual(key, decoded!.Key);
        }
    }

    [TestMethod]
    public void ModifiedKeyPreservesModifiersThroughCsiU()
    {
        var events = RoundTrip(InputEncoder.Encode(new KeyEvent(Key.Character, KeyModifiers.Control, Text: "a")));
        Assert.HasCount(1, events);
        var decoded = events[0] as KeyEvent;
        Assert.IsNotNull(decoded);
        Assert.AreEqual(KeyModifiers.Control, decoded!.Modifiers);
    }

    [TestMethod]
    public void EscapeEncodesViaCsiUWithNoTimeoutNeeded()
    {
        var events = RoundTrip(InputEncoder.Encode(new KeyEvent(Key.Escape)));
        Assert.HasCount(1, events);
        var decoded = events[0] as KeyEvent;
        Assert.IsNotNull(decoded);
        Assert.AreEqual(Key.Escape, decoded!.Key);
    }

    [TestMethod]
    public void MouseEncodesAsSgrAndRoundTripsPositionButtonAndAction()
    {
        var events = RoundTrip(InputEncoder.Encode(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(3, 5))));
        Assert.HasCount(1, events);
        var decoded = events[0] as MouseEvent;
        Assert.IsNotNull(decoded);
        Assert.AreEqual(MouseAction.Press, decoded!.Action);
        Assert.AreEqual(MouseButton.Left, decoded.Button);
        Assert.AreEqual(new Point(3, 5), decoded.Position);
    }

    [TestMethod]
    public void NoButtonMotionEncodesWithAllMotionAndRoundTripsThroughTheParser()
    {
        var expected = new MouseEvent(MouseAction.Move, MouseButton.None, new Point(4, 2), KeyModifiers.Control);
        var bytes = InputEncoder.Encode(expected);

        CollectionAssert.AreEqual("\x1b[<51;5;3M"u8.ToArray(), bytes);
        var decoded = (MouseEvent)RoundTrip(bytes).Single();
        Assert.AreEqual(expected.Action, decoded.Action);
        Assert.AreEqual(expected.Button, decoded.Button);
        Assert.AreEqual(expected.Position, decoded.Position);
        Assert.AreEqual(expected.Modifiers, decoded.Modifiers);
    }
}
