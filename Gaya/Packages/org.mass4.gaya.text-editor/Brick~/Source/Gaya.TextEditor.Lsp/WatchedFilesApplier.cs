namespace Gaya.TextEditor.Lsp;

/// <summary>An edit applier that reports the files an applied edit wrote to disk, so the language servers can be told
/// of them.</summary>
/// <param name="inner">The applier that makes the edits.</param>
/// <param name="written">Called with the files an applied edit wrote while no document had them open.</param>
sealed class WatchedFilesApplier(IWorkspaceEditApplier inner, Action<IReadOnlyList<WrittenFile>> written)
    : IWorkspaceEditApplier
{
    /// <inheritdoc />
    public async Task<WorkspaceEditResult> ApplyAsync(
        WorkspaceEditRequest request, CancellationToken cancellation = default)
    {
        var result = await inner.ApplyAsync(request, cancellation).ConfigureAwait(false);
        if (result is { Applied: true, WrittenFiles: { Count: > 0 } files })
        {
            written(files);
        }

        return result;
    }
}
