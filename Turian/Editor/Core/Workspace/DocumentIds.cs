namespace Turian.Editor.Core;

/// <summary>How the workspace names the documents it opens: an asset by its GUID, a file without metadata by its path.</summary>
public static class DocumentIds
{
    /// <summary>The prefix of the id of a document opened from a file that has no asset metadata.</summary>
    public const string FilePrefix = "file:";

    /// <summary>The id of the document for an asset.</summary>
    /// <param name="assetId">The asset's id.</param>
    /// <returns>The GUID in its default form.</returns>
    public static string ForAsset(Guid assetId) => assetId.ToString("D");

    /// <summary>The id of the document for a file without asset metadata, equal for every spelling of its path.</summary>
    /// <param name="path">Path of the file.</param>
    /// <returns><see cref="FilePrefix"/> and the full path, lowercased where the file system ignores case.</returns>
    public static string ForFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return FilePrefix + (OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full);
    }

    /// <summary>The GUID the undo history files a document's steps under: its asset id, or one derived from its id.</summary>
    /// <param name="documentId">A document id.</param>
    /// <returns>The same GUID for the same id.</returns>
    public static Guid HistoryKey(string documentId)
    {
        ArgumentNullException.ThrowIfNull(documentId);

        return Guid.TryParse(documentId, out var assetId)
            ? assetId
            : new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(documentId)).AsSpan(0, 16));
    }

    /// <summary>Whether a path lies inside a folder, ignoring case where the file system does.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="path">The path.</param>
    public static bool IsInside(string folder, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Path.GetFullPath(path).StartsWith(root, comparison);
    }
}
