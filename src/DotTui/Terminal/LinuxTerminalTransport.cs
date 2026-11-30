// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using DotTui.Terminal.Native;

namespace DotTui.Terminal;

/// <summary>Real POSIX terminal I/O for glibc/musl Linux via direct libc P/Invoke (tcgetattr/tcsetattr,
/// ioctl(TIOCGWINSZ), poll, a self-pipe for signals and cancellation). No managed Stream/Console wrapper
/// sits between this transport and the OS: it reads/writes fd 0/1 directly so raw mode is real and
/// restoration is guaranteed on every exit path, including SIGTERM/SIGHUP/SIGTSTP/SIGCONT.</summary>
internal sealed class LinuxTerminalTransport : ITerminalTransport
{
    private const int StdinFd = 0;
    private const int StdoutFd = 1;

    private enum State { Created, Active, Closed }

    // Only one LinuxTerminalTransport may be Active at a time (TerminalSession enforces single ownership),
    // so a process-wide static write end is safe and required: the signal handler itself must be a static
    // UnmanagedCallersOnly method (no instance state, no managed allocation, async-signal-safe only).
    private static int s_signalWriteFd = -1;

    private State _state = State.Created;
    private LinuxNative.Termios _saved;
    private bool _hasSaved;
    private int _wakeReadFd = -1, _wakeWriteFd = -1;
    private int _signalReadFd = -1;
    private readonly Lock _writeLock = new();

    /// <summary>Detects interactivity from whether the standard handles are redirected.</summary>
    public LinuxTerminalTransport() => IsInteractive = !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>Set once at construction from the standard handles' redirection state.</summary>
    public bool IsInteractive { get; }

    /// <summary>Reads the window size via <c>ioctl(TIOCGWINSZ)</c> on stdout, falling back to 80x24 if the
    /// call fails or reports a zero dimension (e.g. stdout is not a TTY).</summary>
    public unsafe TerminalSize GetSize()
    {
        if (LinuxNative.ioctl_gwinsz(StdoutFd, LinuxNative.TiocgWinsz, out var ws) == 0 && ws.Col > 0 && ws.Row > 0)
            return new TerminalSize(ws.Col, ws.Row);
        return new TerminalSize(80, 24);
    }

