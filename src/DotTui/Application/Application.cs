// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using DotTui.Input;
using DotTui.Styling;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui;

/// <summary>Owns a dedicated background thread pumping a bounded (1,024-item) external work queue plus a separate, nonblocking ready queue for captured async continuations, giving mutable application state one consistent owning thread - the role a UI framework's UI-thread dispatcher plays. <see cref="Post"/>, <see cref="PostAsync"/> and the <c>InvokeAsync</c> overloads are the only ways to run code on it from off-thread; <see cref="Invoke"/> runs inline for a caller already on it.</summary>
public sealed class Dispatcher : IAsyncDisposable
{
    // At most 64 ready continuations are pumped before one queued external
    // item is admitted (starvation bound), and at most 64 started-but-incomplete async callbacks are in
    // flight at once; further admissions wait in the bounded external queue, which applies backpressure.
    private const int MaxContinuationsPerAdmission = 64;
    private const int MaxConcurrentCallbacks = 64;

    private readonly Channel<Work> _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(1024) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Queue<ReadyItem> _ready = new();
    private readonly Lock _readyGate = new();
    private readonly ManualResetEventSlim _wake = new(false);
    // _stop is intentionally never disposed: the pump thread may still read its token after DisposeAsync
    // returns (on-owner dispose, or a Join timeout), and a CancellationTokenSource with no timer or linked
    // tokens owns no unmanaged resource.
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private int _owner;
    private int _inFlight;
    private volatile bool _disposed;
    private bool _pumpExited; // guarded by _readyGate
    [ThreadStatic] private static Dispatcher? t_current;
    private readonly record struct Work(Func<ValueTask> Action, TaskCompletionSource<object?> Completion, CancellationToken Cancellation);
    private readonly record struct ReadyItem(SendOrPostCallback Callback, object? State, Action? OnAbandoned, bool ReportsFailure = false);

    /// <summary>Starts the dedicated pump thread and blocks until it has taken ownership, so <see cref="CheckAccess"/> and <see cref="Current"/> are reliable as soon as the constructor returns.</summary>
    public Dispatcher() { _thread = new Thread(Run) { IsBackground = true, Name = "DotTui.Dispatcher" }; _thread.Start(); SpinWait.SpinUntil(() => Volatile.Read(ref _owner) != 0); }

    /// <summary>The dispatcher owning the currently executing thread, or null off-dispatcher. Set only
    /// inside <see cref="Run"/>; used by <see cref="Binding.Create{TSource,TValue}(State{TSource},Func{TSource,TValue},Action{TValue})"/> to attach a
    /// <see cref="State{T}"/> to "the dispatcher that creates the binding" without a passed-in parameter.</summary>
    public static Dispatcher? Current => t_current;

    /// <summary>Whether the calling thread currently owns this dispatcher.</summary>
    /// <returns>True if the calling thread is this dispatcher's pump thread.</returns>
    public bool CheckAccess() => Environment.CurrentManagedThreadId == Volatile.Read(ref _owner);
    /// <summary>Runs <paramref name="action"/> synchronously and inline on the calling thread, which must be the dispatcher thread; reentrant by design. Off-owner calls fail fast rather than silently queuing: use <see cref="Post"/>, <see cref="PostAsync"/> or <see cref="InvokeAsync(Func{ValueTask},CancellationToken)"/> from another thread.</summary>
    /// <param name="action">The callback to run.</param>
    /// <exception cref="InvalidOperationException">The calling thread does not own this dispatcher.</exception>
    /// <exception cref="ObjectDisposedException">The dispatcher has been disposed.</exception>
    public void Invoke(Action action) { ArgumentNullException.ThrowIfNull(action); if (_disposed) throw new ObjectDisposedException(nameof(Dispatcher)); if (!CheckAccess()) throw new InvalidOperationException("Invoke is owner-only; use Post, PostAsync or InvokeAsync off-owner."); action(); }
    /// <summary>Queues <paramref name="action"/> to run on the dispatcher thread and returns at once, from any thread. It never blocks and never runs the callback inline: called on the dispatcher thread, the callback runs after the current one returns. Callbacks posted from one thread run in the order posted. Nothing reports completion, and a callback still queued when the dispatcher shuts down does not run; use <see cref="PostAsync"/> to await it or to have a full queue slow the caller down.</summary>
    /// <param name="action">The callback to run on the dispatcher thread. If it throws, the exception is raised through <see cref="UnhandledException"/>.</param>
    /// <exception cref="ObjectDisposedException">The dispatcher has been disposed, so the callback was not queued.</exception>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed || !TryEnqueueReady(new ReadyItem(static state => ((Action)state!)(), action, null, ReportsFailure: true))) throw new ObjectDisposedException(nameof(Dispatcher));
    }
    /// <summary>Raised on the dispatcher thread when a callback queued with <see cref="Post"/> throws. The pump carries on afterwards. With no handler attached the exception is discarded; <see cref="Application"/> attaches one that reports through <see cref="ApplicationOptions.ReportException"/> and requests exit with code 1.</summary>
    public event Action<Exception>? UnhandledException;
    /// <summary>Enqueues <paramref name="action"/> to run on the dispatcher thread, awaiting queue space (backpressure) before the returned operation itself completes. Canceling <paramref name="cancellationToken"/> before the callback starts withdraws it from the queue; it cannot cancel a callback that has already begun running.</summary>
    /// <param name="action">The callback to run on the dispatcher thread.</param>
    /// <param name="cancellationToken">Cancels admission, not an already-started callback.</param>
    /// <returns>A task completing once <paramref name="action"/> has run, or faulting with <see cref="ObjectDisposedException"/> if the dispatcher shuts down first.</returns>
    public ValueTask PostAsync(Action action, CancellationToken cancellationToken = default) { ArgumentNullException.ThrowIfNull(action); return Enqueue(() => { action(); return ValueTask.CompletedTask; }, cancellationToken); }
    /// <summary>Runs <paramref name="action"/> on the dispatcher thread: inline and reentrant when already called from that thread (see <see cref="Invoke"/>), or enqueued with the same backpressure/cancellation semantics as <see cref="PostAsync"/> otherwise.</summary>
    /// <param name="action">The callback to run.</param>
    /// <param name="cancellationToken">Cancels admission when off-thread; observed before starting when on-thread.</param>
    /// <returns>A task completing with the callback's own result or exception.</returns>
    public ValueTask InvokeAsync(Func<ValueTask> action, CancellationToken cancellationToken = default) { ArgumentNullException.ThrowIfNull(action); return CheckAccess() ? ExecuteInline(action, cancellationToken) : Enqueue(action, cancellationToken); }
    /// <summary>Runs <paramref name="function"/> on the dispatcher thread and returns its result, with the same rules as <see cref="InvokeAsync(Func{ValueTask},CancellationToken)"/>: inline when already on that thread, queued otherwise. This is how another thread reads state the dispatcher owns.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="function">The callback to run; wrap a plain value with <see cref="ValueTask.FromResult{TResult}(TResult)"/>.</param>
    /// <param name="cancellationToken">Cancels admission when off-thread; observed before starting when on-thread.</param>
    /// <returns>A task completing with the callback's own result or exception.</returns>
    public ValueTask<T> InvokeAsync<T>(Func<ValueTask<T>> function, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (CheckAccess())
        {
            if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<T>(cancellationToken);
            try { return function(); }
            catch (Exception e) { return ValueTask.FromException<T>(e); }
        }
        return InvokeQueuedAsync(function, cancellationToken);
    }
    private async ValueTask<T> InvokeQueuedAsync<T>(Func<ValueTask<T>> function, CancellationToken token)
    {
        T result = default!;
        await Enqueue(async () => result = await function().ConfigureAwait(true), token).ConfigureAwait(false);
        return result;
    }
    private static async ValueTask ExecuteInline(Func<ValueTask> action, CancellationToken token) { token.ThrowIfCancellationRequested(); await action().ConfigureAwait(true); }
    private ValueTask Enqueue(Func<ValueTask> action, CancellationToken token)
    { if (_disposed) return ValueTask.FromException(new ObjectDisposedException(nameof(Dispatcher))); var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously); var work = new Work(action, tcs, token); return EnqueueCore(work); }
    private async ValueTask EnqueueCore(Work work)
    {
        try { await _queue.Writer.WriteAsync(work, work.Cancellation).ConfigureAwait(false); }
        catch (OperationCanceledException) { work.Completion.TrySetCanceled(work.Cancellation); throw; }
        catch (ChannelClosedException) { throw new ObjectDisposedException(nameof(Dispatcher)); }
        _wake.Set();
        await work.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>Queues a continuation (or an off-thread <see cref="SynchronizationContext.Send"/>) on the
    /// unbounded ready queue. Never blocks, so the pump thread can post to itself while the external queue
    /// is full. Returns false once the pump has exited; the item is then not queued.</summary>
    private bool TryEnqueueReady(ReadyItem item)
    {
        lock (_readyGate)
        {
            if (_pumpExited) return false;
            _ready.Enqueue(item);
        }
        _wake.Set();
        return true;
    }

    private bool TryDequeueReady(out ReadyItem item) { lock (_readyGate) return _ready.TryDequeue(out item); }

    // The pump loop never awaits a work item's own Task inline: that item's internal `await`s resume via
    // DispatcherSynchronizationContext.Post onto the ready queue, which nothing would pump while blocked.
    // Each external item is *started* synchronously (running up to its first await) and its eventual
    // completion is observed independently, so "CheckAccess() is true inside a continuation after an
    // await" holds for every continuation, not just at initial invocation.
    private void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(this));
        t_current = this;
        Volatile.Write(ref _owner, Environment.CurrentManagedThreadId);
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                if (PumpOnce()) continue;
                _wake.Reset();
                if (HasRunnableWork()) continue;
                try { _wake.Wait(_stop.Token); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally { AbandonPendingWork(); }
    }

    private bool PumpOnce()
    {
        var didWork = false;
        for (var i = 0; i < MaxContinuationsPerAdmission && !_stop.IsCancellationRequested && TryDequeueReady(out var item); i++)
        {
            didWork = true;
            try { item.Callback(item.State); }
            catch (Exception e) { if (item.ReportsFailure) ReportUnhandled(e); }
        }
        if (!_stop.IsCancellationRequested && Volatile.Read(ref _inFlight) < MaxConcurrentCallbacks && _queue.Reader.TryRead(out var work))
        {
            didWork = true;
            Start(work);
        }
        return didWork;
    }

    // A handler that throws must not take the pump thread down with it.
    private void ReportUnhandled(Exception error)
    {
        try { UnhandledException?.Invoke(error); }
        catch (Exception) { }
    }

    private bool HasRunnableWork()
    {
        lock (_readyGate) { if (_ready.Count > 0) return true; }
        return Volatile.Read(ref _inFlight) < MaxConcurrentCallbacks && _queue.Reader.TryPeek(out _);
    }

    private void Start(Work work)
    {
        if (work.Cancellation.IsCancellationRequested) { work.Completion.TrySetCanceled(work.Cancellation); return; }
        try
        {
            var task = work.Action();
            if (task.IsCompletedSuccessfully) { work.Completion.TrySetResult(null); return; }
            Interlocked.Increment(ref _inFlight);
            _ = ObserveAsync(task, work.Completion);
        }
        catch (OperationCanceledException e) { work.Completion.TrySetCanceled(e.CancellationToken); }
        catch (Exception e) { work.Completion.TrySetException(e); }
    }

    private async ValueTask ObserveAsync(ValueTask task, TaskCompletionSource<object?> completion)
    {
        try { await task.ConfigureAwait(false); completion.TrySetResult(null); }
        catch (OperationCanceledException e) { completion.TrySetCanceled(e.CancellationToken); }
        catch (Exception e) { completion.TrySetException(e); }
        finally { Interlocked.Decrement(ref _inFlight); _wake.Set(); }
    }

    // Runs on the pump thread as it exits. No callback may run after shutdown, so everything still pending
    // is completed without running: queued external work faults with ObjectDisposedException, a pending
    // off-thread Send is released with ObjectDisposedException, and posted continuations are dropped.
    // DisposeAsync completes the channel before cancelling _stop, so nothing can be written after this drain.
    private void AbandonPendingWork()
    {
        ReadyItem[] abandoned;
        lock (_readyGate) { _pumpExited = true; abandoned = [.. _ready]; _ready.Clear(); }
        foreach (var item in abandoned) item.OnAbandoned?.Invoke();
        while (_queue.Reader.TryRead(out var work)) work.Completion.TrySetException(new ObjectDisposedException(nameof(Dispatcher)));
    }

    /// <summary>Idempotent shutdown: stops accepting new work, cancels the pump loop, and - when called off the dispatcher thread - waits up to 5 seconds for the pump thread to exit. No callback runs after shutdown: work still queued completes with <see cref="ObjectDisposedException"/>, and a pending off-thread <see cref="SynchronizationContext.Send"/> throws <see cref="ObjectDisposedException"/>. The pump thread does that draining as it exits, so if a callback still running on the pump outlasts the 5-second wait, queued work is faulted as soon as that callback returns.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.Writer.TryComplete();
        _stop.Cancel();
        _wake.Set();
        if (!CheckAccess()) await Task.Run(() => _thread.Join(5000)).ConfigureAwait(false);
    }

    private sealed class DispatcherSynchronizationContext(Dispatcher owner) : SynchronizationContext
    {
        // Never blocks: continuations go to the unbounded ready queue, not the bounded external queue. After
        // shutdown the continuation is dropped, since no callback runs after shutdown.
        public override void Post(SendOrPostCallback d, object? state) => owner.TryEnqueueReady(new ReadyItem(d, state, null));
        public override void Send(SendOrPostCallback d, object? state)
        {
            if (owner.CheckAccess()) { d(state); return; }
            using var done = new ManualResetEventSlim(false);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? captured = null;
            var enqueued = owner.TryEnqueueReady(new ReadyItem(
                _ => { try { d(state); } catch (Exception e) { captured = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); } finally { done.Set(); } },
                null,
                () => { captured = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(new ObjectDisposedException(nameof(Dispatcher))); done.Set(); }));
            if (!enqueued) throw new ObjectDisposedException(nameof(Dispatcher));
            done.Wait();
            captured?.Throw();
        }
        public override SynchronizationContext CreateCopy() => this;
    }
}

