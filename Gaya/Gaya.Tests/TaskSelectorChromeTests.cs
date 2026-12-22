namespace Gaya.Tests;

/// <summary>Exercises task selection, execution, cancellation and file editing through the application bar.</summary>
[Collection(SerialTests.Name)]
public sealed class TaskSelectorChromeTests : IDisposable
{
    readonly TaskWorkspaceFolder folder = new();
    readonly WorkspaceContext workspace = new();
    readonly TaskRunner runner = new(NullLogger.Instance);
    readonly WorkbenchFrame frame = new();
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly TaskCatalog catalog;
    readonly WorkspaceTaskFiles files;
    readonly TaskSelector selector;

    /// <summary>Builds the application bar over isolated task and workspace services.</summary>
    public TaskSelectorChromeTests()
    {
        workspace.Set(folder.Root, new Dictionary<string, string>());
        catalog = new TaskCatalog(workspace, NullLogger.Instance);
        files = new WorkspaceTaskFiles(workspace, NullLogger.Instance);
        catalog.Register(new WorkspaceTaskFileProvider(files));
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        selector = new TaskSelector(catalog, runner, workspace, NullLogger.Instance, files, opener);
        var chrome = new TaskSelectorChrome(selector, Substitute.For<IShellHost>());
        frame.Chrome.Register(new ChromeDescriptor(TaskSelectorChrome.ChromeId, ChromeSlot.MenuBar, _ => chrome));
        frame.Input.IsMouseButtonUp(GMouseButton.Left).Returns(true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        frame.Dispose();
        selector.Dispose();
        files.Dispose();
        runner.Dispose();
        folder.Dispose();
    }

    LayoutNode? Find(string id) => WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    void Click(string id)
    {
        frame.Draw();
        var node = Assert.IsType<LayoutNode>(Find(id));
        frame.Input.MousePosition.Returns(node.Rect.Center);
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

    async Task Ready()
    {
        await GitModelTests.Until(() =>
        {
            frame.Draw();
            return !selector.IsLoading;
        });
    }

    /// <summary>Selecting a task does not run it, and the selected task can be started and stopped with the same button.</summary>
    [Fact]
    public async Task SelectRunAndStopAreSeparateActions()
    {
        var provider = Substitute.For<ITaskProvider>();
        provider.Id.Returns("fixture");
        var task = TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep());
        provider.GetTasksAsync(workspace, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<WorkspaceTask>>([task]));
        using var registration = catalog.Register(provider);
        await Ready();
        Click(TaskSelectorChrome.NodeId + "/button");
        Click("treeview/row0");

        Assert.Equal(task.Id, selector.Selected!.Id);
        Assert.Empty(runner.Runs);
        Click(TaskSelectorChrome.NodeId + "/run");
        var run = Assert.Single(runner.Runs);
        try
        {
            Assert.True(run.IsRunning);
            Click(TaskSelectorChrome.NodeId + "/run");
            await TaskTestProcesses.Finished(run);
            Assert.True(run.WasTerminated);
        }
        finally
        {
            run.Terminate();
            await TaskTestProcesses.Finished(run);
        }
    }

    /// <summary>Edit Tasks is available after the task list and only creates a native file when no source exists.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditTasksIsTheFinalActionAndPreservesExistingSources(bool malformed)
    {
        var path = Path.Combine(folder.Root, ".gaya", "tasks.json");
        if (malformed)
        {
            folder.Write(".gaya/tasks.json", "{ malformed");
        }
        await Ready();
        Click(TaskSelectorChrome.NodeId + "/button");
        var empty = Assert.IsType<LayoutNode>(Find(TaskSelectorChrome.NodeId + "/empty"));
        var edit = Assert.IsType<LayoutNode>(Find(TaskSelectorChrome.NodeId + "/edit"));
        Assert.True(edit.Rect.Y > empty.Rect.Y);
        Assert.Equal(malformed, File.Exists(path));
        if (malformed)
        {
            Assert.NotNull(Find(TaskSelectorChrome.NodeId + "/problem0"));
        }
        Click(TaskSelectorChrome.NodeId + "/edit");

        Assert.True(File.Exists(path));
        Assert.Equal(malformed ? "{ malformed" : WorkspaceTaskFile.Template, File.ReadAllText(path));
        _ = opener.Received(1).OpenAsync(path, 0, 0, Arg.Any<CancellationToken>());
        Assert.Empty(runner.Runs);
    }
}
