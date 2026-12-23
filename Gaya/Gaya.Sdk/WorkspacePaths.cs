namespace Gaya.Sdk;

/// <summary>How the studio compares and names the paths of a workspace.</summary>
public static class WorkspacePaths
{
    /// <summary>
    /// How two paths are compared: ignoring case where the file system does by default (Windows and macOS), exactly
    /// elsewhere, so two Linux folders that differ only in case stay two entries.
    /// </summary>
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The name a folder is listed under: its last segment, or the whole path for a root.</summary>
    /// <param name="path">The folder.</param>
    /// <returns>The name to draw.</returns>
    public static string TitleOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 ? name : path;
    }
}
