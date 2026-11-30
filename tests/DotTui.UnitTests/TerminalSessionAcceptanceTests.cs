// SPDX-License-Identifier: MIT

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal;

namespace DotTui.UnitTests;

/// <summary>Minimal in-memory transport that logs every mode Enter/Exit call (in order) so tests can
/// assert restoration ordering, and supports a mutable reported size for resize-detection tests.</summary>
internal sealed class CallLogTransport : ITerminalTransport
{
    public List<string> Calls { get; } = [];
    public List<string> Writes { get; } = [];
    public Func<TerminalSize> Size { get; set; } = () => new TerminalSize(80, 24);
    public bool IsInteractive { get; set; } = true;
    public string? FailWriteContaining { get; set; }
    public TerminalSize GetSize() => Size();
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) { Calls.Add($"Enter:{mode}"); return ValueTask.CompletedTask; }
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) { Calls.Add("Exit"); return ValueTask.CompletedTask; }
    public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        var delay = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return new ValueTask<int>(delay.ContinueWith<int>(_ => 0, TaskContinuationOptions.ExecuteSynchronously));
    }
    public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        var bytes = Encoding.ASCII.GetString(source.Span);
        Writes.Add(bytes);
        Calls.Add($"Write:{bytes}");
        if (FailWriteContaining is not null && bytes.Contains(FailWriteContaining, StringComparison.Ordinal))
            throw new IOException($"Injected write failure: {FailWriteContaining}");
        return ValueTask.CompletedTask;
    }
    public ValueTask DisposeAsync() { Calls.Add("Dispose"); return ValueTask.CompletedTask; }
}

[TestClass]
[TestCategory("acceptance:terminal-restore")]
public sealed class TerminalRestoreTests
{
    [TestMethod]
    public async Task DisposeExitsBeforeDisposingTheTransport()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        Assert.Contains("Enter:Raw", transport.Calls);

        await session.DisposeAsync();

