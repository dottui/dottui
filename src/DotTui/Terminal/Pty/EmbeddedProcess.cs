// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using DotTui.Terminal.Emulation;

namespace DotTui.Terminal.Pty;

/// <summary>A child process on a pseudo-terminal together with the <see cref="TerminalScreen"/> that interprets its output. Output is read continuously from the moment <see cref="Start"/> returns, so nothing the child prints is lost before a <see cref="TerminalView"/> is attached. Input is written in the order it was queued. Show it with <c>new TerminalView(process)</c>.</summary>
public sealed class EmbeddedProcess : IAsyncDisposable
{
    private static readonly TimeSpan s_outputDrainAfterExit = TimeSpan.FromSeconds(1);

    private readonly TerminalStreamConnection _connection;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<QueuedInput> _input = Channel.CreateUnbounded<QueuedInput>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _outputPump;
    private readonly Task _inputPump;
    private int _disposed;

    private readonly record struct QueuedInput(byte[] Data, TaskCompletionSource Done);

    private EmbeddedProcess(PseudoTerminalProcess process, TerminalScreen screen)
    {
        Process = process;
        Screen = screen;
        _connection = new TerminalStreamConnection(process.Stream, screen, leaveOpen: true);
        _outputPump = Task.Run(PumpOutputAsync);
        _inputPump = Task.Run(PumpInputAsync);
        Completion = Task.Run(WaitForCompletionAsync);
    }

    /// <summary>Starts <paramref name="info"/>'s program on a pseudo-terminal and begins interpreting its output.</summary>
    /// <param name="info">What to run; <see cref="PtyStartInfo.Size"/> is also the initial screen size.</param>
    /// <param name="screenOptions">Scrollback limits for the screen, or null for the defaults.</param>
    /// <returns>The running process.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The program could not be started.</exception>
    /// <exception cref="PlatformNotSupportedException">The platform lacks pseudo-terminal support; see <see cref="PseudoTerminalProcess.Start"/>.</exception>
    public static EmbeddedProcess Start(PtyStartInfo info, TerminalScreenOptions? screenOptions = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        var screen = new TerminalScreen(info.Size, screenOptions);
        var process = PseudoTerminalProcess.Start(info);
        return new EmbeddedProcess(process, screen);
    }

    /// <summary>The screen holding what the child has drawn.</summary>
    public TerminalScreen Screen { get; }

    /// <summary>The underlying pseudo-terminal process.</summary>
    public PseudoTerminalProcess Process { get; }

    /// <summary>Completes with the child's exit code once it has exited and its remaining output has reached <see cref="Screen"/> (or one second has passed, if a background job it started still holds the terminal open).</summary>
    public Task<int> Completion { get; }

    /// <summary>Raised on a background thread after output has been applied to <see cref="Screen"/>, and once more when the output ends. Handlers must be quick and must not touch controls directly.</summary>
    public event Action? OutputReceived;

    /// <summary>Queues bytes for the child's input. Writes happen in call order; the returned task completes when this write has reached the terminal.</summary>
    /// <param name="bytes">The bytes, typically from <see cref="VtInputEncoder"/>.</param>
    /// <param name="cancellationToken">Stops waiting for the write; bytes already queued are still written.</param>
    /// <returns>A task that completes when the bytes have been written.</returns>
    /// <exception cref="ObjectDisposedException">The process has been disposed.</exception>
    public ValueTask WriteInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_input.Writer.TryWrite(new QueuedInput(bytes.ToArray(), done))) throw new ObjectDisposedException(nameof(EmbeddedProcess));
        return new ValueTask(done.Task.WaitAsync(cancellationToken));
    }

    /// <summary>Queues input without waiting for it. Failures (the child has gone, the process is disposed) are ignored, which is what a keystroke aimed at a finished program should do.</summary>
    internal void QueueInput(byte[] bytes)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_input.Writer.TryWrite(new QueuedInput(bytes, done))) _ = done.Task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Resizes both the screen and the child's terminal (which delivers <c>SIGWINCH</c> or its Windows equivalent).</summary>
    /// <param name="size">The new size in columns and rows.</param>
    public void Resize(Size size)
    {
        Process.Resize(size);
        Screen.Resize(size);
    }

    private async Task PumpOutputAsync()
    {
        try
        {
            while (await _connection.ReadAsync(_lifetime.Token).ConfigureAwait(false) > 0) OutputReceived?.Invoke();
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Disposal, or the terminal closed from the child's side: nothing further to read.
        }
        finally
        {
            Screen.Disconnect();
            OutputReceived?.Invoke();
        }
    }

    private async Task PumpInputAsync()
    {
        var reader = _input.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                try
                {
                    await Process.Stream.WriteAsync(item.Data).ConfigureAwait(false);
                    item.Done.TrySetResult();
                }
                catch (Exception e)
                {
                    item.Done.TrySetException(e);
                }
            }
        }
    }

    private async Task<int> WaitForCompletionAsync()
    {
        var exitCode = await Process.WaitForExitAsync().ConfigureAwait(false);
        try
        {
            await _outputPump.WaitAsync(s_outputDrainAfterExit).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A job the child left running still holds the terminal; its output keeps arriving but the exit is real.
        }
        return exitCode;
    }

    /// <summary>Stops the child (see <see cref="PseudoTerminalProcess.DisposeAsync"/>), ends the output and input pumps and releases the terminal. Idempotent. Pending <see cref="WriteInputAsync"/> calls fault with <see cref="ObjectDisposedException"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _input.Writer.TryComplete();
        await Process.DisposeAsync().ConfigureAwait(false);
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(Task.WhenAll(_outputPump, _inputPump), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        // Completion is the child's exit as callers observe it; it follows the pumps, so settle it before reporting disposal done.
        await Task.WhenAny(Completion, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (Completion.IsFaulted) _ = Completion.Exception;
        while (_input.Reader.TryRead(out var pending)) pending.Done.TrySetException(new ObjectDisposedException(nameof(EmbeddedProcess)));
        await _connection.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
