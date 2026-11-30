// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Testing;
using DotTui.Input;
using DotTui.Widgets;

namespace DotTui.UnitTests;

/// <summary>Application.PreviewInput lets code outside the control tree see, swallow or rewrite typed input events before DevTools, focus dispatch, overlays and the Keymap do.</summary>
[TestClass]
[TestCategory("acceptance:input-preview")]
public sealed class InputPreviewTests
{
    private const string Esc = "\x1b";

    private sealed class Probe : Control
    {
        public Probe() => Focusable = true;
        public List<string> Log { get; } = [];
        protected internal override bool OnPreviewKey(KeyEvent e) { Log.Add($"preview:{e.Key}:{e.Text}"); return false; }
        protected internal override bool OnKey(KeyEvent e) { Log.Add($"key:{e.Key}:{e.Text}"); return true; }
        protected internal override bool OnPaste(string text) { Log.Add($"paste:{text}"); return true; }
        protected internal override bool OnMouse(MouseEvent e) { Log.Add($"mouse:{e.Action}:{e.Position.X},{e.Position.Y}"); return true; }
        protected override DesiredSize MeasureCore(MeasureConstraint constraint) => new(10, 1);
    }

    private static async Task<(TestApplication App, Probe Probe)> StartAsync(ApplicationOptions? options = null)
    {
        var probe = new Probe();
        var app = new TestApplication(new Column([probe]), new Size(20, 4), options: options);
        app.Application.SetFocus(probe);
        await app.PumpUntilIdleAsync();
        return (app, probe);
    }

    private static Command Cmd(List<string> fired, string id) => new(id, _ => { fired.Add(id); return ValueTask.CompletedTask; });

    // ---- The result type ----------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheDefaultResultPassesTheEvent()
    {
        Assert.AreEqual(InputPreviewAction.Pass, default(InputPreviewResult).Action);
        Assert.AreEqual(default, InputPreviewResult.Pass);
        Assert.AreEqual(InputPreviewAction.Consume, InputPreviewResult.Consume.Action);
    }

    [TestMethod]
    public void ReplaceCarriesTheEventsInOrderAndRejectsNull()
    {
        var a = new KeyEvent(Key.Character, Text: "a");
        var b = new KeyEvent(Key.Enter);

        var result = InputPreviewResult.Replace(a, b);

        Assert.AreEqual(InputPreviewAction.Replace, result.Action);
        CollectionAssert.AreEqual(new TerminalEvent[] { a, b }, result.Replacement!.ToArray());
        Assert.ThrowsExactly<ArgumentNullException>(() => InputPreviewResult.Replace(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => InputPreviewResult.Replace(a, null!));
    }

    // ---- Pass, consume, replace ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task APassingHandlerLeavesDispatchUntouched()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        var seen = new List<TerminalEvent>();
        app.Application.PreviewInput += e => { seen.Add(e); return InputPreviewResult.Pass; };

        app.Press("enter");
        await app.PumpUntilIdleAsync();

        Assert.HasCount(1, seen);
        Assert.AreEqual(new KeyEvent(Key.Enter), seen[0]);
        CollectionAssert.AreEqual(new[] { "preview:Enter:", "key:Enter:" }, probe.Log);
    }

    [TestMethod]
    public async Task ConsumingAKeyKeepsItFromEveryControlAndFromTheKeymap()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        var fired = new List<string>();
        app.Application.Keymap.Bind(Cmd(fired, "save"), KeyChord.Parse("ctrl+s"));
        app.Application.PreviewInput += e => e is KeyEvent { Key: Key.Character, Text: "s" } ? InputPreviewResult.Consume : InputPreviewResult.Pass;

        app.Press("ctrl+s");
        app.Press("enter");
        await app.PumpUntilIdleAsync();

