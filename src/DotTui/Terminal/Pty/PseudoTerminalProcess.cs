// SPDX-License-Identifier: MIT

namespace DotTui.Terminal.Pty;

/// <summary>The platform-specific half of <see cref="PseudoTerminalProcess"/>.</summary>
internal interface IPtyBackend : IAsyncDisposable
{
    Stream Stream { get; }
    int ProcessId { get; }
    Task<int> Exited { get; }
    void Resize(Size size);
    void Kill();
}

/// <summary>A child process attached to a pseudo-terminal: a Unix PTY on Linux and macOS, a ConPTY on Windows. <see cref="Stream"/> reads what the child writes to its terminal and writes what the child reads from it, as raw VT bytes; pair it with a <see cref="Emulation.TerminalScreen"/> to display the child. The process is created with <c>posix_spawn</c> (never <c>fork</c> from managed code) or <c>CreateProcessW</c>.</summary>
public sealed class PseudoTerminalProcess : IAsyncDisposable
{
    private readonly IPtyBackend _backend;

    private PseudoTerminalProcess(IPtyBackend backend) => _backend = backend;

    /// <summary>Starts <paramref name="info"/>'s program on a new pseudo-terminal of <see cref="PtyStartInfo.Size"/>.</summary>
    /// <param name="info">What to run and how.</param>
    /// <returns>The running process.</returns>
    /// <exception cref="ArgumentException"><paramref name="info"/> has an empty file name or a size outside 1..65535 in either dimension.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">The program could not be started, for example because it does not exist.</exception>
    /// <exception cref="PlatformNotSupportedException">The platform lacks the required spawn or pseudo-terminal support (for example <c>POSIX_SPAWN_SETSID</c> on an old libc, or ConPTY before Windows 10 1809).</exception>
    public static PseudoTerminalProcess Start(PtyStartInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        info.Validate();
        return new PseudoTerminalProcess(OperatingSystem.IsWindows() ? WindowsPtyBackend.Start(info) : UnixPtyBackend.Start(info));
    }

    /// <summary>The child's terminal: reading yields the child's output, writing delivers keyboard input to it. Reading reports end of stream once the child and everything it spawned have closed the terminal.</summary>
    public Stream Stream => _backend.Stream;

    /// <summary>The operating-system process id of the child.</summary>
    public int ProcessId => _backend.ProcessId;

    /// <summary>Tells the child's terminal its new size; the child sees <c>SIGWINCH</c> (Unix) or a resize notification (Windows).</summary>
    /// <param name="size">The new size in columns and rows.</param>
    public void Resize(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0 || size.Width > ushort.MaxValue || size.Height > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(size), "Size must be between 1x1 and 65535x65535.");
        _backend.Resize(size);
    }

    /// <summary>Completes with the child's exit code: the code it passed to <c>exit</c>, or 128 plus the signal number when it was killed by a signal (Unix).</summary>
    /// <param name="cancellationToken">Stops waiting; the child keeps running.</param>
    /// <returns>The exit code.</returns>
    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) => _backend.Exited.WaitAsync(cancellationToken);

    /// <summary>Asks the child to stop: <c>SIGHUP</c> to its whole process group on Unix, <c>TerminateProcess</c> on Windows. A child that ignores <c>SIGHUP</c> keeps running until <see cref="DisposeAsync"/>, which escalates to <c>SIGKILL</c> after two seconds. Does nothing once the child has exited.</summary>
    public void Kill() => _backend.Kill();

    /// <summary>Stops the child if it is still running (hang-up, then kill after two seconds), waits for it, and closes the terminal. Idempotent.</summary>
    public ValueTask DisposeAsync() => _backend.DisposeAsync();
}
