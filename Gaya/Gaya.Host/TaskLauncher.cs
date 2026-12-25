namespace Gaya.Host;

/// <summary>
/// The state behind the task commands and the task picker: it asks the catalog for the tasks of the open workspace,
/// then either starts a group's default task or lists the tasks to choose from. Used from the UI thread only.
/// </summary>
public sealed class TaskLauncher
{
    readonly ITaskCatalog catalog;
    readonly TaskRunner runner;
    readonly ILogger logger;
    readonly WorkspaceTaskFiles? files;
    Task<IReadOnlyList<WorkspaceTask>>? loading;
    CancellationTokenSource? cancellation;
    WorkspaceTaskGroup? group;
    bool runDefault;
    IReadOnlyList<WorkspaceTask> tasks = [];
    int workspaceVersion;
    int requestedVersion;

    /// <summary>Creates a launcher.</summary>
    /// <param name="catalog">Where the tasks come from.</param>
    /// <param name="runner">Starts the chosen task.</param>
    /// <param name="logger">Where a failed lookup is reported.</param>
    /// <param name="workspace">
    /// The open folder; when it changes, a lookup in progress or a list on screen is dropped, because its tasks belong to
    /// the folder that was left. Null never drops them.
    /// </param>
    /// <param name="files">The workspace's task file, whose problems the picker shows; null shows only failed providers.</param>
    public TaskLauncher(ITaskCatalog catalog, TaskRunner runner, ILogger logger, IWorkspaceContext? workspace = null,
        WorkspaceTaskFiles? files = null)
    {
        this.catalog = catalog;
        this.runner = runner;
        this.logger = logger;
        this.files = files;
        if (workspace is not null)
        {
            workspace.Changed += () => Interlocked.Increment(ref workspaceVersion);
        }
    }

    /// <summary>What is wrong with the tasks, such as an unusable task file; empty when nothing is.</summary>
    public IReadOnlyList<string> Problems => TaskProblems.Of(catalog, files);

    /// <summary>Whether the workspace changed since the tasks were asked for, so what the picker holds is out of date.</summary>
    public bool IsStale => requestedVersion != Volatile.Read(ref workspaceVersion);

    /// <summary>Whether the picker is showing.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Whether the tasks are still being looked up.</summary>
    public bool IsLoading => loading is not null;

    /// <summary>What the picker says besides the list, such as why it is empty; empty for nothing.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>The text the list is narrowed to.</summary>
    public string Query { get; set; } = string.Empty;

    /// <summary>The tasks the picker lists: the ones whose label holds <see cref="Query"/>.</summary>
    public IReadOnlyList<WorkspaceTask> Items =>
        [.. tasks.Where(task => task.Label.Contains(Query.Trim(), StringComparison.OrdinalIgnoreCase))];

    /// <summary>Looks the tasks up for a command.</summary>
    /// <param name="taskGroup">The group to run or list, or null for every task.</param>
    /// <param name="runDefaultTask">
    /// Whether to start the group's default task as soon as it is known and list the group only when it has none.
    /// </param>
    public void Request(WorkspaceTaskGroup? taskGroup, bool runDefaultTask)
    {
        cancellation?.Cancel();
        cancellation = new CancellationTokenSource();
        group = taskGroup;
        runDefault = runDefaultTask && taskGroup is not null;
        tasks = [];
        Query = string.Empty;
        Status = string.Empty;
        IsOpen = !runDefault;
        requestedVersion = Volatile.Read(ref workspaceVersion);
        loading = catalog.GetTasksAsync(cancellation.Token);
    }

    /// <summary>Takes in the lookup once it finished; call it every frame.</summary>
    /// <returns>The run it started, when the lookup ended in a task to run.</returns>
    public TaskRun? Update()
    {
        if (IsStale && (IsOpen || loading is not null))
        {
            // The tasks were asked for in a folder that is no longer open.
            Close();
            return null;
        }

        if (loading is not { IsCompleted: true } finished)
        {
            return null;
        }

        loading = null;
        IReadOnlyList<WorkspaceTask> found;
        try
        {
            found = finished.GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Looking up the tasks failed");
            found = [];
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (runDefault && group is { } wanted && TaskCatalog.DefaultOf(found, wanted) is { } task)
        {
            return Choose(task);
        }

        Show(found);
        return null;
    }

    /// <summary>Starts a task and closes the picker.</summary>
    /// <param name="task">The task to run.</param>
    /// <returns>The run.</returns>
    public TaskRun Choose(WorkspaceTask task)
    {
        Close();
        return runner.Start(task);
    }

    /// <summary>Closes the picker and drops a lookup that is still going.</summary>
    public void Close()
    {
        cancellation?.Cancel();
        loading = null;
        IsOpen = false;
    }

    void Show(IReadOnlyList<WorkspaceTask> found)
    {
        var inGroup = group is { } wanted ? found.Where(task => task.Group == wanted).ToList() : [.. found];
        tasks = inGroup.Count > 0 ? inGroup : found;
        IsOpen = true;
        Status = found.Count == 0 ? L("No tasks are available for this workspace.")
            : inGroup.Count == 0 ? L("No task of this kind is defined; pick another one.")
            : runDefault ? L("No default task is set; pick one.")
            : string.Empty;
    }
}
