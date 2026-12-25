namespace Gaya.Sdk;

/// <summary>Lists the files of a workspace folder that are worth showing or searching.</summary>
public static class WorkspaceFileList
{
    // Folders of tools and build results, for a folder no source control knows.
    static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", "node_modules", "bin", "obj",
    };

    /// <summary>
    /// Lists what the source knows, or walks the folder without tool and build folders when it knows nothing.
    /// </summary>
    /// <param name="files">The source control's listing, or null for none.</param>
    /// <param name="root">Absolute path of the folder.</param>
    /// <param name="cancellation">Stops the listing.</param>
    /// <returns>Absolute paths, some possibly gone from disk; walked folders are read while enumerating.</returns>
    public static async Task<IEnumerable<string>> ListAsync(IWorkspaceFiles? files, string root,
        CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var listed = files is null ? null : await files.ListAsync(root, cancellation).ConfigureAwait(false);

        // A nested repository is listed as its folder.
        return listed?.SelectMany(static path => Directory.Exists(path) ? Walk(path) : [path]) ?? Walk(root);
    }

    static IEnumerable<string> Walk(string folder)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var pending = new Stack<string>([folder]);
        while (pending.TryPop(out var current))
        {
            foreach (var file in Directory.EnumerateFiles(current, "*", options))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(current, "*", options)
                         .Where(static child => !Skipped.Contains(Path.GetFileName(child))))
            {
                pending.Push(child);
            }
        }
    }
}
