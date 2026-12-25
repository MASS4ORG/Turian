namespace Gaya.Host;

/// <summary>
/// The default <see cref="IWorkspaceOpener"/>. It turns a path into a folder, asks the registered kinds which one
/// recognizes it best, and opens it in this window, or in a new one when the kind now open cannot give way.
/// </summary>
/// <param name="kinds">Every registered kind, in registration order.</param>
/// <param name="context">The workspace that is open now.</param>
/// <param name="logger">Where refused paths and failures are reported.</param>
/// <param name="sources">Opens a path that is a plain file, when the host can show one.</param>
/// <param name="launchWindow">Starts a new window on a path; the default starts this executable again.</param>
/// <param name="tabs">Swaps the open files with the folder; null leaves them open.</param>
public sealed class WorkspaceOpener(
    IEnumerable<IWorkspaceKind> kinds,
    IWorkspaceContext context,
    ILogger logger,
    ISourceOpener? sources = null,
    Action<string>? launchWindow = null,
    WorkspaceFileTabs? tabs = null) : IWorkspaceOpener
{
    static readonly string[] WorkspaceFileExtensions = [".sln", ".slnx", ".csproj"];

    readonly IWorkspaceKind[] registered = [.. kinds];
    readonly Action<string> launch = launchWindow ?? HostProcess.LaunchWindow;

    /// <inheritdoc />
    public void Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Directory.Exists(full))
        {
            OpenWorkspace(new WorkspaceOpenRequest(full));
        }
        else if (File.Exists(full) && IsWorkspaceFile(full))
        {
            OpenWorkspace(new WorkspaceOpenRequest(Path.GetDirectoryName(full)!, full));
        }
        else if (File.Exists(full))
        {
            OpenDocument(full);
        }
        else
        {
            logger.LogWarning("Cannot open {Path}: it does not exist", full);
        }
    }

    /// <inheritdoc />
    public void OpenInNewWindow(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        launch(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
    }

    static bool IsWorkspaceFile(string file) =>
        WorkspaceFileExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    void OpenWorkspace(WorkspaceOpenRequest request)
    {
        if (Best(request.Folder) is not { } next)
        {
            logger.LogWarning("No workspace kind opens {Folder}", request.Folder);
            return;
        }

        var current = context.RootPath is { } root ? Best(root) : null;
        if (current is not null && !current.CanHandOver(next))
        {
            logger.LogInformation("Opening {Folder} in a new window: {Current} cannot hand over to {Next}",
                request.Folder, current.Id, next.Id);
            launch(request.File ?? request.Folder);
            return;
        }

        if (tabs is null || next.ReplacesDocuments)
        {
            next.Open(request);
        }
        else
        {
            tabs.Switch(request.Folder, () => next.Open(request));
        }
    }

    void OpenDocument(string file)
    {
        if (sources is null)
        {
            logger.LogWarning("Cannot open {Path}: this application has no document editor", file);
            return;
        }

        _ = OpenInEditor(sources, file);
    }

    async Task OpenInEditor(ISourceOpener opener, string file)
    {
        try
        {
            await opener.OpenAsync(file).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not open {Path}", file);
        }
    }

    // The highest score wins, and the kind registered first wins a tie.
    IWorkspaceKind? Best(string folder)
    {
        IWorkspaceKind? best = null;
        var bestScore = 0;
        foreach (var kind in registered)
        {
            var score = kind.Detect(folder);
            if (score > bestScore)
            {
                best = kind;
                bestScore = score;
            }
        }

        return best;
    }
}
