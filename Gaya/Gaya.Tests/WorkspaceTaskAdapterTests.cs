namespace Gaya.Tests;

/// <summary>The Visual Studio Code and Zed adapters map what they support, refuse the rest by name, and link dependencies.</summary>
public sealed class WorkspaceTaskAdapterTests : IDisposable
{
    readonly TaskWorkspaceFolder folder = new();

    /// <inheritdoc/>
    public void Dispose() => folder.Dispose();

    WorkspaceTaskFileResult Code(string tasks, string header = "\"version\": \"2.0.0\",")
    {
        folder.Write(".vscode/tasks.json", "{ " + header + " \"tasks\": [ " + tasks + " ] }");
        return folder.Read();
    }

    WorkspaceTaskFileResult Native(string tasks)
    {
        folder.Write(".gaya/tasks.json", "{ \"tasks\": [ " + tasks + " ] }");
        return folder.Read();
    }

    /// <summary>A Visual Studio Code process and shell task map program, arguments, options and group.</summary>
    [Fact]
    public void CodeTasksMapTheirSupportedFields()
    {
        var result = Code("""
            { "label": "build", "type": "process", "command": "dotnet", "args": ["build", "${workspaceFolder}/a b.slnx"],
              "options": { "cwd": "${workspaceFolder}/src", "env": { "CI": "1" } },
              "group": { "kind": "build", "isDefault": true },
              "presentation": { "reveal": "always" }, "icon": { "id": "x" }, "detail": "d", "hide": false,
              "promptOnClose": true },
            { "label": "test", "type": "shell", "command": "dotnet test", "args": ["--filter", "a b"], "group": "test" },
            { "label": "plain", "type": "shell", "command": "echo", "group": "none" }
            """);

        Assert.Empty(result.Issues);
        Assert.Equal(WorkspaceTaskFileFormat.VsCode, result.Format);
        var build = TaskWorkspaceFolder.Task(result, "build");
        Assert.Equal(WorkspaceTaskGroup.Build, build.Group);
        Assert.True(build.IsDefault);
        Assert.Equal("dotnet", build.Launch.FileName);
        Assert.Equal(["build", $"{folder.Root}/a b.slnx"], build.Launch.Arguments);
        Assert.Equal(Path.Combine(folder.Root, "src"), build.Launch.WorkingDirectory);
        Assert.Equal("1", build.Launch.Environment!["CI"]);
        var test = TaskWorkspaceFolder.Task(result, "test");
        Assert.Equal(WorkspaceTaskGroup.Test, test.Group);
        Assert.EndsWith("dotnet test --filter 'a b'", test.Launch.Arguments[^1], StringComparison.Ordinal);
        Assert.Equal(WorkspaceTaskGroup.Other, TaskWorkspaceFolder.Task(result, "plain").Group);
    }

    /// <summary>Everything Visual Studio Code tasks can do that these tasks cannot is refused, naming the field.</summary>
    [Theory]
    [InlineData("\"problemMatcher\": \"$msCompile\"", "problemMatcher")]
    [InlineData("\"isBackground\": true", "isBackground")]
    [InlineData("\"runOptions\": { \"runOn\": \"folderOpen\" }", "runOptions")]
    [InlineData("\"windows\": { \"command\": \"x.cmd\" }", "windows")]
    [InlineData("\"options\": { \"shell\": { \"executable\": \"bash\" } }", "shell")]
    [InlineData("\"options\": { \"statusbar\": {} }", "statusbar")]
    [InlineData("\"args\": [ { \"value\": \"a\", \"quoting\": \"strong\" } ]", "args")]
    [InlineData("\"args\": [ \"${input:version}\" ]", "${input:version}")]
    [InlineData("\"args\": [ \"${file}\" ]", "${file}")]
    [InlineData("\"dependsOn\": [ { \"type\": \"npm\", \"script\": \"x\" } ]", "dependsOn")]
    [InlineData("\"group\": \"clean\"", "group")]
    public void UnsupportedCodeFieldsAreRefusedByName(string extra, string name)
    {
        var result = Code("{ \"label\": \"t\", \"type\": \"shell\", \"command\": \"x\", " + extra + " }, "
                          + "{ \"label\": \"ok\", \"type\": \"shell\", \"command\": \"x\" }");

        Assert.Equal("ok", Assert.Single(result.Tasks).Label);
        Assert.Contains(name, string.Join('\n', TaskWorkspaceFolder.Issues(result, "t")), StringComparison.Ordinal);
    }

