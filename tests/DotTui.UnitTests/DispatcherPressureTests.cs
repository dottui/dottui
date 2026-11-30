// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:dispatcher-pressure")]
public sealed class DispatcherPressureTests
{
    [TestMethod]
    public async Task OwnerOnlyInvokeThrowsOffOwnerNeverSilentlyDrops()
    {
        await using var dispatcher = new Dispatcher();
        Assert.ThrowsExactly<InvalidOperationException>(() => dispatcher.Invoke(() => { }));
    }

    [TestMethod]
    public async Task InvokeOnTheOwnerRunsInline()
    {
        await using var dispatcher = new Dispatcher();
        var ranInline = false;
        await dispatcher.PostAsync(() =>
        {
            var ran = false;
            dispatcher.Invoke(() => ran = true);
            ranInline = ran;
        });
        Assert.IsTrue(ranInline);
    }

    [TestMethod]
    public async Task PostFromAnotherThreadRunsOnTheOwner()
    {
        await using var dispatcher = new Dispatcher();
        var ran = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsFalse(dispatcher.CheckAccess());
        dispatcher.Post(() => ran.TrySetResult(dispatcher.CheckAccess()));
        Assert.IsTrue(await ran.Task.WaitAsync(TimeSpan.FromSeconds(10)), "the posted callback did not run on the dispatcher thread");
    }

    [TestMethod]
    public async Task PostOnTheOwnerIsQueuedBehindTheCallerNotRunInline()
    {
        await using var dispatcher = new Dispatcher();
        var order = new List<string>();
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await dispatcher.PostAsync(() =>
        {
            dispatcher.Post(() => { order.Add("posted"); ran.TrySetResult(); });
            order.Add("caller");
        });
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CollectionAssert.AreEqual(new[] { "caller", "posted" }, order);
    }

