namespace Gaya.Host;

/// <summary>Gathers what is wrong with the tasks of the open workspace, so the pickers can show it instead of hiding it.</summary>
public static class TaskProblems
{
    /// <summary>The problems of the task file and of the task providers that failed.</summary>
    /// <param name="catalog">The task catalog; its failing providers are reported when it is the host's.</param>
    /// <param name="files">The workspace's task file, or null when the host does not read one.</param>
    /// <returns>One line per problem; empty when everything is fine.</returns>
    public static IReadOnlyList<string> Of(ITaskCatalog catalog, WorkspaceTaskFiles? files)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        List<string> problems = [];
        if (files?.Current is { Format: { } format } result)
        {
            var name = $"{WorkspaceTaskFile.FolderOf(format)}/tasks.json";
            problems.AddRange(result.Issues.Select(issue => $"{name}: {issue.Describe()}"));
        }

        if (catalog is TaskCatalog host)
        {
            problems.AddRange(host.Failures);
        }

        return problems;
    }
}
