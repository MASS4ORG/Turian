namespace Gaya.Host;

/// <summary>
/// Turns the tasks an adapter accepted into runnable <see cref="WorkspaceTask"/> values: it replaces variables, resolves
/// the working folder, builds the process or the shell line, and links dependencies, refusing duplicates, unknown
/// dependencies and cycles by name.
/// </summary>
static class TaskFileBuilder
{
    /// <summary>The start of the id of every task a file defines; the rest is the task's label.</summary>
    public const string IdPrefix = "workspace-file:";

    /// <summary>Builds the tasks of a draft.</summary>
    /// <param name="format">The file's format.</param>
    /// <param name="path">The file's path.</param>
    /// <param name="root">The workspace root.</param>
    /// <param name="dialect">The variable syntax of the format.</param>
    /// <param name="draft">What the adapter found.</param>
    /// <returns>The tasks that can run and every problem.</returns>
    public static WorkspaceTaskFileResult Build(WorkspaceTaskFileFormat format, string path, string root,
        TaskVariableDialect dialect, TaskFileDraft draft)
    {
        List<WorkspaceTaskIssue> issues = [.. draft.Issues];
        if (draft.FileFailed)
        {
            return new WorkspaceTaskFileResult(format, path, [], issues);
        }

        Dictionary<string, (DraftTask Draft, ProcessLaunch Launch)> usable = new(StringComparer.Ordinal);
        HashSet<string> broken = new(draft.Rejected, StringComparer.Ordinal);

        // Dependencies name tasks by label, so a label two tasks share names none of them.
        var ambiguous = draft.Tasks.GroupBy(static task => task.Label, StringComparer.Ordinal)
            .Where(static group => group.Count() > 1).Select(static group => group.Key).ToHashSet(StringComparer.Ordinal);
        broken.UnionWith(ambiguous);
        foreach (var task in draft.Tasks)
        {
            if (ambiguous.Contains(task.Label))
            {
                issues.Add(new WorkspaceTaskIssue(task.Label,
                    "The label is used by more than one task; labels must be unique, so none of them is offered."));
                continue;
            }

            if (Launch(task, root, dialect, out var error) is { } launch)
            {
                usable[task.Label] = (task, launch);
            }
            else
            {
                issues.Add(new WorkspaceTaskIssue(task.Label, error!));
                broken.Add(task.Label);
            }
        }

        var linker = new Linker(usable, broken, issues);
        var tasks = draft.Tasks.Where(task => usable.ContainsKey(task.Label))
            .Select(task => linker.Resolve(task.Label)).OfType<WorkspaceTask>().ToList();
        return new WorkspaceTaskFileResult(format, path, tasks, issues);
    }

    static ProcessLaunch? Launch(DraftTask task, string root, TaskVariableDialect dialect, out string? error)
    {
        string? failure = null;
        var command = Expand(task.Command, root, dialect, ref failure);
        List<string> arguments = [];
        foreach (var argument in task.Arguments)
        {
            arguments.Add(Expand(argument, root, dialect, ref failure));
        }

        var folder = task.WorkingDirectory is { } written ? Expand(written, root, dialect, ref failure) : null;
        Dictionary<string, string> environment = [];
        foreach (var (name, value) in task.Environment)
        {
            environment[name] = Expand(value, root, dialect, ref failure);
        }

        if (failure is null && string.IsNullOrWhiteSpace(command))
        {
            failure = "The command is empty once its variables are replaced.";
        }

        if (failure is not null)
        {
            error = failure;
            return null;
        }

        try
        {
            var working = folder is null ? root : Path.GetFullPath(folder, root);
            IReadOnlyDictionary<string, string>? variables = environment.Count == 0 ? null : environment;
            error = null;
            if (task.Shell)
            {
                return TaskShellLine.Create(command, arguments, working, variables);
            }

            var program = command.IndexOfAny(['/', '\\']) >= 0 && !Path.IsPathRooted(command)
                ? Path.GetFullPath(command, working)
                : command;
            return new ProcessLaunch(program, arguments, working, variables);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"The working folder or the program path is not valid: {exception.Message}";
            return null;
        }
    }

    static string Expand(string text, string root, TaskVariableDialect dialect, ref string? error)
    {
        var expanded = TaskVariables.Expand(text, root, dialect, out var failure);
        error ??= failure;
        return expanded;
    }

    sealed class Linker(Dictionary<string, (DraftTask Draft, ProcessLaunch Launch)> usable, HashSet<string> broken,
        List<WorkspaceTaskIssue> issues)
    {
        readonly Dictionary<string, WorkspaceTask?> done = new(StringComparer.Ordinal);
        readonly List<string> path = [];

        public WorkspaceTask? Resolve(string label)
        {
            if (done.TryGetValue(label, out var known))
            {
                return known;
            }

            var (draft, launch) = usable[label];
            path.Add(label);
            List<WorkspaceTask> prerequisites = [];
            var runnable = true;
            foreach (var dependency in draft.DependsOn.Distinct(StringComparer.Ordinal))
            {
                if (Prerequisite(label, dependency) is { } built)
                {
                    prerequisites.Add(built);
                }
                else
                {
                    runnable = false;
                }
            }

            path.RemoveAt(path.Count - 1);
            var result = runnable ? Create(draft, launch, prerequisites) : null;
            done[label] = result;
            return result;
        }

        WorkspaceTask? Prerequisite(string label, string dependency)
        {
            string? problem = null;
            if (path.Contains(dependency))
            {
                problem = $"Depends on \"{dependency}\", which depends on it in turn ("
                          + string.Join(" → ", path.SkipWhile(step => step != dependency).Append(dependency)) + ").";
            }
            else if (broken.Contains(dependency))
            {
                problem = $"Depends on \"{dependency}\", which has errors and cannot run.";
            }
            else if (!usable.ContainsKey(dependency))
            {
                problem = $"Depends on \"{dependency}\", which is not a task of this file.";
            }
            else if (Resolve(dependency) is { } built)
            {
                return built;
            }
            else
            {
                problem = $"Depends on \"{dependency}\", which cannot run.";
            }

            issues.Add(new WorkspaceTaskIssue(label, problem));
            return null;
        }

        static WorkspaceTask Create(DraftTask draft, ProcessLaunch launch, List<WorkspaceTask> prerequisites) =>
            new(IdPrefix + draft.Label, draft.Label, draft.Group, launch, draft.IsDefault)
            {
                Prerequisites = prerequisites.Count == 0 ? null : prerequisites,
                PrerequisitesInParallel = draft.Parallel,
            };
    }
}
