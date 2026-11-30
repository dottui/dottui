// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using DotTui.Terminal.Native;

namespace DotTui.Terminal;

/// <summary>Real POSIX terminal I/O for macOS via direct libSystem P/Invoke. Structurally identical
/// to <see cref="LinuxTerminalTransport"/> but against Darwin's termios layout/constants and BSD
/// signal numbers (see DarwinNative.cs), and Darwin's pipe()+fcntl(F_SETFD) instead of pipe2().</summary>
internal sealed class DarwinTerminalTransport : ITerminalTransport
{
    private const int StdinFd = 0;
    private const int StdoutFd = 1;

    private enum State { Created, Active, Closed }

    private static int s_signalWriteFd = -1;

    private State _state = State.Created;
    private DarwinNative.Termios _saved;
    private bool _hasSaved;
    private int _wakeReadFd = -1, _wakeWriteFd = -1;
    private int _signalReadFd = -1;
    private readonly Lock _writeLock = new();

    /// <summary>Detects interactivity from whether the standard handles are redirected.</summary>
    public DarwinTerminalTransport() => IsInteractive = !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>Set once at construction from the standard handles' redirection state.</summary>
    public bool IsInteractive { get; }

    /// <summary>Reads the window size via <c>ioctl(TIOCGWINSZ)</c> on stdout, falling back to 80x24 if the
    /// call fails or reports a zero dimension (e.g. stdout is not a TTY).</summary>
    public unsafe TerminalSize GetSize()
    {
        if (DarwinNative.ioctl_gwinsz(StdoutFd, DarwinNative.TiocgWinsz, out var ws) == 0 && ws.Col > 0 && ws.Row > 0)
            return new TerminalSize(ws.Col, ws.Row);
        return new TerminalSize(80, 24);
    }