        Assert.IsEmpty(fired, "the Keymap never sees a consumed key");
        CollectionAssert.AreEqual(new[] { "preview:Enter:", "key:Enter:" }, probe.Log, "the control saw only the key that was passed");
    }

    [TestMethod]
    public async Task ConsumingRunsBeforeDevTools()
    {
        var (app, _) = await StartAsync(new ApplicationOptions { DevTools = true });
        await using var _ = app;
        app.Application.PreviewInput += e => e is KeyEvent { Key: Key.F12 } ? InputPreviewResult.Consume : InputPreviewResult.Pass;

        app.Press("f12");
        await app.PumpUntilIdleAsync();

        Assert.IsFalse(app.Application.IsDevToolsVisible, "DevTools never saw the consumed F12");
    }

    [TestMethod]
    public async Task ReplacingARewritesTheEventTheControlSees()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += e => e is KeyEvent { Key: Key.Enter, Modifiers: KeyModifiers.Shift } ? InputPreviewResult.Replace(new KeyEvent(Key.Character, Text: "\n")) : InputPreviewResult.Pass;

        app.Press("shift+enter");
        await app.PumpUntilIdleAsync();

        CollectionAssert.AreEqual(new[] { "preview:Character:\n", "key:Character:\n" }, probe.Log);
    }

    [TestMethod]
    public async Task AReplacementMayBeSeveralEventsAndIsDispatchedInOrder()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += e => e is KeyEvent { Key: Key.F5 }
            ? InputPreviewResult.Replace(new KeyEvent(Key.Character, Text: "a"), new PasteEvent("pasted"), new KeyEvent(Key.Escape))
            : InputPreviewResult.Pass;

        app.Press("f5");
        await app.PumpUntilIdleAsync();

        CollectionAssert.AreEqual(new[] { "preview:Character:a", "key:Character:a", "paste:pasted", "preview:Escape:", "key:Escape:" }, probe.Log);
    }

    [TestMethod]
    public async Task ReplacementEventsAreNotPreviewedAgain()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        var seen = new List<TerminalEvent>();
        // Rewrites every "a" into another "a": would recurse forever if replacements re-entered the chain.
        app.Application.PreviewInput += e =>
        {
            seen.Add(e);
            return e is TextInputEvent { Text: "a" } ? InputPreviewResult.Replace(new TextInputEvent("a")) : InputPreviewResult.Pass;
        };

        app.Press("a");
        await app.PumpUntilIdleAsync();

        Assert.HasCount(1, seen, "only the original event is previewed");
        CollectionAssert.AreEqual(new[] { "preview:Character:a", "key:Character:a" }, probe.Log, "and the replacement is delivered once");
    }

    [TestMethod]
    public async Task AnEmptyReplacementDropsTheEvent()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += _ => InputPreviewResult.Replace();

        app.Press("enter");
        await app.PumpUntilIdleAsync();

        Assert.IsEmpty(probe.Log);
    }

    // ---- Order --------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task HandlersRunInSubscriptionOrderAndTheFirstDecisionWins()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        var calls = new List<string>();
        app.Application.PreviewInput += e => { calls.Add("first"); return InputPreviewResult.Pass; };
        app.Application.PreviewInput += e => { calls.Add("second"); return e is KeyEvent { Key: Key.Tab } ? InputPreviewResult.Consume : InputPreviewResult.Pass; };
        app.Application.PreviewInput += e => { calls.Add("third"); return InputPreviewResult.Pass; };

        app.Press("tab");
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls, "a consume ends the chain");

        calls.Clear();
        app.Press("enter");
        await app.PumpUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "first", "second", "third" }, calls, "all pass: every handler ran, in order");
        CollectionAssert.AreEqual(new[] { "preview:Enter:", "key:Enter:" }, probe.Log);
    }

    [TestMethod]
    public async Task AReplaceFromAnEarlierHandlerHidesTheEventFromLaterOnes()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        var later = new List<TerminalEvent>();
        app.Application.PreviewInput += e => e is TextInputEvent { Text: "a" } ? InputPreviewResult.Replace(new TextInputEvent("b")) : InputPreviewResult.Pass;
        app.Application.PreviewInput += e => { later.Add(e); return InputPreviewResult.Pass; };

        app.Press("a");
        await app.PumpUntilIdleAsync();

        Assert.IsEmpty(later);
        CollectionAssert.AreEqual(new[] { "preview:Character:b", "key:Character:b" }, probe.Log);
    }

    [TestMethod]
    public async Task AnUnsubscribedHandlerStopsRunning()
    {
        var (app, _) = await StartAsync();
        await using var _ = app;
        var count = 0;
        InputPreviewHandler handler = e => { count++; return InputPreviewResult.Pass; };
        app.Application.PreviewInput += handler;
        app.Press("a");
        await app.PumpUntilIdleAsync();
        Assert.AreEqual(1, count);

        app.Application.PreviewInput -= handler;
        app.Press("b");
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public async Task HandlersRunOnTheDispatcher()
    {
        var (app, _) = await StartAsync();
        await using var _ = app;
        bool? onDispatcher = null;
        app.Application.PreviewInput += e => { onDispatcher = app.Application.Dispatcher.CheckAccess(); return InputPreviewResult.Pass; };

        app.Press("a");
        await app.PumpUntilIdleAsync();

        Assert.AreEqual(true, onDispatcher);
    }

    // ---- Events of every kind -----------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task KeyTextPasteMouseAndFocusEventsAreAllPreviewed()
    {
        var (app, _) = await StartAsync();
        await using var _ = app;
        var seen = new List<TerminalEvent>();
        app.Application.PreviewInput += e => { seen.Add(e); return InputPreviewResult.Pass; };

        app.Press("ctrl+s");
        app.TypeText("é");
        app.Paste("clip");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(2, 0)));
        app.Focus(false);
        await app.PumpUntilIdleAsync();

        var kinds = seen.Select(e => e.Kind).ToArray();
        CollectionAssert.Contains(kinds, TerminalEventKind.Key);
        CollectionAssert.Contains(kinds, TerminalEventKind.Text);
        CollectionAssert.Contains(kinds, TerminalEventKind.Paste);
        CollectionAssert.Contains(kinds, TerminalEventKind.Mouse);
        CollectionAssert.Contains(kinds, TerminalEventKind.Focus);
        Assert.AreEqual("clip", seen.OfType<PasteEvent>().Single().Text);
        Assert.AreEqual(new FocusEvent(false), seen.OfType<FocusEvent>().Single());
    }

    [TestMethod]
    public async Task ConsumedTextPasteMouseAndFocusEventsNeverReachTheApplication()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += _ => InputPreviewResult.Consume;

        app.TypeText("x");
        app.Paste("clip");
        app.Mouse(new MouseEvent(MouseAction.Press, MouseButton.Left, new Point(2, 0)));
        app.Focus(false);
        await app.PumpUntilIdleAsync();

        Assert.IsEmpty(probe.Log);
        Assert.IsTrue(app.Application.IsTerminalFocused, "the focus-out report was consumed");
    }

    [TestMethod]
    public async Task ATypedCharacterCanBeReplacedByAnEventOfAnotherKind()
    {
        var (app, probe) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += e => e is TextInputEvent { Text: "x" } ? InputPreviewResult.Replace(new PasteEvent("expanded")) : InputPreviewResult.Pass;

        app.TypeText("x");
        await app.PumpUntilIdleAsync();

        CollectionAssert.AreEqual(new[] { "paste:expanded" }, probe.Log);
    }

    [TestMethod]
    public async Task ResizeCapabilityAndInvalidEventsAreNotPreviewed()
    {
        var (app, _) = await StartAsync();
        await using var _ = app;
        var seen = new List<TerminalEvent>();
        app.Application.PreviewInput += e => { seen.Add(e); return InputPreviewResult.Consume; };

        app.Resize(new Size(30, 5));
        app.TypeText(Encoding.UTF8.GetString([0x1b]) + "[?62;4c"); // a late DA1 reply: surfaces as CapabilitiesChangedEvent
        await app.PumpUntilIdleAsync();

        Assert.IsEmpty(seen, string.Join(", ", seen));
        Assert.AreEqual(new Size(30, 5), app.CaptureFrame().Size, "the resize was still applied despite a consume-everything handler");
    }

    [TestMethod]
    public async Task AHandlerExceptionIsNotSwallowed()
    {
        var (app, _) = await StartAsync();
        await using var _ = app;
        app.Application.PreviewInput += _ => throw new InvalidOperationException("handler failed");

        app.Press("a");

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => app.PumpUntilIdleAsync().AsTask());
        Assert.AreEqual("handler failed", failure.Message);
    }
}