/// <summary>Immutable configuration for a single <see cref="Application.RunAsync"/> run: terminal setup, clock, frame rate, transport override, and the application-wide exception/accessibility policy.</summary>
public sealed record ApplicationOptions
{
    /// <summary>Options forwarded to <see cref="TerminalSession.OpenAsync(ITerminalTransport,TerminalOptions,CancellationToken)"/> when <see cref="Application.RunAsync"/> opens the session.</summary>
    public TerminalOptions TerminalOptions { get; init; } = new();
    /// <summary>The clock driving the frame loop, animations and the <see cref="Keymap"/> chord timeout; real wall-clock time by default, overridable with a manual clock for tests. Exposed once running as <see cref="Application.TimeProvider"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    /// <summary>Overrides how <see cref="Application.RunAsync"/> obtains its <see cref="ITerminalTransport"/>; null uses <see cref="SystemTerminalTransport.Open"/>. Tests substitute a factory returning a <c>TestTerminal</c> instead.</summary>
    public Func<TerminalOptions, CancellationToken, ValueTask<ITerminalTransport>>? TransportFactory { get; init; }
    /// <summary>Upper bound on redraw rate; the frame loop only actually redraws when something has called <see cref="Application.Invalidate"/> since the last frame. Default 60.</summary>
    public int MaxFramesPerSecond { get; init; } = 60;
    /// <summary>Invoked once, on the dispatcher, when an unhandled exception ends <see cref="Application.RunAsync"/> or a <see cref="Application.RunBackground"/> worker; observational only - it does not stop <see cref="Application.RunAsync"/> from rethrowing, or a failed worker from calling <see cref="Application.RequestExit"/> with exit code 1.</summary>
    public Action<Exception>? ReportException { get; init; }
    /// <summary>Requests reduced-motion rendering: <see cref="Application.RegisterAnimation"/> sets <see cref="Animation.ReducedMotion"/> on every registered animation, so it jumps to its final state instead of animating. Controls that draw their own indeterminate indicators should read this and draw a static one.</summary>
    public bool ReducedMotion { get; init; }
    /// <summary>Turns on the developer inspector: F12 toggles a panel with frame statistics, the control under the pointer, the focus path and the control tree, and F11 outlines every control's bounds. Off by default; while off, F11 and F12 reach the focused control as usual.</summary>
    public bool DevTools { get; init; }
    /// <summary>Selects between normal rendering (<see cref="AccessibilityMode.Standard"/>) and plain-text semantic snapshots (<see cref="AccessibilityMode.Linear"/>).</summary>
    public AccessibilityMode AccessibilityMode { get; init; }
    /// <summary>The theme to use, or null (the default) to follow the terminal: <see cref="DotTui.Styling.Theme.Light"/> on a light background, <see cref="DotTui.Styling.Theme.Dark"/> otherwise.</summary>
    public Theme? Theme { get; init; }
    /// <summary>The clipboard to use, or null (the default) for a <see cref="DotTui.Terminal.TerminalClipboard"/>: a local copy that is also written to the host terminal's clipboard with OSC 52 where the terminal supports it.</summary>
    public DotTui.Terminal.IClipboard? Clipboard { get; init; }
    /// <summary>Whether the default clipboard may read the host terminal's clipboard (OSC 52 query). Off by default: reading is never probed at startup and only happens when a control asks to paste.</summary>
    public bool AllowClipboardRead { get; init; }
}

/// <summary>The retained-mode host: owns the <see cref="Dispatcher"/>, the focus/modal-scope/animation state behind the members below, and the single <see cref="TerminalSession"/> opened by <see cref="RunAsync"/>. One instance runs exactly one <see cref="RunAsync"/> call.</summary>
public sealed partial class Application : IAsyncDisposable
{
    private readonly ApplicationOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenSource _exitSignal = new();
    private readonly List<Task> _workers = [];
    private int _requestedExit = int.MinValue;
    private bool _running;
    private bool _disposed;
    private Control? _hovered;
    private Control? _focused;
    private readonly List<Control> _hoverPath = [];
    private readonly List<Control> _previousHoverPath = [];
    private readonly List<Control> _candidateHoverPath = [];
    private MouseEvent? _lastPointer;
    private bool _terminalFocused = true;
    private bool _reconcilingHover;
    private bool _hoverReconcilePending;
    private Control? _root;
    private readonly List<Control> _modalScopes = [];
    private readonly List<Animation> _animations = [];
    private TerminalSession? _session;
    private readonly List<IFrameLayerPresenter> _pendingPresenters = [];
    private volatile bool _needsRedraw = true;
    private Theme? _explicitTheme;
    private volatile Theme _theme;
    private SuspendGate? _suspendGate;
    private CancellationTokenSource? _readCts;
    private bool _loopActive;
    private CancellationToken _runToken;

    /// <summary>Test-support hook (see <c>DotTui.Testing.TestApplication</c>): fires once per unit of
    /// dispatcher-queued work in <see cref="RunAsync"/>/<see cref="RunLoopAsync"/> that responds to a
    /// delivered terminal event or an animation-frame tick - i.e. exactly the work a caller might need to
    /// await before asserting state. Lets a test detect "no further work will happen without either new
    /// input or a manual clock advance" without polling wall-clock time.</summary>
    internal event Action? TestLoopTicked;
    internal event Action? InteractionStateChanged;
    internal bool IsTerminalFocused => _terminalFocused;
    internal TerminalSession? Session => _session;

    /// <summary>Creates the application's own <see cref="Dispatcher"/> and <see cref="Keymap"/> immediately; nothing else happens until <see cref="RunAsync"/> is called.</summary>
    /// <param name="options">Configuration for the eventual run; defaults to <c>new ApplicationOptions()</c>.</param>
    public Application(ApplicationOptions? options = null)
    {
        _options = options ?? new();
        _explicitTheme = _options.Theme;
        _theme = _explicitTheme ?? DotTui.Styling.Theme.Dark;
        Dispatcher = new Dispatcher();
        Dispatcher.UnhandledException += e => { _options.ReportException?.Invoke(e); RequestExit(1); };
        Keymap = new Keymap(_options.TimeProvider);
        Clipboard = _options.Clipboard ?? (DotTui.Terminal.IClipboard)new DotTui.Terminal.TerminalClipboard(() => _session, Dispatcher, _options.AllowClipboardRead);
    }
    /// <summary>The dispatcher thread every mounted <see cref="Control"/>, <see cref="State{T}"/> mutation and terminal event is required to run on.</summary>
    public Dispatcher Dispatcher { get; }
    /// <summary>The chord-to-<see cref="Command"/> bindings consulted by <see cref="DispatchKey"/> once no focused control's <see cref="Control.OnPreviewKey"/>/<see cref="Control.OnKey"/> and no focus-traversal Tab press has claimed a key.</summary>
    public Keymap Keymap { get; }
    /// <summary>The application's selected clock (see <see cref="ApplicationOptions.TimeProvider"/>) -
    /// real wall-clock time by default, or a test's manual clock. Controls construct their own
    /// <see cref="Animation"/>/<see cref="Tween{T}"/> instances directly (there is no owning-widget
    /// animation factory), so this is the only way one can be built driven by the same clock the
    /// frame loop itself ticks against instead of silently defaulting to <c>TimeProvider.System</c>.</summary>
    public TimeProvider TimeProvider => _options.TimeProvider;
    /// <summary>The active session's negotiated capabilities, or <c>default</c> before the terminal has
    /// completed its capability handshake / before RunAsync has opened a session. Controls that submit
    /// pixel layers (e.g. ImageView) read this to negotiate a protocol without needing a direct session
    /// reference.</summary>
    public TerminalCapabilities? Capabilities => _session?.Capabilities;
    /// <summary>The theme controls resolve their semantic styles against. Either the explicit theme from
    /// <see cref="ApplicationOptions.Theme"/>/<see cref="SetTheme"/>, or - when none is set - <see cref="DotTui.Styling.Theme.Light"/> if the
    /// terminal reports a light background and <see cref="DotTui.Styling.Theme.Dark"/> otherwise.</summary>
    public Theme Theme => _theme;
    /// <summary>The clipboard controls copy to and paste from: <see cref="ApplicationOptions.Clipboard"/> when set, otherwise a <see cref="DotTui.Terminal.TerminalClipboard"/> (a local copy mirrored to the host with OSC 52).</summary>
    public DotTui.Terminal.IClipboard Clipboard { get; }
    /// <summary>Sets the application's theme and repaints. Passing null restores automatic light/dark selection from the terminal's reported colour scheme. An explicit theme always beats terminal hints.</summary>
    /// <param name="theme">The theme to use, or null for automatic selection.</param>
    public void SetTheme(Theme? theme) { _explicitTheme = theme; ResolveTheme(); Interlocked.Increment(ref _layoutEpoch); Invalidate(); }
    private int _layoutEpoch;
    /// <summary>A counter that grows when something other than a control changes how every control may measure: the theme (<see cref="SetTheme"/>) or the terminal's capabilities. Containers that cache measurements key them on it together with <see cref="Control.SubtreeVersion"/>.</summary>
    internal int LayoutEpoch => Volatile.Read(ref _layoutEpoch);
    private void ResolveTheme() => _theme = _explicitTheme ?? (_session?.Capabilities.Scheme == ColorScheme.Light ? DotTui.Styling.Theme.Light : DotTui.Styling.Theme.Dark);
    /// <summary>Registers a presenter so submitted layers routed to its <see cref="IFrameLayerPresenter.Id"/>
    /// are composited. Callable before RunAsync (buffered and applied once the session opens) or while
    /// running (applied immediately).</summary>
    public void RegisterPresenter(IFrameLayerPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        if (_session is not null) _session.RegisterPresenter(presenter);
        else _pendingPresenters.Add(presenter);
    }

