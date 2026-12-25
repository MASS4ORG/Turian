namespace Gaya.Sdk;

/// <summary>An immutable workspace description used throughout one asynchronous explorer request.</summary>
/// <param name="RootPath">The absolute folder path, or null when no folder is open.</param>
/// <param name="Properties">A snapshot of the workspace's named properties.</param>
public sealed record WorkspaceTreeContext(string? RootPath, IReadOnlyDictionary<string, string> Properties);

/// <summary>A file, folder or virtual item contributed to the workspace explorer.</summary>
/// <param name="Id">Stable identity within its provider.</param>
/// <param name="Label">The name shown in the tree.</param>
/// <param name="HasChildren">Whether expanding the item can request children.</param>
/// <param name="SourcePath">An optional absolute file path opened through the host's source opener.</param>
public sealed record WorkspaceTreeNode(string Id, string Label, bool HasChildren, string? SourcePath = null);

/// <summary>A replaceable explorer view, registered through DI as an enumerable service.</summary>
public interface IWorkspaceTreeProvider
{
    /// <summary>The unique view identity, independent of the identities of its nodes.</summary>
    string Id { get; }

    /// <summary>The view name shown in the explorer's selector.</summary>
    string DisplayName { get; }

    /// <summary>Whether this view applies to the current workspace.</summary>
    /// <param name="context">The workspace snapshot.</param>
    bool IsAvailable(WorkspaceTreeContext context);

    /// <summary>Reads immediate children without recursively scanning the workspace.</summary>
    /// <param name="context">The workspace snapshot.</param>
    /// <param name="parent">The expanded item, or null to request roots.</param>
    /// <param name="cancellation">Cancels a stale workspace or refresh request.</param>
    /// <returns>The children in display order.</returns>
    Task<IReadOnlyList<WorkspaceTreeNode>> GetChildrenAsync(WorkspaceTreeContext context,
        WorkspaceTreeNode? parent, CancellationToken cancellation);
}
