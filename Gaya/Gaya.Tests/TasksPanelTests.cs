namespace Gaya.Tests;

/// <summary>The Tasks panel streams the current run, has a toolbar and opens the places its lines name.</summary>
[Collection(SerialTests.Name)]
public sealed class TasksPanelTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("gaya-tasks-panel-").FullName;
    readonly TaskRunner runner = new(NullLogger.Instance);
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly ICommandDispatcher commands = Substitute.For<ICommandDispatcher>();
    readonly INotifications notifications = Substitute.For<INotifications>();
    readonly List<string> external = [];
    readonly WorkbenchFrame frame = new();
    readonly TasksPanel panel;

    /// <summary>Shows the panel over a runner of its own.</summary>
    public TasksPanelTests()
    {
        panel = new TasksPanel(runner, opener, NullLogger.Instance, commands: commands, notifications: notifications,
            openExternal: target =>
            {
                external.Add(target);
                return !target.Contains("refused", StringComparison.Ordinal);
            });
        commands.CanExecute(TaskCommands.RunTask).Returns(true);
        frame.Panels.Register(new PanelDescriptor(TasksPanel.PanelId, "Tasks", PanelPlacement.Center, _ => panel));
        frame.Input.IsMouseButtonUp(Arg.Any<GMouseButton>()).Returns(true);
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        File.WriteAllText(Path.Combine(folder, "Program.cs"), string.Empty);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        runner.Dispose();
        frame.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    LayoutNode? Find(string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    void Click(string id) => ClickAt(Find(id)!.Rect.Center);

    // The middle of a character cell of the drawn output.
    void ClickCell(int row, int column)
    {
        var content = Find($"{TasksPanel.PanelId}/log/content")!.Rect;
        ClickAt(new Vector2(content.X + (column + 0.5f) * panel.Metrics.CellWidth,
            content.Y + (row + 0.5f) * panel.Metrics.RowHeight));
    }

    void ClickAt(Vector2 position)
    {
        frame.Input.MousePosition.Returns(position);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        frame.Input.IsMouseButtonUp(GMouseButton.Left).Returns(false);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        frame.Input.IsMouseButtonUp(GMouseButton.Left).Returns(true);
        frame.Draw();
    }

    async Task<TaskRun> Run(string id, ProcessLaunch launch)
    {
        var run = runner.Start(TaskTestProcesses.Define(id, launch));
        await TaskTestProcesses.Finished(run);
        frame.Draw();
        frame.Draw();
        return run;
    }

    /// <summary>The icon of a tab runs its task again, whichever tab is shown.</summary>
    [Fact]
    public async Task TheIconOfATabRunsItAgain()
    {
        var build = await Run("build", TaskTestProcesses.Echo("one"));
        var test = await Run("test", TaskTestProcesses.Echo("two"));

        Click($"{TasksPanel.PanelId}/tabs/build/rerun");

        Assert.Equal("build", runner.Current!.Definition.Id);
        Assert.NotSame(build, runner.Current);
        await TaskTestProcesses.Finished(runner.Current);
        Assert.Contains(test, runner.Runs);
        Assert.Equal(2, runner.Runs.Count);
    }

    /// <summary>With nothing run, the panel only offers to run a task.</summary>
    [Fact]
    public void WithoutARunThereIsOnlyTheToolbar()
    {
        frame.Draw();
        frame.Draw();

        Assert.Null(Find($"{TasksPanel.PanelId}/status"));
        Assert.Null(Find($"{TasksPanel.PanelId}/log"));
        Click($"{TasksPanel.PanelId}/run-task");

        commands.Received(1).Execute(TaskCommands.RunTask);
    }

    /// <summary>A finished run shows its status and its output, which Clear empties.</summary>
    [Fact]
    public async Task AFinishedRunShowsItsLinesUntilCleared()
    {
        var run = await Run("echo", TaskTestProcesses.Echo("hello"));

        Assert.NotNull(Find($"{TasksPanel.PanelId}/status"));
        Assert.True(Find($"{TasksPanel.PanelId}/log/content")!.Rect.H > 0f);
        Click($"{TasksPanel.PanelId}/clear");

        Assert.Empty(run.Lines(out var first));
        Assert.Equal(1, first);
    }

    /// <summary>A source location in a line is a link, and a click on it opens the file at the position.</summary>
    [Fact]
    public async Task ClickingALocationOpensItAtThePosition()
    {
        await Run("build", TaskTestProcesses.Echo("Program.cs(3,4): error CS0001: boom", folder));

        ClickCell(0, 2);

        _ = opener.Received(1).OpenAsync(Path.Combine(folder, "Program.cs"), 3, 4, Arg.Any<CancellationToken>());
        Assert.Empty(external);
    }

    /// <summary>Folders and web addresses go to the system, not to the editor.</summary>
    [Fact]
    public async Task FoldersAndAddressesOpenExternally()
    {
        var other = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;
        await Run("log", TaskTestProcesses.Echo("https://example.com/a ./out", folder));

        ClickCell(0, 3);
        ClickCell(0, 24);

        Assert.Equal(["https://example.com/a", other], external);
        _ = opener.DidNotReceiveWithAnyArgs()
            .OpenAsync(default!, default, default, TestContext.Current.CancellationToken);
    }

    /// <summary>A file that cannot be opened and an address the system refuses are both reported.</summary>
    [Fact]
    public async Task FailedOpensAreReported()
    {
        var replies = new Queue<Task<bool>>([Task.FromResult(false),
            Task.FromException<bool>(new InvalidOperationException("locked"))]);
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => replies.Dequeue());
        await Run("build", TaskTestProcesses.Echo("Program.cs(1,1): https://refused.test", folder));

        // Alternating cells, so that no click counts as a double click.
        ClickCell(0, 2);
        ClickCell(0, 30);
        ClickCell(0, 2);
        frame.Draw();

        notifications.Received(1).Show("The file could not be opened.", StatusKind.Error);
        notifications.Received(1).Show("locked", StatusKind.Error);
        notifications.Received(1).Show("https://refused.test could not be opened.", StatusKind.Error);
    }

    /// <summary>Stop ends a running task and Re-run starts the current task again.</summary>
    [Fact]
    public async Task StopAndRerunControlTheCurrentRun()
    {
        var sleeping = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));
        frame.Draw();
        frame.Draw();

        Assert.False(runner.Remove("sleep"));
        Click($"{TasksPanel.PanelId}/stop");
        await TaskTestProcesses.Finished(sleeping);
        Assert.True(sleeping.WasTerminated);

        Click($"{TasksPanel.PanelId}/rerun");
        var again = runner.Current!;
        Assert.NotSame(sleeping, again);
        Assert.Equal("sleep", again.Definition.Id);
        again.Terminate();
        await TaskTestProcesses.Finished(again);
    }

    /// <summary>Each run has a tab that switches to its output and closes it once finished.</summary>
    [Fact]
    public async Task TabsSwitchAndCloseRuns()
    {
        var build = await Run("build", TaskTestProcesses.Echo("built"));
        var test = await Run("test", TaskTestProcesses.Echo("tested"));

        Click($"{TasksPanel.PanelId}/tabs/build");
        Assert.Same(build, runner.Current);

        Click($"{TasksPanel.PanelId}/tabs/build/close");
        Assert.Same(test, Assert.Single(runner.Runs));
        Assert.Same(test, runner.Current);
    }

    /// <summary>The child is asked for colors, which the task's own settings and NO_COLOR override.</summary>
    [Fact]
    public async Task RunsAskForColorsAndKeepThem()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("NO_COLOR") is not null
            || Environment.GetEnvironmentVariable("FORCE_COLOR") is not null, "The environment decides already.");

        var forced = await Run("forced", Variable("FORCE_COLOR", null));
        var own = await Run("own", TaskTestProcesses.EchoVariable("FORCE_COLOR", "0"));
        var none = await Run("none", Variable("FORCE_COLOR", new Dictionary<string, string> { ["NO_COLOR"] = "1" }));
        var colored = await Run("red", TaskTestProcesses.Echo("\u001b[31merror: red\u001b[0m"));
        var plain = await Run("plain", TaskTestProcesses.Echo("x.cs: warning CS1: y"));

        Assert.Equal("1", forced.Lines()[0].Text);
        Assert.Equal("0", own.Lines()[0].Text);
        Assert.DoesNotContain("1", none.Lines()[0].Text, StringComparison.Ordinal);
        Assert.Equal(ConsoleInk.Palette(1), Assert.Single(colored.Lines()[0].Line.Spans).Foreground);
        Assert.Null(colored.Lines()[0].Severity);
        Assert.Equal(StatusKind.Warning, plain.Lines()[0].Severity);
    }

    static ProcessLaunch Variable(string name, Dictionary<string, string>? environment) => OperatingSystem.IsWindows()
        ? new ProcessLaunch("cmd.exe", ["/c", "echo", $"%{name}%"], null, environment)
        : new ProcessLaunch("sh", ["-c", $"echo \"${name}\""], null, environment);
}
