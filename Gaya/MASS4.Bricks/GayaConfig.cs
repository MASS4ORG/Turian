namespace MASS4.Bricks;

/// <summary>
/// Where Gaya keeps its per-user files: <c>~/.gaya</c>, or <c>GAYA_CONFIG_HOME</c> when set, so the same path holds
/// on every system and tests can redirect it.
/// </summary>
public static class GayaConfig
{
    /// <summary>The variable that redirects the per-user folder.</summary>
    public const string HomeVariable = "GAYA_CONFIG_HOME";

    /// <summary>The per-user folder, created lazily by whatever writes into it.</summary>
    public static string Directory
    {
        get
        {
            if (Environment.GetEnvironmentVariable(HomeVariable) is { Length: > 0 } directory)
            {
                return Path.GetFullPath(directory);
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
            {
                home = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }

            return Path.Combine(string.IsNullOrEmpty(home) ? Path.GetTempPath() : home, ".gaya");
        }
    }

    /// <summary>The folder holding the studio's brick manifest, lock file and embedded studio bricks.</summary>
    public static string StudioRoot => Path.Combine(Directory, "studio");

    /// <summary>
    /// The folder of the bricks that ship with Gaya: <c>gaya-packages</c> beside the running assemblies, else the
    /// source tree they were built from.
    /// </summary>
    public static string BuiltinDirectory { get; } = FindBuiltinDirectory();

    /// <summary>The built-in bricks every studio uses until the user disables them.</summary>
    public static IReadOnlyList<string> DefaultBricks { get; } =
    [
        "org.mass4.gaya.git", "org.mass4.gaya.text-editor", "org.mass4.gaya.terminal", "org.mass4.gaya.ai",
    ];

    static string FindBuiltinDirectory()
    {
        // Beside the assembly, not AppContext.BaseDirectory: a launcher can load the assemblies from another folder.
        var published = Path.Combine(Path.GetDirectoryName(typeof(GayaConfig).Assembly.Location) ?? AppContext.BaseDirectory,
            "gaya-packages");
        return System.IO.Directory.Exists(published) ? published
            : typeof(GayaConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(static attribute => attribute.Key == "GayaBuiltinPackages")?.Value ?? published;
    }
}
