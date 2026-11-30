// SPDX-License-Identifier: MIT

using System.Text;
using DotTui;
using DotTui.Terminal;
using DotTui.Input;
using DotTui.Widgets;

namespace DotTui.Testing;

/// <summary>In-memory <see cref="ITerminalTransport"/> with blocking, fragmentable byte-level read
/// semantics matching a real transport: <see cref="ReadAsync"/> suspends until bytes are fed (via
/// <see cref="FeedUtf8"/>) or the transport is <see cref="Close"/>d, and honors cancellation exactly like
/// <c>TerminalSession</c>'s periodic resize-poll expects. Never hands pre-built <see cref="TerminalEvent"/>
/// objects to a consumer - all input flows through the real <c>InputParser</c>.</summary>
public sealed class TestTerminal : ITerminalTransport
{
    private readonly Lock _lock = new();
    private readonly Queue<byte> _input = new();
    private readonly List<byte> _output = [];
    private Exception? _nextError;
    private Size _size;
    private bool _closed;
    private TaskCompletionSource? _signal;

    /// <summary>Creates a fixed-size in-memory transport reporting the given <paramref name="capabilities"/>.</summary>
    /// <param name="size">The initial terminal size returned from <see cref="GetSize"/>.</param>
    /// <param name="capabilities">The capabilities reported to the session; must not be null.</param>
    public TestTerminal(Size size, TerminalCapabilities capabilities)
    {
        _size = size;
        Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
    }

    /// <summary>The capabilities passed to the constructor.</summary>
    public TerminalCapabilities Capabilities { get; }
    /// <summary>Always <c>true</c>: a <see cref="TestTerminal"/> always behaves as an interactive terminal.</summary>
    public bool IsInteractive => true;
    /// <summary>Returns the size last set via the constructor or <see cref="Resize"/>.</summary>
    public TerminalSize GetSize() { lock (_lock) return new TerminalSize(_size.Width, _size.Height); }

    /// <summary>Feeds raw bytes as if received from the terminal, exercising the real InputParser exactly
    /// as production input does. Callers may split any logical sequence across multiple calls to exercise
    /// fragmentation handling.</summary>
    public void FeedUtf8(ReadOnlySpan<byte> bytes)
    {
        TaskCompletionSource? toSignal;
        lock (_lock)
        {
            foreach (var b in bytes) _input.Enqueue(b);
            toSignal = _signal;
            _signal = null;
        }
        toSignal?.TrySetResult();
    }

    /// <summary>True while bytes fed via <see cref="FeedUtf8"/> remain unread.</summary>
    public bool HasPendingInput { get { lock (_lock) return _input.Count > 0; } }

    /// <summary>Updates the size subsequently reported by <see cref="GetSize"/>.</summary>
    public void Resize(Size size) { lock (_lock) _size = size; }

    /// <summary>Simulates the terminal disconnecting: once any already-queued bytes drain, the next
    /// <see cref="ReadAsync"/> returns EOF (0 bytes), surfacing a <c>TerminalClosedEvent</c> to the
    /// session exactly as a real closed transport would.</summary>
    public void Close()
    {
        TaskCompletionSource? toSignal;
        lock (_lock) { _closed = true; toSignal = _signal; _signal = null; }
        toSignal?.TrySetResult();
    }

    /// <summary>Returns and clears every byte written via <see cref="WriteAsync"/> since the last call.</summary>
    public ReadOnlyMemory<byte> TakeOutput() { lock (_lock) { var value = _output.ToArray(); _output.Clear(); return value; } }
    /// <summary>Arranges for the next <see cref="WriteAsync"/> call to fail with <paramref name="error"/> instead of succeeding.</summary>
    /// <param name="error">The exception the next write throws.</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is null.</exception>
    public void FailNextWrite(Exception error) { lock (_lock) _nextError = error ?? throw new ArgumentNullException(nameof(error)); }

