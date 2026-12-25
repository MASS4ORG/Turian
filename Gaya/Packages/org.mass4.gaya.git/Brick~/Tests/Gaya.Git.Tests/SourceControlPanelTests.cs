namespace Gaya.Git.Tests;

/// <summary>The Git panels and the branch selector draw each phase of the model and run what is clicked in them.</summary>
[Collection(SerialTests.Name)]
public sealed class SourceControlPanelTests : IDisposable
{
    const string Panel = SourceControlPanel.PanelId;
    const string Selector = GitBranchChrome.NodeId;

    readonly GitTestRepository repo = new();
    readonly WorkspaceContext workspace = new();
    readonly WorkbenchFrame frame = new();
    readonly GitModel model;
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly IDiffOpener diffs = Substitute.For<IDiffOpener>();
    readonly IWorkspaceOpener workspaces = Substitute.For<IWorkspaceOpener>();
    readonly INotifications notifications = Substitute.For<INotifications>();
    readonly SourceControlSettings settings = new();
    readonly List<(string Title, bool Keep)> opened = [];

    /// <summary>Shows the panels and the selector over a model of its own.</summary>
    public SourceControlPanelTests()
    {
        model = new GitModel(workspace, NullLogger.Instance, GitTestRepository.Runner, watch: false,
            notifications: notifications);
        var shell = Substitute.For<IShellHost>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        diffs.OpenDiff(Arg.Any<IFileComparison>(), Arg.Any<bool>()).Returns(call =>
        {
            opened.Add((call.Arg<IFileComparison>().Title, call.Arg<bool>()));
            return true;
        });
        frame.Settings.Register(settings);
        frame.Input.IsMouseButtonUp(Arg.Any<GMouseButton>()).Returns(true);
        frame.Panels.Register(new PanelDescriptor(Panel, "Source Control", PanelPlacement.Center,
            _ => new SourceControlPanel(model, opener, shell, NullLogger.Instance, null, diffs, frame.Settings)));
        frame.Chrome.Register(new ChromeDescriptor(GitBranchChrome.ChromeId, ChromeSlot.MenuBarStart,
            _ => new GitBranchChrome(model, workspace, workspaces)));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        model.Dispose();
        frame.Dispose();
        repo.Dispose();
    }

    LayoutNode? Find(string id) => WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    void Click(string id, GMouseButton button = GMouseButton.Left)
    {
        frame.Draw();
        frame.Draw();
        var ids = WorkbenchFrame.Descendants(frame.Gui.RootNode!).Select(static node => node.Id).ToList();
        Assert.True(ids.Count(found => found == id) == 1, $"{id} is not in: {string.Join('\n', ids)}");
        Click(Find(id)!, button);
    }

    void Click(LayoutNode node, GMouseButton button = GMouseButton.Left)
    {
        frame.Input.MousePosition.Returns(node.Rect.Center);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(button).Returns(true);
        frame.Input.IsMouseButtonDown(button).Returns(true);
        frame.Input.IsMouseButtonUp(button).Returns(false);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(button).Returns(false);
        frame.Input.IsMouseButtonDown(button).Returns(false);
        frame.Input.IsMouseButtonUp(button).Returns(true);
        frame.Draw();
        frame.Draw();
    }

    // Closes an open popup with a click outside it.
    void Dismiss()
    {
        frame.Input.MousePosition.Returns(new Vector2(1, 1));
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        frame.Draw();
        frame.Draw();
    }

    // Opens the context menu of a row and picks the entry at a position, separators counted.
    void Pick(string row, int entry)
    {
        Click(row, GMouseButton.Right);
        Click($"/menubar/{Panel}/menu/v0/i{entry}");
    }

    async Task OpenRepository()
    {
        workspace.Set(repo.Root, new Dictionary<string, string>());
        await Eventually.Until(() => model.State.Status is not null);
        frame.Draw();
        frame.Workbench.ShowPanel(Panel);
        frame.Draw();
        frame.Draw();
    }

