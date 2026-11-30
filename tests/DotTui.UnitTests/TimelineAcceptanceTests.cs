// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Testing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:timeline-clock")]
public sealed class TimelineAcceptanceTests
{
    [TestMethod]
    public void PauseStopsProgressAndResumeContinuesFromTheSamePosition()
    {
        var clock = new ManualTimeProvider();
        double value = -1;
        var tween = new Tween<double>(0, 100, TimeSpan.FromMilliseconds(100), v => value = v, timeProvider: clock);
        tween.Start();

        clock.Advance(TimeSpan.FromMilliseconds(50));
        tween.Tick();
        Assert.AreEqual(50, value, 0.01);

        tween.Pause();
        clock.Advance(TimeSpan.FromMilliseconds(1000)); // must not advance progress while paused
        tween.Tick();
        Assert.AreEqual(50, value, 0.01);

        tween.Resume();
        clock.Advance(TimeSpan.FromMilliseconds(50));
        tween.Tick();
        Assert.AreEqual(100, value, 0.01);
        Assert.AreEqual(AnimationState.Completed, tween.State);
    }

    [TestMethod]
    public void SeekScrubsToAnArbitraryPositionWithoutFiringCompletedAndWithoutAffectingPlaybackTiming()
    {
        var clock = new ManualTimeProvider();
        double value = -1;
        var completions = 0;
        var tween = new Tween<double>(0, 100, TimeSpan.FromMilliseconds(100), v => value = v, timeProvider: clock);
        tween.Completed += () => completions++;
        tween.Start();

        tween.Seek(TimeSpan.FromMilliseconds(80));
        Assert.AreEqual(80, value, 0.01);
        Assert.AreEqual(0, completions, "Seek must never fire Completed - only natural Tick-driven playback does.");

        // Playback timing is unaffected by the seek: ticking after only 10ms of real elapsed clock time
        // reflects that elapsed time, not the scrubbed position.
        clock.Advance(TimeSpan.FromMilliseconds(10));
        tween.Tick();
        Assert.AreEqual(10, value, 0.01);
    }

    [TestMethod]
    public void ZeroDurationAppliesTheEndValueExactlyOnceOnStart()
    {
        var clock = new ManualTimeProvider();
        var applyCount = 0;
        double value = -1;
        var tween = new Tween<double>(0, 42, TimeSpan.Zero, v => { value = v; applyCount++; }, timeProvider: clock);

        tween.Start();

        Assert.AreEqual(42, value, 0.01);
        Assert.AreEqual(AnimationState.Completed, tween.State);
        Assert.AreEqual(1, applyCount, "a zero-duration animation (the reduced-motion case: jump straight to the final value) must apply exactly once, never animate.");
    }