    /// <summary>Extension task types, a missing type and tasks that only group other tasks are refused.</summary>
    [Fact]
    public void CodeTaskTypesMustBeShellOrProcessWithACommand()
    {
        var result = Code("""
            { "label": "npm", "type": "npm", "script": "build" },
            { "label": "untyped", "command": "x" },
            { "label": "group", "type": "shell", "dependsOn": ["a"] }
            """);

        Assert.Empty(result.Tasks);
        Assert.Contains("npm", string.Join('\n', TaskWorkspaceFolder.Issues(result, "npm")), StringComparison.Ordinal);
        Assert.Contains("type", string.Join('\n', TaskWorkspaceFolder.Issues(result, "untyped")), StringComparison.Ordinal);
        Assert.Contains("command", string.Join('\n', TaskWorkspaceFolder.Issues(result, "group")), StringComparison.Ordinal);
    }

    /// <summary>The Visual Studio Code file's own version, inputs and global fields are checked too.</summary>
    [Theory]
    [InlineData("\"version\": \"1.0.0\",", "version")]
    [InlineData("\"version\": \"2.0.0\", \"inputs\": [ { \"id\": \"a\", \"type\": \"promptString\" } ],", "inputs")]
    [InlineData("\"version\": \"2.0.0\", \"command\": \"make\",", "command")]
    [InlineData("\"version\": \"2.0.0\", \"problemMatcher\": [],", "problemMatcher")]
    public void CodeFileLevelProblemsMakeTheFileUnusable(string header, string name)
    {
        var result = Code(string.Empty, header);

        Assert.Empty(result.Tasks);
        Assert.Contains(name, Assert.Single(TaskWorkspaceFolder.Issues(result, null)), StringComparison.Ordinal);
    }

    /// <summary>A tasks.json with comments, as Visual Studio Code writes it, is read.</summary>
    [Fact]
    public void CodeFilesMayCarryComments()
    {
        folder.Write(".vscode/tasks.json", """
            {
              // See https://go.microsoft.com/fwlink/?LinkId=733558
              "version": "2.0.0",
              "inputs": [],
              "tasks": [ { "label": "x", "type": "shell", "command": "echo", }, ],
            }
            """);

        var result = folder.Read();

        Assert.Empty(result.Issues);
        Assert.Equal("x", Assert.Single(result.Tasks).Label);
    }

    /// <summary>A Zed task is always a shell line; its worktree variable, arguments, folder and environment are mapped.</summary>
    [Fact]
    public void ZedTasksMapTheirSupportedFields()
    {
        folder.Write(".zed/tasks.json", """
            // Zed tasks
            [ { "label": "Build", "command": "dotnet build", "args": ["$ZED_WORKTREE_ROOT/a b.slnx", "x y"],
                "cwd": "$ZED_WORKTREE_ROOT/src", "env": { "A": "$ZED_WORKTREE_ROOT" },
                "use_new_terminal": false, "reveal": "always", "reveal_target": "dock", "hide": "never",
                "tags": ["build"], "shell": "system", "allow_concurrent_runs": false } ]
            """);

        var result = folder.Read();

        Assert.Empty(result.Issues);
        Assert.Equal(WorkspaceTaskFileFormat.Zed, result.Format);
        var task = TaskWorkspaceFolder.Task(result, "Build");
        Assert.Equal(WorkspaceTaskGroup.Other, task.Group);
        Assert.Equal(OperatingSystem.IsWindows() ? "powershell.exe" : "sh", task.Launch.FileName);
        Assert.EndsWith($"dotnet build '{folder.Root}/a b.slnx' 'x y'", task.Launch.Arguments[^1], StringComparison.Ordinal);
        Assert.Equal(Path.Combine(folder.Root, "src"), task.Launch.WorkingDirectory);
        Assert.Equal(folder.Root, task.Launch.Environment!["A"]);
    }

    /// <summary>Zed fields and variables without an equivalent here are refused by name.</summary>
    [Theory]
    [InlineData("\"allow_concurrent_runs\": true", "allow_concurrent_runs")]
    [InlineData("\"shell\": { \"program\": \"bash\" }", "shell")]
    [InlineData("\"args\": [ \"$ZED_FILE\" ]", "ZED_FILE")]
    [InlineData("\"cwd\": \"$ZED_DIRNAME\"", "ZED_DIRNAME")]
    [InlineData("\"depends_on\": [ \"x\" ]", "depends_on")]
    [InlineData("\"env\": { \"A\": \"$ZED_CUSTOM_a\" }", "ZED_CUSTOM_a")]
    public void UnsupportedZedFieldsAreRefusedByName(string extra, string name)
    {
        folder.Write(".zed/tasks.json", "[ { \"label\": \"t\", \"command\": \"x\", " + extra + " }, "
                                         + "{ \"label\": \"ok\", \"command\": \"x\" } ]");

        var result = folder.Read();

        Assert.Equal("ok", Assert.Single(result.Tasks).Label);
        Assert.Contains(name, string.Join('\n', TaskWorkspaceFolder.Issues(result, "t")), StringComparison.Ordinal);
    }