    /// <summary>Opens a terminal session, mounts <paramref name="root"/> as the application's root control, and runs the event/frame loop until <see cref="RequestExit"/> is called, the terminal closes, or <paramref name="cancellationToken"/> is canceled. Single-use: a second call throws. Always unmounts <paramref name="root"/> and disposes the session/transport before returning or throwing, even on failure.</summary>
    /// <param name="root">The control tree to run; attached via <see cref="Control.Attach"/> for the duration of the run.</param>
    /// <param name="cancellationToken">Stops the run; surfaces as <see cref="OperationCanceledException"/> rather than a normal exit code.</param>
    /// <returns>The exit code passed to <see cref="RequestExit"/>, or 0 if the terminal simply closed without one being requested.</returns>
    /// <exception cref="InvalidOperationException">RunAsync has already been called on this instance.</exception>
    public async Task<int> RunAsync(Control root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (_running) throw new InvalidOperationException("RunAsync is single-use.");
        _running = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _runToken = linked.Token;
        var transportFactory = _options.TransportFactory ?? DefaultTransportFactory;
        ITerminalTransport? transport = null; TerminalSession? session = null;
        try
        {
            transport = await transportFactory(_options.TerminalOptions, linked.Token);
            session = await TerminalSession.OpenAsync(transport, _options.TerminalOptions with { TimeProvider = _options.TimeProvider }, linked.Token);
            _session = session;
            if (_title is not null) session.SetTitle(_title);
            ResolveTheme();
            foreach (var presenter in _pendingPresenters) session.RegisterPresenter(presenter);
            _pendingPresenters.Clear();
            await Dispatcher.InvokeAsync(() => { _root = root; root.Attach(this, null); return ValueTask.CompletedTask; }, linked.Token);
            await RunLoopAsync(root, session, linked.Token).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            return Volatile.Read(ref _requestedExit) == int.MinValue ? 0 : Volatile.Read(ref _requestedExit);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception e) { _options.ReportException?.Invoke(e); throw; }
        finally
        {
            ClearHover();
            SetFocus(null);
            CloseAllOverlays();
            root.Detach();
            _root = null;
            _modalScopes.Clear();
            if (session is not null) await session.DisposeAsync();
            else if (transport is not null) await transport.DisposeAsync();
            await ShutdownWorkers();
        }
    }

    private static ValueTask<ITerminalTransport> DefaultTransportFactory(TerminalOptions options, CancellationToken _) => new(SystemTerminalTransport.Open(options));

