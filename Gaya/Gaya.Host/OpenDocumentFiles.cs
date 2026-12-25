namespace Gaya.Host;

/// <summary>The files open in <see cref="WorkspaceDocuments"/>; a comparison is no file and is not kept.</summary>
/// <param name="services">Where the documents and the unsaved-work dialog are resolved.</param>
sealed class OpenDocumentFiles(IServiceProvider services) : IOpenFiles
{
    WorkspaceDocuments Documents => services.GetRequiredService<WorkspaceDocuments>();

    /// <inheritdoc />
    public IReadOnlyList<string> Files => [.. Documents.Tabs.Select(PathOf).OfType<string>()];

    /// <inheritdoc />
    public string? Active => PathOf(Documents.Active);

    static string? PathOf(WorkspaceDocumentTab? tab) =>
        tab?.Id.StartsWith(WorkspaceDocuments.FilePrefix, StringComparison.Ordinal) == true
            ? tab.Document.SourcePath : null;

    /// <inheritdoc />
    public void Open(string path) => _ = Documents.OpenAsync(path);

    /// <inheritdoc />
    public void CloseAll(Action closed) => DocumentCommands.Settle(services,
        L("Some documents have unsaved changes. Save them before leaving the folder?"), () =>
        {
            foreach (var tab in Documents.Tabs)
            {
                Documents.Close(tab);
            }

            closed();
        });
}
