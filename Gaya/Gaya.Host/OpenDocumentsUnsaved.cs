namespace Gaya.Host;

/// <summary>
/// Names the files with unsaved edits among the host's open documents. A host that tracks documents elsewhere registers its own <see cref="IUnsavedDocuments"/>.
/// </summary>
/// <param name="documents">The open documents; null reports none.</param>
public sealed class OpenDocumentsUnsaved(IDocumentService? documents) : IUnsavedDocuments
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths => documents is null ? [] : [.. documents.Documents
        .OfType<IWorkspaceDocument>().SelectMany(static document => document.UnsavedPaths)];
}
