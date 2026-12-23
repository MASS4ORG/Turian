using System.Reflection;

namespace Gaya.Terminal;

/// <summary>Finds the native libraries the brick calls: libghostty-vt and the process' own C library.</summary>
static class NativeResolver
{
    public const string Ghostty = "ghostty-vt";
    public const string LibC = "libc";

    static readonly Lazy<(IntPtr Handle, string? Reason)> Library = new(Load);

    static NativeResolver() => NativeLibrary.SetDllImportResolver(typeof(NativeResolver).Assembly, Resolve);

    /// <summary>Why libghostty-vt cannot be used, or null when it is loaded.</summary>
    public static string? UnavailableReason => Library.Value.Reason;

    /// <summary>Installs the resolver; a class with imports calls this from its static constructor.</summary>
    public static void Ensure()
    {
        // The static constructor does the work, once.
    }

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path) => name switch
    {
        Ghostty => Library.Value.Handle,
        LibC => NativeLibrary.GetMainProgramHandle(),
        _ => IntPtr.Zero,
    };

    static (string Os, string File) Platform()
    {
        if (OperatingSystem.IsWindows())
        {
            return ("win", "ghostty-vt.dll");
        }

        return OperatingSystem.IsMacOS() ? ("osx", "libghostty-vt.dylib") : ("linux", "libghostty-vt.so");
    }

    static (IntPtr, string?) Load()
    {
        var (os, file) = Platform();
        var rid = $"{os}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";

        var location = typeof(NativeResolver).Assembly.Location;
        var folder = location.Length > 0 ? Path.GetDirectoryName(location)! : AppContext.BaseDirectory;

        // Beside the assembly in a test build; in Brick~/Native when installed (the assembly is in Precast/studio).
        string[] candidates =
        [
            Path.Combine(folder, "Native", rid, file),
            Path.GetFullPath(Path.Combine(folder, "..", "..", "Native", rid, file)),
        ];
        var found = candidates.FirstOrDefault(File.Exists);
        if (found is null)
        {
            return (IntPtr.Zero, $"libghostty-vt is not shipped for {rid}: {candidates[^1]} is missing.");
        }

        return NativeLibrary.TryLoad(found, out var handle)
            ? (handle, null)
            : (IntPtr.Zero, $"libghostty-vt could not be loaded from {found}.");
    }
}
