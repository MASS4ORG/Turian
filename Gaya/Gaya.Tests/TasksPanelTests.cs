namespace Gaya.Tests;

/// <summary>The Tasks panel streams the current run, offers Stop and Re-run, and opens the places its lines name.</summary>
[Collection(SerialTests.Name)]
public sealed class TasksPanelTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("gaya-tasks-panel-").FullName;
    readonly TaskRunner runner = new(NullLogger.Instance);
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly WorkbenchFrame frame = new();

    /// <summary>Shows the panel over a runner of its own.</summary>
    public TasksPanelTests()
    {
        var panel = new TasksPanel(runner, opener, NullLogger.Instance);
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

    LayoutNode? Find(string id) => WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    void Click(string id) => ClickAt(Find(id)!.Rect.Center);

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

    /// <summary>With nothing run, the panel only tells how to start a task.</summary>
    [Fact]
    public void WithoutARunThereIsNoLog()
    {
        frame.Draw();
        frame.Draw();

        Assert.Null(Find($"{TasksPanel.PanelId}/status"));
        Assert.Null(Find($"{TasksPanel.PanelId}/line0"));
    }

    /// <summary>A finished run shows its status and one row per output line.</summary>
    [Fact]
    public async Task AFinishedRunShowsItsLines()
    {
        await Run("echo", TaskTestProcesses.Echo("hello"));

        Assert.NotNull(Find($"{TasksPanel.PanelId}/status"));
        Assert.NotNull(Find($"{TasksPanel.PanelId}/line0"));
        Assert.Null(Find($"{TasksPanel.PanelId}/line1"));
        Assert.Null(Find($"{TasksPanel.PanelId}/line0/link0"));
    }

    /// <summary>A source location in a line is a link, and a click on it opens the file at the position.</summary>
    [Fact]
    public async Task ClickingALocationOpensItAtThePosition()
    {
        await Run("build", TaskTestProcesses.Echo("Program.cs(3,4): error CS0001: boom", folder));

        Assert.NotNull(Find($"{TasksPanel.PanelId}/line0/link0"));
        Click($"{TasksPanel.PanelId}/line0/link0");

        _ = opener.Received(1).OpenAsync(Path.Combine(folder, "Program.cs"), 3, 4, Arg.Any<CancellationToken>());
    }

    /// <summary>Stop ends a running task and Re-run starts the current task again.</summary>
    [Fact]
    public async Task StopAndRerunControlTheCurrentRun()
    {
        var sleeping = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));
        frame.Draw();
        frame.Draw();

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

    /// <summary>With several tasks run, a header button per task switches which output is shown.</summary>
    [Fact]
    public async Task HeaderButtonsSwitchBetweenRuns()
    {
        var build = await Run("build", TaskTestProcesses.Echo("built"));
        await Run("test", TaskTestProcesses.Echo("tested"));

        Assert.NotNull(Find($"{TasksPanel.PanelId}/select/build"));
        Click($"{TasksPanel.PanelId}/select/build");

        Assert.Same(build, runner.Current);
    }
}