    /// <summary>No-op: a <see cref="TestTerminal"/> requires no raw-mode setup.</summary>
    public ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <summary>Reads bytes fed via <see cref="FeedUtf8"/>, suspending until input arrives or the transport is
    /// <see cref="Close"/>d, at which point it returns 0 to signal EOF.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task wait;
            lock (_lock)
            {
                if (_input.Count > 0)
                {
                    var n = 0;
                    var span = destination.Span;
                    while (n < span.Length && _input.Count > 0) span[n++] = _input.Dequeue();
                    return n;
                }
                if (_closed) return 0;
                _signal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _signal.Task;
            }
            var cancelWait = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            var completed = await Task.WhenAny(wait, cancelWait).ConfigureAwait(false);
            if (completed == cancelWait) await cancelWait.ConfigureAwait(false); // throws OperationCanceledException
        }
    }

    /// <summary>Records <paramref name="source"/> for later retrieval via <see cref="TakeOutput"/>, or fails
    /// with the exception armed by <see cref="FailNextWrite"/>.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_nextError is { } error) { _nextError = null; return ValueTask.FromException(error); }
            _output.AddRange(source.ToArray());
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>No-op: a <see cref="TestTerminal"/> requires no raw-mode teardown.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    /// <summary>No-op: a <see cref="TestTerminal"/> owns no unmanaged resources.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A <see cref="TimeProvider"/> whose clock advances only when <see cref="Advance"/> is called,
/// letting tests drive timers, animations and frame-due ticks deterministically without real delay.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    // The application loop creates and re-arms timers on its own thread while the test thread advances the
    // clock, so the queue and the tick count are guarded. Callbacks run outside the lock: a callback may
    // create or re-arm a timer.
    private readonly Lock _gate = new();
    private long _ticks;
    private readonly PriorityQueue<ManualTimer, long> _timers = new();
    /// <summary>Returns the current manual-clock tick count, in <see cref="TimeSpan"/> ticks.</summary>
    public override long GetTimestamp() => Volatile.Read(ref _ticks);
    // GetTimestamp() returns raw TimeSpan.Ticks (100ns units, TimeSpan.TicksPerSecond per second) - the
    // base TimeProvider.TimestampFrequency default (Stopwatch.Frequency, commonly 1GHz on Linux) does not
    // match that unit. Left unoverridden, every GetElapsedTime()/Task.Delay(TimeSpan, TimeProvider,...)
    // caller - including Application's own frame-due and Animation.Tick's elapsed calculations - silently
    // computes elapsed durations off by (Stopwatch.Frequency / TimeSpan.TicksPerSecond)x.
    /// <summary>Always <see cref="TimeSpan.TicksPerSecond"/>, matching the tick unit <see cref="GetTimestamp"/> returns.</summary>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    /// <summary>Always <see cref="TimeZoneInfo.Utc"/>.</summary>
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    /// <summary>A fixed epoch (2000-01-01T00:00:00Z) plus the manual-clock time elapsed so far, so wall-clock readings are deterministic too.</summary>
    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) + TimeSpan.FromTicks(GetTimestamp());

    /// <summary>Advances the manual clock by <paramref name="duration"/>, firing every timer whose due time
    /// has now elapsed.</summary>
    /// <param name="duration">The amount of clock time to advance; must not be negative.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is negative.</exception>
    public void Advance(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        lock (_gate) _ticks += duration.Ticks;
        while (true)
        {
            ManualTimer timer;
            lock (_gate)
            {
                if (!_timers.TryPeek(out var next, out var due) || due > _ticks) return;
                timer = _timers.Dequeue();
            }
            timer.Fire();
        }
    }

    /// <summary>Time remaining until the earliest still-pending timer fires, or <c>null</c> if none is
    /// scheduled. Backs <see cref="TestApplication.PendingDeadline"/> so a caller can distinguish "nothing
    /// more will happen without new input" from "an animation/frame timer is scheduled - advance the
    /// clock to proceed" instead of spinning through it.</summary>
    public TimeSpan? PeekNextDue()
    {
        lock (_gate) return _timers.TryPeek(out _, out var due) ? TimeSpan.FromTicks(Math.Max(0, due - _ticks)) : null;
    }

    /// <summary>Creates a timer scheduled against the manual clock; it fires only when <see cref="Advance"/>
    /// crosses its due time, never on a real wall-clock thread.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state, this);
        if (dueTime != Timeout.InfiniteTimeSpan) Schedule(timer, dueTime);
        return timer;
    }

    private void Schedule(ManualTimer timer, TimeSpan dueTime)
    {
        lock (_gate) { timer.Due = _ticks + dueTime.Ticks; _timers.Enqueue(timer, timer.Due); }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, ManualTimeProvider owner) : ITimer
    {
        public long Due { get; set; }
        public bool Change(TimeSpan dueTime, TimeSpan newPeriod) { if (dueTime != Timeout.InfiniteTimeSpan) owner.Schedule(this, dueTime); return true; }
        public void Dispose() { }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        public void Fire() => callback(state);
    }
}

