namespace Gaya.TextEditor;

/// <summary>Compares the paths of source files the way the file system does.</summary>
public static class SourcePaths
{
    /// <summary>How two paths are compared: case-insensitively on Windows and macOS, exactly elsewhere.</summary>
    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>Whether two paths name the same file, ignoring relative segments and case where the file system
    /// does.</summary>
    public static bool Same(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), Comparison);

    /// <summary>The path to show for a file: relative to a folder when the file is inside it.</summary>
    internal static string Label(string path, string? root)
    {
        if (root is null)
        {
            return path;
        }

        var relative = Path.GetRelativePath(root, path);
        if (relative == ".")
        {
            return "";
        }

        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
    }
}
