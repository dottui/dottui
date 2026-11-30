// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DotTui.Terminal.Native;
using Microsoft.Win32.SafeHandles;

namespace DotTui.Terminal.Pty;

/// <summary>The Windows backend: a ConPTY pseudo-console (Windows 10 1809 or later) wired to two anonymous pipes, with the child created by <c>CreateProcessW</c> carrying a <c>PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE</c> attribute.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPtyBackend : IPtyBackend
{
    private static readonly TimeSpan s_drainTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_graceBeforeKill = TimeSpan.FromSeconds(2);

    private readonly Lock _consoleGate = new();
    private readonly DuplexPipeStream _stream;
    private readonly Stream _output;
    private readonly nint _process;
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private nint _console;
    private int _disposed;

    private WindowsPtyBackend(nint console, nint process, int processId, Stream output, Stream input)
    {
        _console = console;
        _process = process;
        ProcessId = processId;
        _output = output;
        _stream = new DuplexPipeStream(output, input);
        new Thread(WaitLoop) { IsBackground = true, Name = $"DotTui.Pty.Wait[{processId}]" }.Start();
    }

    public Stream Stream => _stream;
    public int ProcessId { get; }
    public Task<int> Exited => _exit.Task;

    public static unsafe WindowsPtyBackend Start(PtyStartInfo info)
    {
        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        nint console = 0, attributeList = 0;
        var attributeListInitialised = false;
        // The pipe ends are released in whichever branch ends up owning them.
        try
        {
            if (!WindowsNative.CreatePipe(out inputRead, out inputWrite, 0, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed");
            if (!WindowsNative.CreatePipe(out outputRead, out outputWrite, 0, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed");

            int hr;
            try
            {
                hr = WindowsNative.CreatePseudoConsole(new WindowsNative.Coord { X = (short)info.Size.Width, Y = (short)info.Size.Height }, inputRead, outputWrite, 0, out console);
            }
            catch (EntryPointNotFoundException e)
            {
                throw new PlatformNotSupportedException("ConPTY needs Windows 10 version 1809 or later (CreatePseudoConsole is missing from kernel32).", e);
            }
            if (hr < 0) throw Marshal.GetExceptionForHR(hr) ?? new Win32Exception(hr, "CreatePseudoConsole failed");
            // The pseudo-console holds its own references; ours would keep the pipes open after the child ends.
            inputRead.Dispose();
            outputWrite.Dispose();

            nuint size = 0;
            WindowsNative.InitializeProcThreadAttributeList(0, 1, 0, ref size);
            attributeList = (nint)NativeMemory.AllocZeroed(size);
            if (!WindowsNative.InitializeProcThreadAttributeList(attributeList, 1, 0, ref size)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "InitializeProcThreadAttributeList failed");
            attributeListInitialised = true;
            // The attribute value is the HPCON itself, not a pointer to it.
            if (!WindowsNative.UpdateProcThreadAttribute(attributeList, 0, WindowsNative.ProcThreadAttributePseudoConsole, console, (nuint)sizeof(nint), 0, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "UpdateProcThreadAttribute failed");

            var startup = new WindowsNative.StartupInfoEx { AttributeList = attributeList };
            startup.StartupInfo.Cb = (uint)sizeof(WindowsNative.StartupInfoEx);
            // Without explicit (invalid) standard handles the child inherits this process's redirected stdio and
            // writes there instead of to the pseudo-console, so nothing reaches the output pipe.
            startup.StartupInfo.Flags = WindowsNative.StartfUseStdHandles;
            startup.StartupInfo.StdInput = startup.StartupInfo.StdOutput = startup.StartupInfo.StdError = WindowsNative.InvalidHandleValue;

            // CreateProcessW may modify the command line buffer, so it must be writable and NUL-terminated.
            var commandLine = (WindowsCommandLine.Build(info.FileName, info.Arguments) + "\0").ToCharArray();
            var environment = WindowsCommandLine.BuildEnvironmentBlock(info.BuildEnvironment(PtyStartInfo.CurrentEnvironment())).ToCharArray();
            WindowsNative.ProcessInformation processInformation;
            bool ok;
            int error = 0;
            fixed (char* commandLinePointer = commandLine)
            fixed (char* environmentPointer = environment)
            {
                ok = WindowsNative.CreateProcessW(0, commandLinePointer, 0, 0, false,
                    WindowsNative.ExtendedStartupInfoPresent | WindowsNative.CreateUnicodeEnvironment,
                    environmentPointer, info.WorkingDirectory, ref startup, out processInformation);
                if (!ok) error = Marshal.GetLastPInvokeError();
            }
            if (!ok) throw new Win32Exception(error, $"Cannot start '{info.FileName}'");
            WindowsNative.CloseHandle(processInformation.Thread);

            var output = new FileStream(outputRead, FileAccess.Read, bufferSize: 0, isAsync: false);
            var input = new FileStream(inputWrite, FileAccess.Write, bufferSize: 0, isAsync: false);
            var backend = new WindowsPtyBackend(console, processInformation.Process, (int)processInformation.ProcessId, output, input);
            console = 0;
            return backend;
        }
        catch
        {
            if (console != 0) WindowsNative.ClosePseudoConsole(console);
            inputRead?.Dispose();
            inputWrite?.Dispose();
            outputRead?.Dispose();
            outputWrite?.Dispose();
            throw;
        }
        finally
        {
            if (attributeListInitialised) WindowsNative.DeleteProcThreadAttributeList(attributeList);
            if (attributeList != 0) NativeMemory.Free((void*)attributeList);
        }
    }

    private void WaitLoop()
    {
        WindowsNative.WaitForSingleObject(_process, WindowsNative.Infinite);
        var code = WindowsNative.GetExitCodeProcess(_process, out var raw) ? unchecked((int)raw) : -1;
        _exit.TrySetResult(code);
    }

    public void Resize(Size size)
    {
        lock (_consoleGate)
        {
            if (_console == 0) return;
            var hr = WindowsNative.ResizePseudoConsole(_console, new WindowsNative.Coord { X = (short)size.Width, Y = (short)size.Height });
            if (hr < 0) throw Marshal.GetExceptionForHR(hr) ?? new Win32Exception(hr, "ResizePseudoConsole failed");
        }
    }

    public void Kill()
    {
        if (!_exit.Task.IsCompleted) WindowsNative.TerminateProcess(_process, 1);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // 1. End of input for the child.
        _stream.CloseWrite();

        // 2. ClosePseudoConsole can block until the output pipe is drained, so it runs off-thread while we keep reading to EOF.
        nint console;
        lock (_consoleGate)
        {
            console = _console;
            _console = 0;
        }
        var drain = Task.Run(() =>
        {
            var buffer = new byte[4096];
            try
            {
                while (_output.Read(buffer, 0, buffer.Length) > 0) { }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // Broken pipe: the pseudo-console has gone, which is the end of output we were waiting for.
            }
        });
        var close = console == 0 ? Task.CompletedTask : Task.Run(() => WindowsNative.ClosePseudoConsole(console));
        await Task.WhenAny(Task.WhenAll(close, drain), Task.Delay(s_drainTimeout)).ConfigureAwait(false);

        // 3. Anything still running after the grace period is terminated, then the output pipe and process handle are released.
        if (await Task.WhenAny(_exit.Task, Task.Delay(s_graceBeforeKill)).ConfigureAwait(false) != _exit.Task)
        {
            Kill();
            await Task.WhenAny(_exit.Task, Task.Delay(s_graceBeforeKill)).ConfigureAwait(false);
        }
        await _stream.DisposeAsync().ConfigureAwait(false);
        if (_exit.Task.IsCompleted) WindowsNative.CloseHandle(_process);
    }
}
