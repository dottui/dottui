// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DotTui.Terminal.Pty;

/// <summary>Owns a pseudo-terminal master descriptor and closes it exactly once, after every in-flight read or write has released its reference.</summary>
internal sealed class PtyMasterHandle : SafeHandleMinusOneIsInvalid
{
    public PtyMasterHandle(int fd) : base(ownsHandle: true) => SetHandle(fd);

    protected override bool ReleaseHandle() => UnixPtyApi.Close((int)handle) == 0;
}

/// <summary>The master side of a pseudo-terminal as a stream. Reads poll in short slices instead of blocking indefinitely, so a cancellation token or <see cref="Stream.Dispose()"/> always unblocks them, and Linux's <c>EIO</c> after the last slave closes is reported as a normal end of stream.</summary>
internal sealed unsafe class UnixPtyStream(PtyMasterHandle handle) : Stream
{
    private const int PollSliceMilliseconds = 100;
    private volatile bool _closed;

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => ReadCore(buffer.AsSpan(offset, count), CancellationToken.None);
    public override int Read(Span<byte> buffer) => ReadCore(buffer, CancellationToken.None);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<int>(cancellationToken)
            : new ValueTask<int>(Task.Run(() => ReadCore(buffer.Span, cancellationToken), cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => WriteCore(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) => WriteCore(buffer);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : new ValueTask(Task.Run(() => WriteCore(buffer.Span), cancellationToken));

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int ReadCore(Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty) return 0;
        var added = false;
        try
        {
            handle.DangerousAddRef(ref added);
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }
        try
        {
            var fd = (int)handle.DangerousGetHandle();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_closed) return 0;
                var ready = UnixPtyApi.PollReadable(fd, PollSliceMilliseconds);
                if (ready < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    if (errno == UnixPtyApi.EIntr) continue;
                    throw new IOException("poll on the pseudo-terminal failed.", new Win32Exception(errno));
                }
                if (ready == 0) continue;
                nint n;
                fixed (byte* p = buffer) n = UnixPtyApi.Read(fd, p, (nuint)buffer.Length);
                if (n > 0) return (int)n;
                if (n == 0) return 0;
                var readErrno = Marshal.GetLastPInvokeError();
                if (readErrno == UnixPtyApi.EIntr || readErrno == UnixPtyApi.EAgain) continue;
                // Linux reports "every slave descriptor is closed" as EIO rather than end-of-file.
                if (readErrno == UnixPtyApi.EIo) return 0;
                throw new IOException("read from the pseudo-terminal failed.", new Win32Exception(readErrno));
            }
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        var added = false;
        try
        {
            handle.DangerousAddRef(ref added);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(UnixPtyStream));
        }
        try
        {
            var fd = (int)handle.DangerousGetHandle();
            while (!buffer.IsEmpty)
            {
                nint n;
                fixed (byte* p = buffer) n = UnixPtyApi.Write(fd, p, (nuint)buffer.Length);
                if (n < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    if (errno == UnixPtyApi.EIntr || errno == UnixPtyApi.EAgain) continue;
                    throw new IOException("write to the pseudo-terminal failed.", new Win32Exception(errno));
                }
                buffer = buffer[(int)n..];
            }
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }

    protected override void Dispose(bool disposing)
    {
        _closed = true;
        if (disposing) handle.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The Linux/macOS backend: <c>posix_openpt</c>/<c>grantpt</c>/<c>unlockpt</c> for the master, then <c>posix_spawnp</c> with <c>POSIX_SPAWN_SETSID</c> opening the slave as the child's stdin/stdout/stderr. The runtime never forks.</summary>
internal sealed class UnixPtyBackend : IPtyBackend
{
    private static readonly TimeSpan s_graceBeforeKill = TimeSpan.FromSeconds(2);

    private readonly PtyMasterHandle _master;
    private readonly UnixPtyStream _stream;
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _exited;
    private int _disposed;

    private UnixPtyBackend(PtyMasterHandle master, int processId)
    {
        _master = master;
        _stream = new UnixPtyStream(master);
        ProcessId = processId;
        new Thread(WaitLoop) { IsBackground = true, Name = $"DotTui.Pty.Wait[{processId}]" }.Start();
    }

    public Stream Stream => _stream;
    public int ProcessId { get; }
    public Task<int> Exited => _exit.Task;

    public static UnixPtyBackend Start(PtyStartInfo info)
    {
        var master = new PtyMasterHandle(CheckErrno(UnixPtyApi.OpenMaster(), "posix_openpt"));
        try
        {
            var fd = (int)master.DangerousGetHandle();
            CheckErrno(UnixPtyApi.GrantPt(fd), "grantpt");
            CheckErrno(UnixPtyApi.UnlockPt(fd), "unlockpt");
            var slavePath = UnixPtyApi.SlaveName(fd, out var nameError)
                ?? throw new Win32Exception(nameError, "ptsname failed");
            // macOS rejects TIOCSWINSZ on a master whose slave has never been opened, so the initial size is set
            // through a parent-held slave descriptor (as openpty does), kept open until the child has its own.
            var slave = CheckErrno(UnixPtyApi.OpenSlave(slavePath), "open(slave)");
            int pid;
            try
            {
                CheckErrno(UnixPtyApi.SetWindowSize(slave, info.Size.Width, info.Size.Height), "ioctl(TIOCSWINSZ)");
                pid = Spawn(info, fd, slavePath);
            }
            finally
            {
                UnixPtyApi.Close(slave);
            }
            return new UnixPtyBackend(master, pid);
        }
        catch
        {
            master.Dispose();
            throw;
        }
    }

    private static int CheckErrno(int result, string call)
    {
        if (result < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw new Win32Exception(errno, $"{call} failed (errno {errno})");
        }
        return result;
    }

    private static unsafe int Spawn(PtyStartInfo info, int masterFd, string slavePath)
    {
        var allocations = new List<nint>();
        var attr = (nint)NativeMemory.AllocZeroed(512);
        var actions = (nint)NativeMemory.AllocZeroed(512);
        var sigset = (nint)NativeMemory.AllocZeroed(512);
        var attrInitialised = false;
        var actionsInitialised = false;
        byte** argv = null;
        byte** envp = null;
        try
        {
            byte* Utf8(string s)
            {
                var p = Marshal.StringToCoTaskMemUTF8(s);
                allocations.Add(p);
                return (byte*)p;
            }

            SpawnCheck(UnixPtyApi.AttrInit(attr), "posix_spawnattr_init");
            attrInitialised = true;
            // A runtime-owned thread may have blocked or ignored signals (SIGPIPE is ignored process-wide); the child must start clean.
            SpawnCheck(UnixPtyApi.SigEmptySet(sigset), "sigemptyset");
            SpawnCheck(UnixPtyApi.AttrSetSigMask(attr, sigset), "posix_spawnattr_setsigmask");
            SpawnCheck(UnixPtyApi.SigFillSet(sigset), "sigfillset");
            SpawnCheck(UnixPtyApi.AttrSetSigDefault(attr, sigset), "posix_spawnattr_setsigdefault");
            var flagsResult = UnixPtyApi.AttrSetFlags(attr, (short)((ushort)UnixPtyApi.SpawnSetSigDef | (ushort)UnixPtyApi.SpawnSetSigMask | (ushort)UnixPtyApi.SpawnSetSid));
            if (flagsResult != 0)
            {
                // EINVAL/ENOSYS: this libc predates POSIX_SPAWN_SETSID (glibc < 2.26, old musl, macOS < 10.15).
                throw new PlatformNotSupportedException($"posix_spawnattr_setflags rejected POSIX_SPAWN_SETSID (errno {flagsResult}); a pseudo-terminal child cannot get a controlling terminal on this system without fork.");
            }

            SpawnCheck(UnixPtyApi.ActionsInit(actions), "posix_spawn_file_actions_init");
            actionsInitialised = true;
            if (info.WorkingDirectory is { } cwd)
            {
                int chdirResult;
                try
                {
                    chdirResult = UnixPtyApi.ActionsAddChdir(actions, Utf8(cwd));
                }
                catch (EntryPointNotFoundException e)
                {
                    throw new PlatformNotSupportedException("PtyStartInfo.WorkingDirectory needs posix_spawn_file_actions_addchdir_np, which this libc does not provide.", e);
                }
                SpawnCheck(chdirResult, "posix_spawn_file_actions_addchdir_np");
            }
            // The child is a session leader by now, so opening the slave without O_NOCTTY makes it the controlling terminal.
            SpawnCheck(UnixPtyApi.ActionsAddOpen(actions, 0, Utf8(slavePath), UnixPtyApi.ORdwr), "posix_spawn_file_actions_addopen");
            SpawnCheck(UnixPtyApi.ActionsAddDup2(actions, 0, 1), "posix_spawn_file_actions_adddup2");
            SpawnCheck(UnixPtyApi.ActionsAddDup2(actions, 0, 2), "posix_spawn_file_actions_adddup2");
            SpawnCheck(UnixPtyApi.ActionsAddClose(actions, masterFd), "posix_spawn_file_actions_addclose");

            argv = (byte**)NativeMemory.AllocZeroed((nuint)(info.Arguments.Count + 2), (nuint)sizeof(byte*));
            argv[0] = Utf8(info.FileName);
            for (var i = 0; i < info.Arguments.Count; i++) argv[i + 1] = Utf8(info.Arguments[i]);

            var env = info.BuildEnvironment(PtyStartInfo.CurrentEnvironment());
            envp = (byte**)NativeMemory.AllocZeroed((nuint)(env.Count + 1), (nuint)sizeof(byte*));
            for (var i = 0; i < env.Count; i++) envp[i] = Utf8($"{env[i].Key}={env[i].Value}");

            int pid;
            var rc = UnixPtyApi.SpawnP(&pid, argv[0], actions, attr, argv, envp);
            if (rc != 0) throw new Win32Exception(rc, $"Cannot start '{info.FileName}'");
            return pid;
        }
        finally
        {
            if (actionsInitialised) UnixPtyApi.ActionsDestroy(actions);
            if (attrInitialised) UnixPtyApi.AttrDestroy(attr);
            NativeMemory.Free((void*)attr);
            NativeMemory.Free((void*)actions);
            NativeMemory.Free((void*)sigset);
            NativeMemory.Free(argv);
            NativeMemory.Free(envp);
            foreach (var p in allocations) Marshal.FreeCoTaskMem(p);
        }
    }

    private static void SpawnCheck(int errno, string call)
    {
        if (errno != 0) throw new Win32Exception(errno, $"{call} failed");
    }

    private void WaitLoop()
    {
        var code = UnixPtyApi.WaitForExit(ProcessId);
        Volatile.Write(ref _exited, 1);
        _exit.TrySetResult(code);
    }

    public void Resize(Size size)
    {
        var added = false;
        try
        {
            _master.DangerousAddRef(ref added);
            var result = UnixPtyApi.SetWindowSize((int)_master.DangerousGetHandle(), size.Width, size.Height);
            if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "ioctl(TIOCSWINSZ) failed");
        }
        catch (ObjectDisposedException)
        {
            // The pseudo-terminal is already closed; resizing it is a no-op.
        }
        finally
        {
            if (added) _master.DangerousRelease();
        }
    }

    public void Kill() => Signal(UnixPtyApi.SigHup);

    // The child is a session leader, so its pid is also its process group id; signalling the group reaches the jobs a shell started.
    private void Signal(int signal)
    {
        if (Volatile.Read(ref _exited) != 0) return;
        if (UnixPtyApi.KillProcessGroup(ProcessId, signal) != 0) UnixPtyApi.Kill(ProcessId, signal);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (!_exit.Task.IsCompleted)
        {
            Signal(UnixPtyApi.SigHup);
            if (await Task.WhenAny(_exit.Task, Task.Delay(s_graceBeforeKill)).ConfigureAwait(false) != _exit.Task)
            {
                Signal(UnixPtyApi.SigKill);
                await Task.WhenAny(_exit.Task, Task.Delay(s_graceBeforeKill)).ConfigureAwait(false);
            }
        }
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