/// <summary>An immutable owned copy of what a real <c>Draw</c> call wrote to the terminal, never a
/// reference into the session's pooled buffers.</summary>
public sealed class FrameSnapshot
{
    /// <summary>The dimensions of the captured frame.</summary>
    public Size Size { get; }
    /// <summary>The captured cells, in row-major order.</summary>
    public IReadOnlyList<Cell> Cells { get; }
    /// <summary>The cursor position at capture time, or <c>null</c> if the cursor was hidden.</summary>
    public Point? Cursor { get; }
    private readonly Cell[] _cells;
    /// <summary>Creates a snapshot owning a copy of <paramref name="cells"/>.</summary>
    /// <param name="size">The dimensions of the captured frame.</param>
    /// <param name="cells">The cells to copy into the snapshot.</param>
    /// <param name="cursor">The cursor position at capture time, or <c>null</c> if hidden.</param>
    public FrameSnapshot(Size size, IReadOnlyList<Cell> cells, Point? cursor = null) { Size = size; _cells = cells.ToArray(); Cells = _cells; Cursor = cursor; }
    /// <summary>Returns the cell at the given column and row.</summary>
    public Cell this[int x, int y] => Cells[y * Size.Width + x];
    /// <summary>Renders the frame as an SVG document; see <see cref="SvgExport.ToSvg(ReadOnlySpan{Cell}, Size, SvgExportOptions?)"/>.</summary>
    /// <param name="options">Appearance options, or null for the defaults.</param>
    /// <returns>The SVG document.</returns>
    public string ToSvg(SvgExportOptions? options = null) => SvgExport.ToSvg(_cells, Size, options);
}

/// <summary>A single node in a <see cref="SemanticSnapshot"/> tree, describing one control's
/// accessibility-relevant state.</summary>
/// <param name="Role">The control's type name.</param>
/// <param name="Name">The control's key, or its type name if unkeyed.</param>
/// <param name="Value">The control's textual value (redacted for password inputs), or <c>null</c>.</param>
/// <param name="Enabled">Whether the control is enabled.</param>
/// <param name="Children">The node's child nodes.</param>
public readonly record struct SemanticNode(string Role, string Name, string? Value, bool Enabled, IReadOnlyList<SemanticNode> Children);

/// <summary>An immutable owned tree of <see cref="SemanticNode"/> values captured from an application's
/// controls, redacting password text before capture.</summary>
public sealed class SemanticSnapshot
{
    /// <summary>The tree's root-level nodes.</summary>
    public IReadOnlyList<SemanticNode> Children { get; }
    /// <summary>Creates a snapshot owning a copy of <paramref name="children"/>.</summary>
    public SemanticSnapshot(IReadOnlyList<SemanticNode> children) => Children = children.ToArray();
}


/// <summary>Whether a scheduled timer (animation frame, frame-due tick, input timeout) remains pending,
/// and how much manual-clock time remains until it fires. <see cref="HasValue"/> false means nothing is
/// scheduled: the application is fully idle and no <see cref="TestApplication.Advance"/> call can produce
/// further work without new input.</summary>
public readonly record struct PendingDeadline(bool HasValue, TimeSpan Remaining);

/// <summary>Owns a real <see cref="Application"/> running against an in-memory <see cref="TestTerminal"/>
/// and <see cref="ManualTimeProvider"/> clock, driving the exact same <c>RunAsync</c>/input-parsing/
/// render/diff/dispatch pipeline production code uses - never a shortcut re-implementation.</summary>
public sealed class TestApplication : IAsyncDisposable
{
    private readonly Application _application;
    private readonly Control _root;
    private readonly ManualTimeProvider _clock;
    private readonly TestTerminal _terminal;
    private readonly Task<int> _runTask;
    private readonly TaskCompletionSource _firstTick = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _tickCount;
    private int _processStopCount;
    private bool _disposed;

