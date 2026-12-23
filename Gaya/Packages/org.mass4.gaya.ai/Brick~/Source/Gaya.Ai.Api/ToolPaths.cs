namespace Gaya.Ai.Api;

/// <summary>Where a tool's path really leads and whether it needs the user's consent.</summary>
sealed class ToolPaths
{
    static readonly string[] SecretEndings = [".pem", ".key", ".pfx", ".p12", ".ppk", ".keystore", ".jks"];
    static readonly string[] SecretNames =
        [".netrc", ".npmrc", ".pypirc", ".git-credentials", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519"];
    static readonly string[] SecretFolders = [".ssh", ".aws", ".gnupg"];
    static readonly string[] Samples = [".example", ".sample", ".template"];
    static readonly string[] Protected = [".git", ".gaya", ".vscode"];

    readonly StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public ToolPaths(string root) => Root = Resolve(Path.GetFullPath(root), 0);

    public string Root { get; }

    /// <summary>The absolute path with every symbolic link followed, dangling ones included.</summary>
    public string Real(string path) => Resolve(Path.GetFullPath(path.Length == 0 ? "." : path, Root), 0);

    public bool IsInside(string real) => string.Equals(real, Root, comparison)
        || real.StartsWith(Path.TrimEndingDirectorySeparator(Root) + Path.DirectorySeparatorChar, comparison);

    public static bool IsSecret(string real)
    {
        var name = Path.GetFileName(real).ToLowerInvariant();
        return Segments(real).Any(static s => SecretFolders.Contains(s))
            || SecretNames.Contains(name)
            || SecretEndings.Any(name.EndsWith)
            || name.Contains("credential") || name.Contains("secret")
            || IsEnvironmentFile(name);
    }

    static bool IsEnvironmentFile(string name) =>
        (name.EndsWith(".env", StringComparison.Ordinal) || name.StartsWith(".env.", StringComparison.Ordinal))
        && !Samples.Any(name.EndsWith);

    /// <summary>Files whose change can run programs later, such as hooks and tasks.</summary>
    public bool IsProtected(string real) =>
        Segments(Path.GetRelativePath(Root, real)).Any(static s => Protected.Contains(s));

    static string[] Segments(string path) =>
        path.ToLowerInvariant().Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    static string Resolve(string full, int depth)
    {
        if (depth > 40)
        {
            throw new IOException("Too many symbolic links.");
        }

        if (Path.GetDirectoryName(full) is not { } parent)
        {
            return full;
        }

        var folder = Resolve(parent, depth);
        var here = Path.Combine(folder, Path.GetFileName(full));
        return new FileInfo(here).LinkTarget is { } target
            ? Resolve(Path.GetFullPath(target, folder), depth + 1)
            : here;
    }
}
