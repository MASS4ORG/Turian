using System.Runtime.Versioning;

namespace Gaya.Terminal;

/// <summary>The C library calls a pseudoterminal needs on Linux and macOS.</summary>
[UnsupportedOSPlatform("windows")]
static unsafe partial class UnixNative
{
    const string Lib = NativeResolver.LibC;

    static UnixNative() => NativeResolver.Ensure();

    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor
    {
        public int Descriptor;
        public short Events;
        public short Returned;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowSize
    {
        public ushort Rows;
        public ushort Columns;
        public ushort WidthPx;
        public ushort HeightPx;
    }

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int posix_openpt(int flags);

    // Two arguments only: the variadic mode of open is never passed.
    [LibraryImport(Lib, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int open(string path, int flags);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int grantpt(int descriptor);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int unlockpt(int descriptor);

    [LibraryImport(Lib)]
    public static partial int ptsname_r(int descriptor, byte* buffer, nuint length);

    [LibraryImport(Lib)]
    public static partial IntPtr ptsname(int descriptor);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int close(int descriptor);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial nint read(int descriptor, byte* buffer, nuint length);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial nint write(int descriptor, byte* buffer, nuint length);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int poll(PollDescriptor* descriptors, nuint count, int timeoutMs);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int waitpid(int process, int* status, int options);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int kill(int process, int signal);

    [LibraryImport(Lib)]
    public static partial int sigemptyset(void* set);

    [LibraryImport(Lib)]
    public static partial int sigfillset(void* set);

    [LibraryImport(Lib)]
    public static partial int posix_spawnattr_init(void* attributes);

    [LibraryImport(Lib)]
    public static partial int posix_spawnattr_destroy(void* attributes);

    [LibraryImport(Lib)]
    public static partial int posix_spawnattr_setflags(void* attributes, short flags);

    [LibraryImport(Lib)]
    public static partial int posix_spawnattr_setsigdefault(void* attributes, void* set);

    [LibraryImport(Lib)]
    public static partial int posix_spawnattr_setsigmask(void* attributes, void* set);

    [LibraryImport(Lib)]
    public static partial int posix_spawn_file_actions_init(void* actions);

    [LibraryImport(Lib)]
    public static partial int posix_spawn_file_actions_destroy(void* actions);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int posix_spawn_file_actions_addopen(
        void* actions, int descriptor, string path, int flags, uint mode);

    [LibraryImport(Lib)]
    public static partial int posix_spawn_file_actions_adddup2(void* actions, int descriptor, int target);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int posix_spawn_file_actions_addchdir_np(void* actions, string path);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int posix_spawnp(
        int* process, string file, void* actions, void* attributes, byte** arguments, byte** environment);

    /// <summary>ioctl with one pointer argument, whatever the platform's convention for variadic calls.</summary>
    public static int Ioctl(int descriptor, nuint request, void* argument) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? IoctlAppleArm(descriptor, request, 0, 0, 0, 0, 0, 0, argument)
            : IoctlDefault(descriptor, request, argument);

    [LibraryImport(Lib, EntryPoint = "ioctl", SetLastError = true)]
    private static partial int IoctlDefault(int descriptor, nuint request, void* argument);

    // Apple arm64 reads variadic arguments from the stack, so six dummies fill x2-x7 to push the real one there.
    [LibraryImport(Lib, EntryPoint = "ioctl", SetLastError = true)]
    private static partial int IoctlAppleArm(
        int descriptor, nuint request, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, void* argument);
}
