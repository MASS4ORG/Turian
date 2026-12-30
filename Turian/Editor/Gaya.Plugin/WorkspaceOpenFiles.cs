namespace Gaya.Plugin.Turian;

/// <summary>
/// The files open while Studio works on a plain folder; a Turian project keeps its documents in its own session.
/// </summary>
/// <param name="services">Where the workspace, the project and the unsaved-work guard are resolved.</param>
sealed class WorkspaceOpenFiles(IServiceProvider services) : IOpenFiles
{
    AssetWorkspace Workspace => services.GetRequiredService<AssetWorkspace>();

    /// <inheritdoc />
    public IReadOnlyList<string>? Files => services.GetRequiredService<SettingsService>().HasSettings
        ? null
        : [.. Workspace.Documents.Select(PathOf).OfType<string>()];

    /// <inheritdoc />
    public string? Active => PathOf(Workspace.Active);

    static string? PathOf(AssetWrapper? tab) =>
        tab is null || DiffDocuments.IsDiff(tab.Id) ? null : tab.Document?.SourcePath;

    /// <inheritdoc />
    public void Open(string path) => Workspace.Open(path);

    /// <summary>
    /// Closes every document, and the open project with them, once the user settles unsaved work; Cancel closes nothing.
    /// </summary>
    /// <param name="closed">Runs after everything closed.</param>
    public void CloseAll(Action closed) => services.GetRequiredService<UnsavedChangesGuard>().Leave(
        StudioCommands.LeaveProjectQuestion, () =>
        {
            services.GetRequiredService<ProjectSession>().Close();
            Workspace.CloseAll();
            closed();
        });
}