    // Event-driven: races the next terminal event against a MaxFramesPerSecond-driven frame-due timer,
    // sharing the application's selected TimeProvider (so tests can drive it with a manual clock). A
    // frame is only drawn when something actually invalidated the tree since the last draw - never an
    // unconditional busy loop.
    private async Task RunLoopAsync(Control root, TerminalSession session, CancellationToken token)
    {
        var frameInterval = TimeSpan.FromSeconds(1.0 / Math.Max(1, _options.MaxFramesPerSecond));
        var lastFrame = _options.TimeProvider.GetTimestamp();
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(token, _exitSignal.Token);
        var loopToken = loopCts.Token;

        await Dispatcher.InvokeAsync(() => { root.Arrange(new Rect(0, 0, session.Size.Width, session.Size.Height)); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() => { DrawIfNeeded(root, session, force: true); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
        TestLoopTicked?.Invoke();

        Task<TerminalEvent>? pendingRead = null;
        var readCts = CancellationTokenSource.CreateLinkedTokenSource(loopToken);
        _readCts = readCts;
        Volatile.Write(ref _loopActive, true);
        try
        {
            while (Volatile.Read(ref _requestedExit) == int.MinValue && !token.IsCancellationRequested)
            {
                if (Volatile.Read(ref _suspendGate) is { } gate)
                {
                    // SuspendAsync cancelled the read; park until it hands the terminal back. A read that finished with an event before the cancel landed is kept and handled after resuming.
                    if (pendingRead is not null)
                    {
                        await Task.WhenAny(pendingRead).ConfigureAwait(false);
                        if (pendingRead.IsCanceled) pendingRead = null;
                    }
                    gate.Paused.TrySetResult();
                    await gate.Resumed.Task.WaitAsync(token).ConfigureAwait(false);
                    _readCts = null;
                    readCts.Dispose();
                    readCts = CancellationTokenSource.CreateLinkedTokenSource(loopToken);
                    _readCts = readCts;
                    lastFrame = _options.TimeProvider.GetTimestamp();
                    continue;
                }
                // Never abandon an in-flight ReadEventAsync: TerminalSession permits only one outstanding
                // consumer, and the read genuinely may still be pending (mid-sequence, or just waiting on
                // its own 100ms resize-poll tick) after the frame timer wins a given race. Only start a
                // new read once the previous one has actually been consumed. RequestExit cancels loopToken
                // (via _exitSignal) so a pending read is promptly unblocked instead of orphaned.
                pendingRead ??= session.ReadEventAsync(readCts.Token).AsTask();
                var due = frameInterval - _options.TimeProvider.GetElapsedTime(lastFrame);
                var frameTask = due > TimeSpan.Zero ? Task.Delay(due, _options.TimeProvider, loopToken) : Task.CompletedTask;
                await Task.WhenAny(pendingRead, frameTask).ConfigureAwait(false);
                if (loopToken.IsCancellationRequested) break;
                if (pendingRead.IsCanceled) { pendingRead = null; continue; } // cancelled by SuspendAsync: the top of the loop parks

                if (pendingRead.IsCompleted)
                {
                    var evt = await pendingRead.ConfigureAwait(false);
                    pendingRead = null;
                    var stop = false;
                    await Dispatcher.InvokeAsync(() => { stop = HandleEvent(root, session, evt); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
                    TestLoopTicked?.Invoke();
                    if (stop) break;
                }

                if (_options.TimeProvider.GetElapsedTime(lastFrame) >= frameInterval)
                {
                    lastFrame = _options.TimeProvider.GetTimestamp();
                    await Dispatcher.InvokeAsync(() => { TickAnimations(); DrawIfNeeded(root, session, force: false); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
                    TestLoopTicked?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* RequestExit-driven orderly shutdown */ }
        finally
        {
            // Observe (and discard) the abandoned read's eventual cancellation instead of letting it
            // surface as an unobserved task exception.
            if (pendingRead is not null) _ = pendingRead.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            _readCts = null;
            readCts.Dispose();
            Volatile.Write(ref _loopActive, false);
            if (Volatile.Read(ref _suspendGate) is { } gate) gate.Paused.TrySetException(new InvalidOperationException("The application stopped running before it could be suspended."));
        }
    }

    /// <summary>Registers an animation to be Tick()ed once per Application frame (never a per-widget
    /// timer); automatically unregistered when it completes, is canceled, or is disposed.</summary>
    public void RegisterAnimation(Animation animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        if (_options.ReducedMotion) animation.ReducedMotion = true;
        _animations.Add(animation);
        Invalidate();
    }
    /// <summary>Removes <paramref name="animation"/> from the per-frame tick list without disposing it; normally unnecessary since <see cref="RegisterAnimation"/> auto-unregisters on completion or cancellation.</summary>
    /// <param name="animation">The animation to stop ticking.</param>
    public void UnregisterAnimation(Animation animation) => _animations.Remove(animation);

    private void TickAnimations()
    {
        if (_animations.Count == 0) return;
        for (var i = _animations.Count - 1; i >= 0; i--)
        {
            var animation = _animations[i];
            animation.Tick();
            if (animation.State is AnimationState.Completed or AnimationState.Canceled) _animations.RemoveAt(i);
        }
        if (_animations.Count > 0) Invalidate(); // keep redrawing every frame while any animation is still running
    }

    private void DrawIfNeeded(Control root, TerminalSession session, bool force)
    {
        if (Volatile.Read(ref _suspendGate) is not null) { _needsRedraw = true; return; } // the terminal belongs to the suspended action; SuspendAsync repaints on return
        if (!force && !_needsRedraw) return;
        _needsRedraw = false;
        // Invalidate() is a single blanket "redraw everything" signal with no finer-grained kind
        // tracked per control (see its own doc comment); re-running Arrange here, every time a frame is
        // actually drawn, keeps that same "always whole-tree" philosophy consistent for layout too - a
        // control whose child arrangement depends on its own state (e.g. Tabs.ActiveIndex choosing which
        // child gets real bounds vs a zero-size rect) would otherwise keep rendering the stale pre-change
        // arrangement forever, since previously only ResizeEvent (and the one-time startup draw) ever
        root.Arrange(new Rect(0, 0, session.Size.Width, session.Size.Height));
        ArrangeOverlays(new Size(session.Size.Width, session.Size.Height));
        ReconcileHover();
        session.Draw(frame => { root.Render(frame); RenderOverlays(frame); RenderDevTools(frame, root); });
    }

    /// <summary>Returns true when the loop should stop (terminal closed).</summary>
    private bool HandleEvent(Control root, TerminalSession session, TerminalEvent evt)
    {
        if (PreviewInput is { } handlers && IsPreviewable(evt))
        {
            var result = RunPreview(handlers, evt);
            if (result.Action == InputPreviewAction.Consume) return false;
            if (result.Action == InputPreviewAction.Replace)
            {
                if (result.Replacement is { } replacement)
                    foreach (var e in replacement) if (DispatchEvent(root, session, e)) return true;
                return false;
            }
        }
        return DispatchEvent(root, session, evt);
    }

    private bool DispatchEvent(Control root, TerminalSession session, TerminalEvent evt)
    {
        switch (evt)
        {
            case TerminalClosedEvent: ClearHover(); RequestExit(0); return true;
            case ResizeEvent r: root.Arrange(new Rect(0, 0, r.Size.Width, r.Size.Height)); ReconcileHover(); Invalidate(); return false;
            case FocusEvent f: SetTerminalFocus(f.IsFocused); return false;
            case KeyEvent k: DispatchKey(root, k); return false;
            case MouseEvent m: DispatchMouse(root, m); return false;
            case TextInputEvent t: DispatchText(root, t.Text); return false;
            case PasteEvent p: DispatchPaste(root, p.Text); return false;
            case CapabilitiesChangedEvent: ResolveTheme(); Interlocked.Increment(ref _layoutEpoch); Invalidate(); return false;
            default: return false;
        }
    }

    /// <summary>Routes typed/pasted text as a sequence of synthetic <see cref="Key.Character"/> key
    /// presses (one per grapheme cluster, never a raw UTF-16 char) through the same
    /// <see cref="DispatchKey"/> path a CSI-u-encoded key press takes - the only place
    /// <see cref="TextInputEvent"/>/<see cref="PasteEvent"/> content reaches a focused control.</summary>
    private void DispatchText(Control root, string text)
    {
        foreach (var grapheme in DotTui.Unicode.GraphemeBreaker.Segment(text))
            DispatchKey(root, new KeyEvent(Key.Character, Text: grapheme));
    }

    /// <summary>Offers a bracketed paste to the focused control and its ancestors through <see cref="Control.OnPaste"/>, and falls back to delivering it as typed text when none of them takes it.</summary>
    private void DispatchPaste(Control root, string text)
    {
        for (var c = _focused ?? root; c is not null; c = c.Parent)
            if (c.OnPaste(text)) return;
        DispatchText(root, text);
    }

    private void DispatchKey(Control root, KeyEvent key)
    {
        if (HandleDevToolsKey(key)) return;
        var target = _focused ?? root;
        var chain = new List<Control>();
        for (var c = (Control?)target; c is not null; c = c.Parent) chain.Add(c);

        if (key.Action == KeyAction.Release)
        {
            // A release goes only to the controls on the chain that asked for it, and to no application fallback.
            for (var i = chain.Count - 1; i >= 0; i--) if (chain[i].WantsKeyRelease && chain[i].OnPreviewKey(key)) return;
            for (var i = 0; i < chain.Count; i++) if (chain[i].WantsKeyRelease && chain[i].OnKey(key)) return;
            return;
        }

        // Preview/tunnel: root -> target.
        for (var i = chain.Count - 1; i >= 0; i--) if (chain[i].OnPreviewKey(key)) return;
        // Target's own behavior, then bubble target -> root.
        for (var i = 0; i < chain.Count; i++) if (chain[i].OnKey(key)) return;
        // Application fallback: focus traversal, then keymap chords.
        if (key.Action == KeyAction.Press && key.Key == Key.Tab)
        {
            FocusNext(backward: key.Modifiers.HasFlag(KeyModifiers.Shift));
            return;
        }
        if (key.Action == KeyAction.Press && key.Key == Key.F10 && key.Modifiers.HasFlag(KeyModifiers.Shift))
        {
            for (var c = _focused ?? root; c is not null; c = c.Parent)
            {
                if (c.ContextMenuItems is not { Count: > 0 } items) continue;
                ContextMenu.ShowAt(this, new Point(c.Bounds.X, c.Bounds.Bottom), items);
                return;
            }
        }
        if (key.Action == KeyAction.Press && key.Key == Key.Escape && CloseTopmostOverlay(onEscape: true)) return;
        Keymap.TryHandle(key);
    }

    private static readonly TimeSpan ClickInterval = TimeSpan.FromMilliseconds(500);
    private long _lastPressTimestamp;
    private MouseButton _lastPressButton;
    private Point _lastPressPosition;
    private int _clickCount;
    private Control? _pointerCapture;
    internal void CapturePointer(Control control) => _pointerCapture = control;
    internal void ReleasePointer(Control control) { if (ReferenceEquals(_pointerCapture, control)) _pointerCapture = null; }

    private void DispatchMouse(Control root, MouseEvent mouse)
    {
        if (mouse.Action == MouseAction.Press)
        {
            var now = _options.TimeProvider.GetTimestamp();
            var repeated = _clickCount > 0 && _lastPressButton == mouse.Button && _lastPressPosition == mouse.Position
                && _options.TimeProvider.GetElapsedTime(_lastPressTimestamp, now) <= ClickInterval;
            _clickCount = repeated ? (_clickCount % 3) + 1 : 1;
            _lastPressTimestamp = now; _lastPressButton = mouse.Button; _lastPressPosition = mouse.Position;
            mouse = mouse with { ClickCount = _clickCount };
        }
        if (mouse.Action is MouseAction.Move or MouseAction.Drag or MouseAction.Press or MouseAction.Release or MouseAction.Wheel)
        {
            _lastPointer = mouse;
            ReconcileHover();
        }
        if (_pointerCapture is { } captor && (mouse.Action is MouseAction.Drag or MouseAction.Move or MouseAction.Release))
        {
            if (mouse.Action == MouseAction.Release) _pointerCapture = null;
            captor.OnMouse(mouse);
            return;
        }
        for (var i = _overlays.Count - 1; i >= 0; i--)
        {
            var entry = _overlays[i];
            var overlayHit = entry.Content.HitTest(mouse.Position);
            if (overlayHit is not null)
            {
                for (var c = overlayHit; c is not null; c = c.Parent) if (c.OnMouse(mouse)) return;
                if (mouse.Action == MouseAction.Press && overlayHit.Focusable) SetFocus(overlayHit);
                return;
            }
            if (mouse.Action == MouseAction.Press && entry.Options.CloseOnOutsideClick) { CloseOverlay(entry); if (entry.Options.Modal) return; }
            else if (entry.Options.Modal) return;
        }
        if (mouse.Action == MouseAction.Press && mouse.Button == MouseButton.Right)
        {
            var menuScope = _modalScopes.Count > 0 ? _modalScopes[^1] : root;
            for (var c = menuScope.HitTest(mouse.Position); c is not null; c = c.Parent)
            {
                if (c.ContextMenuItems is not { Count: > 0 } items) continue;
                ContextMenu.ShowAt(this, mouse.Position, items);
                return;
            }
        }
        var scope = _modalScopes.Count > 0 ? _modalScopes[^1] : root;
        var hit = scope.HitTest(mouse.Position);
        for (var c = hit; c is not null; c = c.Parent)
        {
            if (c.OnMouse(mouse)) return;
            if (ReferenceEquals(c, scope)) break;
        }
        if (mouse.Action == MouseAction.Wheel && _modalScopes.Count == 0 && PrimaryScrollView is { } primary && primary.OnMouse(mouse)) return;
        if (mouse.Action == MouseAction.Press && hit is { Focusable: true }) SetFocus(hit);
    }

    /// <summary>The control currently receiving bubbled key events and cursor placement, or null if nothing is focused.</summary>
    public Control? FocusedControl => _focused;
    /// <summary>The current hit-tested pointer target, or null when no pointer target is eligible.</summary>
    public Control? HoveredControl => _hovered;
    /// <summary>Moves keyboard focus to <paramref name="control"/> (or clears it, if null) without validating it against <see cref="Control.Focusable"/>, modal scope, or visibility - callers are expected to have already decided it is a valid target.</summary>
    /// <param name="control">The control to focus, or null to clear focus.</param>
    public void SetFocus(Control? control)
    {
        if (ReferenceEquals(_focused, control)) return;
        var previous = _focused;
        _focused = control;
        Invalidate();
        PublishInteractionStateChanged();
        previous?.OnFocusLost();
        control?.OnFocusGained();
    }

    private bool _interactionStatePending;
    private void PublishInteractionStateChanged()
    {
        if (_reconcilingHover) _interactionStatePending = true;
        else InteractionStateChanged?.Invoke();
    }

    private void SetTerminalFocus(bool focused)
    {
        if (_terminalFocused == focused) return;
        _terminalFocused = focused;
        if (!focused)
        {
            ClearHover();
            _lastPointer = null;
        }
        Invalidate();
        PublishInteractionStateChanged();
    }

    internal void ReconcileHover()
    {
        if (_reconcilingHover) { _hoverReconcilePending = true; return; }
        _reconcilingHover = true;
        try
        {
            do
            {
                _hoverReconcilePending = false;
                var pointerEvent = _lastPointer ?? new MouseEvent(MouseAction.Move, MouseButton.None, default);
                var target = _terminalFocused && _lastPointer is { } pointer
                    ? HitTestLayers(pointer.Position)
                    : null;
                var oldPath = _previousHoverPath;
                oldPath.Clear();
                oldPath.AddRange(_hoverPath);
                var next = _candidateHoverPath;
                next.Clear();
                for (var current = target; current is not null; current = current.Parent) next.Add(current);
                next.Reverse();
                var common = 0;
                while (common < oldPath.Count && common < next.Count && ReferenceEquals(oldPath[common], next[common])) common++;
                var changed = common != oldPath.Count || common != next.Count;
                for (var i = oldPath.Count - 1; i >= common; i--)
                {
                    var old = oldPath[i];
                    if (old.IsAttachedTo(this)) old.UpdatePointerOver(false, pointerEvent);
                    else old.ClearPointerOverWithoutNotification();
                }
                for (var i = common; i < next.Count; i++)
                {
                    var entered = next[i];
                    if (entered.IsAttachedTo(this)) entered.UpdatePointerOver(true, pointerEvent);
                }
                _hoverPath.Clear();
                foreach (var item in next)
                {
                    if (item.IsAttachedTo(this)) _hoverPath.Add(item);
                    else item.ClearPointerOverWithoutNotification();
                }
                _hovered = _hoverPath.Count == 0 ? null : _hoverPath[^1];
                if (changed) { Invalidate(); _interactionStatePending = true; }
            } while (_hoverReconcilePending);
        }
        finally
        {
            _reconcilingHover = false;
            if (_interactionStatePending)
            {
                _interactionStatePending = false;
                InteractionStateChanged?.Invoke();
            }
        }
    }

    private void ClearHover()
    {
        _lastPointer = null;
        if (_hoverPath.Count == 0) { _hovered = null; return; }
        var oldPath = _hoverPath.ToArray();
        _hoverPath.Clear();
        _hovered = null;
        var wasReconciling = _reconcilingHover;
        _reconcilingHover = true;
        try
        {
            var evt = new MouseEvent(MouseAction.Move, MouseButton.None, default);
            for (var i = oldPath.Length - 1; i >= 0; i--)
            {
                var old = oldPath[i];
                if (old.IsAttachedTo(this)) old.UpdatePointerOver(false, evt);
                else old.ClearPointerOverWithoutNotification();
            }
        }
        finally { _reconcilingHover = wasReconciling; }
        Invalidate();
        _interactionStatePending = true;
        if (!wasReconciling)
        {
            if (_hoverReconcilePending) { _hoverReconcilePending = false; ReconcileHover(); }
            if (_interactionStatePending) { _interactionStatePending = false; InteractionStateChanged?.Invoke(); }
        }
    }

    internal void OnControlDetaching(Control control)
    {
        if (_pointerCapture is { } captured && IsDescendantOrSelf(captured, control)) _pointerCapture = null;
        var saved = _hoverPath.ToArray();
        var changed = false;
        var pointerEvent = _lastPointer ?? new MouseEvent(MouseAction.Move, MouseButton.None, default);
        var wasReconciling = _reconcilingHover;
        _reconcilingHover = true;
        try
        {
            for (var i = saved.Length - 1; i >= 0; i--)
            {
                var current = saved[i];
                if (!IsDescendantOrSelf(current, control)) continue;
                _hoverPath.Remove(current);
                if (current.IsAttachedTo(this)) current.UpdatePointerOver(false, pointerEvent);
                else current.ClearPointerOverWithoutNotification();
                changed = true;
            }
            if (control.IsPointerOver && control.IsAttachedTo(this))
            {
                control.UpdatePointerOver(false, pointerEvent);
                changed = true;
            }
            _hovered = _hoverPath.Count == 0 ? null : _hoverPath[^1];
            if (changed) Invalidate();
        }
        finally { _reconcilingHover = wasReconciling; }
        if (changed) PublishInteractionStateChanged();
        if (_reconcilingHover) _hoverReconcilePending = true;
        if (!_reconcilingHover) _hoverReconcilePending = false;
    }
    internal void OnTreeChanged() { ReconcileHover(); Invalidate(); }
    internal void OnEligibilityChanged(Control control, bool eligible)
    {
        if (!eligible && _focused is { } focused && IsDescendantOrSelf(focused, control)) SetFocus(null);
        ReconcileHover();
    }
    private static bool IsDescendantOrSelf(Control node, Control ancestor)
    {
        for (Control? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    /// <summary>Restricts subsequent focus traversal to descendants of <paramref name="scopeRoot"/> until
    /// popped (dialog-style modal controls push their own subtree on mount and pop it on unmount).</summary>
    public void PushModalScope(Control scopeRoot)
    {
        _modalScopes.Add(scopeRoot ?? throw new ArgumentNullException(nameof(scopeRoot)));
        ReconcileHover();
    }
    /// <summary>Pops the most recently pushed modal scope, restoring focus traversal to the previous scope (or the whole tree, once none remain). A no-op when no scope is pushed.</summary>
    public void PopModalScope() { if (_modalScopes.Count > 0) { _modalScopes.RemoveAt(_modalScopes.Count - 1); ReconcileHover(); } }

    /// <summary>Moves focus to the next (or, if <paramref name="backward"/>, previous) focusable control within the current modal scope (see <see cref="PushModalScope"/>), wrapping around at either end. A no-op when nothing in scope is focusable.</summary>
    /// <param name="backward">Traverses in reverse order, e.g. for Shift+Tab.</param>
    public void FocusNext(bool backward = false)
    {
        var scope = _modalScopes.Count > 0 ? _modalScopes[^1] : _root;
        var candidates = new List<Control>();
        CollectFocusable(scope, candidates);
        if (candidates.Count == 0) return;
        var index = _focused is not null ? candidates.IndexOf(_focused) : -1;
        var next = backward
            ? candidates[(index <= 0 ? candidates.Count : index) - 1]
            : candidates[(index + 1) % candidates.Count];
        SetFocus(next);
    }
    private static void CollectFocusable(Control? node, List<Control> destination)
    {
        if (node is null || !node.IsVisible) return;
        if (node.Focusable && node.IsEnabled) destination.Add(node);
        foreach (var child in node.Children) CollectFocusable(child, destination);
    }

    /// <summary>Signals <see cref="RunAsync"/>'s loop to stop after the current event/frame, and wakes an in-flight terminal read that would otherwise block shutdown. Callable from any thread; idempotent - only the first call's <paramref name="exitCode"/> is kept.</summary>
    /// <param name="exitCode">The value <see cref="RunAsync"/> will return.</param>
    public void RequestExit(int exitCode = 0) { if (Interlocked.CompareExchange(ref _requestedExit, exitCode, int.MinValue) == int.MinValue) _exitSignal.Cancel(); }
    /// <summary>Marks the application dirty so the next frame-due tick redraws the whole tree. Cheap and idempotent; see <see cref="Control.Invalidate"/> for the per-control entry point that calls this.</summary>
    public void Invalidate() => _needsRedraw = true;
    /// <summary>Inserts <paramref name="text"/> into the scrollback above an inline viewport and redraws the application below it. Runs on the dispatcher.</summary>
    /// <param name="text">The styled text to write; a final line break is always added.</param>
    /// <param name="cancellationToken">Cancels the request before it runs.</param>
    /// <exception cref="InvalidOperationException">The application is not running, or its viewport is not <see cref="ViewportMode.Inline"/>.</exception>
    public ValueTask WriteAboveAsync(StyledText text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Dispatcher.InvokeAsync(() =>
        {
            var session = _session ?? throw new InvalidOperationException("WriteAbove requires a running application.");
            session.WriteAbove(text);
            if (_root is { } root) DrawIfNeeded(root, session, force: true);
            return ValueTask.CompletedTask;
        }, cancellationToken);
    }
    /// <summary>Inserts <paramref name="text"/> into the scrollback above an inline viewport using the default style; see <see cref="WriteAboveAsync(StyledText, CancellationToken)"/>.</summary>
    /// <param name="text">The text to write.</param>
    /// <param name="cancellationToken">Cancels the request before it runs.</param>
    public ValueTask WriteAboveAsync(string text, CancellationToken cancellationToken = default) => WriteAboveAsync(new StyledText(text), cancellationToken);
    private string? _title;
    /// <summary>The terminal window title. Setting it saves the terminal's current title the first time and restores it when the application exits; control characters are removed and the title is capped at 256 UTF-16 units. Safe from any thread; it takes effect on the dispatcher.</summary>
    public string? Title
    {
        get => _title;
        set
        {
            _title = value;
            var session = _session;
            if (session is null) return;
            if (Dispatcher.CheckAccess()) session.SetTitle(value);
            else _ = Dispatcher.PostAsync(() => session.SetTitle(value));
        }
    }
    /// <summary>Asks the terminal for a desktop notification (kitty, foot, Ghostty, WezTerm, iTerm2, Windows Terminal and ConEmu); see <see cref="TerminalSession.Notify"/>.</summary>
    /// <param name="title">The notification title.</param>
    /// <param name="body">The notification body.</param>
    /// <param name="cancellationToken">Cancels the request before it runs.</param>
    /// <returns>True if a notification sequence was sent; false when the terminal is not one of those, or no session is open.</returns>
    public async ValueTask<bool> NotifyAsync(string title, string body, CancellationToken cancellationToken = default)
    {
        var sent = false;
        await Dispatcher.InvokeAsync(() => { sent = _session?.Notify(title, body) ?? false; return ValueTask.CompletedTask; }, cancellationToken);
        return sent;
    }
    /// <summary>Shows progress in the terminal's tab or taskbar; see <see cref="TerminalSession.SetProgress"/>.</summary>
    /// <param name="state">The progress state; <see cref="TerminalProgressState.None"/> clears it.</param>
    /// <param name="percent">The completion, 0 to 100.</param>
    /// <param name="cancellationToken">Cancels the request before it runs.</param>
    /// <returns>True if a progress sequence was sent; false when the terminal does not support it, or no session is open.</returns>
    public async ValueTask<bool> SetProgressAsync(TerminalProgressState state, int percent = 0, CancellationToken cancellationToken = default)
    {
        var sent = false;
        await Dispatcher.InvokeAsync(() => { sent = _session?.SetProgress(state, percent) ?? false; return ValueTask.CompletedTask; }, cancellationToken);
        return sent;
    }
    /// <summary>Renders what the terminal currently shows (the front buffer of the most recent frame) as an SVG document. Runs on the dispatcher.</summary>
    /// <param name="options">Appearance options, or null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the request before it runs.</param>
    /// <returns>The SVG document; see <see cref="SvgExport.ToSvg(ReadOnlySpan{Cell}, Size, SvgExportOptions?)"/>.</returns>
    /// <exception cref="InvalidOperationException">The application is not running.</exception>
    public async ValueTask<string> CaptureSvgAsync(SvgExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        string? svg = null;
        await Dispatcher.InvokeAsync(() =>
        {
            var session = _session ?? throw new InvalidOperationException("CaptureSvgAsync requires a running application.");
            svg = SvgExport.ToSvg(session.CaptureFront(), options);
            return ValueTask.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        return svg!;
    }
    /// <summary>Hands the terminal to <paramref name="action"/>: stops reading input and drawing, unwinds the terminal modes in reverse order (see <see cref="TerminalSession.SuspendAsync"/>), returns the terminal to its
    /// original state, runs <paramref name="action"/>, then re-enters raw mode, re-enables the modes, and repaints the whole screen. The restore and the repaint happen even when <paramref name="action"/> throws or is
    /// canceled; the exception then reaches the caller. Use it to run an external editor or pager. <paramref name="action"/> runs on the dispatcher thread, so await rather than block; input typed
    /// while it runs belongs to whatever the action started and is not read here.</summary>
    /// <param name="action">Runs with the terminal released; receives <paramref name="cancellationToken"/> linked to the run's own cancellation.</param>
    /// <param name="cancellationToken">Passed to <paramref name="action"/>, and cancels the request if it has not started.</param>
    /// <returns>A task that completes once the terminal is restored and repainted.</returns>
    /// <exception cref="InvalidOperationException">The application is not running, or is already suspended.</exception>
    public ValueTask SuspendAsync(Func<CancellationToken, ValueTask> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Dispatcher.InvokeAsync(() => SuspendOnDispatcherAsync(action, cancellationToken), cancellationToken);
    }
    /// <summary>Stops the whole process like a shell does for Ctrl+Z: suspends as <see cref="SuspendAsync"/> does, stops the process group with SIGSTOP, and resumes with a full repaint once the shell continues the job
    /// (<c>fg</c>). Raw mode clears <c>ISIG</c>, so Ctrl+Z reaches the application as a key and nothing stops the process unless it calls this. SIGSTOP rather than SIGTSTP: the POSIX transports catch SIGTSTP.</summary>
    /// <param name="cancellationToken">Cancels the request if it has not started.</param>
    /// <returns>True when the process was stopped and has since been continued; false on Windows, which has no process groups, where nothing happens.</returns>
    /// <exception cref="InvalidOperationException">The application is not running, or is already suspended.</exception>
    public async ValueTask<bool> SuspendProcessAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows()) return false;
        var stopped = false;
        await SuspendAsync(_ => { stopped = ProcessGroupStopper(); return ValueTask.CompletedTask; }, cancellationToken);
        return stopped;
    }
    /// <summary>What <see cref="SuspendProcessAsync"/> calls to stop the process group; tests replace it so no signal is sent.</summary>
    internal Func<bool> ProcessGroupStopper { get; set; } = DotTui.Terminal.Native.ProcessGroup.TryStop;

    private sealed class SuspendGate
    {
        /// <summary>Completed by the event loop once it has stopped reading and drawing.</summary>
        public readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completed by the suspender once the terminal is back; releases the event loop.</summary>
        public readonly TaskCompletionSource Resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async ValueTask SuspendOnDispatcherAsync(Func<CancellationToken, ValueTask> action, CancellationToken cancellationToken)
    {
        var session = _session ?? throw new InvalidOperationException("SuspendAsync requires a running application.");
        var gate = new SuspendGate();
        if (Interlocked.CompareExchange(ref _suspendGate, gate, null) is not null) throw new InvalidOperationException("The application is already suspended.");
        try
        {
            if (!Volatile.Read(ref _loopActive)) throw new InvalidOperationException("SuspendAsync requires a running application.");
            // The loop must be parked before the terminal is released: an in-flight read would take the bytes the action's own child process is waiting for, and a frame would draw over it.
            try { _readCts?.Cancel(); }
            catch (ObjectDisposedException) { throw new InvalidOperationException("The application stopped running before it could be suspended."); }
            await gate.Paused.Task;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _runToken);
            await session.SuspendAsync(action, linked.Token);
        }
        finally
        {
            Volatile.Write(ref _suspendGate, null);
            try
            {
                Invalidate();
                if (_root is { } root && Volatile.Read(ref _loopActive)) DrawIfNeeded(root, session, force: true);
            }
            finally { gate.Resumed.TrySetResult(); }
        }
    }
    /// <summary>Registers <paramref name="work"/> as an owned background worker linked to the application's lifetime, returning once it has started - not once it completes. An unhandled exception is reported once via <see cref="ApplicationOptions.ReportException"/> on the dispatcher and then calls <see cref="RequestExit"/> with exit code 1. <see cref="RunAsync"/> awaits every registered worker (with a 5-second grace period) before returning.</summary>
    /// <param name="work">The worker; receives a token canceled when the application shuts down or <paramref name="cancellationToken"/> fires.</param>
    /// <param name="cancellationToken">Canceling this stops the worker; it does not affect the rest of the application.</param>
    /// <exception cref="ObjectDisposedException">The application has already been disposed.</exception>
    public ValueTask RunBackground(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_disposed) return ValueTask.FromException(new ObjectDisposedException(nameof(Application)));
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var task = Task.Run(async () => { try { await work(linked.Token).ConfigureAwait(false); } catch (Exception e) { await Dispatcher.InvokeAsync(() => { _options.ReportException?.Invoke(e); RequestExit(1); return ValueTask.CompletedTask; }); } finally { linked.Dispose(); } });
        _workers.Add(task); return ValueTask.CompletedTask;
    }
    private async Task ShutdownWorkers() { _lifetime.Cancel(); try { await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(5)); } catch { } }
    /// <summary>Idempotent shutdown: cancels every <see cref="RunBackground"/> worker and awaits them (the same grace period as <see cref="RunAsync"/>'s own cleanup), then disposes <see cref="Dispatcher"/>.</summary>
    public async ValueTask DisposeAsync() { if (_disposed) return; _disposed = true; _lifetime.Cancel(); await ShutdownWorkers(); await Dispatcher.DisposeAsync(); _lifetime.Dispose(); _exitSignal.Dispose(); }
}

/// <summary>The retained-mode identity: one node in the tree a running <see cref="DotTui.Application"/> mounts, owning its own children, layout, style and input handling, and drawing through the same <see cref="Frame"/> the immediate-mode widgets use rather than reimplementing rendering.</summary>
public abstract class Control
{
    [ThreadStatic] private static int t_arrangeDepth;
    private readonly List<Control> _children = [];
    private Application? _application;
    private bool _isVisible = true, _isEnabled = true, _isHitTestVisible = true;
    private bool _isDetaching;
    private List<Func<IDisposable>>? _bindingFactories;
    private List<IDisposable>? _activeBindings;
    private bool _bindingsActive;
    /// <summary>Optional sibling-unique identity used for lookup and focus restoration - never layout or rendering.</summary>
    public string? Id { get; init; }
    /// <summary>Optional semantic metadata (role, accessible name, description, value) for accessibility tooling and <c>TestApplication.CaptureSemantics</c>; null for controls that have none.</summary>
    public AccessibilityInfo? Accessibility { get; set; }
    /// <summary>Entries of the context menu to open for this control: on a right-button press over it (or a descendant with none of its own) and on Shift+F10 while it (or a descendant) has focus. Null or empty means no menu.</summary>
    public IReadOnlyList<MenuItem>? ContextMenuItems { get; set; }
    /// <summary>True for a key press that activates a button-like control: Enter, Space, or a typed space (a real terminal delivers Space as text, which the application turns into a character key).</summary>
    /// <param name="e">The key event.</param>
    protected static bool IsActivationKey(KeyEvent e) =>
        e.Action == KeyAction.Press && (e.Key is Key.Enter or Key.Space
            || (e.Key == Key.Character && e.Text == " " && !e.Modifiers.HasFlag(KeyModifiers.Control) && !e.Modifiers.HasFlag(KeyModifiers.Alt)));
    /// <summary>This control's parent, or null for a root/unattached control.</summary>
    public Control? Parent { get; private set; }
    /// <summary>This control's children, in render/layout order.</summary>
    public IReadOnlyList<Control> Children => _children;
    /// <summary>Flex sizing/spacing hints consulted by container controls such as <see cref="Column"/>, <see cref="Row"/> and <see cref="FlexArrange"/>.</summary>
    public LayoutStyle LayoutStyle { get => _layoutStyle; set { _layoutStyle = value; BumpSubtreeVersion(); } }
    private LayoutStyle _layoutStyle = new();
    private long _subtreeVersion;
    /// <summary>A counter that grows whenever this control or anything below it may have changed in a way that affects its size: <see cref="Invalidate"/> on it or a descendant, a child added or removed anywhere beneath it, an <see cref="IsVisible"/> change and a new <see cref="LayoutStyle"/>. Containers that cache measurements (a virtualising <see cref="ScrollView"/>) key them on it.</summary>
    internal long SubtreeVersion => Interlocked.Read(ref _subtreeVersion);
    /// <summary>The mounted application's <see cref="Application.LayoutEpoch"/>, or 0 while the control is not mounted.</summary>
    internal int ApplicationLayoutEpoch => _application?.LayoutEpoch ?? 0;
    /// <summary>Increments <see cref="SubtreeVersion"/> on this control and every ancestor.</summary>
    internal void BumpSubtreeVersion() { for (var c = this; c is not null; c = c.Parent) Interlocked.Increment(ref c._subtreeVersion); }
    /// <summary>Style overrides applied on top of whatever this control renders.</summary>
    public StylePatch StylePatch { get; set; }
    /// <summary>Whether this control (and its subtree) renders and participates in layout/hit-testing.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            if (!value) _application?.OnControlDetaching(this);
            _isVisible = value;
            Invalidate();
            _application?.OnEligibilityChanged(this, value && _isEnabled && _isHitTestVisible);
        }
    }
    /// <summary>Binds <see cref="IsVisible"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly BindableProperty<Control, bool> IsVisibleProperty = new(static (c, v) => c.IsVisible = v);
    /// <summary>Whether this control accepts input; a disabled control is skipped by <see cref="Application.FocusNext"/>.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            if (!value) _application?.OnControlDetaching(this);
            _isEnabled = value;
            Invalidate();
            _application?.OnEligibilityChanged(this, value && _isVisible && _isHitTestVisible);
        }
    }
    /// <summary>Binds <see cref="IsEnabled"/>; see <see cref="BindableProperty{TOwner,TValue}"/>.</summary>
    public static readonly BindableProperty<Control, bool> IsEnabledProperty = new(static (c, v) => c.IsEnabled = v);
    /// <summary>Whether this control and its descendants participate in pointer hit-testing.</summary>
    public bool IsHitTestVisible
    {
        get => _isHitTestVisible;
        set
        {
            if (_isHitTestVisible == value) return;
            if (!value) _application?.OnControlDetaching(this);
            _isHitTestVisible = value;
            Invalidate();
            _application?.OnEligibilityChanged(this, value && _isVisible && _isEnabled);
        }
    }
    /// <summary>Whether this control can receive keyboard focus.</summary>
    public bool Focusable { get; set; }
    /// <summary>Whether this control wants key-release events (<see cref="KeyAction.Release"/>, reported when <see cref="KittyKeyboardFlags.ReportEventTypes"/> is on). Releases are delivered only along the focus chain's controls that set this; every other control, and every application fallback (focus traversal, context menu, Escape closing an overlay, <see cref="Keymap"/>), sees presses and repeats only. Off by default.</summary>
    public bool WantsKeyRelease { get; init; }
    /// <summary>Reserved for future explicit focus-order control; not yet consulted by <see cref="Application.FocusNext"/>, which currently walks tree order.</summary>
    public int TabIndex { get; set; }
    /// <summary>This control's arranged rectangle, set by <see cref="Arrange"/>.</summary>
    public Rect Bounds { get; private set; }
    /// <summary>Appends <paramref name="child"/> as the last child, attaching it immediately if this control is already mounted.</summary>
    /// <param name="child">The control to add; must not already have a parent.</param>
    /// <exception cref="InvalidOperationException"><paramref name="child"/> already has a parent, or its <see cref="Key"/> collides with an existing sibling's.</exception>
    public void Add(Control child) { ArgumentNullException.ThrowIfNull(child); if (child.Parent is not null) throw new InvalidOperationException("A control can have only one parent."); if (child.Id is not null && _children.Any(c => c.Id == child.Id)) throw new InvalidOperationException("Sibling keys must be unique."); child.Parent = this; _children.Add(child); BumpSubtreeVersion(); if (_application is not null) child.Attach(_application, this); _application?.OnTreeChanged(); }
    /// <summary>Detaches and removes <paramref name="child"/>, if present.</summary>
    /// <param name="child">The child to remove.</param>
    public void Remove(Control child) { if (_children.Contains(child)) { _application?.OnControlDetaching(child); _children.Remove(child); BumpSubtreeVersion(); child.Detach(); child.Parent = null; _application?.OnTreeChanged(); } }
    /// <summary>Computes this control's desired size within <paramref name="available"/> by delegating to <see cref="MeasureCore"/>.</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>The control's desired size.</returns>
    public DesiredSize Measure(MeasureConstraint available) => MeasureCore(available);
    /// <summary>Sets <see cref="Bounds"/> and delegates to <see cref="ArrangeCore"/> to position children. Recursion beyond 256 levels (a cyclic or pathological tree) throws instead of overflowing the stack.</summary>
    /// <param name="bounds">The rectangle this control occupies.</param>
    /// <exception cref="LayoutDepthExceededException">The arrange recursion exceeded 256 levels.</exception>
    public void Arrange(Rect bounds)
    {
        if (++t_arrangeDepth > 256) { t_arrangeDepth--; throw new LayoutDepthExceededException(); }
        try { Bounds = bounds; ArrangeCore(bounds); }
        finally { t_arrangeDepth--; }
        if (t_arrangeDepth == 0) _application?.ReconcileHover();
    }
    /// <summary>Renders this control (via <see cref="RenderCore"/>) and then every visible child, in order. A no-op when <see cref="IsVisible"/> is false or <see cref="Bounds"/> is empty.</summary>
    /// <param name="frame">The frame to render into.</param>
    public void Render(Frame frame) { if (!IsVisible || Bounds.IsEmpty) return; RenderCore(frame); RenderChildren(frame); }
    /// <summary>Renders every visible child, in order, after <see cref="RenderCore"/> has drawn this control. Override to change how the subtree is drawn, typically to render children through <see cref="Frame.Clipped"/> so they cannot paint outside a viewport or to skip children that are known to be off screen; call <c>base.RenderChildren</c> with the frame to keep the default walk. The frame is borrowed: use it only for the duration of the call.</summary>
    /// <param name="frame">The frame to render children into.</param>
    protected virtual void RenderChildren(Frame frame) { for (var i = 0; i < _children.Count; i++) { var c = _children[i]; if (c.IsVisible) c.Render(frame); } }
    /// <summary>Lets a container claim a point inside its bounds for itself before any child is hit-tested, for an area its children are not drawn in (a scroll view's padding and scrollbar, say). The default claims nothing.</summary>
    /// <param name="point">A point inside <see cref="Bounds"/>.</param>
    internal virtual bool CapturesPointAt(Point point) => false;
    /// <summary>Walks the arranged tree in reverse child order (later/topmost children win, matching
    /// Overlay z-order-by-insertion) and returns the topmost enabled, visible, hit-test-visible control
    /// whose bounds contain <paramref name="point"/>, or null if nothing was hit.</summary>
    public Control? HitTest(Point point)
    {
        if (!IsVisible || !IsEnabled || !IsHitTestVisible || _isDetaching || !Bounds.Contains(point)) return null;
        if (CapturesPointAt(point)) return this;
        for (var i = _children.Count - 1; i >= 0; i--) { var hit = _children[i].HitTest(point); if (hit is not null) return hit; }
        return this;
    }
    /// <param name="app">The application to attach to.</param>
    internal void AttachForTesting(Application app) => Attach(app, null);
    /// <summary>Test-only counterpart to <see cref="AttachForTesting"/>.</summary>
    internal void DetachForTesting() => Detach();
    /// <summary>Marks the application dirty so the next frame-due tick repaints. Cheap/idempotent to call
    /// from any input handler or state change; rendering always redraws the whole tree (diffing happens
    /// below, in AnsiEncoder), so no finer-grained invalidation kind is tracked per control.</summary>
    protected internal void Invalidate() { BumpSubtreeVersion(); _application?.Invalidate(); }
    /// <summary>Registers a binding to be created while this control is mounted. The factory runs immediately if the control is already mounted (on the caller's thread, which must then be the dispatcher thread), and again on every remount; the returned disposable is disposed on unmount.</summary>
    /// <param name="factory">Creates the binding; exceptions propagate unchanged.</param>
    internal void AddBinding(Func<IDisposable> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        (_bindingFactories ??= []).Add(factory);
        if (_bindingsActive) (_activeBindings ??= []).Add(factory());
    }
    private void ActivateBindings()
    {
        if (_bindingsActive) return;
        _bindingsActive = true;
        if (_bindingFactories is null) return;
        _activeBindings ??= [];
        foreach (var factory in _bindingFactories.ToArray()) _activeBindings.Add(factory());
    }
    private void DeactivateBindings()
    {
        if (_activeBindings is not null)
        {
            for (var i = _activeBindings.Count - 1; i >= 0; i--) _activeBindings[i].Dispose();
            _activeBindings.Clear();
        }
        _bindingsActive = false;
    }
    /// <summary>Routes every drag, move and release to this control, wherever the pointer is, until the button is released, the control is detached or <see cref="ReleasePointer"/> is called. Call it from the handler of a press.</summary>
    protected void CapturePointer() => _application?.CapturePointer(this);
    /// <summary>Ends a <see cref="CapturePointer"/> held by this control.</summary>
    protected void ReleasePointer() => _application?.ReleasePointer(this);
    /// <summary>Resolves <paramref name="token"/> against the mounted application's <see cref="Application.Theme"/> (<see cref="DotTui.Styling.Theme.Dark"/> when detached), then applies this control's own <see cref="Style"/> patch on top, so a per-control override always wins.</summary>
    /// <param name="token">The semantic token to resolve.</param>
    /// <returns>The resolved style.</returns>
    protected Style ThemeStyle(ThemeToken token) => StylePatch.Apply((_application?.Theme ?? DotTui.Styling.Theme.Dark).Resolve(token));
    /// <summary>The same as <see cref="ThemeStyle(ThemeToken)"/>, layered over <paramref name="baseStyle"/>.</summary>
    /// <param name="token">The semantic token to resolve.</param>
    /// <param name="baseStyle">The style to layer the token over.</param>
    /// <returns>The resolved style.</returns>
    protected Style ThemeStyle(ThemeToken token, Style baseStyle) => StylePatch.Apply((_application?.Theme ?? DotTui.Styling.Theme.Dark).Resolve(token, baseStyle));
    /// <summary>The raw <see cref="StylePatch"/> the current theme defines for <paramref name="token"/>, for widgets that overlay a style onto existing cells rather than replacing it.</summary>
    /// <param name="token">The semantic token to look up.</param>
    /// <returns>The token's patch, or an empty patch.</returns>
    protected StylePatch ThemePatch(ThemeToken token) => (_application?.Theme ?? DotTui.Styling.Theme.Dark).GetPatch(token);
    /// <summary>True when this control or one of its descendants holds keyboard focus.</summary>
    protected bool IsFocusWithin
    {
        get
        {
            for (var current = _application?.FocusedControl; current is not null; current = current.Parent)
                if (ReferenceEquals(current, this)) return true;
            return false;
        }
    }
    /// <summary>Preview/tunnel pass, root-to-target, run before the target's own OnKey and before bubbling.
    /// Return true to stop further dispatch (including bubbling).</summary>
    protected internal virtual bool OnPreviewKey(KeyEvent e) => false;
    /// <summary>Bubble pass, target-to-root. The focused control (or hit-tested control for pointer-
    /// originated commands) sees this first; returning false lets the event bubble to Parent.</summary>
    protected internal virtual bool OnKey(KeyEvent e) => false;
    /// <summary>Bubble pass for pointer events: the hit-tested control sees this first, then its ancestors. Returning true stops further dispatch.</summary>
    protected internal virtual bool OnMouse(MouseEvent e) => false;
    /// <summary>Bubble pass for a bracketed paste, target-to-root. A control that wants the paste as one block (for example a terminal forwarding it to a child process) returns true; otherwise the paste is delivered as typed text.</summary>
    /// <param name="text">The pasted text.</param>
    /// <returns>True to stop further dispatch.</returns>
    protected internal virtual bool OnPaste(string text) => false;
    /// <summary>Called when this control or a descendant becomes the pointer target.</summary>
    protected internal virtual void OnPointerEnter(MouseEvent e) { }
    /// <summary>Called when this control or a descendant stops being the pointer target.</summary>
    protected internal virtual void OnPointerLeave(MouseEvent e) { }
    /// <summary>Called when this control becomes the application's focused control.</summary>
    protected internal virtual void OnFocusGained() { }
    /// <summary>Called when this control stops being the application's focused control (including when it is detached while focused).</summary>
    protected internal virtual void OnFocusLost() { }
    /// <summary>Override to compute a custom desired size; the default fills all of <paramref name="available"/> (or 0 on an unconstrained axis).</summary>
    /// <param name="available">The space the parent can offer.</param>
    /// <returns>This control's desired size.</returns>
    protected virtual DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 0, available.MaxHeight ?? 0);
    /// <summary>Default: pass this control's own bounds through to every visible child unchanged (correct
    /// for transparent wrappers like Component). Layout containers (Column/Row/Grid/Overlay/Dock) override
    /// this to compute per-child rectangles and call child.Arrange(childRect) themselves.</summary>
    protected virtual void ArrangeCore(Rect bounds) { for (var i = 0; i < _children.Count; i++) { var c = _children[i]; if (c.IsVisible) c.Arrange(bounds); } }
    /// <summary>Override to draw this control's own content into <paramref name="frame"/>, before its children render. The default draws nothing.</summary>
    /// <param name="frame">The frame to render into.</param>
    protected virtual void RenderCore(Frame frame) { }
    internal void Attach(Application app, Control? parent)
    {
        _isDetaching = false;
        _application = app; Parent = parent;
        OnMounted();
        ActivateBindings();
        foreach (var c in _children) if (!c.IsAttached) c.Attach(app, this);
        app.OnTreeChanged();
    }
    internal void Detach()
    {
        var owner = _application;
        if (owner is null) return;
        _isDetaching = true;
        owner.OnControlDetaching(this);
        owner.OnEligibilityChanged(this, false);
        foreach (var c in _children.ToArray()) c.Detach();
        DeactivateBindings();
        OnUnmounted();
        _application = null;
        owner.OnTreeChanged();
    }
    internal bool IsAttached => _application is not null;
    internal bool IsAttachedTo(Application application) => ReferenceEquals(_application, application);
    internal void UpdatePointerOver(bool isOver, MouseEvent e)
    {
        if (IsPointerOver == isOver) return;
        IsPointerOver = isOver;
        if (isOver) OnPointerEnter(e); else OnPointerLeave(e);
    }
    /// <summary>Whether this control or one of its descendants is under the pointer.</summary>
    public bool IsPointerOver { get; private set; }
    internal void ClearPointerOverWithoutNotification() => IsPointerOver = false;
    /// <summary>Drops a reference to a child this control's own Detach() loop already detached, without
    /// re-invoking Detach()/OnUnmounted() on it a second time. Used by Component.OnUnmounted to remove its
    /// stale content reference so a subsequent remount does not compound duplication.</summary>
    protected void RemoveDetachedChild(Control child) { if (_children.Remove(child)) BumpSubtreeVersion(); }
    /// <summary>Override to run setup once this control's own <see cref="Application"/>/<see cref="Parent"/> are set.</summary>
    protected virtual void OnMounted() { }
    /// <summary>Override to run teardown when this control is detached.</summary>
    protected virtual void OnUnmounted() { }
    /// <summary>The application this control is mounted under.</summary>
    protected Application Application => _application ?? throw new InvalidOperationException("Control is not mounted.");
}
/// <summary>Base for components that build their subtree once from typed state rather than composing it inline: <see cref="CreateContent"/> runs once on mount, and resources registered via <see cref="Own{T}"/> are disposed, in reverse registration order, on unmount.</summary>
public abstract class Component : Control
{
    private readonly List<IDisposable> _owned = []; private Control? _content;
    /// <summary>Builds this component's retained subtree once, on mount. The returned control becomes this component's sole child.</summary>
    /// <returns>The subtree to mount as this component's content.</returns>
    protected abstract Control CreateContent();
    /// <summary>Registers <paramref name="resource"/> for disposal, in reverse registration order, when this component unmounts.</summary>
    /// <param name="resource">The resource to own.</param>
    /// <returns><paramref name="resource"/>, unchanged, for fluent assignment.</returns>
    protected T Own<T>(T resource) where T : IDisposable { _owned.Add(resource); return resource; }
    /// <summary>Builds and mounts this component's content via <see cref="CreateContent"/>.</summary>
    protected override void OnMounted() { _content = CreateContent(); Add(_content); }
    /// <summary>Disposes every resource registered via <see cref="Own{T}"/>, in reverse order, then drops the content reference built by <see cref="OnMounted"/>.</summary>
    protected override void OnUnmounted() { foreach (var resource in Enumerable.Reverse(_owned)) resource.Dispose(); _owned.Clear(); if (_content is not null) { RemoveDetachedChild(_content); _content = null; } }
}
/// <summary>A typed, dispatcher-owned observable value: unowned until the first <see cref="Binding.Create{TSource,TValue}(State{TSource},Func{TSource,TValue},Action{TValue})"/> attaches it to a dispatcher, after which every <see cref="Value"/> write must happen on that same dispatcher, whether or not anything is currently subscribed.</summary>
public sealed class State<T> : IObservableValue
{
    private T _value; private Dispatcher? _owner; private event Action<T>? Changed; private Action? _dependents;
    /// <summary>Creates an unowned state, usable before any control is mounted.</summary>
    /// <param name="value">The initial value.</param>
    public State(T value) => _value = value;
    /// <summary>The current value. Reading it inside a <see cref="Computed{T}"/> evaluation records this state as a dependency. Setting it to a value equal to the current one is a no-op; otherwise every subscriber added via a <see cref="Binding.Create{TSource,TValue}(State{TSource},Func{TSource,TValue},Action{TValue})"/> binding is notified synchronously, and dependent <see cref="Computed{T}"/> values are refreshed once the notification completes.</summary>
    /// <exception cref="InvalidOperationException">This state is already owned by a dispatcher and the calling thread is not that dispatcher.</exception>
    public T Value
    {
        get { DependencyTracker.Record(this); return _value; }
        set
        {
            if (_owner is not null && !_owner.CheckAccess()) throw new InvalidOperationException("State mutation must run on its owning dispatcher.");
            if (EqualityComparer<T>.Default.Equals(_value, value)) return;
            _value = value;
            var saved = DependencyTracker.BeginPropagation(); var completed = false;
            try { _dependents?.Invoke(); Changed?.Invoke(value); completed = true; }
            finally { DependencyTracker.EndPropagation(saved, completed); }
        }
    }
    internal void Attach(Dispatcher dispatcher) { if (_owner is not null && !ReferenceEquals(_owner, dispatcher)) throw new InvalidOperationException("State already belongs to another dispatcher."); _owner = dispatcher; }
    internal void Subscribe(Action<T> callback) => Changed += callback; internal void Unsubscribe(Action<T> callback) => Changed -= callback;
    int IObservableValue.Level => 0;
    void IObservableValue.Attach(Dispatcher dispatcher) => Attach(dispatcher);
    void IObservableValue.Subscribe(Action changed) => _dependents += changed;
    void IObservableValue.Unsubscribe(Action changed) => _dependents -= changed;
}
/// <summary>A value other values can depend on: <see cref="State{T}"/> and <see cref="Computed{T}"/>.</summary>
internal interface IObservableValue
{
    /// <summary>Topological depth: 0 for a state, one more than the deepest dependency for a computed value.</summary>
    int Level { get; }
    void Attach(Dispatcher dispatcher);
    void Subscribe(Action changed);
    void Unsubscribe(Action changed);
}
/// <summary>A <see cref="Computed{T}"/> the tracker can refresh once a propagation completes.</summary>
internal interface IRefreshable
{
    int Level { get; }
    void Refresh();
}
/// <summary>Per-thread dependency recording and glitch-free propagation for <see cref="Computed{T}"/>. A propagation starts when a source notifies; dirtied computed values queue here and are refreshed lowest level first when the outermost propagation ends, so each recomputes at most once per source change.</summary>
internal static class DependencyTracker
{
    [ThreadStatic] private static List<IObservableValue>? t_reads;
    [ThreadStatic] private static List<IRefreshable>? t_pending;
    [ThreadStatic] private static int t_depth;

    internal static void Record(IObservableValue value)
    {
        var reads = t_reads; if (reads is null) return;
        foreach (var read in reads) if (ReferenceEquals(read, value)) return;
        reads.Add(value);
    }
    /// <summary>Starts recording reads into <paramref name="reads"/>; returns the previous recording target for <see cref="EndRecording"/>.</summary>
    internal static List<IObservableValue>? BeginRecording(List<IObservableValue> reads) { var previous = t_reads; t_reads = reads; return previous; }
    internal static void EndRecording(List<IObservableValue>? previous) => t_reads = previous;

    internal static void Enqueue(IRefreshable node) => (t_pending ??= []).Add(node);
    /// <summary>Opens a propagation and suspends read recording, so notification callbacks never record into an unrelated evaluation.</summary>
    internal static List<IObservableValue>? BeginPropagation() { var saved = t_reads; t_reads = null; t_depth++; return saved; }
    /// <summary>Closes a propagation. The outermost one refreshes every queued computed value; a failure there is rethrown only when the notification itself completed (otherwise the original exception wins).</summary>
    internal static void EndPropagation(List<IObservableValue>? saved, bool completed)
    {
        if (t_depth > 1) { t_depth--; t_reads = saved; return; }
        Exception? failure = null;
        try
        {
            var pending = t_pending;
            while (pending is { Count: > 0 })
            {
                var next = 0;
                for (var i = 1; i < pending.Count; i++) if (pending[i].Level < pending[next].Level) next = i;
                var node = pending[next]; pending.RemoveAt(next);
                try { node.Refresh(); } catch (Exception ex) { failure ??= ex; }
            }
        }
        finally { t_depth = 0; t_reads = saved; }
        if (failure is not null && completed) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
/// <summary>A lazily evaluated value derived from <see cref="State{T}"/> and other <see cref="Computed{T}"/> values. Whatever the compute function reads while it runs is recorded as its dependency set, which is re-diffed on every recompute. When a dependency changes the value is refreshed once the change has fully propagated, and subscribers (see <see cref="Binding.Create{TSource,TValue}(Computed{TSource},Func{TSource,TValue},Action{TValue})"/>) are notified only if the result differs per the comparer. It subscribes to its dependencies until disposed. Once attached to a dispatcher by a binding, it and its dependencies are dispatcher-owned: <see cref="Value"/> must be read on that dispatcher.</summary>
/// <typeparam name="T">The computed value type.</typeparam>
public sealed class Computed<T> : IObservableValue, IRefreshable, IDisposable
{
    private readonly Func<T> _compute;
    private readonly IEqualityComparer<T> _comparer;
    private readonly Action _onDependencyChanged;
    private List<IObservableValue> _dependencies = [], _recording = [];
    private Action? _subscribers;
    private Dispatcher? _owner;
    private T _value = default!;
    private int _level = 1;
    private bool _hasValue, _dirty, _queued, _evaluating, _disposed;

    /// <summary>Creates a computed value; nothing runs until <see cref="Value"/> is first read.</summary>
    /// <param name="compute">Derives the value; every <see cref="State{T}"/> or <see cref="Computed{T}"/> it reads becomes a dependency. It should be free of side effects.</param>
    /// <param name="comparer">Decides whether a recomputed value counts as changed; defaults to <see cref="EqualityComparer{T}.Default"/>.</param>
    public Computed(Func<T> compute, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(compute);
        _compute = compute; _comparer = comparer ?? EqualityComparer<T>.Default; _onDependencyChanged = OnDependencyChanged;
    }

    /// <summary>The current value, evaluating it first if it has never been read or a dependency changed. Reading it inside another <see cref="Computed{T}"/> evaluation records it as a dependency.</summary>
    /// <exception cref="InvalidOperationException">The compute function (directly or through other computed values) reads this value, or the value is dispatcher-owned and the calling thread is not that dispatcher.</exception>
    /// <exception cref="ObjectDisposedException">The value has been disposed.</exception>
    public T Value
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_owner is not null && !_owner.CheckAccess()) throw new InvalidOperationException("Computed access must run on its owning dispatcher.");
            if (_evaluating) throw new InvalidOperationException("Computed dependency cycle detected.");
            if (!_hasValue || _dirty) Recompute();
            DependencyTracker.Record(this);
            return _value;
        }
    }

    /// <summary>Unsubscribes from every dependency. Idempotent; reading <see cref="Value"/> afterwards throws.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var dependency in _dependencies) dependency.Unsubscribe(_onDependencyChanged);
        _dependencies.Clear(); _subscribers = null;
    }

    internal void Attach(Dispatcher dispatcher)
    {
        if (_owner is not null && !ReferenceEquals(_owner, dispatcher)) throw new InvalidOperationException("Computed already belongs to another dispatcher.");
        _owner = dispatcher;
        foreach (var dependency in _dependencies) dependency.Attach(dispatcher);
    }
    internal void Subscribe(Action changed) => _subscribers += changed;
    internal void Unsubscribe(Action changed) => _subscribers -= changed;
    int IObservableValue.Level => _level;
    int IRefreshable.Level => _level;
    void IObservableValue.Attach(Dispatcher dispatcher) => Attach(dispatcher);
    void IObservableValue.Subscribe(Action changed) => Subscribe(changed);
    void IObservableValue.Unsubscribe(Action changed) => Unsubscribe(changed);
    void IRefreshable.Refresh() { _queued = false; if (_dirty && !_disposed) Recompute(); }

    private void OnDependencyChanged()
    {
        if (_disposed) return;
        _dirty = true;
        if (_queued) return;
        _queued = true; DependencyTracker.Enqueue(this);
    }

    private void Recompute()
    {
        _recording.Clear();
        _evaluating = true;
        var previous = DependencyTracker.BeginRecording(_recording);
        T result = default!; var succeeded = false;
        try { result = _compute(); succeeded = true; }
        finally
        {
            DependencyTracker.EndRecording(previous);
            _evaluating = false;
            Rediff();
            // A failed evaluation stays dirty so the next read or dependency change retries it.
            _dirty = !succeeded;
        }
        var changed = _hasValue && !_comparer.Equals(_value, result);
        _value = result; _hasValue = true;
        if (changed && _subscribers is not null) Notify();
    }

    private void Rediff()
    {
        var old = _dependencies; var current = _recording;
        var level = 0;
        foreach (var dependency in old) if (!ContainsReference(current, dependency)) dependency.Unsubscribe(_onDependencyChanged);
        foreach (var dependency in current)
        {
            if (!ContainsReference(old, dependency))
            {
                if (_owner is not null) dependency.Attach(_owner);
                dependency.Subscribe(_onDependencyChanged);
            }
            if (dependency.Level > level) level = dependency.Level;
        }
        _level = level + 1;
        _dependencies = current; _recording = old;
    }

    private static bool ContainsReference(List<IObservableValue> list, IObservableValue value)
    {
        foreach (var item in list) if (ReferenceEquals(item, value)) return true;
        return false;
    }

    private void Notify()
    {
        var saved = DependencyTracker.BeginPropagation(); var completed = false;
        try { _subscribers?.Invoke(); completed = true; }
        finally { DependencyTracker.EndPropagation(saved, completed); }
    }
}
/// <summary>Factory for one-way bindings from a <see cref="State{T}"/> to a property or control, using typed bindings (no string property names or reflection).</summary>
public static class Binding
{
    /// <summary>Applies <c>apply(map(value))</c> immediately with <paramref name="source"/>'s current value, then again every time it changes to a value not equal to the previous one, until disposed. Must run on a dispatcher thread (see <see cref="Dispatcher.Current"/>); attaches <paramref name="source"/> to that dispatcher if it is not already owned.</summary>
    /// <param name="source">The observed state.</param>
    /// <param name="map">Projects the state's value to the bound value.</param>
    /// <param name="apply">Consumes the projected value.</param>
    /// <returns>Disposing unsubscribes; disposal is idempotent.</returns>
    /// <exception cref="InvalidOperationException">Called off a dispatcher thread, or <paramref name="source"/> is already owned by a different dispatcher.</exception>
    public static IDisposable Create<TSource, TValue>(State<TSource> source, Func<TSource, TValue> map, Action<TValue> apply)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(map); ArgumentNullException.ThrowIfNull(apply);
        var dispatcher = Dispatcher.Current ?? throw new InvalidOperationException("Binding.Create must run on a dispatcher thread.");
        source.Attach(dispatcher);
        var previous = source.Value; apply(map(previous));
        Action<TSource> changed = _ => { var value = source.Value; if (EqualityComparer<TSource>.Default.Equals(previous, value)) return; previous = value; apply(map(value)); };
        source.Subscribe(changed);
        return new DelegateDisposable(() => source.Unsubscribe(changed));
    }
    /// <summary>Applies <c>apply(map(value))</c> immediately with <paramref name="source"/>'s current value, then again every time it recomputes to a value not equal to the previous one, until disposed. Must run on a dispatcher thread; attaches <paramref name="source"/> (and its dependencies) to that dispatcher.</summary>
    /// <param name="source">The observed computed value.</param>
    /// <param name="map">Projects the computed value to the bound value.</param>
    /// <param name="apply">Consumes the projected value.</param>
    /// <returns>Disposing unsubscribes; disposal is idempotent.</returns>
    /// <exception cref="InvalidOperationException">Called off a dispatcher thread, or <paramref name="source"/> is already owned by a different dispatcher.</exception>
    public static IDisposable Create<TSource, TValue>(Computed<TSource> source, Func<TSource, TValue> map, Action<TValue> apply)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(map); ArgumentNullException.ThrowIfNull(apply);
        var dispatcher = Dispatcher.Current ?? throw new InvalidOperationException("Binding.Create must run on a dispatcher thread.");
        source.Attach(dispatcher);
        var previous = source.Value; apply(map(previous));
        Action changed = () => { var value = source.Value; if (EqualityComparer<TSource>.Default.Equals(previous, value)) return; previous = value; apply(map(value)); };
        source.Subscribe(changed);
        return new DelegateDisposable(() => source.Unsubscribe(changed));
    }
    internal static IDisposable CreateTwoWay<TOwner, TSource, TValue>(TOwner control, TwoWayBindableProperty<TOwner, TValue> property, State<TSource> source, Func<TSource, TValue> toTarget, Func<TValue, TSource> toSource) where TOwner : Control
    {
        var dispatcher = Dispatcher.Current ?? throw new InvalidOperationException("Binding.Create must run on a dispatcher thread.");
        source.Attach(dispatcher);
        Action<TValue> fromTarget = value => source.Value = toSource(value);
        Action<TSource> fromSource = _ =>
        {
            var target = toTarget(source.Value);
            property.SetValue(control, target);
            var actual = property.GetValue(control);
            // A control that coerces the applied value raises its change event only when its own value changes; write the coerced value back even when it did not.
            if (!EqualityComparer<TValue>.Default.Equals(actual, target)) source.Value = toSource(actual);
            control.Invalidate();
        };
        property.Subscribe(control, fromTarget);
        source.Subscribe(fromSource);
        fromSource(source.Value);
        return new DelegateDisposable(() => { source.Unsubscribe(fromSource); property.Unsubscribe(control, fromTarget); });
    }
    internal sealed class DelegateDisposable(Action dispose) : IDisposable { private int _done; public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) dispose(); } }
}
/// <summary>A named, reentrancy-guarded action bindable to a <see cref="Button"/> or a <see cref="Keymap"/> chord.</summary>
public sealed class Command
{
    private int _running;
    /// <summary>Stable identifier, e.g. for keymap/command-palette lookup.</summary>
    public string Id { get; }
    /// <summary>Human-readable name; defaults to <see cref="Id"/>.</summary>
    public string DisplayName { get; }
    /// <summary>Optional gate checked before every execution; null means always executable.</summary>
    public Func<bool>? CanExecute { get; }
    /// <summary>The action run by <see cref="TryExecuteAsync"/>.</summary>
    public Func<CancellationToken, ValueTask> Execute { get; }
    /// <summary>Creates a command.</summary>
    /// <param name="id">Stable identifier; see <see cref="Id"/>.</param>
    /// <param name="execute">Runs when the command is executed.</param>
    /// <param name="displayName">Human-readable name; defaults to <paramref name="id"/>.</param>
    /// <param name="canExecute">Optional gate checked before every execution.</param>
    public Command(string id, Func<CancellationToken, ValueTask> execute, string? displayName = null, Func<bool>? canExecute = null) { Id = id; DisplayName = displayName ?? id; Execute = execute; CanExecute = canExecute; }
    /// <summary>Runs <see cref="Execute"/> if <see cref="CanExecute"/> allows it and the command is not already running; concurrent calls while running are dropped rather than queued.</summary>
    /// <param name="token">Forwarded to <see cref="Execute"/>.</param>
    /// <returns>True if the command actually ran.</returns>
    public async ValueTask<bool> TryExecuteAsync(CancellationToken token = default) { if (CanExecute is not null && !CanExecute()) return false; if (Interlocked.Exchange(ref _running, 1) != 0) return false; try { await Execute(token); return true; } finally { Volatile.Write(ref _running, 0); } }
}

