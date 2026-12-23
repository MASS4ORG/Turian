namespace Gaya.Tests;

/// <summary>Exercises explorer interactions through the workbench's offscreen GUI frames.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceExplorerPanelTests
{
    /// <summary>Header controls select a view and refresh its cached roots.</summary>
    [Fact]
    public async Task HeaderSelectsAndRefreshesViews()
    {
        var first = new View("first");
        var second = new View("second");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [first, second], NullLogger.Instance);
        using var frame = CreateFrame(model, null);
        frame.Draw();
        Assert.Single(first.Reads, static parent => parent is null);

        Click(frame, WorkspaceExplorerPanel.PanelId + "/view/second");
        Assert.Same(second, model.SelectedView);
        Assert.Single(second.Reads, static parent => parent is null);

        Click(frame, WorkspaceExplorerPanel.PanelId + "/refresh");
        Assert.Equal(2, second.Reads.Count(static parent => parent is null));
        Assert.Same(second, model.SelectedView);
    }

    /// <summary>Only expanded folders request their children, and changing views resets expansion.</summary>
    [Fact]
    public async Task ExpandingFoldersLoadsChildrenAndViewSwitchResetsExpansion()
    {
        var first = new View("first");
        var second = new View("second");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [first, second], NullLogger.Instance);
        using var frame = CreateFrame(model, null);
        frame.Draw();
        Assert.Equal(new string?[] { null, "root" }, first.Reads);
        Assert.Null(Find(frame, "treeview/row2"));

        Click(frame, "treeview/row1/expander");
        frame.Draw();
        Assert.Equal(new string?[] { null, "root", "folder" }, first.Reads);
        Assert.NotNull(Find(frame, "treeview/row2"));

        Click(frame, WorkspaceExplorerPanel.PanelId + "/view/second");
        Click(frame, WorkspaceExplorerPanel.PanelId + "/view/first");
        frame.Draw();
        Assert.Null(Find(frame, "treeview/row2"));
        Assert.Equal(1, first.Reads.Count(static id => id == "folder"));
    }

    /// <summary>Only a double click opens a file, and pending opens cannot be duplicated.</summary>
    [Fact]
    public async Task FileOpenWaitsForPendingOperation()
    {
        var view = new View("files");
        var opener = Substitute.For<ISourceOpener>();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => pending.Task);
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [view], NullLogger.Instance);
        using var frame = CreateFrame(model, opener);
        frame.Draw();
        Click(frame, "treeview/row1/expander");
        frame.Draw();

        ClickRow(frame, 2);
        _ = opener.DidNotReceive().OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        ClickRow(frame, 2);
        _ = opener.Received(1).OpenAsync("source.txt", 0, 0, Arg.Any<CancellationToken>());
        ClickRow(frame, 2);
        ClickRow(frame, 2);
        _ = opener.Received(1).OpenAsync("source.txt", 0, 0, Arg.Any<CancellationToken>());
        pending.SetResult(true);
        frame.Draw();
        frame.Gui.Time.Update(1);
        ClickRow(frame, 2);
        ClickRow(frame, 2);
        _ = opener.Received(2).OpenAsync("source.txt", 0, 0, Arg.Any<CancellationToken>());
    }

    /// <summary>Unsuccessful and faulted opens are completed and the next activation can retry.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOpenCanBeRetried(bool throws)
    {
        var view = new View("files");
        var opener = Substitute.For<ISourceOpener>();
        var attempts = 0;
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++attempts == 1
                ? throws ? Task.FromException<bool>(new IOException("Open failed")) : Task.FromResult(false)
                : Task.FromResult(true));
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [view], NullLogger.Instance);
        using var frame = CreateFrame(model, opener);
        frame.Draw();
        Click(frame, "treeview/row1/expander");
        frame.Draw();
        ClickRow(frame, 2);
        ClickRow(frame, 2);
        frame.Draw();
        Assert.Equal(1, attempts);
        frame.Gui.Time.Update(1);
        ClickRow(frame, 2);
        ClickRow(frame, 2);
        frame.Draw();
        Assert.Equal(2, attempts);
    }

    /// <summary>The menu of a row opens a terminal in the folder, or in the one a file is in.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TheMenuOpensATerminalInTheFolder(int row)
    {
        var folder = Directory.CreateTempSubdirectory("gaya-explorer-");
        try
        {
            var file = Path.Combine(folder.FullName, "source.txt");
            await File.WriteAllTextAsync(file, "", TestContext.Current.CancellationToken);
            var terminals = Substitute.For<ITerminals>();
            await using var model = new WorkspaceExplorerModel(new WorkspaceContext(),
                [new View("files", folder.FullName, file)], NullLogger.Instance);
            using var frame = CreateFrame(model, null, terminals);
            frame.Draw();
            Click(frame, "treeview/row1/expander");
            frame.Draw();

            ClickRow(frame, row, GMouseButton.Right);
            frame.Draw();
            Click(frame, $"/menubar/{WorkspaceExplorerPanel.PanelId}/menu/v0/i0");

            terminals.Received(1).Open(null, null, folder.FullName);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    static WorkbenchFrame CreateFrame(WorkspaceExplorerModel model, ISourceOpener? opener,
        ITerminals? terminals = null)
    {
        var frame = new WorkbenchFrame();
        var panel = new WorkspaceExplorerPanel(model, opener, NullLogger.Instance, terminals: terminals);
        frame.Panels.Register(new PanelDescriptor(WorkspaceExplorerPanel.PanelId, "Files", PanelPlacement.Center,
            _ => panel));
        frame.Input.IsMouseButtonUp(Arg.Any<GMouseButton>()).Returns(true);
        return frame;
    }

    static LayoutNode? Find(WorkbenchFrame frame, string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    static void ClickRow(WorkbenchFrame frame, int row, GMouseButton button = GMouseButton.Left)
    {
        var rect = Find(frame, $"treeview/row{row}")!.Rect;
        ClickAt(frame, new Vector2(rect.X + rect.W - 20, rect.Center.Y), button);
    }

    static void Click(WorkbenchFrame frame, string id) => ClickAt(frame, Find(frame, id)!.Rect.Center);

    static void ClickAt(WorkbenchFrame frame, Vector2 position, GMouseButton button = GMouseButton.Left)
    {
        frame.Input.MousePosition.Returns(position);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(button).Returns(true);
        frame.Input.IsMouseButtonDown(button).Returns(true);
        frame.Input.IsMouseButtonUp(button).Returns(false);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(button).Returns(false);
        frame.Input.IsMouseButtonDown(button).Returns(false);
        frame.Input.IsMouseButtonUp(button).Returns(true);
        frame.Draw();
    }

    sealed class View(string id, string folder = "folder", string file = "source.txt") : IWorkspaceTreeProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public List<string?> Reads { get; } = [];
        public bool IsAvailable(WorkspaceTreeContext context) => true;

        public Task<IReadOnlyList<WorkspaceTreeNode>> GetChildrenAsync(WorkspaceTreeContext context,
            WorkspaceTreeNode? parent, CancellationToken cancellation)
        {
            Reads.Add(parent?.Id);
            IReadOnlyList<WorkspaceTreeNode> nodes = parent?.Id switch
            {
                null => [new("root", "Root", true)],
                "root" => [new(folder, "Folder", true)],
                { } parentId when parentId == folder => [new("file", "File", false, file)],
                _ => []
            };
            return Task.FromResult(nodes);
        }
    }
}
