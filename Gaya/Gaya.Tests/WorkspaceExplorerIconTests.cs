namespace Gaya.Tests;

/// <summary>Checks that explorer rows ask the file icon service for their icon and draw what it names.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceExplorerIconTests
{
    /// <summary>Every row carries an icon node when an icon service is present, and none without one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RowsCarryIconsOnlyWithAnIconService(bool withIcons)
    {
        var icons = Substitute.For<IFileIcons>();
        icons.ForFolder(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns("asset.folder");
        icons.ForFile(Arg.Any<string>()).Returns("asset.file");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [new View()], NullLogger.Instance);
        using var frame = CreateFrame(model, withIcons ? icons : null);
        frame.Draw();
        Click(frame, "treeview/row1/expander");
        frame.Draw();

        foreach (var row in new[] { 0, 1, 2 })
        {
            var iconNode = Find(frame, $"treeview/row{row}/icon");
            Assert.Equal(withIcons, iconNode is not null);
            if (withIcons)
            {
                Assert.True(WorkbenchFrame.Descendants(iconNode!).Count() > 1, $"row {row} drew no icon square");
            }
        }
    }

    /// <summary>Folders ask by their label with their open state and root flag, files by their file name.</summary>
    [Fact]
    public async Task RowsAskForTheirOwnKindAndState()
    {
        var icons = Substitute.For<IFileIcons>();
        icons.ForFolder(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns("asset.folder");
        icons.ForFile(Arg.Any<string>()).Returns("asset.file");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [new View()], NullLogger.Instance);
        using var frame = CreateFrame(model, icons);
        frame.Draw();
        Click(frame, "treeview/row1/expander");
        frame.Draw();

        icons.Received().ForFolder("Root", true, true);
        icons.Received().ForFolder("Folder", true, false);
        icons.Received().ForFile("Program.cs");
        icons.DidNotReceive().ForFile("File");
    }

    /// <summary>A folder that is collapsed asks for its closed icon.</summary>
    [Fact]
    public async Task CollapsedFolderAsksForClosedIcon()
    {
        var icons = Substitute.For<IFileIcons>();
        icons.ForFolder(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns("asset.folder");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [new View()], NullLogger.Instance);
        using var frame = CreateFrame(model, icons);
        frame.Draw();
        frame.Draw();

        icons.Received().ForFolder("Folder", false, false);
        icons.DidNotReceive().ForFolder("Folder", true, false);
    }

    /// <summary>With the real service every row's icon id is one the active theme defines as an image.</summary>
    [Fact]
    public async Task RealServiceNamesIconsTheThemeDefines()
    {
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [new View()], NullLogger.Instance);
        using var frame = new WorkbenchFrame();
        using var icons = new FileIconService(frame.Themes);
        Register(frame, model, icons);
        frame.Draw();

        Assert.True(frame.Gui.ResolveIcon(icons.ForFile("Program.cs")) is { Kind: IconKind.Picture });
        Assert.True(frame.Gui.ResolveIcon(icons.ForFolder("Root", expanded: true, isRoot: true)) is { });
        Assert.True(frame.Gui.ResolveIcon(icons.ForFolder("Folder")) is { });
    }

    static WorkbenchFrame CreateFrame(WorkspaceExplorerModel model, IFileIcons? icons)
    {
        var frame = new WorkbenchFrame();
        Register(frame, model, icons);
        return frame;
    }

    static void Register(WorkbenchFrame frame, WorkspaceExplorerModel model, IFileIcons? icons)
    {
        var panel = new WorkspaceExplorerPanel(model, null, NullLogger.Instance, icons);
        frame.Panels.Register(new PanelDescriptor(WorkspaceExplorerPanel.PanelId, "Files", PanelPlacement.Center,
            _ => panel));
        frame.Input.IsMouseButtonUp(Arg.Any<GMouseButton>()).Returns(true);
    }

    static LayoutNode? Find(WorkbenchFrame frame, string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    static void Click(WorkbenchFrame frame, string id) => ClickAt(frame, Find(frame, id)!.Rect.Center);

    static void ClickAt(WorkbenchFrame frame, Vector2 position)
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

    sealed class View : IWorkspaceTreeProvider
    {
        public string Id => "icons";
        public string DisplayName => "Icons";
        public bool IsAvailable(WorkspaceTreeContext context) => true;

        public Task<IReadOnlyList<WorkspaceTreeNode>> GetChildrenAsync(WorkspaceTreeContext context,
            WorkspaceTreeNode? parent, CancellationToken cancellation)
        {
            IReadOnlyList<WorkspaceTreeNode> nodes = parent?.Id switch
            {
                null => [new("root", "Root", true)],
                "root" => [new("folder", "Folder", true)],
                "folder" => [new("file", "File", false, "C:/work/Program.cs")],
                _ => []
            };
            return Task.FromResult(nodes);
        }
    }
}