/// <summary>Shared main-axis distribution for Column/Row: reuses <see cref="Layout.Split"/> (not a
/// reimplementation) with a per-child Constraint derived from LayoutStyle - an explicit Width/Height is
/// Length, a positive FlexGrow is Fill(weight), otherwise the child's own measured desired size is used
/// as a fixed Length (CSS-flexbox-style "flex-grow:0 sizes to content").</summary>
internal static class FlexArrange
{
    private static MeasureConstraint Deflate(MeasureConstraint available, Insets insets) =>
        insets == default
            ? available
            : new MeasureConstraint(
                available.MaxWidth is { } w ? Math.Max(0, w - insets.Horizontal) : null,
                available.MaxHeight is { } h ? Math.Max(0, h - insets.Vertical) : null);

    public static DesiredSize Measure(Control container, Axis axis, MeasureConstraint available)
    {
        var padding = container.LayoutStyle.Padding;
        var inner = Deflate(available, padding);
        double main = 0, cross = 0;
        var children = container.Children;
        for (var i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (!c.IsVisible) continue;
            var margin = c.LayoutStyle.Margin;
            var d = c.Measure(Deflate(inner, margin));
            var width = d.Width + margin.Horizontal;
            var height = d.Height + margin.Vertical;
            if (axis == Axis.Vertical) { main += height; cross = Math.Max(cross, width); }
            else { main += width; cross = Math.Max(cross, height); }
        }
        var gap = Math.Max(0, container.Children.Count - 1) * container.LayoutStyle.Gap;
        return axis == Axis.Vertical
            ? new DesiredSize(available.MaxWidth ?? (cross + padding.Horizontal), available.MaxHeight ?? (main + gap + padding.Vertical))
            : new DesiredSize(available.MaxWidth ?? (main + gap + padding.Horizontal), available.MaxHeight ?? (cross + padding.Vertical));
    }

