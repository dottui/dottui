// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace DotTui.Terminal.Native;

// Struct layout, control-character indices and flag bit values verified by compiling
// tests/native/abi-probe.c against glibc's <termios.h> (offsetof/sizeof match exactly)
// and cross-checked against musl's arch/generic/bits/termios.h, which is byte-identical
// to glibc on x86_64/arm64 for every field this transport touches (both mirror the Linux
// kernel termios ABI). One struct/constant set is therefore correct for glibc and musl.
internal static partial class LinuxNative
{
    internal const string LibC = "libc.so.6";
    internal const int Nccs = 32;

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct Termios
    {
        public uint CIflag, COflag, CCflag, CLflag;
        public byte CLine;
        public fixed byte CCc[Nccs];
        public uint CIspeed, COspeed;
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

    internal const uint TiocgWinsz = 0x5413;
    internal const int TcsaNow = 0, TcsaDrain = 1, TcsaFlush = 2;

    internal const uint ISig = 0x1, ICanon = 0x2, Echo = 0x8, EchoE = 0x10, IExten = 0x8000;
    internal const uint IXon = 0x400, ICrnl = 0x100, BrkInt = 0x2, InPck = 0x10, IStrip = 0x20, IgnBrk = 0x1;
    internal const uint OPost = 0x1, CSize = 0x30, Cs8 = 0x30;
    internal const int Vmin = 6, Vtime = 5;

    internal const short PollIn = 0x0001;
    internal const int EIntr = 4, EAgain = 11;

    internal const int SigHup = 1, SigInt = 2, SigQuit = 3, SigTerm = 15, SigCont = 18, SigTstp = 20, SigWinch = 28;
    internal const int SigStop = 19;

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int tcgetattr(int fd, out Termios termios);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int tcsetattr(int fd, int optionalActions, in Termios termios);

    [LibraryImport(LibC, EntryPoint = "ioctl", SetLastError = true)]
    internal static partial int ioctl_gwinsz(int fd, nuint request, out Winsize ws);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial int pipe2(int* pipefd, int flags);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial nint read(int fd, byte* buf, nuint count);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial nint write(int fd, byte* buf, nuint count);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int close(int fd);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial nint signal(int signum, nint handler);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial int poll(PollFd* fds, nuint nfds, int timeoutMilliseconds);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int kill(int pid, int sig);

    [LibraryImport(LibC)]
    internal static partial int getpid();

    [LibraryImport(LibC)]
    internal static partial int raise(int sig);

    internal const int OCloExec = 0x80000;

    // ---- Pseudo-terminal master/slave creation and posix_spawn (see DotTui.Terminal.Pty.UnixPtyBackend) ----
    internal const int ORdwr = 2, ONoCtty = 0x100;
    internal const uint TiocSwinsz = 0x5414;
    internal const short PosixSpawnSetSigDef = 0x04, PosixSpawnSetSigMask = 0x08, PosixSpawnSetSid = 0x80;
    internal const int EIo = 5, EChild = 10, ESrch = 3;
    internal const int SigKill = 9;
    internal const short PollErr = 0x0008, PollHup = 0x0010;

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int posix_openpt(int flags);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int grantpt(int fd);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int unlockpt(int fd);

    // ptsname_r reports failure through its return value (an errno), not errno itself.
    [LibraryImport(LibC)]
    internal static unsafe partial int ptsname_r(int fd, byte* buf, nuint buflen);

    // open is variadic, but the mode argument exists only with O_CREAT, so this fixed two-argument shape is exact.
    [LibraryImport(LibC, EntryPoint = "open", SetLastError = true)]
    internal static unsafe partial int open(byte* path, int flags);

    [LibraryImport(LibC, EntryPoint = "ioctl", SetLastError = true)]
    internal static partial int ioctl_swinsz(int fd, nuint request, in Winsize ws);

    [LibraryImport(LibC)]
    internal static partial int posix_spawnattr_init(nint attr);

    [LibraryImport(LibC)]
    internal static partial int posix_spawnattr_destroy(nint attr);

    [LibraryImport(LibC)]
    internal static partial int posix_spawnattr_setflags(nint attr, short flags);

    [LibraryImport(LibC)]
    internal static partial int posix_spawnattr_setsigmask(nint attr, nint sigset);

    [LibraryImport(LibC)]
    internal static partial int posix_spawnattr_setsigdefault(nint attr, nint sigset);

    [LibraryImport(LibC)]
    internal static partial int sigemptyset(nint sigset);

    [LibraryImport(LibC)]
    internal static partial int sigfillset(nint sigset);

    [LibraryImport(LibC)]
    internal static partial int posix_spawn_file_actions_init(nint actions);

    [LibraryImport(LibC)]
    internal static partial int posix_spawn_file_actions_destroy(nint actions);

    [LibraryImport(LibC)]
    internal static unsafe partial int posix_spawn_file_actions_addopen(nint actions, int fd, byte* path, int oflag, uint mode);

    [LibraryImport(LibC)]
    internal static partial int posix_spawn_file_actions_adddup2(nint actions, int fd, int newFd);

    [LibraryImport(LibC)]
    internal static partial int posix_spawn_file_actions_addclose(nint actions, int fd);

    // glibc 2.29+ and recent musl; absent entry points surface as EntryPointNotFoundException.
    [LibraryImport(LibC)]
    internal static unsafe partial int posix_spawn_file_actions_addchdir_np(nint actions, byte* path);

    [LibraryImport(LibC)]
    internal static unsafe partial int posix_spawnp(int* pid, byte* file, nint actions, nint attr, byte** argv, byte** envp);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial int waitpid(int pid, int* status, int options);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int killpg(int pgrp, int sig);
}
