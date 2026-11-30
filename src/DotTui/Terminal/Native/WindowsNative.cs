// SPDX-License-Identifier: MIT

using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace DotTui.Terminal.Native;

// P/Invoke declarations for the Win32 console API. Compiles on every OS (these are just
// extern signatures); only executes when SystemTerminalTransport selects WindowsTerminalTransport
// under RuntimeInformation.IsOSPlatform(OSPlatform.Windows). Unverifiable on this Linux sandbox;
// confirmed by the native abi-probe and PTY/ConPTY fixtures on Windows CI runners.
internal static partial class WindowsNative
{
    internal const string Kernel32 = "kernel32.dll";

    internal const int StdInputHandle = -10;
    internal const int StdOutputHandle = -11;

    internal const uint EnableProcessedInput = 0x0001;
    internal const uint EnableLineInput = 0x0002;
    internal const uint EnableEchoInput = 0x0004;
    internal const uint EnableWindowInput = 0x0008;
    internal const uint EnableMouseInput = 0x0010;
    internal const uint EnableInsertMode = 0x0020;
    internal const uint EnableQuickEditMode = 0x0040;
    internal const uint EnableExtendedFlags = 0x0080;
    internal const uint EnableVirtualTerminalInput = 0x0200;

    internal const uint EnableProcessedOutput = 0x0001;
    internal const uint EnableWrapAtEolOutput = 0x0002;
    internal const uint EnableVirtualTerminalProcessing = 0x0004;
    internal const uint DisableNewlineAutoReturn = 0x0008;

    internal const uint CpUtf8 = 65001;

    internal const uint GenericRead = 0x80000000;
    internal const uint GenericWrite = 0x40000000;
    internal const uint FileShareRead = 0x1;
    internal const uint FileShareWrite = 0x2;
    internal const uint OpenExisting = 3;

    internal const uint KeyEvent = 0x0001;
    internal const uint WindowBufferSizeEvent = 0x0004;
    internal const uint FocusEvent = 0x0010;
    internal const uint MenuEvent = 0x0008;

    internal const uint WaitObject0 = 0;
    internal const uint WaitTimeout = 0x102;
    internal const uint Infinite = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Coord
    {
        public short X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SmallRect
    {
        public short Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConsoleScreenBufferInfo
    {
        public Coord Size;
        public Coord CursorPosition;
        public ushort Attributes;
        public SmallRect Window;
        public Coord MaximumWindowSize;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct KeyEventRecord
    {
        [FieldOffset(0)] public int BKeyDown;
        [FieldOffset(4)] public ushort RepeatCount;
        [FieldOffset(6)] public ushort VirtualKeyCode;
        [FieldOffset(8)] public ushort VirtualScanCode;
        [FieldOffset(10)] public char UnicodeChar;
        [FieldOffset(12)] public uint ControlKeyState;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct WindowBufferSizeRecord
    {
        [FieldOffset(0)] public Coord Size;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct FocusEventRecord
    {
        [FieldOffset(0)] public int BSetFocus;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public KeyEventRecord KeyEvent;
        [FieldOffset(4)] public WindowBufferSizeRecord WindowBufferSizeEvent;
        [FieldOffset(4)] public FocusEventRecord FocusEvent;
    }

    [LibraryImport(Kernel32, SetLastError = true)]
    internal static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport(Kernel32, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetConsoleMode(SafeFileHandle hConsoleHandle, out uint lpMode);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetConsoleMode(SafeFileHandle hConsoleHandle, uint dwMode);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetConsoleCP(uint wCodePageID);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetConsoleOutputCP(uint wCodePageID);

    [LibraryImport(Kernel32, SetLastError = true)]
    internal static partial uint GetConsoleCP();

    [LibraryImport(Kernel32, SetLastError = true)]
    internal static partial uint GetConsoleOutputCP();

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetConsoleScreenBufferInfo(nint hConsoleOutput, out ConsoleScreenBufferInfo lpConsoleScreenBufferInfo);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool ReadConsoleInputW(SafeFileHandle hConsoleInput, InputRecord* lpBuffer, uint nLength, out uint lpNumberOfEventsRead);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CancelIoEx(SafeFileHandle hFile, nint lpOverlapped);

    [LibraryImport(Kernel32, SetLastError = true)]
    internal static partial uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [LibraryImport(Kernel32, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateEventW(nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetEvent(nint hEvent);

    // ---- ConPTY pseudo-console process creation (see DotTui.Terminal.Pty.WindowsPtyBackend) ----
    internal const uint ExtendedStartupInfoPresent = 0x00080000;
    internal const uint CreateUnicodeEnvironment = 0x00000400;
    internal const uint StartfUseStdHandles = 0x00000100;
    internal const nint InvalidHandleValue = -1;
    internal const nuint ProcThreadAttributePseudoConsole = 0x00020016;
    internal const uint ErrorInsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfo
    {
        public uint Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, CbReserved2;
        public nint Reserved2;
        public nint StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, nint lpPipeAttributes, uint nSize);

    // HRESULT result, not a Win32 last error.
    [LibraryImport(Kernel32)]
    internal static partial int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out nint phPC);

    [LibraryImport(Kernel32)]
    internal static partial int ResizePseudoConsole(nint hPC, Coord size);

    [LibraryImport(Kernel32)]
    internal static partial void ClosePseudoConsole(nint hPC);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool InitializeProcThreadAttributeList(nint lpAttributeList, int dwAttributeCount, int dwFlags, ref nuint lpSize);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UpdateProcThreadAttribute(nint lpAttributeList, uint dwFlags, nuint attribute, nint lpValue, nuint cbSize, nint lpPreviousValue, nint lpReturnSize);

    [LibraryImport(Kernel32)]
    internal static partial void DeleteProcThreadAttributeList(nint lpAttributeList);

    [LibraryImport(Kernel32, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool CreateProcessW(nint lpApplicationName, char* lpCommandLine, nint lpProcessAttributes, nint lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, char* lpEnvironment, string? lpCurrentDirectory, ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetExitCodeProcess(nint hProcess, out uint lpExitCode);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool TerminateProcess(nint hProcess, uint uExitCode);

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint hObject);
}
