namespace Gaya.Host;

/// <summary>The persisted list behind <see cref="RecentWorkspaces"/>; a hidden page, so it is stored but never listed.</summary>
[EditorSetting("General/Recent Folders", Id = PageId, Hidden = true)]
public sealed class RecentWorkspacesSettings
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.recentWorkspaces";

    /// <summary>How many folders are kept.</summary>
    public const int Capacity = 12;

    /// <summary>
    /// How two folder paths are compared: ignoring case where the file system does by default (Windows and macOS),
    /// exactly elsewhere, so two Linux folders that differ only in case stay two entries.
    /// </summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    List<string> paths = [];

    /// <summary>
    /// Gets or sets the recent folders as absolute paths without a trailing separator, newest first, without repeats.
    /// Entries that are empty or not valid paths are dropped.
    /// </summary>
    public List<string> Paths
    {
        get => paths;
        set => paths = [.. (value ?? []).Select(Normalize).OfType<string>().Distinct(PathComparer).Take(Capacity)];
    }

    /// <summary>The absolute form a folder is stored in.</summary>
    /// <param name="path">A folder path, possibly empty or invalid.</param>
    /// <returns>The full path without a trailing separator, or null when it names nothing usable.</returns>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                       or IOException)
        {
            return null;
        }
    }
}

/// <summary>The default <see cref="IRecentWorkspaces"/>: a bounded list stored in the editor settings.</summary>
public sealed class RecentWorkspaces : IRecentWorkspaces
{
    readonly RecentWorkspacesSettings settings = new();
    readonly IEditorSettings store;

    /// <summary>Registers the storage page, which restores the persisted list.</summary>
    /// <param name="store">The settings the list is kept in.</param>
    public RecentWorkspaces(IEditorSettings store)
    {
        ArgumentNullException.ThrowIfNull(store);

        this.store = store;
        store.Register(settings);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Paths => settings.Paths;

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public void Add(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = RecentWorkspacesSettings.Normalize(path)
                   ?? throw new ArgumentException($"'{path}' is not a valid path.", nameof(path));
        settings.Paths = [full, .. settings.Paths];
        Persist();
    }

    /// <inheritdoc />
    public bool Remove(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = RecentWorkspacesSettings.Normalize(path);
        var remaining = settings.Paths.Where(existing =>
            !RecentWorkspacesSettings.PathComparer.Equals(existing, full)).ToList();
        if (full is null || remaining.Count == settings.Paths.Count)
        {
            return false;
        }

        settings.Paths = remaining;
        Persist();
        return true;
    }

    void Persist()
    {
        store.NotifyChanged(RecentWorkspacesSettings.PageId);
        Changed?.Invoke();
    }
}

/// <summary>Keeps every folder the workspace opens in the recent list, whatever kind of workspace it is.</summary>
public sealed class RecentWorkspacesTracker : IDisposable
{
    readonly IWorkspaceContext workspace;
    readonly IRecentWorkspaces recent;

    /// <summary>Follows the open workspace and records one that is already open.</summary>
    /// <param name="workspace">What is open.</param>
    /// <param name="recent">The list that receives it.</param>
    public RecentWorkspacesTracker(IWorkspaceContext workspace, IRecentWorkspaces recent)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(recent);

        this.workspace = workspace;
        this.recent = recent;
        workspace.Changed += Record;
        Record();
    }

    void Record()
    {
        if (RecentWorkspacesSettings.Normalize(workspace.RootPath) is not { } root || !Directory.Exists(root)
            || RecentWorkspacesSettings.PathComparer.Equals(recent.Paths.FirstOrDefault(), root))
        {
            return;
        }

        recent.Add(root);
    }

    /// <inheritdoc />
    public void Dispose() => workspace.Changed -= Record;
}
