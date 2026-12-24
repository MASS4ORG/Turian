namespace Gaya.Sdk;

/// <summary>What a task is for, which decides the command that runs it by default.</summary>
public enum WorkspaceTaskGroup
{
    /// <summary>Compiles or packages the workspace.</summary>
    Build,

    /// <summary>Starts an application of the workspace.</summary>
    Run,

    /// <summary>Runs the workspace's tests.</summary>
    Test,

    /// <summary>Anything else a task can do.</summary>
    Other,
}

/// <summary>A command a workspace offers to run, such as building it or starting one of its applications.</summary>
/// <param name="Id">Stable id, unique among all tasks; running a task again while it runs restarts it.</param>
/// <param name="Label">What the task is called in the task list and the output panel.</param>
/// <param name="Group">What the task is for.</param>
/// <param name="Launch">The process to start, with its arguments and working folder.</param>
/// <param name="IsDefault">Whether the task is the one its group's command runs.</param>
public sealed record WorkspaceTask(
    string Id,
    string Label,
    WorkspaceTaskGroup Group,
    ProcessLaunch Launch,
    bool IsDefault = false)
{
    /// <summary>
    /// Tasks that run to a zero exit code first; when one fails or is stopped this task does not start. Null for none.
    /// </summary>
    public IReadOnlyList<WorkspaceTask>? Prerequisites { get; init; }

    /// <summary>Whether the prerequisites start together instead of one after the other.</summary>
    public bool PrerequisitesInParallel { get; init; }
}

/// <summary>
/// Offers the tasks of one kind of workspace, such as the build and run commands of a .NET solution. A brick registers
/// one in <see cref="ITaskCatalog"/>, and it returns nothing for a workspace it has no tasks for.
/// </summary>
public interface ITaskProvider
{
    /// <summary>Stable unique id; registering the same id again replaces the earlier provider.</summary>
    string Id { get; }

    /// <summary>The tasks that apply to the open workspace.</summary>
    /// <param name="workspace">The open folder and its properties.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The tasks, empty when the workspace is not one the provider knows.</returns>
    Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation);
}

/// <summary>The task providers bricks contributed and the tasks they offer for the open workspace.</summary>
public interface ITaskCatalog
{
    /// <summary>Every registered provider, in registration order.</summary>
    IReadOnlyList<ITaskProvider> All { get; }

    /// <summary>Adds a provider; one with the same id is replaced.</summary>
    /// <param name="provider">The provider to add.</param>
    /// <returns>The registration; disposing it removes the provider unless a later registration replaced it.</returns>
    IDisposable Register(ITaskProvider provider);

    /// <summary>The tasks of every provider for the open workspace; a provider that fails is skipped and logged.</summary>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The tasks in provider order; a task id an earlier provider already offered is left out.</returns>
    Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(CancellationToken cancellation = default);

    /// <summary>The task a group's command runs.</summary>
    /// <param name="group">The group.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>The first task of the group marked default, else the group's only task, else null.</returns>
    Task<WorkspaceTask?> GetDefaultAsync(WorkspaceTaskGroup group, CancellationToken cancellation = default);

    /// <summary>Raised after a provider was added, replaced or removed.</summary>
    event Action? Changed;
}

/// <summary>Ids of the command and the panel the host contributes for tasks.</summary>
public static class TaskCommands
{
    /// <summary>The panel that shows a task's output.</summary>
    public const string PanelId = "gaya.tasks";

    /// <summary>Asks which task to run, then runs it.</summary>
    public const string RunTask = "gaya.tasks.run";

    /// <summary>Runs the default build task.</summary>
    public const string RunBuild = "gaya.tasks.build";

    /// <summary>Runs the default run task, which starts the workspace's application.</summary>
    public const string RunApplication = "gaya.tasks.start";

    /// <summary>Runs the default test task.</summary>
    public const string RunTest = "gaya.tasks.test";

    /// <summary>Stops every running task and its child processes.</summary>
    public const string Terminate = "gaya.tasks.terminate";

    /// <summary>Stops the task whose output the panel shows, with its child processes.</summary>
    public const string TerminateShown = "gaya.tasks.terminateShown";

    /// <summary>Closes the tab the panel shows, once its task has finished.</summary>
    public const string CloseShown = "gaya.tasks.closeShown";

    /// <summary>Opens the workspace's task file for editing, creating a native template when none exists.</summary>
    public const string Edit = "gaya.tasks.edit";
}