    /// <summary>Creates and starts a real <see cref="Application"/> running <paramref name="root"/> against
    /// an in-memory transport of the given size, blocking until the loop's initial arrange-and-draw
    /// completes so capture methods work immediately.</summary>
    /// <param name="root">The root control to run.</param>
    /// <param name="size">The initial terminal size.</param>
    /// <param name="capabilities">The capabilities to report, or <c>null</c> to use defaults.</param>
    /// <param name="options">Application options to run with (theme, clipboard policy and so on), or <c>null</c> for defaults. The clock and transport are always the test's own.</param>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    public TestApplication(Control root, Size size, TerminalCapabilities? capabilities = null, ApplicationOptions? options = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _clock = new ManualTimeProvider();
        _terminal = new TestTerminal(size, capabilities ?? new());
        _application = new Application((options ?? new ApplicationOptions()) with
        {
            TimeProvider = _clock,
            TransportFactory = (_, _) => ValueTask.FromResult<ITerminalTransport>(_terminal),
        });
        _application.TestLoopTicked += OnTick;
        _application.ProcessGroupStopper = () => { Interlocked.Increment(ref _processStopCount); return true; };
        _runTask = _application.RunAsync(root);
        // Constructors can't be async: block synchronously until the loop's unconditional initial
        // arrange+draw completes (or the run task fails outright), so CaptureFrame/CaptureSemantics work
        // immediately after construction without the caller needing an extra pump.
        Task.WhenAny(_firstTick.Task, _runTask).GetAwaiter().GetResult();
        ThrowIfRunFaulted();
    }

    /// <summary>Returns and clears every byte the application has written to the terminal since the last call (frames, mode changes and control sequences such as clipboard writes).</summary>
    public ReadOnlyMemory<byte> TakeOutput() => _terminal.TakeOutput();

    /// <summary>The application under test, for state that has no wire-level equivalent (for example <see cref="Application.SetTheme"/>).</summary>
    public Application Application => _application;
    /// <summary>How many times the application asked to stop the process (<see cref="Application.SuspendProcessAsync"/>). A test application never sends a signal; it only counts the request, so the test process keeps running.</summary>
    public int ProcessStopCount => Volatile.Read(ref _processStopCount);
    private void OnTick() { Interlocked.Increment(ref _tickCount); _firstTick.TrySetResult(); }

    private void ThrowIfRunFaulted() { if (_runTask.IsFaulted) _runTask.GetAwaiter().GetResult(); }

    /// <summary>The next scheduled timer's remaining manual-clock time, or a deadline with
    /// <c>HasValue == false</c> when nothing is scheduled.</summary>
    public PendingDeadline PendingDeadline
    {
        get
        {
            var due = _clock.PeekNextDue();
            return due is { } d ? new PendingDeadline(true, d) : new PendingDeadline(false, TimeSpan.Zero);
        }
    }

    /// <summary>Feeds a key as the equivalent wire bytes, as if typed on the real terminal. A press is encoded as <see cref="InputEncoder.Encode(KeyEvent)"/> does; a repeat or release as
    /// <see cref="InputEncoder.EncodeKitty"/> does, since only the Kitty protocol reports them.</summary>
    public void SendKey(KeyEvent key) { ArgumentNullException.ThrowIfNull(key); _terminal.FeedUtf8(key.Action == KeyAction.Press ? InputEncoder.Encode(key) : InputEncoder.EncodeKitty(key)); }
    /// <summary>Presses the key named by a key id, as <see cref="SendKey"/> would send it: <c>app.Press("ctrl+shift+p")</c>, <c>app.Press("alt+enter")</c>, <c>app.Press("f5")</c>. The id is parsed with <see cref="KeyChord.Parse"/>.</summary>
    /// <param name="id">A key id such as <c>ctrl+s</c> or <c>pageDown</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="FormatException"><paramref name="id"/> is not a key id.</exception>
    /// <exception cref="NotSupportedException">The key has no wire encoding (<see cref="InputEncoder.Encode(KeyEvent)"/> covers F1 to F20).</exception>
    public void Press(string id) => SendKey(KeyChord.Parse(id).ToKeyEvent());
    /// <summary>Feeds UTF-8 text as raw character input, as if typed on the real terminal.</summary>
    public void TypeText(string text) { ArgumentNullException.ThrowIfNull(text); _terminal.FeedUtf8(Encoding.UTF8.GetBytes(text)); }

    /// <summary>Feeds <paramref name="text"/> wrapped in bracketed-paste markers, as if pasted into the
    /// real terminal.</summary>
    public void Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var body = Encoding.UTF8.GetBytes(text);
        var framed = new byte[6 + body.Length + 6];
        "\x1b[200~"u8.CopyTo(framed);
        body.CopyTo(framed.AsSpan(6));
        "\x1b[201~"u8.CopyTo(framed.AsSpan(6 + body.Length));
        _terminal.FeedUtf8(framed);
    }

    /// <summary>Feeds a mouse event as the equivalent SGR wire bytes, as if reported by the real terminal.</summary>
    public void Mouse(MouseEvent mouse) { ArgumentNullException.ThrowIfNull(mouse); _terminal.FeedUtf8(InputEncoder.Encode(mouse)); }
    /// <summary>Feeds a terminal focus-in or focus-out report through the real input parser.</summary>
    public void Focus(bool isFocused) => _terminal.FeedUtf8(isFocused ? "\x1b[I"u8 : "\x1b[O"u8);

    /// <summary>Updates the transport's reported size. The real session notices on its own periodic
    /// resize-poll tick (a genuine, currently wall-clock-driven interval - not the manual clock), so
    /// callers observing the resulting <c>ResizeEvent</c>/re-layout should await
    /// <see cref="PumpUntilIdleAsync"/> after this, which yields long enough for that poll to land.</summary>
    public void Resize(Size size) => _terminal.Resize(size);

    /// <summary>Advances the manual clock by <paramref name="duration"/>, firing any timers now due.</summary>
    public void Advance(TimeSpan duration) => _clock.Advance(duration);

    /// <summary>The application's currently focused control, or null if nothing is focused.</summary>
    public Control? FocusedControl => _application.FocusedControl;

    /// <summary>Pumps the dispatcher until a round-trip produces no further loop activity and no fed
    /// input remains unconsumed: everything reachable without a new <see cref="Advance"/> call or new
    /// input has happened. Never spins through a pending animation/frame timer waiting on the manual
    /// clock - check <see cref="PendingDeadline"/> and call <see cref="Advance"/> to proceed past one.</summary>
    public async ValueTask PumpUntilIdleAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfRunFaulted();
        // A single dispatcher-flush-and-check is not sufficient: FeedUtf8 unblocks TestTerminal.ReadAsync
        // via a TaskCompletionSource continuation that resumes on the thread pool, then flows through
        // TerminalSession's own parse/pending-event queue before a dispatcher-queued HandleEvent call
        // even exists to flush - a multi-hop cross-thread chain a single Task.Yield does not reliably
        // drain. Require several consecutive rounds (each a real, if tiny, wall-clock delay - purely for
        // OS thread-pool scheduling, never simulated application time) that observe no new tick and no
        // remaining fed-but-unread input before declaring the loop genuinely idle.
        const int requiredStableRounds = 4;
        var stable = 0;
        for (var i = 0; i < 4000 && stable < requiredStableRounds; i++)
        {
            ThrowIfRunFaulted();
            var before = Interlocked.Read(ref _tickCount);
            await _application.Dispatcher.PostAsync(() => { }, cancellationToken).ConfigureAwait(false);
            var changed = Interlocked.Read(ref _tickCount) != before || _terminal.HasPendingInput;
            stable = changed ? 0 : stable + 1;
            if (stable < requiredStableRounds) await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }
        ThrowIfRunFaulted();
        if (stable < requiredStableRounds) throw new TimeoutException("PumpUntilIdleAsync did not settle; the application may be producing continuous work (e.g. an animation whose clock keeps advancing).");
    }

    /// <summary>Captures exactly what the most recent real <c>Draw</c> call wrote to the terminal - an
    /// immutable owned snapshot, never a reference into the session's pooled buffers.</summary>
    public FrameSnapshot CaptureFrame()
    {
        ThrowIfRunFaulted();
        var session = _application.Session ?? throw new InvalidOperationException("No terminal session is open.");
        var capture = session.CaptureFront();
        return new FrameSnapshot(capture.Size, capture.Cells, capture.Cursor);
    }

    /// <summary>Captures the current control tree as a redacted, immutable <see cref="SemanticSnapshot"/>.</summary>
    public SemanticSnapshot CaptureSemantics()
    {
        var children = _root.Children.Select(c => new SemanticNode(
            c.GetType().Name,
            c.Id ?? c.GetType().Name,
            c is TextInput t && t.Password ? "\u2022\u2022\u2022\u2022" : c is Label l ? l.Text : null,
            c.IsEnabled,
            Array.Empty<SemanticNode>())).ToArray();
        return new SemanticSnapshot([new SemanticNode(_root.GetType().Name, _root.Id ?? _root.GetType().Name, null, _root.IsEnabled, children)]);
    }

    /// <summary>Requests the application exit and awaits shutdown, tearing down the underlying
    /// <see cref="Application"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _application.TestLoopTicked -= OnTick;
        _application.RequestExit(0);
        try { await _runTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* best-effort; DisposeAsync below still tears down. */ }
        await _application.DisposeAsync().ConfigureAwait(false);
    }
}
