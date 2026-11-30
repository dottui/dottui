// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using DotTui.Terminal.Native;

namespace DotTui.Terminal.Pty;

/// <summary>Selects the Linux or Darwin P/Invoke set for the pseudo-terminal and posix_spawn calls, which have identical shapes but live in different native classes because their library names and constants differ.</summary>
internal static unsafe class UnixPtyApi
{
    private static bool Mac
    {
        get
        {
            if (OperatingSystem.IsMacOS()) return true;
            if (OperatingSystem.IsLinux()) return false;
            throw new PlatformNotSupportedException("Pseudo-terminal processes are supported on Linux, macOS and Windows only.");
        }
    }

    internal static short SpawnSetSigDef => Mac ? DarwinNative.PosixSpawnSetSigDef : LinuxNative.PosixSpawnSetSigDef;
    internal static short SpawnSetSigMask => Mac ? DarwinNative.PosixSpawnSetSigMask : LinuxNative.PosixSpawnSetSigMask;
    internal static short SpawnSetSid => Mac ? DarwinNative.PosixSpawnSetSid : LinuxNative.PosixSpawnSetSid;
    internal static int EIo => Mac ? DarwinNative.EIo : LinuxNative.EIo;
    internal static int EIntr => Mac ? DarwinNative.EIntr : LinuxNative.EIntr;
    internal static int EAgain => Mac ? DarwinNative.EAgain : LinuxNative.EAgain;
    internal static int EChild => Mac ? DarwinNative.EChild : LinuxNative.EChild;
    internal static int ORdwr => Mac ? DarwinNative.ORdwr : LinuxNative.ORdwr;
    internal static int SigHup => Mac ? DarwinNative.SigHup : LinuxNative.SigHup;
    internal static int SigKill => Mac ? DarwinNative.SigKill : LinuxNative.SigKill;
    internal static short PollIn => Mac ? DarwinNative.PollIn : LinuxNative.PollIn;

    internal static int OpenMaster()
    {
        var flags = Mac ? DarwinNative.ORdwr | DarwinNative.ONoCtty | DarwinNative.OCloExec : LinuxNative.ORdwr | LinuxNative.ONoCtty | LinuxNative.OCloExec;
        return Mac ? DarwinNative.posix_openpt(flags) : LinuxNative.posix_openpt(flags);
    }

    internal static int GrantPt(int fd) => Mac ? DarwinNative.grantpt(fd) : LinuxNative.grantpt(fd);

    internal static int UnlockPt(int fd) => Mac ? DarwinNative.unlockpt(fd) : LinuxNative.unlockpt(fd);

    /// <summary>Returns the slave device path for the master <paramref name="fd"/>, or null on failure (errno from <see cref="Marshal.GetLastPInvokeError"/> on macOS, the return value on Linux, surfaced through <paramref name="error"/>).</summary>
    internal static string? SlaveName(int fd, out int error)
    {
        error = 0;
        if (Mac)
        {
            lock (s_ptsnameLock)
            {
                var p = DarwinNative.ptsname(fd);
                if (p == 0) { error = Marshal.GetLastPInvokeError(); return null; }
                return Marshal.PtrToStringUTF8(p);
            }
        }
        var buffer = stackalloc byte[256];
        error = LinuxNative.ptsname_r(fd, buffer, 256);
        return error == 0 ? Marshal.PtrToStringUTF8((nint)buffer) : null;
    }

    private static readonly Lock s_ptsnameLock = new();

