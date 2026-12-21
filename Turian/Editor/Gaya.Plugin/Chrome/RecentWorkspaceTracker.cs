namespace Gaya.Plugin.Turian;

/// <summary>Keeps successful folder opens in the existing recent-project list, regardless of workspace kind.</summary>
sealed class RecentWorkspaceTracker : IDisposable
{
    readonly IWorkspaceContext workspace;
    readonly RecentProjectsSettings recent;
    readonly IEditorSettings settings;

    /// <summary>Follows the open workspace and records one already open.</summary>
    public RecentWorkspaceTracker(IWorkspaceContext workspace, RecentProjectsSettings recent, IEditorSettings settings)
    {
        this.workspace = workspace;
        this.recent = recent;
        this.settings = settings;
        workspace.Changed += Record;
        Record();
    }

    void Record()
    {
        if (workspace.RootPath is not { } root || !Directory.Exists(root)
            || string.Equals(recent.Paths.FirstOrDefault(), root, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        recent.Add(root);
        settings.NotifyChanged("gaya.turian.recentProjects");
    }

    /// <inheritdoc />
    public void Dispose() => workspace.Changed -= Record;
}
