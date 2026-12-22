namespace Gaya.Plugin.Turian;

/// <summary>Exposes unsaved source paths so disk-changing tools can preserve the Studio's open edits.</summary>
/// <param name="workspace">The documents edited by the Studio.</param>
sealed class WorkspaceUnsavedDocuments(AssetWorkspace workspace) : IUnsavedDocuments
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths => workspace.Documents
        .Where(static document => document.IsDirty && document.SourcePath is not null)
        .Select(static document => document.SourcePath!)
        .ToArray();
}