    public static void Arrange(Control container, Rect bounds, Axis axis)
    {
        bounds = bounds.Deflate(container.LayoutStyle.Padding);
        var children = container.Children;
        var visible = new List<Control>(children.Count);
        for (var i = 0; i < children.Count; i++) if (children[i].IsVisible) visible.Add(children[i]);
        if (visible.Count == 0) return;
        Span<Rect> rects = visible.Count <= 64 ? stackalloc Rect[visible.Count] : new Rect[visible.Count];
        Span<Constraint> constraints = visible.Count <= 64 ? stackalloc Constraint[visible.Count] : new Constraint[visible.Count];
        for (var i = 0; i < visible.Count; i++) constraints[i] = ChildConstraint(visible[i], axis, bounds);
        Layout.Split(bounds, axis, constraints, rects, new SplitOptions(container.LayoutStyle.Gap));
        for (var i = 0; i < visible.Count; i++) visible[i].Arrange(rects[i].Deflate(visible[i].LayoutStyle.Margin));
    }

    private static Constraint ChildConstraint(Control child, Axis axis, Rect bounds)
    {
        var style = child.LayoutStyle;
        var margin = style.Margin;
        var marginMain = axis == Axis.Vertical ? margin.Vertical : margin.Horizontal;
        var explicitLength = axis == Axis.Vertical ? style.Height : style.Width;
        if (explicitLength is { } length) return Constraint.Length((int)Math.Round(length) + marginMain);
        if (style.FlexGrow > 0) return Constraint.Fill(style.FlexGrow);
        var crossAvailable = axis == Axis.Vertical ? Math.Max(0, bounds.Width - margin.Horizontal) : Math.Max(0, bounds.Height - margin.Vertical);
        var measureConstraint = axis == Axis.Vertical ? new MeasureConstraint(crossAvailable, null) : new MeasureConstraint(null, crossAvailable);
        var desired = child.Measure(measureConstraint);
        var size = axis == Axis.Vertical ? desired.Height : desired.Width;
        return Constraint.Length((int)Math.Ceiling(size) + marginMain);
    }
}
/// <summary>Optional per-control semantic metadata (role, accessible name, description, current value/state) for accessibility tooling - a testable aid, not portable OS screen-reader tree integration.</summary>
public sealed class AccessibilityInfo
{
    /// <summary>The control's semantic role, e.g. "button" or "checkbox".</summary>
    public string? Role { get; init; }
    /// <summary>The control's accessible name (its visible label, or an explicit override).</summary>
    public string? AccessibleName { get; init; }
    /// <summary>Additional descriptive text beyond <see cref="AccessibleName"/>.</summary>
    public string? Description { get; init; }
    /// <summary>The control's current value or state, as exposed to accessibility tooling.</summary>
    public string? Value { get; init; }
}
