namespace Gaya.Tests;

/// <summary>A scratch workspace folder, with a space in its name, that holds task files for the task tests.</summary>
sealed class TaskWorkspaceFolder : IDisposable
{
    /// <summary>The absolute path of the folder.</summary>
    public string Root { get; } = Directory.CreateTempSubdirectory("gaya-task files ").FullName;

    /// <summary>Writes a file below the folder, creating its folders.</summary>
    /// <param name="relative">The path below the folder.</param>
    /// <param name="text">The text, written as UTF-8 without a byte order mark.</param>
    /// <returns>The absolute path.</returns>
    public string Write(string relative, string text)
    {
        var path = Path.GetFullPath(Path.Combine(Root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Reads the task file that applies to the folder.</summary>
    public WorkspaceTaskFileResult Read() => WorkspaceTaskFile.Read(Root);

    /// <summary>Deletes the folder.</summary>
    public void Dispose() => TestFiles.Delete(Root);

    /// <summary>The task of a result with a label.</summary>
    /// <param name="result">The result.</param>
    /// <param name="label">The label.</param>
    public static WorkspaceTask Task(WorkspaceTaskFileResult result, string label) =>
        Assert.Single(result.Tasks, task => task.Label == label);

    /// <summary>The issues of a result that name a task, or the whole file when the label is null.</summary>
    /// <param name="result">The result.</param>
    /// <param name="label">The label, or null for the whole file.</param>
    public static string[] Issues(WorkspaceTaskFileResult result, string? label) =>
        [.. result.Issues.Where(issue => issue.Task == label).Select(static issue => issue.Message)];
}
