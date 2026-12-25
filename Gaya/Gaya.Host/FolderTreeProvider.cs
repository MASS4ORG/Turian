namespace Gaya.Host;

/// <summary>Browses ordinary workspace files without following directory links or scanning collapsed folders.</summary>
public sealed class FolderTreeProvider : IWorkspaceTreeProvider
{
    /// <inheritdoc />
    public string Id => "gaya.explorer.folders";

    /// <inheritdoc />
    public string DisplayName => L("Folders");

    /// <inheritdoc />
    public bool IsAvailable(WorkspaceTreeContext context) => context.RootPath is not null;

    /// <inheritdoc />
    public Task<IReadOnlyList<WorkspaceTreeNode>> GetChildrenAsync(WorkspaceTreeContext context,
        WorkspaceTreeNode? parent, CancellationToken cancellation) =>
        Task.Run(() => Read(context, parent, cancellation), cancellation);

    static IReadOnlyList<WorkspaceTreeNode> Read(WorkspaceTreeContext context, WorkspaceTreeNode? parent,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (context.RootPath is not { } workspace)
        {
            return [];
        }

        var root = Path.GetFullPath(workspace);
        if (parent is null)
        {
            return [RootNode(root)];
        }

        var path = ValidatedPath(root, parent);
        if (!parent.HasChildren || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            return [];
        }

        return ReadDirectory(path, cancellation);
    }

    static WorkspaceTreeNode RootNode(string root)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        return new(root, name.Length > 0 ? name : root, true);
    }

    static string ValidatedPath(string root, WorkspaceTreeNode parent)
    {
        var path = Path.GetFullPath(parent.Id);
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("The folder is outside the workspace.", nameof(parent));
        }

        return path;
    }

    static IReadOnlyList<WorkspaceTreeNode> ReadDirectory(string path, CancellationToken cancellation)
    {
        var entries = new List<(bool Directory, WorkspaceTreeNode Node)>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            cancellation.ThrowIfCancellationRequested();
            var directory = (entry.Attributes & FileAttributes.Directory) != 0;
            var expandable = directory && (entry.Attributes & FileAttributes.ReparsePoint) == 0;
            entries.Add((directory, new(entry.FullName, entry.Name, expandable, directory ? null : entry.FullName)));
        }

        return [.. entries.OrderByDescending(static entry => entry.Directory)
            .ThenBy(static entry => entry.Node.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.Node.Label, StringComparer.Ordinal)
            .Select(static entry => entry.Node)];
    }
}
