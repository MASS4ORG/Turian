namespace Turian.Editor.Core;

/// <summary>
/// Documents that are not one source file: comparisons, shown by the first contributed kind that can, and those a
/// plugin creates itself.
/// </summary>
public sealed partial class AssetWorkspace : IDiffOpener, IDocumentTabs
{
    string? passingDiff;

    /// <inheritdoc />
    public bool OpenDiff(IFileComparison comparison, bool keep = true)
    {
        ArgumentNullException.ThrowIfNull(comparison);

        var id = DiffDocuments.IdFor(comparison);
        var previous = passingDiff;
        if (Find(id) is { } open)
        {
            Activate(open);
            passingDiff = keep && passingDiff == id ? null : passingDiff;
            return true;
        }

        if (kinds.Kinds.OfType<IDiffDocumentKind>().FirstOrDefault() is not { } kind)
        {
            return false;
        }

        if (!AddTab(id, tabHistory =>
            {
                var path = Path.GetFullPath(comparison.Path);
                var isReadOnly = comparison.Newer != ComparedVersion.WorkingFile || IsDependency(path)
                    || IsReadOnlySource(path);
                return (kind.OpenDiff(comparison, new DocumentOpenContext(path, id, isReadOnly, tabHistory)), isReadOnly);
            }))
        {
            return false;
        }

        // Closed after the new one opened, so the dock layout does not change in between.
        if (!keep && previous is not null && Find(previous) is { IsDirty: false } replaced)
        {
            Close(replaced);
        }

        passingDiff = keep ? previous : id;
        return true;
    }

    /// <inheritdoc />
    public bool OpenTab(string id, Func<IDocumentHistory, IWorkspaceDocument> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(create);

        if (Find(id) is { } open)
        {
            Activate(open);
            return true;
        }

        return AddTab(id, tabHistory => (create(tabHistory), false));
    }

    // Opens a tab that is read-only when the document or its source is.
    bool AddTab(string id, Func<IDocumentHistory, (IWorkspaceDocument Document, bool IsReadOnly)> create)
    {
        AssetWrapper tab;
        try
        {
            var tabHistory = CreateHistory(DocumentIds.HistoryKey(id));
            var (document, isReadOnly) = create(tabHistory);
            tab = new AssetWrapper(document, tabHistory, isReadOnly, origin: null);
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "The document {Id} could not open", id);
            return false;
        }

        Activate(Add(tab));
        return true;
    }

    // A comparison is not opened again when its kind returns: the versions may be gone by then.
    void CloseDiffsOf(IWorkspaceDocumentKind kind)
    {
        foreach (var tab in documents.Where(tab => tab is { Document: not null, Origin: null } && tab.Kind == kind.Id)
                     .ToList())
        {
            Close(tab);
        }
    }
}
