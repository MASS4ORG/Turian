namespace Turian.Editor.Core;

/// <summary>
/// How import log lines name files: by project-relative path with forward slashes, with the asset id in
/// parentheses after the source, so a line reads the same on every machine and names what was imported.
/// </summary>
static class ImportLogNames
{
    static readonly string[] CacheLayout = [".Cache", "Assets", "by-guid"];

    /// <summary>Turns a path into a project-relative one with forward slashes; outside paths stay.</summary>
    /// <param name="path">The absolute or relative path.</param>
    /// <param name="projectRoot">The project's root folder, or null when unknown.</param>
    /// <returns>The display path, or an empty string for a missing path.</returns>
    internal static string Relative(string? path, string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalized = path.Replace('\\', '/');
        return Below(normalized, projectRoot) ?? (IsRooted(normalized) ? path : normalized);
    }

    /// <summary>Names a source asset as <c>relative/path.ext (guid)</c>.</summary>
    /// <param name="sourcePath">The source file, absolute or already project-relative.</param>
    /// <param name="assetId">The asset's id.</param>
    /// <param name="projectRoot">The project's root folder, or null when unknown.</param>
    /// <returns>The display name of the source with its id.</returns>
    internal static string Source(string? sourcePath, Guid assetId, string? projectRoot) =>
        WithId(Relative(sourcePath, projectRoot), assetId);

    /// <summary>Appends the asset id in parentheses to an already-relative source path.</summary>
    /// <param name="relativeSource">The project-relative source path.</param>
    /// <param name="assetId">The asset's id.</param>
    /// <returns>The path followed by the id, or the id alone when the path is empty.</returns>
    internal static string WithId(string relativeSource, Guid assetId) =>
        string.IsNullOrEmpty(relativeSource) ? assetId.ToString() : $"{relativeSource} ({assetId})";

    /// <summary>Finds the project root of an import directory from its <c>.Cache/Assets/by-guid/id</c> path.</summary>
    /// <param name="importDirectory">An asset's import directory.</param>
    /// <returns>The project root, or null when the directory is not in the cache layout.</returns>
    internal static string? ProjectRootOf(string? importDirectory)
    {
        if (string.IsNullOrWhiteSpace(importDirectory))
        {
            return null;
        }

        var parts = importDirectory.Replace('\\', '/').TrimEnd('/').Split('/');
        if (parts.Length < 5 || !parts[^4..^1].SequenceEqual(CacheLayout))
        {
            return null;
        }

        var root = string.Join('/', parts[..^4]);
        return root.Length == 0 ? "/" : root;
    }

    // The part of a normalized path below the root, or null when the path is not inside it.
    static string? Below(string normalized, string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        var root = projectRoot.Replace('\\', '/').TrimEnd('/');
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normalized.TrimEnd('/'), root, comparison))
        {
            return ".";
        }

        return normalized.StartsWith(root + "/", comparison) ? normalized[(root.Length + 1)..] : null;
    }

    static bool IsRooted(string path) => Path.IsPathRooted(path) || IsDriveRooted(path);

    static bool IsDriveRooted(string path) => path.Length > 1 && path[1] == ':' && char.IsAsciiLetter(path[0]);
}