    [TestMethod]
    public void SequenceTimelineRunsChildrenBackToBackAndCompletionCountIsExact()
    {
        var clock = new ManualTimeProvider();
        var completions = 0;
        var values = new List<double>();
        var first = new Tween<double>(0, 1, TimeSpan.FromMilliseconds(50), v => values.Add(v), timeProvider: clock);
        var second = new Tween<double>(0, 1, TimeSpan.FromMilliseconds(50), v => values.Add(v), timeProvider: clock);
        var timeline = new Timeline(clock);
        timeline.Add(first, TimelinePlacement.Sequence);
        timeline.Add(second, TimelinePlacement.Sequence);
        timeline.Completed += () => completions++;
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), timeline.Duration);

        timeline.Start();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        timeline.Tick();

        Assert.AreEqual(1, completions);
        Assert.AreEqual(AnimationState.Completed, timeline.State);
    }

    [TestMethod]
    public async Task IdleApplicationWithNoAnimationEmitsNoRedrawAcrossRepeatedFrameTicks()
    {
        await using var app = new TestApplication(new Label("static"), new Size(10, 2));
        await app.PumpUntilIdleAsync();
        var before = app.CaptureFrame();

        // Advance many frame intervals with nothing invalidated: DrawIfNeeded must be a no-op each time,
        // so the captured content never changes and no exception/spin occurs.
        for (var i = 0; i < 10; i++)
        {
            app.Advance(TimeSpan.FromMilliseconds(20));
            await app.PumpUntilIdleAsync();
        }

        var after = app.CaptureFrame();
        for (var i = 0; i < 10; i++) Assert.AreEqual(before[i, 0].Glyph, after[i, 0].Glyph);
    }
    [TestMethod]
    public void ReducedMotionJumpsATweenToItsFinalValueAndCompletesOnStart()
    {
        var clock = new ManualTimeProvider();
        var applied = new List<double>();
        var completions = 0;
        var tween = new Tween<double>(0, 100, TimeSpan.FromSeconds(10), applied.Add, timeProvider: clock) { ReducedMotion = true };
        tween.Completed += () => completions++;

        tween.Start();

        CollectionAssert.AreEqual(new[] { 100d }, applied);
        Assert.AreEqual(1, completions);
        Assert.AreEqual(AnimationState.Completed, tween.State);
        clock.Advance(TimeSpan.FromSeconds(5));
        tween.Tick();
        CollectionAssert.AreEqual(new[] { 100d }, applied, "a completed reduced-motion animation never animates afterwards");
    }

    [TestMethod]
    public void ReducedMotionHonoursTheFinalLegOfAnAutoReversingRepeat()
    {
        var clock = new ManualTimeProvider();
        double value = -1;
        var tween = new Tween<double>(0, 100, TimeSpan.FromSeconds(1), v => value = v, timeProvider: clock) { RepeatCount = 2, AutoReverse = true, ReducedMotion = true };

        tween.Start();

        Assert.AreEqual(0, value, 0.01);
        Assert.AreEqual(AnimationState.Completed, tween.State);
    }

    [TestMethod]
    public void EnablingReducedMotionOnARunningAnimationJumpsToTheFinalValueOnTheNextTick()
    {
        var clock = new ManualTimeProvider();
        double value = -1;
        var tween = new Tween<double>(0, 100, TimeSpan.FromSeconds(10), v => value = v, timeProvider: clock);
        tween.Start();
        clock.Advance(TimeSpan.FromSeconds(1));
        tween.Tick();
        Assert.AreEqual(10, value, 0.01);

        tween.ReducedMotion = true;
        tween.Tick();

        Assert.AreEqual(100, value, 0.01);
        Assert.AreEqual(AnimationState.Completed, tween.State);
    }

    [TestMethod]
    public void ReducedMotionTimelineSeeksEveryChildToItsFinalValueAndCompletesOnce()
    {
        var clock = new ManualTimeProvider();
        double a = -1, b = -1;
        var completions = 0;
        var timeline = new Timeline(clock) { ReducedMotion = true };
        timeline.Add(new Tween<double>(0, 10, TimeSpan.FromSeconds(1), v => a = v, timeProvider: clock), TimelinePlacement.Sequence);
        timeline.Add(new Tween<double>(0, 20, TimeSpan.FromSeconds(1), v => b = v, timeProvider: clock), TimelinePlacement.Sequence);
        timeline.Completed += () => completions++;

        timeline.Start();
        clock.Advance(TimeSpan.FromMilliseconds(500));
        timeline.Tick();

        Assert.AreEqual(10, a, 0.01);
        Assert.AreEqual(20, b, 0.01);
        Assert.AreEqual(1, completions);
        Assert.AreEqual(AnimationState.Completed, timeline.State);
    }

    [TestMethod]
    public async Task ApplicationReducedMotionAppliesToEveryRegisteredAnimation()
    {
        var clock = new ManualTimeProvider();
        await using var app = new Application(new ApplicationOptions { ReducedMotion = true, TimeProvider = clock });
        double value = -1;
        var tween = new Tween<double>(0, 100, TimeSpan.FromSeconds(10), v => value = v, timeProvider: clock);

        app.RegisterAnimation(tween);
        tween.Start();

        Assert.AreEqual(100, value, 0.01);
        Assert.AreEqual(AnimationState.Completed, tween.State);
    }


}