    /// <summary>Creates the self-pipe wake/signal plumbing, installs the signal handlers
    /// (SIGTERM/SIGHUP/SIGTSTP/SIGCONT), and applies raw termios attributes for <see cref="TerminalMode.Raw"/>.</summary>
    /// <exception cref="ObjectDisposedException">The transport has already been disposed.</exception>
    /// <exception cref="TerminalUnavailableException">stdin is not a TTY, or applying raw mode failed.</exception>
    public unsafe ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default)
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(LinuxTerminalTransport));
        EnsurePipes();
        InstallSignalHandlers();
        if (mode == TerminalMode.Raw) ApplyRawMode();
        _state = State.Active;
        return ValueTask.CompletedTask;
    }

    private unsafe void ApplyRawMode()
    {
        if (LinuxNative.tcgetattr(StdinFd, out var current) != 0)
            throw new TerminalUnavailableException("NoTty", "tcgetattr failed; stdin is not a TTY.");
        if (!_hasSaved) { _saved = current; _hasSaved = true; }
        var raw = current;
        raw.CIflag &= ~(LinuxNative.IXon | LinuxNative.ICrnl | LinuxNative.BrkInt | LinuxNative.InPck | LinuxNative.IStrip | LinuxNative.IgnBrk);
        raw.COflag &= ~LinuxNative.OPost;
        raw.CCflag = (raw.CCflag & ~LinuxNative.CSize) | LinuxNative.Cs8;
        raw.CLflag &= ~(LinuxNative.Echo | LinuxNative.ICanon | LinuxNative.IExten | LinuxNative.ISig);
        raw.CCc[LinuxNative.Vmin] = 1;
        raw.CCc[LinuxNative.Vtime] = 0;
        if (LinuxNative.tcsetattr(StdinFd, LinuxNative.TcsaFlush, in raw) != 0)
            throw new TerminalUnavailableException("RawModeFailed", "tcsetattr failed to apply raw mode.");
    }

    private unsafe void RestoreMode()
    {
        if (_hasSaved) { LinuxNative.tcsetattr(StdinFd, LinuxNative.TcsaFlush, in _saved); }
    }

    /// <summary>Polls stdin, the cancellation wake pipe, and the signal pipe together, reading into
    /// <paramref name="destination"/> once stdin is ready and handling SIGTERM/SIGHUP/SIGTSTP/SIGCONT
    /// in place. Runs on a dedicated thread pool thread since the poll itself is a blocking syscall.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (_state != State.Active) return 0;
        using var registration = cancellationToken.CanBeCanceled ? cancellationToken.Register(static s => ((LinuxTerminalTransport)s!).WakeSelf(), this) : default;
        return await Task.Run(() => ReadCore(destination, cancellationToken), CancellationToken.None).ConfigureAwait(false);
    }

    private unsafe int ReadCore(Memory<byte> destination, CancellationToken cancellationToken)
    {
        Span<LinuxNative.PollFd> fds = stackalloc LinuxNative.PollFd[3];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fds[0] = new LinuxNative.PollFd { Fd = StdinFd, Events = LinuxNative.PollIn };
            fds[1] = new LinuxNative.PollFd { Fd = _wakeReadFd, Events = LinuxNative.PollIn };
            fds[2] = new LinuxNative.PollFd { Fd = _signalReadFd, Events = LinuxNative.PollIn };
            int rc;
            fixed (LinuxNative.PollFd* p = fds) rc = LinuxNative.poll(p, 3, -1);
            if (rc < 0)
            {
                if (Marshal.GetLastPInvokeError() == LinuxNative.EIntr) continue;
                throw new IOException("poll(2) failed reading the terminal.");
            }
            if ((fds[2].REvents & LinuxNative.PollIn) != 0)
            {
                var signum = DrainSignalPipe();
                if (HandleSignal(signum)) return 0; // orderly shutdown (SIGTERM/SIGHUP)
                continue; // SIGTSTP/SIGCONT handled in place; re-poll
            }
            if ((fds[1].REvents & LinuxNative.PollIn) != 0)
            {
                DrainWakePipe();
                cancellationToken.ThrowIfCancellationRequested();
                continue;
            }
            if ((fds[0].REvents & LinuxNative.PollIn) != 0)
            {
                fixed (byte* buf = destination.Span)
                {
                    nint r;
                    do { r = LinuxNative.read(StdinFd, buf, (nuint)destination.Length); }
                    while (r < 0 && Marshal.GetLastPInvokeError() == LinuxNative.EIntr);
                    if (r < 0) throw new IOException("read(2) failed reading the terminal.");
                    return (int)r;
                }
            }
        }
    }

    /// <summary>Restores the terminal then returns true (caller must surface EOF/orderly shutdown) for
    /// SIGTERM/SIGHUP; for SIGTSTP restores, self-stops via SIGSTOP, and reapplies raw mode on resume;
    /// SIGCONT alone just reapplies raw mode and returns false so the read loop continues.</summary>
    private bool HandleSignal(int signum)
    {
        if (signum == LinuxNative.SigTerm || signum == LinuxNative.SigHup)
        {
            RestoreMode();
            return true;
        }
        if (signum == LinuxNative.SigTstp)
        {
            RestoreMode();
            LinuxNative.kill(LinuxNative.getpid(), 19 /* SIGSTOP: uncatchable, stops this process until SIGCONT */);
            ApplyRawMode();
            return false;
        }
        if (signum == LinuxNative.SigCont)
        {
            ApplyRawMode();
            return false;
        }
        return false;
    }

    /// <summary>Writes <paramref name="source"/> to stdout under a lock, retrying a short write until every
    /// byte is sent.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        lock (_writeLock) WriteAll(source.Span);
        return ValueTask.CompletedTask;
    }

    private static unsafe void WriteAll(ReadOnlySpan<byte> data)
    {
        fixed (byte* buf = data)
        {
            var offset = 0;
            while (offset < data.Length)
            {
                nint written;
                do { written = LinuxNative.write(StdoutFd, buf + offset, (nuint)(data.Length - offset)); }
                while (written < 0 && Marshal.GetLastPInvokeError() == LinuxNative.EIntr);
                if (written < 0)
                {
                    if (Marshal.GetLastPInvokeError() == LinuxNative.EAgain) continue;
                    throw new IOException("write(2) failed writing the terminal.");
                }
                offset += (int)written;
            }
        }
    }

    /// <summary>Restores termios attributes if raw mode was applied and removes the installed signal handlers.</summary>
    public ValueTask ExitAsync(CancellationToken cancellationToken = default)
    {
        if (_state == State.Active) RestoreMode();
        UninstallSignalHandlers();
        return ValueTask.CompletedTask;
    }

    /// <summary>Restores terminal state (as <see cref="ExitAsync"/> does), then closes the wake/signal pipes. Idempotent.</summary>
    public ValueTask DisposeAsync()
    {
        if (_state == State.Closed) return ValueTask.CompletedTask;
        RestoreMode();
        UninstallSignalHandlers();
        ClosePipes();
        _state = State.Closed;
        return ValueTask.CompletedTask;
    }

    private unsafe void EnsurePipes()
    {
        if (_wakeReadFd >= 0) return;
        Span<int> wake = stackalloc int[2];
        fixed (int* p = wake) { if (LinuxNative.pipe2(p, LinuxNative.OCloExec) != 0) throw new IOException("pipe2(2) failed creating the cancellation wake pipe."); }
        _wakeReadFd = wake[0]; _wakeWriteFd = wake[1];

        Span<int> sig = stackalloc int[2];
        fixed (int* p = sig) { if (LinuxNative.pipe2(p, LinuxNative.OCloExec) != 0) throw new IOException("pipe2(2) failed creating the signal wake pipe."); }
        _signalReadFd = sig[0];
        s_signalWriteFd = sig[1];
    }

    private void ClosePipes()
    {
        if (_wakeReadFd >= 0) { LinuxNative.close(_wakeReadFd); LinuxNative.close(_wakeWriteFd); _wakeReadFd = _wakeWriteFd = -1; }
        if (_signalReadFd >= 0) { LinuxNative.close(_signalReadFd); LinuxNative.close(s_signalWriteFd); _signalReadFd = -1; s_signalWriteFd = -1; }
    }

    private unsafe void WakeSelf()
    {
        if (_wakeWriteFd < 0) return;
        byte b = 1;
        LinuxNative.write(_wakeWriteFd, &b, 1);
    }

    private unsafe void DrainWakePipe()
    {
        byte b;
        LinuxNative.read(_wakeReadFd, &b, 1);
    }

    private unsafe int DrainSignalPipe()
    {
        byte b = 0;
        LinuxNative.read(_signalReadFd, &b, 1);
        return b;
    }

    private static void InstallSignalHandlers()
    {
        unsafe
        {
            var handler = (nint)(delegate* unmanaged[Cdecl]<int, void>)&OnSignal;
            LinuxNative.signal(LinuxNative.SigTerm, handler);
            LinuxNative.signal(LinuxNative.SigHup, handler);
            LinuxNative.signal(LinuxNative.SigTstp, handler);
            LinuxNative.signal(LinuxNative.SigCont, handler);
        }
    }

    private static void UninstallSignalHandlers()
    {
        const nint sigDfl = 0;
        LinuxNative.signal(LinuxNative.SigTerm, sigDfl);
        LinuxNative.signal(LinuxNative.SigHup, sigDfl);
        LinuxNative.signal(LinuxNative.SigTstp, sigDfl);
        LinuxNative.signal(LinuxNative.SigCont, sigDfl);
    }

    // Async-signal-safe: writes exactly one byte via the raw write(2) syscall and returns. No managed
    // allocation, no GC-tracked state, no exceptions. All real handling happens on the poll loop thread.
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnSignal(int signum)
    {
        var fd = s_signalWriteFd;
        if (fd < 0) return;
        var b = (byte)signum;
        LinuxNative.write(fd, &b, 1);
    }
}
