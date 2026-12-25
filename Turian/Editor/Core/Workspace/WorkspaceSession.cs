namespace Turian.Editor.Core;

/// <summary>
/// Which assets and files were open and which was active, so reopening a project restores the desk rather than
/// guessing what to show.
/// </summary>
/// <param name="OpenAssetIds">The open assets, in tab order.</param>
/// <param name="ActiveAssetId">The asset that was in front, if any.</param>
/// <param name="OpenFiles">The open files that are no assets, relative to the project folder.</param>
/// <param name="ActiveFile">The one of them that was in front, if any.</param>
public sealed record WorkspaceSession(IReadOnlyList<Guid> OpenAssetIds, Guid? ActiveAssetId,
    IReadOnlyList<string>? OpenFiles = null, string? ActiveFile = null)
{
    /// <summary>An empty session — nothing open.</summary>
    public static WorkspaceSession Empty { get; } = new([], null);
}
