namespace Gaya.Host;

/// <summary>
/// The task providers bricks contributed. It asks each one for the tasks of the open workspace, so the answer follows
/// the workspace, and leaves out a provider that throws instead of failing the whole list.
/// </summary>
/// <param name="workspace">The open folder the providers are asked about.</param>
/// <param name="logger">Where a failing provider is reported.</param>
public sealed class TaskCatalog(IWorkspaceContext workspace, ILogger logger)
    : DefinitionCatalog<ITaskProvider>, ITaskCatalog
{
    IReadOnlyList<string> failures = [];

    /// <summary>What each provider that failed in the latest completed lookup reported, one line per provider.</summary>
    public IReadOnlyList<string> Failures => failures;

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(CancellationToken cancellation = default)
    {
        List<WorkspaceTask> tasks = [];
        List<string> failed = [];
        HashSet<string> ids = new(StringComparer.Ordinal);

        foreach (var provider in All)
        {
            cancellation.ThrowIfCancellationRequested();
            IReadOnlyList<WorkspaceTask> offered;
            try
            {
                offered = await provider.GetTasksAsync(workspace, cancellation).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Task provider {Provider} failed", provider.Id);
                failed.Add($"{provider.Id}: {exception.Message}");
                continue;
            }

            tasks.AddRange(offered.Where(task => ids.Add(task.Id)));
        }

        failures = failed;
        return tasks;
    }

    /// <inheritdoc />
    public async Task<WorkspaceTask?> GetDefaultAsync(
        WorkspaceTaskGroup group, CancellationToken cancellation = default) =>
        DefaultOf(await GetTasksAsync(cancellation).ConfigureAwait(false), group);

    /// <summary>The task a group's command runs among a list of tasks.</summary>
    /// <param name="tasks">The tasks to choose from.</param>
    /// <param name="group">The group.</param>
    /// <returns>The first task of the group marked default, else the group's only task, else null.</returns>
    public static WorkspaceTask? DefaultOf(IEnumerable<WorkspaceTask> tasks, WorkspaceTaskGroup group)
    {
        var inGroup = tasks.Where(task => task.Group == group).ToList();
        return inGroup.FirstOrDefault(static task => task.IsDefault) ?? (inGroup.Count == 1 ? inGroup[0] : null);
    }

    /// <inheritdoc />
    protected override string IdOf(ITaskProvider provider) => provider.Id;
}