    Task Idle(Func<GitStatus, bool>? reached = null) => Eventually.Until(() => model.Activity is null
        && (reached is null || reached(model.State.Status!)));

    /// <summary>Without a repository there are no Git controls and no selector.</summary>
    [Fact]
    public void WithoutARepositoryThereAreNoControls()
    {
        frame.Draw();
        frame.Draw();

        Assert.Null(Find($"{Panel}/commitRow"));
        Assert.Null(Find($"{Panel}/branch"));
        Assert.Null(Find(Selector));
    }

    /// <summary>The commit box is below the list, and the branch, sync and staging controls are there.</summary>
    [Fact]
    public async Task ARepositoryShowsTheListAboveTheCommitBox()
    {
        repo.Write("a.txt", "a\n");
        await OpenRepository();

        Assert.NotNull(Find($"{Panel}/stageAll"));
        Assert.NotNull(Find($"{Panel}/sync"));
        Assert.NotNull(Find(Selector));
        Assert.True(Find($"{Panel}/list")!.Rect.Y < Find($"{Panel}/branch")!.Rect.Y);
        Assert.True(Find($"{Panel}/branch")!.Rect.Y < Find($"{Panel}/commitRow")!.Rect.Y);
    }

    /// <summary>A workspace result arriving between GUI passes takes effect on the next complete frame.</summary>
    [Fact]
    public async Task WorkspaceChangesKeepTheCurrentFrameConsistent()
    {
        await OpenRepository();
        var branch = Find($"{Panel}/branch")!.Rect;
        var path = repo.PathOf(".git/frame.png");
        SKColor[] ReadBranch()
        {
            frame.Capture(path);
            using var bitmap = SKBitmap.Decode(path);
            List<SKColor> pixels = [];
            for (var y = Math.Max(0, (int)branch.Y); y < Math.Min(bitmap.Height, (int)(branch.Y + branch.H)); y++)
            {
                for (var x = Math.Max(0, (int)branch.X); x < Math.Min(bitmap.Width, (int)(branch.X + branch.W)); x++)
                {
                    pixels.Add(bitmap.GetPixel(x, y));
                }
            }
            return [.. pixels];
        }
        var before = ReadBranch();

        frame.Draw(() => workspace.Set(null, new Dictionary<string, string>()));

        Assert.NotEmpty(before);
        Assert.Equal(before, ReadBranch());
        frame.Draw();
        Assert.Null(Find($"{Panel}/branch"));
    }

    /// <summary>A click shows a diff in passing, the check box stages, and the menu opens, discards and ignores files.</summary>
    [Fact]
    public async Task ChangesAreReviewedStagedAndDiscarded()
    {
        repo.Write("tracked.txt", "old\n");
        await repo.Commit();
        repo.Write("tracked.txt", "new\n");
        repo.Write("untracked.txt", "remove me\n");
        repo.Write("zz.log", "ignore me\n");
        await OpenRepository();

        Click("treeview/row0");
        Assert.Equal([("tracked.txt", false)], opened);
        Pick("treeview/row0", 3);
        Assert.Equal(("tracked.txt (unstaged)", true), opened[^1]);
        Pick("treeview/row0", 13);
        _ = opener.Received().OpenAsync(repo.PathOf("tracked.txt"), 0, 0, Arg.Any<CancellationToken>());

        Click($"{Panel}/check/changes/tracked.txt");
        await Idle(static status => status.In(GitArea.Staged).Count == 1);
        Click($"{Panel}/check/changes/tracked.txt");
        await Idle(static status => status.In(GitArea.Staged).Count == 0);

        Pick("treeview/row1", 1);
        Click($"{Panel}/discardCancel");
        Assert.True(File.Exists(repo.PathOf("untracked.txt")));
        Pick("treeview/row1", 1);
        Click($"{Panel}/discardConfirm");
        await Idle(static status => status.Changes.Count == 2);
        Assert.False(File.Exists(repo.PathOf("untracked.txt")));
        Pick("treeview/row1", 10);
        await Idle(static status => status.Changes.Count == 1);
        Assert.False(File.Exists(repo.PathOf(".gitignore")));
    }