        var exitIndex = transport.Calls.IndexOf("Exit");
        var disposeIndex = transport.Calls.IndexOf("Dispose");
        Assert.IsGreaterThanOrEqualTo(0, exitIndex);
        Assert.IsGreaterThanOrEqualTo(0, disposeIndex);
        Assert.IsLessThan(disposeIndex, exitIndex, "Exit must be observed before the transport is disposed (reverse-order teardown).");
    }

    [TestMethod]
    public async Task SuspendAsyncExitsBeforeTheCallbackAndReentersAfter()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Calls.Clear();
        var observedDuringCallback = new List<string>();

        await session.SuspendAsync(_ => { observedDuringCallback.AddRange(transport.Calls); return ValueTask.CompletedTask; });

        Assert.Contains("Exit", observedDuringCallback, "Exit must have already happened by the time the suspend callback runs.");
        Assert.IsFalse(observedDuringCallback.Contains("Enter:Raw"), "Raw mode must not be re-entered until after the callback returns.");
        Assert.Contains("Enter:Raw", transport.Calls, "Raw mode must be re-entered once the callback completes.");
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task CallbackExceptionDuringSuspendStillRestoresRawModeBeforePropagating()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Calls.Clear();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.SuspendAsync(_ => throw new InvalidOperationException("boom")).AsTask());

        Assert.Contains("Enter:Raw", transport.Calls, "Mode restoration must happen even when the suspended callback throws.");
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task CancellationDuringSuspendStillRunsRestoration()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Calls.Clear();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => session.SuspendAsync(async token => { cts.Cancel(); token.ThrowIfCancellationRequested(); await Task.CompletedTask; }, cts.Token).AsTask());

        Assert.Contains("Enter:Raw", transport.Calls, "Mode restoration must happen even when the suspended callback is canceled.");
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task ReportingModesAreSelectedIndependentlyAndDisabledBeforeExit()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions { EnableMouse = false, EnableFocusEvents = true });

        Assert.Contains("\x1b[?1004h", transport.Writes);
        Assert.IsFalse(transport.Writes.Any(write => write.Contains("\x1b[?1006h", StringComparison.Ordinal)));
        Assert.IsFalse(transport.Writes.Any(write => write.Contains("\x1b[?1003h", StringComparison.Ordinal)));
        transport.Calls.Clear();
        transport.Writes.Clear();

        await session.DisposeAsync();

        CollectionAssert.AreEqual(new[] { "\x1b[?2004l", "\x1b[?1004l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l" }, transport.Writes);
        Assert.IsLessThan(transport.Calls.IndexOf("Exit"), transport.Calls.IndexOf("Write:\x1b[?1004l"));
        Assert.IsLessThan(transport.Calls.IndexOf("Dispose"), transport.Calls.IndexOf("Write:\x1b[?1004l"));
    }

    [TestMethod]
    public async Task MouseReportingModesRestoreInReverseOrderAndPlainTransportEmitsNone()
    {
        var interactive = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(interactive, new TerminalOptions { EnableFocusEvents = false });
        Assert.Contains("\x1b[?1006h", interactive.Writes);
        Assert.Contains("\x1b[?1003h", interactive.Writes);
        Assert.IsFalse(interactive.Writes.Any(write => write.Contains("\x1b[?1004h", StringComparison.Ordinal)));
        interactive.Calls.Clear();
        interactive.Writes.Clear();
        await session.DisposeAsync();
        CollectionAssert.AreEqual(new[] { "\x1b[?2004l", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l" }, interactive.Writes);

        var plain = new CallLogTransport { IsInteractive = false };
        var plainSession = await TerminalSession.OpenAsync(plain, new TerminalOptions());
        Assert.IsFalse(plain.Writes.Any(write => write.Contains("?100", StringComparison.Ordinal)));
        plain.Calls.Clear();
        plain.Writes.Clear();
        await plainSession.DisposeAsync();
        Assert.IsEmpty(plain.Writes);
    }

    [TestMethod]
    public async Task PartialModeOpenFailureUnwindsAndReleasesOwnership()
    {
        var transport = new CallLogTransport { FailWriteContaining = "?1003h" };

        await Assert.ThrowsExactlyAsync<IOException>(() => TerminalSession.OpenAsync(transport, new TerminalOptions()).AsTask());

        CollectionAssert.AreEqual(new[] { "\x1b[?1049h\x1b[2J", "\x1b[?25l", "\x1b[?7l", "\x1b[?1006h", "\x1b[?1003h", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l" }, transport.Writes);
        Assert.IsLessThan(transport.Calls.IndexOf("Exit"), transport.Calls.IndexOf("Write:\x1b[?1006l"));
        Assert.IsLessThan(transport.Calls.IndexOf("Dispose"), transport.Calls.IndexOf("Exit"));
        var recovered = await TerminalSession.OpenAsync(new CallLogTransport(), new TerminalOptions());
        await recovered.DisposeAsync();
    }

    [TestMethod]
    public async Task SuspendDisablesBeforeCallbackAndReenablesAfterCallbackFailure()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Calls.Clear();
        transport.Writes.Clear();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            session.SuspendAsync(_ =>
            {
                CollectionAssert.AreEqual(new[] { "\x1b[?2004l", "\x1b[?1004l", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l" }, transport.Writes);
                return ValueTask.FromException(new InvalidOperationException("callback"));
            }).AsTask());

        CollectionAssert.AreEqual(
            new[]
            {
                "\x1b[?2004l", "\x1b[?1004l", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l",
                "\x1b[?1049h\x1b[2J", "\x1b[?25l", "\x1b[?7l", "\x1b[?1006h", "\x1b[?1003h", "\x1b[?1004h", "\x1b[?2004h",
            },
            transport.Writes);
        Assert.IsTrue(transport.Calls.IndexOf("Enter:Raw") > transport.Calls.IndexOf("Exit"));
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task DisposalAttemptsEveryReportingDisableAndTransportCleanupAfterFailure()
    {
        var transport = new CallLogTransport();
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        transport.Writes.Clear();
        transport.Calls.Clear();
        transport.FailWriteContaining = "?1004l";

        await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask());

        CollectionAssert.AreEqual(new[] { "\x1b[?2004l", "\x1b[?1004l", "\x1b[?1003l", "\x1b[?1006l", "\x1b[?7h", "\x1b[?25h", "\x1b[?1049l" }, transport.Writes);
        Assert.Contains("Exit", transport.Calls);
        Assert.Contains("Dispose", transport.Calls);
        var recovered = await TerminalSession.OpenAsync(new CallLogTransport(), new TerminalOptions());
        await recovered.DisposeAsync();
    }
}

[TestClass]
[TestCategory("acceptance:resize-modes")]
public sealed class ResizeModesTests
{
    [TestMethod]
    public async Task LiveSizeChangeIsDetectedAndSurfacedAsAResizeEvent()
    {
        var transport = new CallLogTransport { Size = () => new TerminalSize(80, 24) };
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());
        Assert.AreEqual(80, session.Size.Width);
        Assert.AreEqual(24, session.Size.Height);

        transport.Size = () => new TerminalSize(17, 5);
        var evt = await session.ReadEventAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsInstanceOfType<ResizeEvent>(evt);
        var resize = (ResizeEvent)evt;
        Assert.AreEqual(17, resize.Size.Width);
        Assert.AreEqual(5, resize.Size.Height);
        Assert.AreEqual(17, session.Size.Width);
        Assert.AreEqual(5, session.Size.Height);
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task ZeroBySizeDoesNotDeadlockAndRecoveryForcesAFullRedraw()
    {
        var transport = new CallLogTransport { Size = () => new TerminalSize(80, 24) };
        var session = await TerminalSession.OpenAsync(transport, new TerminalOptions());

        transport.Size = () => new TerminalSize(0, 0);
        var toZero = await session.ReadEventAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, ((ResizeEvent)toZero).Size.Width);
        Assert.AreEqual(0, session.Size.Width);

        transport.Size = () => new TerminalSize(120, 40);
        var recovered = await session.ReadEventAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(120, ((ResizeEvent)recovered).Size.Width);

        var drawn = false;
        session.Draw(_ => drawn = true);
        Assert.IsTrue(drawn, "the session must still accept a Draw call after recovering from a zero-size resize.");
        await session.DisposeAsync();
    }
}
