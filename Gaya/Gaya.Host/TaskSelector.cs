namespace Gaya.Host;

/// <summary>
/// The state behind the task selector in the application bar: the tasks of the open workspace, the one the user selected,
/// and what Run, Stop and Edit Tasks do with it. Selecting never runs anything. The list follows the workspace, the task
/// file and the providers; the selection survives a reload that still offers its task and is dropped when the workspace
/// changes or the task disappears. Used from the UI thread only; the change notifications may come from any thread and are
/// only noted until <see cref="Update"/> takes them in.
/// </summary>
public sealed class TaskSelector : IDisposable
{
    readonly ITaskCatalog catalog;
    readonly TaskRunner runner;
    readonly WorkspaceTaskFiles? files;
    readonly IWorkspaceContext workspace;
    readonly ISourceOpener? opener;
    readonly ILogger logger;
    Task<IReadOnlyList<WorkspaceTask>>? loading;
    CancellationTokenSource? cancellation;
    string? loadingRoot;
    string? adoptedRoot;
    string? selectedId;
    string? lookupFailure;
    IReadOnlyList<WorkspaceTask> tasks = [];
    int refreshWanted = 1;
    int workspaceChanged;

    /// <summary>Creates the selector over the services of the host.</summary>
    /// <param name="catalog">Where the tasks come from.</param>
    /// <param name="runner">Runs and stops the selected task.</param>
    /// <param name="workspace">The open folder.</param>
    /// <param name="logger">Where a failed lookup is reported.</param>
    /// <param name="files">The workspace's task file; null when the host reads none.</param>
    /// <param name="opener">Opens the task file for Edit Tasks; null disables editing.</param>
    public TaskSelector(ITaskCatalog catalog, TaskRunner runner, IWorkspaceContext workspace, ILogger logger,
        WorkspaceTaskFiles? files = null, ISourceOpener? opener = null)
    {
        this.catalog = catalog;
        this.runner = runner;
        this.workspace = workspace;
        this.logger = logger;
        this.files = files;
        this.opener = opener;
        catalog.Changed += OnSourceChanged;
        workspace.Changed += OnWorkspaceChanged;
        if (files is not null)
        {
            files.Changed += OnSourceChanged;
        }
    }

    /// <summary>The tasks of the open workspace as of the last lookup that finished.</summary>
    public IReadOnlyList<WorkspaceTask> Tasks => tasks;

    /// <summary>The task the user selected, or null when none is selected or it is no longer offered.</summary>
    public WorkspaceTask? Selected => selectedId is null ? null : tasks.FirstOrDefault(task => task.Id == selectedId);

    /// <summary>Whether a lookup is under way.</summary>
    public bool IsLoading => loading is not null;

    /// <summary>Whether Edit Tasks has a way to open the file.</summary>
    public bool CanEdit => opener is not null && workspace.RootPath is not null;

    /// <summary>Whether the selected task has a run that has not finished.</summary>
    public bool IsSelectedRunning => selectedId is { } id && runner.Runs.Any(run => run.Definition.Id == id && run.IsRunning);

    /// <summary>What is wrong with the tasks: the task file's problems, failed providers and a failed lookup.</summary>
    public IReadOnlyList<string> Problems =>
        lookupFailure is null ? TaskProblems.Of(catalog, files) : [.. TaskProblems.Of(catalog, files), lookupFailure];

    /// <summary>Takes in what changed and what the lookup found; call it once per frame, before drawing.</summary>
    public void Update()
    {
        if (Interlocked.Exchange(ref workspaceChanged, 0) != 0)
        {
            selectedId = null;
            tasks = [];
            adoptedRoot = null;
            lookupFailure = null;
            refreshWanted = 1;
        }

        if (Interlocked.Exchange(ref refreshWanted, 0) != 0)
        {
            Refresh();
        }

        if (loading is { IsCompleted: true } finished)
        {
            Adopt(finished);
        }
    }

    /// <summary>Selects a task; selecting never runs it.</summary>
    /// <param name="id">The task's id.</param>
    /// <returns>Whether the workspace offers the task.</returns>
    public bool Select(string id)
    {
        if (!IsCurrent || tasks.All(task => task.Id != id))
        {
            return false;
        }

        selectedId = id;
        return true;
    }

    /// <summary>Starts the selected task.</summary>
    /// <returns>The run, or null when no task is selected or the list is out of date and is being looked up again.</returns>
    public TaskRun? RunSelected()
    {
        if (!IsCurrent || Selected is not { } task)
        {
            Volatile.Write(ref refreshWanted, 1);
            return null;
        }

        return runner.Start(task);
    }

    /// <summary>Stops the selected task's process and everything it started, and its prerequisites.</summary>
    /// <returns>Whether a running process was told to stop.</returns>
    public bool StopSelected() => selectedId is { } id && runner.Terminate(id);

    /// <summary>Opens the task file that applies, creating the native template first when the workspace has none.</summary>
    /// <param name="cancellation">Stops waiting for the editor.</param>
    /// <returns>
    /// Whether a file was opened. The file is prepared and the opener is called on the calling thread, which must be the UI
    /// thread; only the wait for an external editor continues elsewhere.
    /// </returns>
    public Task<bool> EditAsync(CancellationToken cancellation = default)
    {
        if (opener is null || files is null)
        {
            return Task.FromResult(false);
        }

        // One small file at most is written, so it is done here, on the thread that the opener needs to be called from.
        var path = files.EnsureEditable();
        Volatile.Write(ref refreshWanted, 1);
        return path is null ? Task.FromResult(false) : OpenAsync(opener, path, cancellation);
    }

    async Task<bool> OpenAsync(ISourceOpener source, string path, CancellationToken cancellation)
    {
        try
        {
            return await source.OpenAsync(path, cancellation: cancellation).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not open the task file");
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        catalog.Changed -= OnSourceChanged;
        workspace.Changed -= OnWorkspaceChanged;
        if (files is not null)
        {
            files.Changed -= OnSourceChanged;
        }

        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        loading = null;
    }

    // The list was looked up in the folder that is open now, and no change is waiting or being looked up since.
    bool IsCurrent => adoptedRoot is not null && string.Equals(adoptedRoot, workspace.RootPath, StringComparison.Ordinal)
                      && loading is null && Volatile.Read(ref workspaceChanged) == 0
                      && Volatile.Read(ref refreshWanted) == 0;

    void OnSourceChanged() => Volatile.Write(ref refreshWanted, 1);

    void OnWorkspaceChanged() => Volatile.Write(ref workspaceChanged, 1);

    void Refresh()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        loadingRoot = workspace.RootPath;
        loading = catalog.GetTasksAsync(cancellation.Token);
    }

    void Adopt(Task<IReadOnlyList<WorkspaceTask>> finished)
    {
        loading = null;
        if (!string.Equals(loadingRoot, workspace.RootPath, StringComparison.Ordinal))
        {
            // The workspace switched while this was looked up; its tasks belong to the folder that was left.
            Volatile.Write(ref refreshWanted, 1);
            return;
        }

        try
        {
            tasks = finished.GetAwaiter().GetResult();
            lookupFailure = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Looking up the tasks failed");
            tasks = [];
            lookupFailure = exception.Message;
        }

        adoptedRoot = loadingRoot;
        if (selectedId is not null && tasks.All(task => task.Id != selectedId))
        {
            selectedId = null;
        }
    }
}