    /// <summary>The panel commits what is staged, and its menu turns the next commit into an amendment.</summary>
    [Fact]
    public async Task CommitsAndAmendsThroughThePanel()
    {
        repo.Write("a.txt", "a\n");
        await repo.Commit("first");
        repo.Write("a.txt", "b\n");
        await OpenRepository();

        Click($"{Panel}/stageAll");
        await Idle(static status => status.In(GitArea.Staged).Count == 1);
        frame.Draw();
        frame.Draw();
        Assert.NotNull(Find($"{Panel}/unstageAll"));
        model.CommitMessage = "commit from panel";
        Click($"{Panel}/commit/run");
        await Idle(static status => status.Changes.Count == 0);
        Assert.Equal("commit from panel", (await repo.Git("log", "-1", "--format=%s")).Trim());
        notifications.Received(1).Show("Committed: commit from panel", StatusKind.Success);

        Click($"{Panel}/commit/more");
        Click($"/menubar/{Panel}/commit/menu/v0/i1");
        await Eventually.Until(() => model.CommitMessage == "commit from panel");
        model.CommitMessage = "amended";
        Click($"{Panel}/commit/run");
        await Idle();
        notifications.Received(1).Show("Amended: amended", StatusKind.Success);
        Assert.Equal(["amended", "first"], (await repo.Git("log", "--format=%s")).Trim().Split('\n'));
    }

    /// <summary>
    /// The panel's settings menu switches the tree view on, where a folder's check box stages what is below it.
    /// </summary>
    [Fact]
    public async Task FoldersAreShownAndStagedTogether()
    {
        repo.Write("dir/one.txt", "1\n");
        repo.Write("dir/two.txt", "2\n");
        repo.Write("top.txt", "t\n");
        await OpenRepository();
        Assert.NotNull(Find($"{Panel}/check/changes/dir/"));

        Click($"{Panel}/options");
        Click($"{Panel}/options/tree");
        Assert.False(settings.TreeView);
        Dismiss();
        Assert.Null(Find($"{Panel}/check/changes/dir/"));

        settings.TreeView = true;
        frame.Draw();
        frame.Draw();
        Click($"{Panel}/check/changes/dir/");
        await Idle(static status => status.In(GitArea.Staged).Count == 2);

        settings.GroupBy = GitGrouping.Staging;
        frame.Draw();
        frame.Draw();
        Assert.NotNull(Find($"{Panel}/check/staged/dir/"));
        Assert.NotNull(Find($"{Panel}/check/unstaged/top.txt"));
    }

    /// <summary>In a narrow dock every action stays inside the panel instead of being cut off at its edge.</summary>
    [Fact]
    public async Task ActionsFitANarrowPanel()
    {
        repo.Write("a.txt", "a\n");
        await repo.Commit();
        repo.Write("a.txt", "b\n");
        await OpenRepository();
        var panel = new SourceControlPanel(model, opener, null, NullLogger.Instance);
        const float width = 260f;
        void Narrow(Gui gui)
        {
            using (gui.Node(width, 600f, "narrow").Enter())
            {
                panel.Render(gui);
            }
        }

        var gui = new Gui { Input = frame.Input };
        using var surface = SKSurface.Create(new SKImageInfo(800, 700));
        var font = Font.FromFamilyName("sans-serif", 14);
        WorkbenchFrame.Render(gui, surface, font, Narrow);
        WorkbenchFrame.Render(gui, surface, font, Narrow);

        var nodes = WorkbenchFrame.Descendants(gui.RootNode!).ToList();
        var right = nodes.Find(static node => node.Id == "narrow")!.Rect.X + width;
        string[] actions = ["/branches", "/commit/run", "/commit/more", "/sync/run", "/sync/more", "/stageAll",
            "/check/changes/a.txt"];
        Assert.All(actions, id =>
        {
            var rect = nodes.Find(node => node.Id == Panel + id)!.Rect;
            Assert.InRange(rect.X + rect.W, 0f, right);
        });
    }

