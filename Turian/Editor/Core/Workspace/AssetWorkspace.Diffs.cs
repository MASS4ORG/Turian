namespace Turian.Editor.Core;

/// <summary>
/// Comparisons of two versions of a file, shown as tabs by the first contributed kind that can.
/// </summary>
public sealed partial class AssetWorkspace : IDiffOpener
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

        AssetWrapper document;
        try
        {
            var path = Path.GetFullPath(comparison.Path);
            var isReadOnly = comparison.Newer != ComparedVersion.WorkingFile || IsOutside(path)
                || IsReadOnlySource(path);
            var documentHistory = CreateHistory(DocumentIds.HistoryKey(id));
            document = new AssetWrapper(kind.OpenDiff(comparison,
                new DocumentOpenContext(path, id, isReadOnly, documentHistory)),
                documentHistory, isReadOnly, origin: null);
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "The comparison of {Path} could not open", comparison.Path);
            return false;
        }

        Activate(Add(document));

        // Closed after the new one opened, so the dock layout does not change in between.
        if (!keep && previous is not null && Find(previous) is { IsDirty: false } replaced)
        {
            Close(replaced);
        }

        passingDiff = keep ? previous : id;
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
