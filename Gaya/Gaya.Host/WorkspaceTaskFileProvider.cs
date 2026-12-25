namespace Gaya.Host;

/// <summary>
/// Offers the tasks of the workspace's task file to the task catalog, next to the tasks of the bricks. It reads the file on
/// every lookup, away from the calling thread, so a task is as current as the file; what is wrong with the file is shown
/// through <see cref="WorkspaceTaskFiles"/>, not thrown.
/// </summary>
/// <param name="files">The workspace's task file.</param>
public sealed class WorkspaceTaskFileProvider(WorkspaceTaskFiles files) : ITaskProvider
{
    /// <summary>The provider's id in the task catalog.</summary>
    public const string ProviderId = "gaya.workspace-tasks";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
        Task.Run(() => files.Reload().Tasks, cancellation);
}