    /// <summary>A conflict is settled by taking a side after a confirmation, and the merge is then finished from the panel.</summary>
    [Fact]
    public async Task AConflictIsResolvedAndTheMergeContinuedThroughThePanel()
    {
        await MergeConflict();
        await OpenRepository();
        Pick("treeview/row0", 2);
        Assert.Contains("<<<<<<<", File.ReadAllText(repo.PathOf("c.txt")), StringComparison.Ordinal);
        Click($"{Panel}/discardConfirm");
        await Idle(static status => status.In(GitArea.Conflict).Count == 0);
        Assert.Equal("theirs\n", File.ReadAllText(repo.PathOf("c.txt")));

        Click($"{Panel}/continue");
        await Idle(static status => status.Operation == GitOperation.None);

        Assert.Equal(3, (await repo.Git("rev-list", "--parents", "-n", "1", "HEAD")).Trim().Split(' ').Length);
    }

    /// <summary>Aborting asks first and then restores the state before the merge.</summary>
    [Fact]
    public async Task AMergeIsAbortedThroughThePanel()
    {
        await MergeConflict();
        await OpenRepository();
        Click($"{Panel}/abort");
        Assert.Equal(GitOperation.Merge, model.State.Status!.Operation);
        Click($"{Panel}/abortConfirm");
        await Idle(static status => status.Operation == GitOperation.None);

        Assert.Equal("ours\n", File.ReadAllText(repo.PathOf("c.txt")));
    }

