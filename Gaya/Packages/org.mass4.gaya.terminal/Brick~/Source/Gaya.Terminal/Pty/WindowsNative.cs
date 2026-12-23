using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Gaya.Terminal;

/// <summary>The kernel32 calls a ConPTY terminal needs.</summary>
[SupportedOSPlatform("windows")]
static unsafe partial class WindowsNative
{
    public const uint ExtendedStartupInfo = 0x00080000;
    public const uint UnicodeEnvironment = 0x00000400;
    public const uint CreateSuspended = 0x00000004;
    public const nint PseudoConsoleAttribute = 0x00020016;
    public const int StartUseStdHandles = 0x100;
    public const int ExtendedLimitInformation = 9;
    public const int ExtendedLimitSize = 144;
    public const int LimitFlagsOffset = 16;
    public const uint KillOnJobClose = 0x2000;
    public const uint Infinite = 0xFFFFFFFF;

    const string Lib = "kernel32";

    [StructLayout(LayoutKind.Sequential)]
    public struct Coordinate
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreatePipe(
        out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [LibraryImport(Lib)]
    public static partial int CreatePseudoConsole(
        Coordinate size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [LibraryImport(Lib)]
    public static partial int ResizePseudoConsole(IntPtr console, Coordinate size);

    [LibraryImport(Lib)]
    public static partial void ClosePseudoConsole(IntPtr console);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nuint size);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UpdateProcThreadAttribute(
        IntPtr list, uint flags, nint attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returnSize);

    [LibraryImport(Lib)]
    public static partial void DeleteProcThreadAttributeList(IntPtr list);

    [LibraryImport(Lib, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateProcessW(
        string? application,
        char* commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags,
        char* environment,
        string? currentDirectory,
        StartupInfo* startup,
        out ProcessInformation information);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial IntPtr CreateJobObjectW(IntPtr attributes, IntPtr name);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetInformationJobObject(IntPtr job, int infoClass, void* info, int size);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateJobObject(IntPtr job, uint exitCode);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(IntPtr process, uint exitCode);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial uint ResumeThread(IntPtr thread);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetExitCodeProcess(IntPtr process, out int exitCode);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(IntPtr handle);
}
