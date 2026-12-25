namespace Gaya.Plugin.Turian;

/// <summary>Exposes unsaved source paths so disk-changing tools can preserve the Studio's open edits.</summary>
/// <param name="workspace">The documents edited by the Studio.</param>
sealed class WorkspaceUnsavedDocuments(AssetWorkspace workspace) : IUnsavedDocuments
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths =>
        [.. workspace.Documents.SelectMany(static document => document.UnsavedPaths)];
}