    async Task MergeConflict()
    {
        repo.Write("c.txt", "base\n");
        await repo.Commit("base");
        await repo.Git("checkout", "--quiet", "-b", "other");
        repo.Write("c.txt", "theirs\n");
        await repo.Commit("theirs");
        await repo.Git("checkout", "--quiet", "main");
        repo.Write("c.txt", "ours\n");
        await repo.Commit("ours");
        _ = await GitTestRepository.Runner.RunAsync(repo.Root, ["merge", "other"], TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A double click keeps the diff, or opens the file when the setting says so; a deleted file has only its diff.
    /// </summary>
    [Fact]
    public async Task ADoubleClickOpensWhatTheSettingSays()
    {
        repo.Write("a.txt", "a\n");
        repo.Write("gone.txt", "g\n");
        await repo.Commit();
        repo.Write("a.txt", "b\n");
        File.Delete(repo.PathOf("gone.txt"));
        await OpenRepository();

        DoubleClick("treeview/row0");
        Assert.Equal(("a.txt", true), opened[^1]);
        _ = opener.DidNotReceiveWithAnyArgs()
            .OpenAsync(default!, default, default, TestContext.Current.CancellationToken);

        settings.DoubleClick = GitDoubleClick.File;
        DoubleClick("treeview/row0");
        _ = opener.Received().OpenAsync(repo.PathOf("a.txt"), 0, 0, Arg.Any<CancellationToken>());
        DoubleClick("treeview/row1");
        Assert.Equal(("gone.txt", true), opened[^1]);
        _ = opener.DidNotReceive().OpenAsync(repo.PathOf("gone.txt"), 0, 0, Arg.Any<CancellationToken>());
    }

    void DoubleClick(string id)
    {
        Click(id);
        Click(id);
    }

    /// <summary>A commit unfolds into its files, and a file opens the diff that commit made.</summary>
    [Fact]
    public async Task CommitsUnfoldIntoFiles()
    {
        repo.Write("a.txt", "a\n");
        await repo.Commit("first");
        await OpenRepository();
        model.RequestTab(GitTab.History);
        frame.Draw();
        frame.Draw();
        Assert.Null(Find($"{Panel}/commitRow"));
        await Eventually.Until(() => model.History is { Commits.Count: 1, IsLoading: false });
        var hash = model.History.Commits[0].Hash;

        Click("treeview/row0");
        Assert.Empty(opened);
        var arrow = WorkbenchFrame.Descendants(frame.Gui.RootNode!).First(static node => node.Id == "treeview/row0").Rect;
        frame.Input.MousePosition.Returns(new Vector2(arrow.X + 8, arrow.Center.Y));
        frame.Input.IsKeyPressed(KeyboardKey.Right).Returns(true);
        frame.Draw();
        frame.Input.IsKeyPressed(KeyboardKey.Right).Returns(false);
        frame.Draw();
        await Eventually.Until(() => model.History.Files.ContainsKey(hash));
        Click("treeview/row1");

        Assert.Equal([($"a.txt ({hash[..8]})", false)], opened);
    }

    /// <summary>The selector lists branches newest first and switches, creates and stashes from its popup.</summary>
    [Fact]
    public async Task TheSelectorSwitchesBranchesAndStashes()
    {
        repo.Write("tracked.txt", "content\n");
        await repo.Commit();
        await repo.Git("branch", "other");
        await OpenRepository();

        Click($"{Selector}/branch");
        await Eventually.Until(() => model.Branches is { Branches.Count: 2, IsLoading: false });
        Click($"{Selector}/branch/other/switch");
        await Idle(static status => status.Branch == "other");
        await Eventually.Until(() =>
        {
            frame.Draw();
            return Find($"{Selector}/menu") is null;
        });

        repo.Write("tracked.txt", "changed\n");
        await model.RefreshAsync();
        model.RequestBranchPicker();
        frame.Draw();
        await Eventually.Until(() => !model.Branches.IsLoading);
        frame.Draw();
        frame.Draw();
        Click(WorkbenchFrame.Descendants(Find($"{Selector}/tabs")!).First(static node => node.Children.Count == 2).Children[1]);
        Click($"{Selector}/stash");
        await Idle(static status => status.Changes.Count == 0);
        await model.LoadBranchesAsync();
        Assert.Single(model.Branches.Stashes);
    }

    /// <summary>Another worktree opens here at the same subfolder, or in a new window.</summary>
    [Fact]
    public async Task TheSelectorOpensWorktrees()
    {
        repo.Write("app/a.txt", "a\n");
        await repo.Commit();
        using var other = new GitTestRepository(initialize: false);
        var linked = Path.GetFullPath(other.PathOf("linked"));
        await repo.Git("worktree", "add", "--quiet", "-b", "topic", linked);
        workspace.Set(repo.PathOf("app"), new Dictionary<string, string>());
        await Eventually.Until(() => model.State.Status is not null);
        frame.Draw();
        await Eventually.Until(() => model.Branches is { Worktrees.Count: 2, IsLoading: false });
        var path = model.Branches.Worktrees[1].Path;

        Click($"{Selector}/worktree");
        Click($"{Selector}/worktree/{path}/open");
        workspaces.Received(1).Open(Path.Combine(path, "app"));
        await Eventually.Until(() => !model.Branches.IsLoading);
        Click($"{Selector}/worktree");
        await Eventually.Until(() => !model.Branches.IsLoading);
        Click($"{Selector}/worktree/{path}/window");
        workspaces.Received(1).OpenInNewWindow(Path.Combine(path, "app"));
    }

    /// <summary>Ages are told in the largest unit that fits.</summary>
    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(1, "1 minute ago")]
    [InlineData(59, "59 minutes ago")]
    [InlineData(180, "3 hours ago")]
    [InlineData(1440, "1 day ago")]
    [InlineData(1440 * 65, "2 months ago")]
    [InlineData(1440 * 800, "2 years ago")]
    public void AgesUseTheLargestUnit(double minutes, string expected)
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(expected, GitBranchChrome.Ago(now.AddMinutes(-minutes), now, static text => text));
    }
}