    /// <summary>Creates the self-pipe wake/signal plumbing, installs the BSD signal handlers
    /// (SIGTERM/SIGHUP/SIGTSTP/SIGCONT), and applies raw termios attributes for <see cref="TerminalMode.Raw"/>.</summary>
    /// <exception cref="ObjectDisposedException">The transport has already been disposed.</exception>
    /// <exception cref="TerminalUnavailableException">stdin is not a TTY, or applying raw mode failed.</exception>
    public unsafe ValueTask EnterAsync(TerminalMode mode, CancellationToken cancellationToken = default)
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(DarwinTerminalTransport));
        EnsurePipes();
        InstallSignalHandlers();
        if (mode == TerminalMode.Raw) ApplyRawMode();
        _state = State.Active;
        return ValueTask.CompletedTask;
    }

    private unsafe void ApplyRawMode()
    {
        if (DarwinNative.tcgetattr(StdinFd, out var current) != 0)
            throw new TerminalUnavailableException("NoTty", "tcgetattr failed; stdin is not a TTY.");
        if (!_hasSaved) { _saved = current; _hasSaved = true; }
        var raw = current;
        raw.CIflag &= ~(DarwinNative.IXon | DarwinNative.ICrnl | DarwinNative.BrkInt | DarwinNative.InPck | DarwinNative.IStrip | DarwinNative.IgnBrk);
        raw.COflag &= ~DarwinNative.OPost;
        raw.CCflag = (raw.CCflag & ~DarwinNative.CSize) | DarwinNative.Cs8;
        raw.CLflag &= ~(DarwinNative.Echo | DarwinNative.ICanon | DarwinNative.IExten | DarwinNative.ISig);
        raw.CCc[DarwinNative.Vmin] = 1;
        raw.CCc[DarwinNative.Vtime] = 0;
        if (DarwinNative.tcsetattr(StdinFd, DarwinNative.TcsaFlush, in raw) != 0)
            throw new TerminalUnavailableException("RawModeFailed", "tcsetattr failed to apply raw mode.");
    }

    private unsafe void RestoreMode()
    {
        if (_hasSaved) DarwinNative.tcsetattr(StdinFd, DarwinNative.TcsaFlush, in _saved);
    }

    /// <summary>Polls stdin, the cancellation wake pipe, and the signal pipe together, reading into
    /// <paramref name="destination"/> once stdin is ready and handling SIGTERM/SIGHUP/SIGTSTP/SIGCONT
    /// in place. Runs on a dedicated thread pool thread since the poll itself is a blocking syscall.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (_state != State.Active) return 0;
        using var registration = cancellationToken.CanBeCanceled ? cancellationToken.Register(static s => ((DarwinTerminalTransport)s!).WakeSelf(), this) : default;
        return await Task.Run(() => ReadCore(destination, cancellationToken), CancellationToken.None).ConfigureAwait(false);
    }

    private unsafe int ReadCore(Memory<byte> destination, CancellationToken cancellationToken)
    {
        Span<DarwinNative.PollFd> fds = stackalloc DarwinNative.PollFd[3];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fds[0] = new DarwinNative.PollFd { Fd = StdinFd, Events = DarwinNative.PollIn };
            fds[1] = new DarwinNative.PollFd { Fd = _wakeReadFd, Events = DarwinNative.PollIn };
            fds[2] = new DarwinNative.PollFd { Fd = _signalReadFd, Events = DarwinNative.PollIn };
            int rc;
            fixed (DarwinNative.PollFd* p = fds) rc = DarwinNative.poll(p, 3, -1);
            if (rc < 0)
            {
                if (Marshal.GetLastPInvokeError() == DarwinNative.EIntr) continue;
                throw new IOException("poll(2) failed reading the terminal.");
            }
            if ((fds[2].REvents & DarwinNative.PollIn) != 0)
            {
                var signum = DrainSignalPipe();
                if (HandleSignal(signum)) return 0;
                continue;
            }
            if ((fds[1].REvents & DarwinNative.PollIn) != 0)
            {
                DrainWakePipe();
                cancellationToken.ThrowIfCancellationRequested();
                continue;
            }
            if ((fds[0].REvents & DarwinNative.PollIn) != 0)
            {
                fixed (byte* buf = destination.Span)
                {
                    nint r;
                    do { r = DarwinNative.read(StdinFd, buf, (nuint)destination.Length); }
                    while (r < 0 && Marshal.GetLastPInvokeError() == DarwinNative.EIntr);
                    if (r < 0) throw new IOException("read(2) failed reading the terminal.");
                    return (int)r;
                }
            }
        }
    }

    private bool HandleSignal(int signum)
    {
        if (signum == DarwinNative.SigTerm || signum == DarwinNative.SigHup)
        {
            RestoreMode();
            return true;
        }
        if (signum == DarwinNative.SigTstp)
        {
            RestoreMode();
            DarwinNative.kill(DarwinNative.getpid(), 17 /* SIGSTOP on Darwin: uncatchable, stops until SIGCONT */);
            ApplyRawMode();
            return false;
        }
        if (signum == DarwinNative.SigCont)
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
                do { written = DarwinNative.write(StdoutFd, buf + offset, (nuint)(data.Length - offset)); }
                while (written < 0 && Marshal.GetLastPInvokeError() == DarwinNative.EIntr);
                if (written < 0)
                {
                    if (Marshal.GetLastPInvokeError() == DarwinNative.EAgain) continue;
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
        fixed (int* p = wake) { if (DarwinNative.pipe(p) != 0) throw new IOException("pipe(2) failed creating the cancellation wake pipe."); }
        DarwinNative.fcntl_setfd(wake[0], DarwinNative.FSetFd, DarwinNative.FdCloExec);
        DarwinNative.fcntl_setfd(wake[1], DarwinNative.FSetFd, DarwinNative.FdCloExec);
        _wakeReadFd = wake[0]; _wakeWriteFd = wake[1];

        Span<int> sig = stackalloc int[2];
        fixed (int* p = sig) { if (DarwinNative.pipe(p) != 0) throw new IOException("pipe(2) failed creating the signal wake pipe."); }
        DarwinNative.fcntl_setfd(sig[0], DarwinNative.FSetFd, DarwinNative.FdCloExec);
        DarwinNative.fcntl_setfd(sig[1], DarwinNative.FSetFd, DarwinNative.FdCloExec);
        _signalReadFd = sig[0];
        s_signalWriteFd = sig[1];
    }

    private void ClosePipes()
    {
        if (_wakeReadFd >= 0) { DarwinNative.close(_wakeReadFd); DarwinNative.close(_wakeWriteFd); _wakeReadFd = _wakeWriteFd = -1; }
        if (_signalReadFd >= 0) { DarwinNative.close(_signalReadFd); DarwinNative.close(s_signalWriteFd); _signalReadFd = -1; s_signalWriteFd = -1; }
    }

    private unsafe void WakeSelf()
    {
        if (_wakeWriteFd < 0) return;
        byte b = 1;
        DarwinNative.write(_wakeWriteFd, &b, 1);
    }

    private unsafe void DrainWakePipe()
    {
        byte b;
        DarwinNative.read(_wakeReadFd, &b, 1);
    }

    private unsafe int DrainSignalPipe()
    {
        byte b = 0;
        DarwinNative.read(_signalReadFd, &b, 1);
        return b;
    }

    private static void InstallSignalHandlers()
    {
        unsafe
        {
            var handler = (nint)(delegate* unmanaged[Cdecl]<int, void>)&OnSignal;
            DarwinNative.signal(DarwinNative.SigTerm, handler);
            DarwinNative.signal(DarwinNative.SigHup, handler);
            DarwinNative.signal(DarwinNative.SigTstp, handler);
            DarwinNative.signal(DarwinNative.SigCont, handler);
        }
    }

    private static void UninstallSignalHandlers()
    {
        const nint sigDfl = 0;
        DarwinNative.signal(DarwinNative.SigTerm, sigDfl);
        DarwinNative.signal(DarwinNative.SigHup, sigDfl);
        DarwinNative.signal(DarwinNative.SigTstp, sigDfl);
        DarwinNative.signal(DarwinNative.SigCont, sigDfl);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnSignal(int signum)
    {
        var fd = s_signalWriteFd;
        if (fd < 0) return;
        var b = (byte)signum;
        DarwinNative.write(fd, &b, 1);
    }
}
