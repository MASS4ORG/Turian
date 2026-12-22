namespace Gaya.Tests;

/// <summary>Which task file applies to a workspace, how the native file is read and what Edit Tasks creates.</summary>
public sealed class WorkspaceTaskFileTests : IDisposable
{
    const string Echo = """{ "tasks": [ { "label": "%", "command": "tool" } ] }""";

    readonly TaskWorkspaceFolder folder = new();

    /// <inheritdoc/>
    public void Dispose() => folder.Dispose();

    static string Native(string label) => Echo.Replace("%", label, StringComparison.Ordinal);

    /// <summary>A workspace without a task file offers nothing and creates nothing by being read.</summary>
    [Fact]
    public void WithoutAFileNothingIsOfferedOrCreated()
    {
        var result = folder.Read();

        Assert.Same(WorkspaceTaskFileResult.None, result);
        Assert.Equal(WorkspaceTaskFileResult.None, WorkspaceTaskFile.Read(null));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Root));
    }

    /// <summary>The native file wins over Zed's, which wins over Visual Studio Code's.</summary>
    [Fact]
    public void TheFirstExistingFileInPrecedenceOrderApplies()
    {
        folder.Write(".vscode/tasks.json", """{ "version": "2.0.0", "tasks": [ { "label": "code", "type": "shell", "command": "x" } ] }""");

        Assert.Equal(WorkspaceTaskFileFormat.VsCode, folder.Read().Format);
        Assert.Equal("code", Assert.Single(folder.Read().Tasks).Label);

        folder.Write(".zed/tasks.json", """[ { "label": "zed", "command": "x" } ]""");
        Assert.Equal(WorkspaceTaskFileFormat.Zed, folder.Read().Format);
        Assert.Equal("zed", Assert.Single(folder.Read().Tasks).Label);

        var native = folder.Write(".gaya/tasks.json", Native("native"));
        var result = folder.Read();
        Assert.Equal(WorkspaceTaskFileFormat.Gaya, result.Format);
        Assert.Equal(native, result.Path);
        Assert.Equal("native", Assert.Single(result.Tasks).Label);
        Assert.Empty(result.Issues);
    }

    /// <summary>A malformed higher-priority file reports its error and never hands over to a lower one.</summary>
    [Theory]
    [InlineData("{ \"tasks\": [ ")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void AMalformedNativeFileDoesNotFallBack(string text)
    {
        folder.Write(".vscode/tasks.json", """{ "version": "2.0.0", "tasks": [ { "label": "code", "type": "shell", "command": "x" } ] }""");
        folder.Write(".zed/tasks.json", """[ { "label": "zed", "command": "x" } ]""");
        folder.Write(".gaya/tasks.json", text);

        var result = folder.Read();

        Assert.Equal(WorkspaceTaskFileFormat.Gaya, result.Format);
        Assert.Empty(result.Tasks);
        var issue = Assert.Single(result.Issues);
        Assert.Null(issue.Task);
        Assert.NotEmpty(issue.Message);
    }

    /// <summary>A malformed Zed file also stops the fallback to Visual Studio Code's.</summary>
    [Fact]
    public void AMalformedZedFileDoesNotFallBack()
    {
        folder.Write(".vscode/tasks.json", """{ "version": "2.0.0", "tasks": [ { "label": "code", "type": "shell", "command": "x" } ] }""");
        folder.Write(".zed/tasks.json", "{ \"oops\": ");

        var result = folder.Read();

        Assert.Equal(WorkspaceTaskFileFormat.Zed, result.Format);
        Assert.Empty(result.Tasks);
        Assert.Contains("not valid JSON", Assert.Single(result.Issues).Message, StringComparison.Ordinal);
    }

    /// <summary>Comments, trailing commas and a byte order mark are accepted, since editors write them.</summary>
    [Fact]
    public void CommentsTrailingCommasAndABomAreAccepted()
    {
        var path = Path.Combine(folder.Root, ".gaya", "tasks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            // header
            {
              /* block */ "version": 1,
              "tasks": [
                { "label": "a", "command": "tool", "args": ["x",], }, // trailing
              ],
            }
            """, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var result = folder.Read();

        Assert.Empty(result.Issues);
        Assert.Equal(["x"], TaskWorkspaceFolder.Task(result, "a").Launch.Arguments);
    }

    /// <summary>A native task maps every field: program, arguments, folder, environment, group and default.</summary>
    [Fact]
    public void ANativeTaskMapsEveryField()
    {
        Directory.CreateDirectory(Path.Combine(folder.Root, "sub dir"));
        folder.Write(".gaya/tasks.json", """
            { "version": 1, "tasks": [ {
                "label": "Build It", "type": "process", "command": "dotnet",
                "args": ["build", "${workspaceFolder}/My App.slnx", "-p:Name=a b"],
                "cwd": "sub dir", "env": { "A": "${workspaceFolderBasename}", "B": "2" },
                "group": "Build", "default": true } ] }
            """);

        var result = folder.Read();

        var task = TaskWorkspaceFolder.Task(result, "Build It");
        Assert.Empty(result.Issues);
        Assert.Equal("workspace-file:Build It", task.Id);
        Assert.Equal(WorkspaceTaskGroup.Build, task.Group);
        Assert.True(task.IsDefault);
        Assert.Equal("dotnet", task.Launch.FileName);
        Assert.Equal(["build", $"{folder.Root}/My App.slnx", "-p:Name=a b"], task.Launch.Arguments);
        Assert.Equal(Path.Combine(folder.Root, "sub dir"), task.Launch.WorkingDirectory);
        Assert.Equal(Path.GetFileName(folder.Root), task.Launch.Environment!["A"]);
        Assert.Equal("2", task.Launch.Environment["B"]);
        Assert.Null(task.Prerequisites);
    }

    /// <summary>The working folder is the workspace by default, and a relative program path starts from the folder.</summary>
    [Fact]
    public void TheDefaultFolderIsTheWorkspaceAndRelativeProgramsStartFromTheFolder()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [ { "label": "plain", "command": "tool" },
                         { "label": "script", "command": "./scripts/run.sh", "cwd": "sub" },
                         { "label": "absolute", "command": "${workspaceFolder}/tool" } ] }
            """);

        var result = folder.Read();

        Assert.Equal(folder.Root, TaskWorkspaceFolder.Task(result, "plain").Launch.WorkingDirectory);
        Assert.Null(TaskWorkspaceFolder.Task(result, "plain").Launch.Environment);
        Assert.Equal(Path.GetFullPath("./scripts/run.sh", Path.Combine(folder.Root, "sub")),
            TaskWorkspaceFolder.Task(result, "script").Launch.FileName);
        Assert.Equal($"{folder.Root}/tool", TaskWorkspaceFolder.Task(result, "absolute").Launch.FileName);
    }

    /// <summary>A shell task is one shell line whose arguments are quoted, never concatenated into the command.</summary>
    [Fact]
    public void AShellTaskQuotesItsArguments()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [ { "label": "sh", "type": "shell", "command": "echo hi && tool", "args": ["a b", "x;y"] } ] }
            """);

        var launch = TaskWorkspaceFolder.Task(folder.Read(), "sh").Launch;

        var line = launch.Arguments[^1];
        Assert.EndsWith("echo hi && tool 'a b' 'x;y'", line, StringComparison.Ordinal);
        Assert.Equal(OperatingSystem.IsWindows() ? "powershell.exe" : "sh", launch.FileName);
    }

    /// <summary>Fields the native format does not define are refused by name, and the other tasks stay available.</summary>
    [Fact]
    public void UnsupportedNativeFieldsAreRefusedByName()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [
                { "label": "bad", "command": "x", "problemMatcher": "$msCompile", "isBackground": true },
                { "label": "good", "command": "x" } ] }
            """);

        var result = folder.Read();

        Assert.Equal("good", Assert.Single(result.Tasks).Label);
        var message = Assert.Single(TaskWorkspaceFolder.Issues(result, "bad"));
        Assert.Contains("problemMatcher", message, StringComparison.Ordinal);
        Assert.Contains("isBackground", message, StringComparison.Ordinal);
    }

    /// <summary>Missing and mistyped fields are reported on the task, one problem each.</summary>
    [Fact]
    public void MissingAndWrongFieldsAreReportedOnTheTask()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [
                { "command": "x" },
                { "label": "no-command" },
                { "label": "type", "command": "x", "type": "npm" },
                { "label": "group", "command": "x", "group": "deploy" },
                { "label": "args", "command": "x", "args": "one string" },
                { "label": "env", "command": "x", "env": { "A": 1 } },
                { "label": "order", "command": "x", "dependsOrder": "random" },
                { "label": "default", "command": "x", "default": "yes" },
                "not an object" ] }
            """);

        var result = folder.Read();

        Assert.Empty(result.Tasks);
        Assert.Contains("label", Assert.Single(TaskWorkspaceFolder.Issues(result, "Task #1")), StringComparison.Ordinal);
        Assert.Contains("command", Assert.Single(TaskWorkspaceFolder.Issues(result, "no-command")), StringComparison.Ordinal);
        Assert.Contains("npm", Assert.Single(TaskWorkspaceFolder.Issues(result, "type")), StringComparison.Ordinal);
        Assert.Contains("deploy", Assert.Single(TaskWorkspaceFolder.Issues(result, "group")), StringComparison.Ordinal);
        Assert.Single(TaskWorkspaceFolder.Issues(result, "args"));
        Assert.Single(TaskWorkspaceFolder.Issues(result, "env"));
        Assert.Single(TaskWorkspaceFolder.Issues(result, "order"));
        Assert.Single(TaskWorkspaceFolder.Issues(result, "default"));
        Assert.Single(TaskWorkspaceFolder.Issues(result, "Task #9"));
    }

    /// <summary>A wrong version, an unknown top-level field or a task list of the wrong type makes the whole file unusable.</summary>
    [Theory]
    [InlineData("""{ "version": 2, "tasks": [] }""", "version")]
    [InlineData("""{ "version": "1", "tasks": [] }""", "version")]
    [InlineData("""{ "tasks": [], "options": {} }""", "options")]
    [InlineData("""{ "tasks": {} }""", "tasks")]
    public void FileLevelProblemsMakeTheFileUnusable(string text, string field)
    {
        folder.Write(".gaya/tasks.json", text);

        var result = folder.Read();

        Assert.Empty(result.Tasks);
        Assert.Contains(field, Assert.Single(TaskWorkspaceFolder.Issues(result, null)), StringComparison.Ordinal);
    }

    /// <summary>A variable no task can supply, or one that empties the command, is a problem of that task alone.</summary>
    [Fact]
    public void VariableProblemsStayOnTheirTask()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [
                { "label": "file", "command": "x", "args": ["${file}"] },
                { "label": "empty", "command": "${env:GAYA_TASK_NO_SUCH_VARIABLE}" },
                { "label": "fine", "command": "x" } ] }
            """);

        var result = folder.Read();

        Assert.Equal("fine", Assert.Single(result.Tasks).Label);
        Assert.Contains("${file}", Assert.Single(TaskWorkspaceFolder.Issues(result, "file")), StringComparison.Ordinal);
        Assert.Contains("empty", Assert.Single(TaskWorkspaceFolder.Issues(result, "empty")), StringComparison.Ordinal);
    }

    /// <summary>A path that cannot exist is reported on its task instead of failing the whole file.</summary>
    [Fact]
    public void InvalidPathsAreReportedOnTheirTask()
    {
        folder.Write(".gaya/tasks.json", """
            { "tasks": [
                { "label": "cwd", "command": "x", "cwd": "bad\u0000folder" },
                { "label": "program", "command": "bad\u0000/program" },
                { "label": "fine", "command": "x" } ] }
            """);

        var result = folder.Read();

        Assert.Equal("fine", Assert.Single(result.Tasks).Label);
        Assert.Single(TaskWorkspaceFolder.Issues(result, "cwd"));
        Assert.Single(TaskWorkspaceFolder.Issues(result, "program"));
    }

    /// <summary>A file above the size limit is refused instead of being read.</summary>
    [Fact]
    public void AnOversizedFileIsRefused()
    {
        folder.Write(".gaya/tasks.json", "{ \"tasks\": [] }" + new string(' ', 2 * 1024 * 1024));

        var result = folder.Read();

        Assert.Empty(result.Tasks);
        Assert.Contains("larger", Assert.Single(TaskWorkspaceFolder.Issues(result, null)), StringComparison.Ordinal);
    }

    /// <summary>Edit Tasks creates the native template only when no file exists, and the template is a valid empty file.</summary>
    [Fact]
    public void EditCreatesTheNativeTemplateOnlyWhenNoFileExists()
    {
        var path = WorkspaceTaskFile.EnsureEditable(folder.Root);

        Assert.Equal(Path.Combine(folder.Root, ".gaya", "tasks.json"), path);
        Assert.Equal(WorkspaceTaskFile.Template, File.ReadAllText(path));
        var result = folder.Read();
        Assert.Equal(WorkspaceTaskFileFormat.Gaya, result.Format);
        Assert.Empty(result.Tasks);
        Assert.Empty(result.Issues);

        File.WriteAllText(path, Native("mine"));
        Assert.Equal(path, WorkspaceTaskFile.EnsureEditable(folder.Root));
        Assert.Equal("mine", Assert.Single(folder.Read().Tasks).Label);
    }

    /// <summary>Edit Tasks opens the file that applies, so a Visual Studio Code workspace is not given a second file.</summary>
    [Fact]
    public void EditOpensTheFileThatAppliesWithoutCreatingAnother()
    {
        var existing = folder.Write(".vscode/tasks.json", "{ not valid");

        Assert.Equal(existing, WorkspaceTaskFile.EnsureEditable(folder.Root));
        Assert.False(Directory.Exists(Path.Combine(folder.Root, ".gaya")));
    }
}