    /// <summary>A Zed file must be an array of tasks, each with a label and a command.</summary>
    [Fact]
    public void ZedFilesMustBeArraysOfLabelledTasks()
    {
        folder.Write(".zed/tasks.json", """{ "tasks": [] }""");
        Assert.Contains("array", Assert.Single(TaskWorkspaceFolder.Issues(folder.Read(), null)), StringComparison.Ordinal);

        folder.Write(".zed/tasks.json", """[ { "command": "x" }, { "label": "no command" } ]""");
        var result = folder.Read();
        Assert.Empty(result.Tasks);
        Assert.Equal(2, result.Issues.Count);
    }

    /// <summary>Dependencies become prerequisites, in order and in parallel as written; the default is parallel.</summary>
    [Fact]
    public void DependenciesBecomePrerequisites()
    {
        var result = Native("""
            { "label": "a", "command": "x" }, { "label": "b", "command": "x" },
            { "label": "seq", "command": "x", "dependsOn": ["a", "b"], "dependsOrder": "sequence" },
            { "label": "par", "command": "x", "dependsOn": "a" },
            { "label": "dupes", "command": "x", "dependsOn": ["a", "a"], "dependsOrder": "parallel" }
            """);

        Assert.Empty(result.Issues);
        var sequence = TaskWorkspaceFolder.Task(result, "seq");
        Assert.Equal(["a", "b"], sequence.Prerequisites!.Select(static task => task.Label));
        Assert.False(sequence.PrerequisitesInParallel);
        Assert.True(TaskWorkspaceFolder.Task(result, "par").PrerequisitesInParallel);
        Assert.Equal("a", Assert.Single(TaskWorkspaceFolder.Task(result, "par").Prerequisites!).Label);
        Assert.Single(TaskWorkspaceFolder.Task(result, "dupes").Prerequisites!);
    }

    /// <summary>Dependencies on unknown tasks, on broken tasks and in cycles name the task and keep it from running.</summary>
    [Fact]
    public void BrokenDependenciesKeepTheTaskFromRunning()
    {
        var result = Native("""
            { "label": "unknown", "command": "x", "dependsOn": ["missing"] },
            { "label": "broken", "command": "x", "problemMatcher": "x" },
            { "label": "onBroken", "command": "x", "dependsOn": ["broken"] },
            { "label": "self", "command": "x", "dependsOn": ["self"] },
            { "label": "c1", "command": "x", "dependsOn": ["c2"] },
            { "label": "c2", "command": "x", "dependsOn": ["c1"] },
            { "label": "onCycle", "command": "x", "dependsOn": ["c1"] },
            { "label": "fine", "command": "x" }
            """);

        Assert.Equal("fine", Assert.Single(result.Tasks).Label);
        Assert.Contains("missing", Assert.Single(TaskWorkspaceFolder.Issues(result, "unknown")), StringComparison.Ordinal);
        Assert.Contains("broken", Assert.Single(TaskWorkspaceFolder.Issues(result, "onBroken")), StringComparison.Ordinal);
        Assert.Contains("self", string.Join('\n', TaskWorkspaceFolder.Issues(result, "self")), StringComparison.Ordinal);
        Assert.Contains("c1", string.Join('\n', TaskWorkspaceFolder.Issues(result, "c2")), StringComparison.Ordinal);
        Assert.NotEmpty(TaskWorkspaceFolder.Issues(result, "c1"));
        Assert.NotEmpty(TaskWorkspaceFolder.Issues(result, "onCycle"));
    }

    /// <summary>A label shared by several tasks makes dependencies ambiguous, so none of those tasks is offered.</summary>
    [Fact]
    public void DuplicateLabelsRefuseEveryTaskThatSharesThem()
    {
        var result = Native("""
            { "label": "dup", "command": "one" }, { "label": "dup", "command": "two" },
            { "label": "user", "command": "x", "dependsOn": ["dup"] },
            { "label": "fine", "command": "x" }
            """);

        Assert.Equal("fine", Assert.Single(result.Tasks).Label);
        Assert.Equal(2, TaskWorkspaceFolder.Issues(result, "dup").Length);
        Assert.Contains("dup", Assert.Single(TaskWorkspaceFolder.Issues(result, "user")), StringComparison.Ordinal);
    }

    /// <summary>A task two others depend on is one task, so a diamond links the same definition.</summary>
    [Fact]
    public void ASharedDependencyIsOneTask()
    {
        var result = Native("""
            { "label": "d", "command": "x" },
            { "label": "b", "command": "x", "dependsOn": ["d"] },
            { "label": "c", "command": "x", "dependsOn": ["d"] },
            { "label": "a", "command": "x", "dependsOn": ["b", "c"] }
            """);

        Assert.Empty(result.Issues);
        Assert.Equal(["d", "b", "c", "a"], result.Tasks.Select(static task => task.Label));
        var a = TaskWorkspaceFolder.Task(result, "a");
        Assert.Equal("workspace-file:d", a.Prerequisites![0].Prerequisites![0].Id);
        Assert.Same(a.Prerequisites[0].Prerequisites![0], a.Prerequisites[1].Prerequisites![0]);
    }
}