    [TestMethod]
    public async Task PostsFromOneThreadRunInTheOrderPosted()
    {
        await using var dispatcher = new Dispatcher();
        const int count = 5000;
        var seen = new List<int>(count);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var i = 0; i < count; i++)
        {
            var n = i;
            dispatcher.Post(() => { seen.Add(n); if (seen.Count == count) done.TrySetResult(); });
        }
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CollectionAssert.AreEqual(Enumerable.Range(0, count).ToArray(), seen);
    }

    [TestMethod]
    public async Task PostAfterDisposalThrowsObjectDisposed()
    {
        var dispatcher = new Dispatcher();
        await dispatcher.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => dispatcher.Post(() => { }));
    }

    [TestMethod]
    public async Task AnExceptionFromAPostedCallbackIsRaisedAsUnhandledAndThePumpCarriesOn()
    {
        await using var dispatcher = new Dispatcher();
        var raised = new TaskCompletionSource<(Exception Error, bool OnOwner)>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.UnhandledException += e => raised.TrySetResult((e, dispatcher.CheckAccess()));
        dispatcher.Post(() => throw new InvalidOperationException("posted callback failed"));
        var (error, onOwner) = await raised.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsInstanceOfType<InvalidOperationException>(error);
        Assert.AreEqual("posted callback failed", error.Message);
        Assert.IsTrue(onOwner, "UnhandledException must be raised on the dispatcher thread");
        var stillPumping = false;
        await dispatcher.PostAsync(() => stillPumping = true);
        Assert.IsTrue(stillPumping);
    }

    [TestMethod]
    public async Task AnExceptionFromACallbackPostedToAnApplicationIsReportedAndRequestsExit()
    {
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = new Application(new ApplicationOptions { ReportException = e => reported.TrySetResult(e) });
        app.Dispatcher.Post(() => throw new InvalidOperationException("posted callback failed"));
        var error = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual("posted callback failed", error.Message);
    }

    [TestMethod]
    public async Task InvokeAsyncWithAResultReturnsItFromOffTheOwnerAndInlineOnIt()
    {
        await using var dispatcher = new Dispatcher();
        var offOwner = await dispatcher.InvokeAsync(() => ValueTask.FromResult(dispatcher.CheckAccess() ? 42 : -1));
        Assert.AreEqual(42, offOwner);
        var asyncLambda = await dispatcher.InvokeAsync(async () => { await Task.Yield(); return dispatcher.CheckAccess() ? "owner" : "elsewhere"; });
        Assert.AreEqual("owner", asyncLambda);
        var inline = 0;
        await dispatcher.PostAsync(() =>
        {
            var pending = dispatcher.InvokeAsync(() => ValueTask.FromResult(7));
            inline = pending.IsCompletedSuccessfully ? pending.Result : -1;
        });
        Assert.AreEqual(7, inline, "on the owner a synchronous callback must complete inline");
    }

    [TestMethod]
    public async Task InvokeAsyncWithAResultPropagatesTheCallbacksException()
    {
        await using var dispatcher = new Dispatcher();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await dispatcher.InvokeAsync<int>(() => throw new InvalidOperationException("no value")));
    }

    [TestMethod]
    public async Task PostAsyncFromOffOwnerThreadsExecutesOnTheDispatcherThread()
    {
        await using var dispatcher = new Dispatcher();
        var executedOnOwner = false;
        await dispatcher.PostAsync(() => executedOnOwner = dispatcher.CheckAccess());
        Assert.IsTrue(executedOnOwner);
    }

    [TestMethod]
    public async Task ManyConcurrentOffOwnerPostsAllExecuteExactlyOnceInSubmissionOrderPerPoster()
    {
        await using var dispatcher = new Dispatcher();
        const int count = 500;
        var order = new List<int>();
        var tasks = new Task[count];
        for (var i = 0; i < count; i++)
        {
            var captured = i;
            tasks[i] = dispatcher.PostAsync(() => { lock (order) order.Add(captured); }).AsTask();
        }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.HasCount(count, order);
        CollectionAssert.AreEqual(Enumerable.Range(0, count).ToArray(), order.ToArray());
    }

    [TestMethod]
    public async Task AnItemThatAwaitsIoDoesNotBlockLaterQueuedItemsFromEventuallyRunning()
    {
        await using var dispatcher = new Dispatcher();
        var ioGate = new TaskCompletionSource();
        var laterRan = false;

        var ioTask = dispatcher.InvokeAsync(async () => { await ioGate.Task; }).AsTask();
        var laterTask = dispatcher.PostAsync(() => laterRan = true).AsTask();

        // The later item must be able to run (the pump loop starts the I/O item, sees it's not yet
        // synchronously complete, and keeps pumping) even though the I/O item has not finished awaiting.
        await laterTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(laterRan);

        ioGate.SetResult();
        await ioTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task CancelledTokenBeforeDispatchNeverRunsTheAction()
    {
        await using var dispatcher = new Dispatcher();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ran = false;

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => dispatcher.PostAsync(() => ran = true, cts.Token).AsTask());

        Assert.IsFalse(ran);
    }
    [TestMethod]
    public async Task PumpThreadContinuationsNeverDeadlockWhenTheExternalQueueIsFull()
    {
        await using var dispatcher = new Dispatcher();
        using var started = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var yielding = dispatcher.InvokeAsync(async () =>
        {
            started.Set();
            gate.Wait();
            for (var i = 0; i < 3; i++) await Task.Yield();
        }).AsTask();
        Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));

        var producers = new List<Task>();
        for (var i = 0; i < 1100; i++) producers.Add(dispatcher.PostAsync(() => { }).AsTask());
        gate.Set();

        await Task.WhenAll(producers.Append(yielding)).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task DisposeFaultsStillQueuedWorkWithObjectDisposedExceptionWithoutRunningIt()
    {
        var dispatcher = new Dispatcher();
        using var started = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var blocker = dispatcher.PostAsync(() => { started.Set(); gate.Wait(); }).AsTask();
        Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
        var ran = 0;
        var queued = Enumerable.Range(0, 10).Select(_ => dispatcher.PostAsync(() => Interlocked.Increment(ref ran)).AsTask()).ToArray();

        var disposing = dispatcher.DisposeAsync().AsTask();
        gate.Set();
        await disposing.WaitAsync(TimeSpan.FromSeconds(10));
        await blocker.WaitAsync(TimeSpan.FromSeconds(10));

        foreach (var task in queued)
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(0, Volatile.Read(ref ran));
    }

    [TestMethod]
    public async Task OffThreadSendRunsOnTheDispatcherBeforeDisposeAndThrowsObjectDisposedAfter()
    {
        var dispatcher = new Dispatcher();
        SynchronizationContext context = null!;
        await dispatcher.PostAsync(() => context = SynchronizationContext.Current!);
        Assert.IsNotNull(context);

        var ranOnOwner = false;
        await Task.Run(() => context.Send(_ => ranOnOwner = dispatcher.CheckAccess(), null)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(ranOnOwner);

        await dispatcher.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Task.Run(() => context.Send(_ => { }, null)).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public async Task AtMost64AsyncCallbacksAreInFlightAtOnce()
    {
        await using var dispatcher = new Dispatcher();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var tasks = Enumerable.Range(0, 100).Select(_ => dispatcher.InvokeAsync(async () =>
        {
            Interlocked.Increment(ref started);
            await release.Task;
        }).AsTask()).ToArray();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref started) < 64 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await Task.Delay(200);
        Assert.AreEqual(64, Volatile.Read(ref started));

        release.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(100, Volatile.Read(ref started));
    }

    [TestMethod]
    public async Task ExternalWorkIsAdmittedWhileContinuationsKeepArriving()
    {
        await using var dispatcher = new Dispatcher();
        var sawExternal = false;
        var yields = 0;
        var chain = dispatcher.InvokeAsync(async () =>
        {
            while (!sawExternal && yields < 1_000_000) { yields++; await Task.Yield(); }
        }).AsTask();
        var external = dispatcher.PostAsync(() => sawExternal = true).AsTask();

        await Task.WhenAll(chain, external).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.IsTrue(sawExternal);
        Assert.IsTrue(yields < 1_000_000);
    }
}
