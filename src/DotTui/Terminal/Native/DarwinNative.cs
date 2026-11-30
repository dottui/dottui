// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace DotTui.Terminal.Native;

// Struct layout, control-character indices and flag values transcribed from Apple's public
// XNU source (bsd/sys/termios.h, APSL-2.0): tcflag_t/speed_t are `unsigned long` (8 bytes on
// the LP64 ABI used by both x86_64 and arm64 macOS), cc_t is `unsigned char`, NCCS=20. This
// differs from the Linux/musl layout (4-byte tcflag_t, NCCS=32) and must not be shared with it.
// Unverifiable on this Linux sandbox; confirmed by the native abi-probe on macOS CI runners.
internal static partial class DarwinNative
{
    internal const string LibSystem = "libSystem.B.dylib";
    internal const int Nccs = 20;

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct Termios
    {
        public ulong CIflag, COflag, CCflag, CLflag;
        public fixed byte CCc[Nccs];
        public ulong CIspeed, COspeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Winsize
    {
        public ushort Row, Col, XPixel, YPixel;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd
    {
        public int Fd;
        public short Events;
        public short REvents;
    }

    internal const uint TiocgWinsz = 0x40087468;
    internal const int TcsaNow = 0, TcsaDrain = 1, TcsaFlush = 2;

    internal const ulong ISig = 0x80, ICanon = 0x100, Echo = 0x8, EchoE = 0x2, IExten = 0x400;
    internal const ulong IXon = 0x200, ICrnl = 0x100, BrkInt = 0x2, InPck = 0x10, IStrip = 0x20, IgnBrk = 0x1;
    internal const ulong OPost = 0x1, CSize = 0x300, Cs8 = 0x300;
    internal const int Vmin = 16, Vtime = 17;

    internal const short PollIn = 0x0001;
    internal const int EIntr = 4, EAgain = 35;

    internal const int SigHup = 1, SigInt = 2, SigQuit = 3, SigTerm = 15, SigCont = 19, SigTstp = 18, SigWinch = 28;
    internal const int SigStop = 17;

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int tcgetattr(int fd, out Termios termios);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int tcsetattr(int fd, int optionalActions, in Termios termios);

    // ioctl and fcntl are variadic. Apple's arm64 ABI passes every variadic argument on the stack, never in a
    // register, and P/Invoke cannot emit a variadic call: a plain three-parameter import puts the argument in x2,
    // where the callee's va_arg never looks. The *Stack imports fill x2-x7 with six unused parameters so the real
    // argument lands in the first stack slot, which is where va_arg reads it. x86_64 macOS passes variadic
    // arguments in the same registers as fixed ones, so it keeps the plain shape.
    private static bool VariadicArgumentsOnStack => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [LibraryImport(LibSystem, EntryPoint = "ioctl", SetLastError = true)]
    private static unsafe partial int IoctlRegister(int fd, nuint request, void* argument);

    [LibraryImport(LibSystem, EntryPoint = "ioctl", SetLastError = true)]
    private static unsafe partial int IoctlStack(int fd, nuint request, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, void* argument);

    [LibraryImport(LibSystem, EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlRegister(int fd, int cmd, nint argument);

    [LibraryImport(LibSystem, EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlStack(int fd, int cmd, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, nint argument);

    private static unsafe int Ioctl(int fd, nuint request, void* argument) =>
        VariadicArgumentsOnStack ? IoctlStack(fd, request, 0, 0, 0, 0, 0, 0, argument) : IoctlRegister(fd, request, argument);

    internal static unsafe int ioctl_gwinsz(int fd, nuint request, out Winsize ws)
    {
        Winsize result;
        var rc = Ioctl(fd, request, &result);
        ws = result;
        return rc;
    }

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static unsafe partial int pipe(int* pipefd);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static unsafe partial nint read(int fd, byte* buf, nuint count);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static unsafe partial nint write(int fd, byte* buf, nuint count);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int close(int fd);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial nint signal(int signum, nint handler);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static unsafe partial int poll(PollFd* fds, nuint nfds, int timeoutMilliseconds);

    internal static int fcntl_setfd(int fd, int cmd, int arg) =>
        VariadicArgumentsOnStack ? FcntlStack(fd, cmd, 0, 0, 0, 0, 0, 0, arg) : FcntlRegister(fd, cmd, arg);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int kill(int pid, int sig);

    [LibraryImport(LibSystem)]
    internal static partial int getpid();

    [LibraryImport(LibSystem)]
    internal static partial int raise(int sig);

    internal const int FSetFd = 2, FdCloExec = 1;

    // ---- Pseudo-terminal master/slave creation and posix_spawn (see DotTui.Terminal.Pty.UnixPtyBackend) ----
    // Unverifiable on this Linux sandbox; values transcribed from Apple's public XNU headers.
    internal const int ORdwr = 2, ONoCtty = 0x20000, OCloExec = 0x1000000;
    internal const uint TiocSwinsz = 0x80087467;
    internal const short PosixSpawnSetSigDef = 0x04, PosixSpawnSetSigMask = 0x08, PosixSpawnSetSid = 0x400;
    internal const int EIo = 5, EChild = 10, ESrch = 3;
    internal const int SigKill = 9;
    internal const short PollErr = 0x0008, PollHup = 0x0010;

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int posix_openpt(int flags);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int grantpt(int fd);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int unlockpt(int fd);

    // ptsname_r does not exist on macOS; ptsname returns a pointer into static storage, so callers serialise.
    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial nint ptsname(int fd);

    // open is variadic, but the mode argument exists only with O_CREAT, so this fixed two-argument shape is exact.
    [LibraryImport(LibSystem, EntryPoint = "open", SetLastError = true)]
    internal static unsafe partial int open(byte* path, int flags);

    internal static unsafe int ioctl_swinsz(int fd, nuint request, in Winsize ws)
    {
        var value = ws;
        return Ioctl(fd, request, &value);
    }

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawnattr_init(nint attr);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawnattr_destroy(nint attr);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawnattr_setflags(nint attr, short flags);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawnattr_setsigmask(nint attr, nint sigset);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawnattr_setsigdefault(nint attr, nint sigset);

    [LibraryImport(LibSystem)]
    internal static partial int sigemptyset(nint sigset);

    [LibraryImport(LibSystem)]
    internal static partial int sigfillset(nint sigset);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawn_file_actions_init(nint actions);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawn_file_actions_destroy(nint actions);

    [LibraryImport(LibSystem)]
    internal static unsafe partial int posix_spawn_file_actions_addopen(nint actions, int fd, byte* path, int oflag, uint mode);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawn_file_actions_adddup2(nint actions, int fd, int newFd);

    [LibraryImport(LibSystem)]
    internal static partial int posix_spawn_file_actions_addclose(nint actions, int fd);

    [LibraryImport(LibSystem)]
    internal static unsafe partial int posix_spawn_file_actions_addchdir_np(nint actions, byte* path);

    [LibraryImport(LibSystem)]
    internal static unsafe partial int posix_spawnp(int* pid, byte* file, nint actions, nint attr, byte** argv, byte** envp);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static unsafe partial int waitpid(int pid, int* status, int options);

    [LibraryImport(LibSystem, SetLastError = true)]
    internal static partial int killpg(int pgrp, int sig);
}