    /// <summary>Opens the slave device for the parent's own use: never as its controlling terminal, and closed on exec so a spawned child does not inherit it.</summary>
    internal static int OpenSlave(string path)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        fixed (byte* p = bytes)
            return Mac ? DarwinNative.open(p, DarwinNative.ORdwr | DarwinNative.ONoCtty | DarwinNative.OCloExec) : LinuxNative.open(p, LinuxNative.ORdwr | LinuxNative.ONoCtty | LinuxNative.OCloExec);
    }

    internal static int SetWindowSize(int fd, int columns, int rows)
    {
        if (Mac)
        {
            var ws = new DarwinNative.Winsize { Row = (ushort)rows, Col = (ushort)columns };
            return DarwinNative.ioctl_swinsz(fd, DarwinNative.TiocSwinsz, in ws);
        }
        var lws = new LinuxNative.Winsize { Row = (ushort)rows, Col = (ushort)columns };
        return LinuxNative.ioctl_swinsz(fd, LinuxNative.TiocSwinsz, in lws);
    }

    internal static int AttrInit(nint attr) => Mac ? DarwinNative.posix_spawnattr_init(attr) : LinuxNative.posix_spawnattr_init(attr);
    internal static int AttrDestroy(nint attr) => Mac ? DarwinNative.posix_spawnattr_destroy(attr) : LinuxNative.posix_spawnattr_destroy(attr);
    internal static int AttrSetFlags(nint attr, short flags) => Mac ? DarwinNative.posix_spawnattr_setflags(attr, flags) : LinuxNative.posix_spawnattr_setflags(attr, flags);
    internal static int AttrSetSigMask(nint attr, nint set) => Mac ? DarwinNative.posix_spawnattr_setsigmask(attr, set) : LinuxNative.posix_spawnattr_setsigmask(attr, set);
    internal static int AttrSetSigDefault(nint attr, nint set) => Mac ? DarwinNative.posix_spawnattr_setsigdefault(attr, set) : LinuxNative.posix_spawnattr_setsigdefault(attr, set);
    internal static int SigEmptySet(nint set) => Mac ? DarwinNative.sigemptyset(set) : LinuxNative.sigemptyset(set);
    internal static int SigFillSet(nint set) => Mac ? DarwinNative.sigfillset(set) : LinuxNative.sigfillset(set);
    internal static int ActionsInit(nint actions) => Mac ? DarwinNative.posix_spawn_file_actions_init(actions) : LinuxNative.posix_spawn_file_actions_init(actions);
    internal static int ActionsDestroy(nint actions) => Mac ? DarwinNative.posix_spawn_file_actions_destroy(actions) : LinuxNative.posix_spawn_file_actions_destroy(actions);
    internal static int ActionsAddOpen(nint actions, int fd, byte* path, int oflag) => Mac ? DarwinNative.posix_spawn_file_actions_addopen(actions, fd, path, oflag, 0) : LinuxNative.posix_spawn_file_actions_addopen(actions, fd, path, oflag, 0);
    internal static int ActionsAddDup2(nint actions, int fd, int newFd) => Mac ? DarwinNative.posix_spawn_file_actions_adddup2(actions, fd, newFd) : LinuxNative.posix_spawn_file_actions_adddup2(actions, fd, newFd);
    internal static int ActionsAddClose(nint actions, int fd) => Mac ? DarwinNative.posix_spawn_file_actions_addclose(actions, fd) : LinuxNative.posix_spawn_file_actions_addclose(actions, fd);
    internal static int ActionsAddChdir(nint actions, byte* path) => Mac ? DarwinNative.posix_spawn_file_actions_addchdir_np(actions, path) : LinuxNative.posix_spawn_file_actions_addchdir_np(actions, path);
    internal static int SpawnP(int* pid, byte* file, nint actions, nint attr, byte** argv, byte** envp) => Mac ? DarwinNative.posix_spawnp(pid, file, actions, attr, argv, envp) : LinuxNative.posix_spawnp(pid, file, actions, attr, argv, envp);

    /// <summary>Blocks until <paramref name="pid"/> exits and returns its shell-style exit code (128 + signal when killed by a signal), or -1 when it cannot be waited for.</summary>
    internal static int WaitForExit(int pid)
    {
        int status;
        while (true)
        {
            var r = Mac ? DarwinNative.waitpid(pid, &status, 0) : LinuxNative.waitpid(pid, &status, 0);
            if (r == pid) break;
            if (r < 0 && Marshal.GetLastPInvokeError() == EIntr) continue;
            return -1;
        }
        var signal = status & 0x7f;
        return signal == 0 ? (status >> 8) & 0xff : 128 + signal;
    }

    internal static int KillProcessGroup(int pgid, int signal) => Mac ? DarwinNative.killpg(pgid, signal) : LinuxNative.killpg(pgid, signal);
    internal static int Kill(int pid, int signal) => Mac ? DarwinNative.kill(pid, signal) : LinuxNative.kill(pid, signal);
    internal static int Close(int fd) => Mac ? DarwinNative.close(fd) : LinuxNative.close(fd);

    /// <summary>Waits up to <paramref name="timeoutMilliseconds"/> for the descriptor to become readable or hang up; returns the revents, 0 on timeout, or a negative errno-style failure (-1).</summary>
    internal static int PollReadable(int fd, int timeoutMilliseconds)
    {
        if (Mac)
        {
            var pfd = new DarwinNative.PollFd { Fd = fd, Events = DarwinNative.PollIn };
            var r = DarwinNative.poll(&pfd, 1, timeoutMilliseconds);
            return r < 0 ? -1 : r == 0 ? 0 : Math.Max(1, (int)pfd.REvents);
        }
        var lfd = new LinuxNative.PollFd { Fd = fd, Events = LinuxNative.PollIn };
        var lr = LinuxNative.poll(&lfd, 1, timeoutMilliseconds);
        return lr < 0 ? -1 : lr == 0 ? 0 : Math.Max(1, (int)lfd.REvents);
    }

    internal static nint Read(int fd, byte* buffer, nuint count) => Mac ? DarwinNative.read(fd, buffer, count) : LinuxNative.read(fd, buffer, count);
    internal static nint Write(int fd, byte* buffer, nuint count) => Mac ? DarwinNative.write(fd, buffer, count) : LinuxNative.write(fd, buffer, count);
}
