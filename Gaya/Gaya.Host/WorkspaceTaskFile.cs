namespace Gaya.Host;

/// <summary>The formats a workspace may keep its tasks in, in the order their files are looked for.</summary>
public enum WorkspaceTaskFileFormat
{
    /// <summary>Gaya's own <c>.gaya/tasks.json</c>.</summary>
    Gaya,

    /// <summary>Zed's <c>.zed/tasks.json</c>.</summary>
    Zed,

    /// <summary>Visual Studio Code's <c>.vscode/tasks.json</c>.</summary>
    VsCode,
}

/// <summary>A problem in a workspace task file that makes the file or one of its tasks unusable.</summary>
/// <param name="Task">The label of the task the problem is in, or null when it concerns the whole file.</param>
/// <param name="Message">What is wrong, in a sentence a user can act on.</param>
public sealed record WorkspaceTaskIssue(string? Task, string Message)
{
    /// <summary>The problem as one line, naming the task when there is one.</summary>
    /// <returns>The line.</returns>
    public string Describe() => Task is null ? Message : $"{Task}: {Message}";
}

/// <summary>What reading the workspace's task file produced.</summary>
/// <param name="Format">The format of the file that was read, or null when the workspace has none.</param>
/// <param name="Path">The absolute path of the file that was read, or null when the workspace has none.</param>
/// <param name="Tasks">The tasks the file defines that can run, in file order.</param>
/// <param name="Issues">Everything that kept the file or a task from being used.</param>
public sealed record WorkspaceTaskFileResult(
    WorkspaceTaskFileFormat? Format,
    string? Path,
    IReadOnlyList<WorkspaceTask> Tasks,
    IReadOnlyList<WorkspaceTaskIssue> Issues)
{
    /// <summary>The result for a workspace without a task file.</summary>
    public static WorkspaceTaskFileResult None { get; } = new(null, null, [], []);
}

/// <summary>
/// Finds and reads the workspace's task file. The first file that exists wins, <c>.gaya/tasks.json</c> before
/// <c>.zed/tasks.json</c> before <c>.vscode/tasks.json</c>; a later file is used only when the earlier ones are missing,
/// never because one of them is broken.
/// </summary>
public static class WorkspaceTaskFile
{
    /// <summary>The formats in precedence order.</summary>
    public static IReadOnlyList<WorkspaceTaskFileFormat> Formats { get; } =
        [WorkspaceTaskFileFormat.Gaya, WorkspaceTaskFileFormat.Zed, WorkspaceTaskFileFormat.VsCode];

    /// <summary>The folder, below the workspace root, that holds a format's task file.</summary>
    /// <param name="format">The format.</param>
    /// <returns>The folder name, such as <c>.gaya</c>.</returns>
    public static string FolderOf(WorkspaceTaskFileFormat format) => format switch
    {
        WorkspaceTaskFileFormat.Gaya => ".gaya",
        WorkspaceTaskFileFormat.Zed => ".zed",
        _ => ".vscode",
    };

    /// <summary>The absolute path a format's task file has in a workspace.</summary>
    /// <param name="root">The workspace root.</param>
    /// <param name="format">The format.</param>
    /// <returns>The path; the file may not exist.</returns>
    public static string PathOf(string root, WorkspaceTaskFileFormat format) =>
        Path.Combine(root, FolderOf(format), "tasks.json");

    /// <summary>Finds the task file that applies to a workspace.</summary>
    /// <param name="root">The workspace root.</param>
    /// <returns>The format and path of the first file that exists, or null when there is none.</returns>
    public static (WorkspaceTaskFileFormat Format, string Path)? Find(string root)
    {
        foreach (var format in Formats)
        {
            var path = PathOf(root, format);
            if (File.Exists(path))
            {
                return (format, path);
            }
        }

        return null;
    }

    /// <summary>Reads the task file that applies to a workspace.</summary>
    /// <param name="root">The workspace root, or null when no folder is open.</param>
    /// <returns>The tasks and issues of the file, or <see cref="WorkspaceTaskFileResult.None"/> without one.</returns>
    public static WorkspaceTaskFileResult Read(string? root)
    {
        if (root is null || Find(root) is not { } found)
        {
            return WorkspaceTaskFileResult.None;
        }

        var (format, path) = found;
        TaskFileAdapter adapter = format switch
        {
            WorkspaceTaskFileFormat.Gaya => new GayaTaskFileAdapter(),
            WorkspaceTaskFileFormat.Zed => new ZedTaskFileAdapter(),
            _ => new VsCodeTaskFileAdapter(),
        };
        return adapter.Read(path, root);
    }

    /// <summary>The file Edit Tasks opens: the one that applies, else the native file, which is created from a template.</summary>
    /// <param name="root">The workspace root.</param>
    /// <returns>The path to open; the file exists when this returns.</returns>
    public static string EnsureEditable(string root)
    {
        if (Find(root) is { } found)
        {
            return found.Path;
        }

        var path = PathOf(root, WorkspaceTaskFileFormat.Gaya);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(Template));
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another writer created it between the check and the write; it is the file to edit.
        }

        return path;
    }

    /// <summary>The native file a workspace without tasks starts from: no tasks, with one commented example.</summary>
    public const string Template = """
        {
          // Tasks of this workspace; pick one in the task selector at the top right of the window.
          // Fields: label, type ("process" or "shell"), command, args, cwd, env, group ("build", "run", "test", "other"),
          // default, dependsOn, dependsOrder ("parallel" or "sequence").
          // Variables: ${workspaceFolder}, ${workspaceFolderBasename}, ${userHome}, ${pathSeparator}, ${env:NAME}.
          "version": 1,
          "tasks": [
            // {
            //   "label": "Build",
            //   "type": "process",
            //   "command": "dotnet",
            //   "args": ["build", "${workspaceFolder}"],
            //   "group": "build",
            //   "default": true
            // }
          ]
        }
        """;
}
