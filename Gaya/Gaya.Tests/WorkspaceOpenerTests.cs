namespace Gaya.Tests;

/// <summary>The opener turns a path into a workspace, a document or a new window, and picks the best kind for a folder.</summary>
public sealed class WorkspaceOpenerTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-opener-{Guid.NewGuid():N}");
    readonly WorkspaceContext context = new();
    readonly List<string> launched = [];
    readonly ISourceOpener sources = Substitute.For<ISourceOpener>();

    /// <inheritdoc/>
    public WorkspaceOpenerTests() => Directory.CreateDirectory(root);

    /// <inheritdoc/>
    public void Dispose() => TestFiles.Delete(root);

    WorkspaceOpener Create(params IWorkspaceKind[] kinds) =>
        new(kinds, context, NullLogger.Instance, sources, launched.Add);

    static IWorkspaceKind Kind(string id, Func<string, int> detect, bool canHandOver = true)
    {
        var kind = Substitute.For<IWorkspaceKind>();
        kind.Id.Returns(id);
        kind.Detect(Arg.Any<string>()).Returns(call => detect(call.Arg<string>()));
        kind.CanHandOver(Arg.Any<IWorkspaceKind>()).Returns(canHandOver);
        return kind;
    }

    string Touch(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>A folder opens with the kind that recognizes it, which receives the folder and no file.</summary>
    [Fact]
    public void FolderOpensWithTheBestKind()
    {
        var folder = Kind("folder", static _ => 1);
        var other = Kind("other", static _ => 0);

        Create(folder, other).Open(root);

        folder.Received(1).Open(Arg.Is<WorkspaceOpenRequest>(request => request.Folder == root && request.File == null));
        other.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
    }

    /// <summary>A trailing separator and a relative path resolve to the same absolute folder.</summary>
    [Fact]
    public void PathIsMadeAbsoluteWithoutTrailingSeparator()
    {
        var kind = Kind("folder", static _ => 1);
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), root) + Path.DirectorySeparatorChar;

        Create(kind).Open(relative);

        kind.Received(1).Open(Arg.Is<WorkspaceOpenRequest>(request => request.Folder == root));
    }

    /// <summary>The highest score wins, and the kind registered first wins a tie.</summary>
    [Fact]
    public void HighestScoreWinsAndTiesGoToTheFirstKind()
    {
        var low = Kind("low", static _ => 1);
        var first = Kind("first", static _ => 50);
        var second = Kind("second", static _ => 50);
        var high = Kind("high", static _ => 100);

        Create(low, first, second).Open(root);
        first.Received(1).Open(Arg.Any<WorkspaceOpenRequest>());
        second.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());

        Create(low, first, high, second).Open(root);
        high.Received(1).Open(Arg.Any<WorkspaceOpenRequest>());
    }

    /// <summary>A solution or project file opens its folder and hands the file to the kind.</summary>
    [Theory]
    [InlineData("app/App.sln")]
    [InlineData("app/App.slnx")]
    [InlineData("app/App.csproj")]
    [InlineData("app/APP.CSPROJ")]
    public void WorkspaceFileOpensItsFolderWithTheFile(string relative)
    {
        var file = Touch(relative);
        var kind = Kind("folder", static _ => 1);

        Create(kind).Open(file);

        kind.Received(1).Open(Arg.Is<WorkspaceOpenRequest>(request =>
            request.Folder == Path.GetDirectoryName(file) && request.File == file));
        sources.DidNotReceiveWithAnyArgs().OpenAsync(default!, default, default, TestContext.Current.CancellationToken);
    }

    /// <summary>Any other file opens as a document through the source opener and leaves the workspace alone.</summary>
    [Fact]
    public void PlainFileOpensAsDocument()
    {
        var file = Touch("notes.txt");
        var kind = Kind("folder", static _ => 1);

        Create(kind).Open(file);

        sources.Received(1).OpenAsync(file, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        kind.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
        Assert.Empty(launched);
    }

    /// <summary>A file with nothing to show it is reported and nothing opens.</summary>
    [Fact]
    public void PlainFileWithoutAnEditorOpensNothing()
    {
        var file = Touch("notes.txt");
        var kind = Kind("folder", static _ => 1);

        new WorkspaceOpener([kind], context, NullLogger.Instance, null, launched.Add).Open(file);

        kind.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
    }

    /// <summary>A failing editor is logged, not thrown at the caller.</summary>
    [Fact]
    public void FailingEditorDoesNotThrow()
    {
        var file = Touch("notes.txt");
        sources.OpenAsync(file, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new IOException("busy")));

        Create().Open(file);

        sources.Received(1).OpenAsync(file, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A path that does not exist opens nothing.</summary>
    [Fact]
    public void MissingPathOpensNothing()
    {
        var kind = Kind("folder", static _ => 1);

        Create(kind).Open(Path.Combine(root, "missing"));

        kind.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
        sources.DidNotReceiveWithAnyArgs().OpenAsync(default!, default, default, TestContext.Current.CancellationToken);
        Assert.Empty(launched);
    }

    /// <summary>A folder no kind recognizes opens nothing.</summary>
    [Fact]
    public void UnrecognizedFolderOpensNothing()
    {
        var kind = Kind("none", static _ => 0);

        Create(kind).Open(root);

        kind.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
    }

    /// <summary>A blank path is refused.</summary>
    [Fact]
    public void BlankPathIsRefused()
    {
        var opener = Create();

        Assert.Throws<ArgumentException>(() => opener.Open(" "));
        Assert.Throws<ArgumentException>(() => opener.OpenInNewWindow(""));
    }

    /// <summary>When the kind that is open refuses to hand over, a new window opens the path and this one stays.</summary>
    [Fact]
    public void RefusedHandOverLaunchesANewWindow()
    {
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var current = Kind("current", folder => folder == root ? 100 : 0, canHandOver: false);
        var next = Kind("next", folder => folder == other ? 10 : 0);
        context.Set(root, new Dictionary<string, string>());

        Create(current, next).Open(other);

        Assert.Equal([other], launched);
        next.DidNotReceive().Open(Arg.Any<WorkspaceOpenRequest>());
    }

    /// <summary>A solution file launches its own path, so the new window opens the same solution.</summary>
    [Fact]
    public void RefusedHandOverLaunchesTheNamedFile()
    {
        var file = Touch("app/App.slnx");
        var current = Kind("current", folder => folder == root ? 100 : 0, canHandOver: false);
        var next = Kind("next", static _ => 10);
        context.Set(root, new Dictionary<string, string>());

        Create(current, next).Open(file);

        Assert.Equal([file], launched);
    }

    /// <summary>When the kind that is open accepts the hand over, the next kind opens in this window.</summary>
    [Fact]
    public void AcceptedHandOverOpensInThisWindow()
    {
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var current = Kind("current", folder => folder == root ? 100 : 0);
        var next = Kind("next", folder => folder == other ? 10 : 0);
        context.Set(root, new Dictionary<string, string>());

        Create(current, next).Open(other);

        next.Received(1).Open(Arg.Is<WorkspaceOpenRequest>(request => request.Folder == other));
        current.Received().CanHandOver(next);
        Assert.Empty(launched);
    }

    /// <summary>With nothing open there is no kind to ask, so the first open never launches a window.</summary>
    [Fact]
    public void NothingOpenNeverLaunches()
    {
        var kind = Kind("only", static _ => 5, canHandOver: false);

        Create(kind).Open(root);

        kind.Received(1).Open(Arg.Any<WorkspaceOpenRequest>());
        Assert.Empty(launched);
    }

    /// <summary>Opening in a new window launches the absolute path whatever is open here.</summary>
    [Fact]
    public void OpenInNewWindowLaunchesTheAbsolutePath()
    {
        Create().OpenInNewWindow(root + Path.DirectorySeparatorChar);

        Assert.Equal([root], launched);
    }

    /// <summary>The host's own kind publishes any existing folder with no properties and hands over to anything.</summary>
    [Fact]
    public void FolderKindPublishesTheFolder()
    {
        var kind = new FolderWorkspaceKind(context);
        context.Set(root, new Dictionary<string, string> { ["k"] = "v" });

        Assert.Equal("gaya.folder", kind.Id);
        Assert.Equal(1, kind.Detect(root));
        Assert.Equal(0, kind.Detect(Path.Combine(root, "missing")));
        Assert.True(kind.CanHandOver(Kind("any", static _ => 1, canHandOver: false)));

        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        kind.Open(new WorkspaceOpenRequest(other));

        Assert.Equal(other, context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>A context that cannot be written is left alone.</summary>
    [Fact]
    public void FolderKindIgnoresAReadOnlyContext()
    {
        var kind = new FolderWorkspaceKind(Substitute.For<IWorkspaceContext>());

        kind.Open(new WorkspaceOpenRequest(root));
    }

    /// <summary>The host registers the folder kind and the opener, and opens its launch target once the plugins started.</summary>
    [Fact]
    public void LoadOpensTheLaunchTargetWithTheFolderKind()
    {
        using var app = PluginHost.Load([], NullLogger.Instance, null, [root]);

        Assert.Equal(root, app.Services.GetRequiredService<IWorkspaceContext>().RootPath);
        Assert.IsType<WorkspaceOpener>(app.Services.GetRequiredService<IWorkspaceOpener>());
        Assert.Contains(app.Services.GetServices<IWorkspaceKind>(), static kind => kind.Id == FolderWorkspaceKind.KindId);
    }

    /// <summary>The <c>--project</c> alias opens the same target as a leading path.</summary>
    [Fact]
    public void LoadOpensTheProjectAliasLikeAPositionalTarget()
    {
        using var app = PluginHost.Load([], NullLogger.Instance, null, ["--log-level", "Debug", "--project", root]);

        Assert.Equal(root, app.Services.GetRequiredService<IWorkspaceContext>().RootPath);
    }

    /// <summary>Without a target nothing opens, and a target that is missing is reported without failing the load.</summary>
    [Fact]
    public void LoadWithoutAUsableTargetOpensNothing()
    {
        using (var app = PluginHost.Load([], NullLogger.Instance, null, ["--dump", "out.png"]))
        {
            Assert.Null(app.Services.GetRequiredService<IWorkspaceContext>().RootPath);
        }

        using var missing = PluginHost.Load([], NullLogger.Instance, null, [Path.Combine(root, "missing")]);
        Assert.Null(missing.Services.GetRequiredService<IWorkspaceContext>().RootPath);
    }

    /// <summary>The File menu offers Open Folder and Open File, and Open File has Ctrl+O.</summary>
    [Fact]
    public void LoadRegistersTheOpenCommands()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);

        Assert.Contains(app.Commands.All, static command => command.Id == ShellCommands.OpenFolder);
        Assert.Contains(app.Commands.All, static command => command.Id == ShellCommands.OpenFile);
        Assert.Contains(app.Shortcuts.Entries, static entry => entry.CommandId == ShellCommands.OpenFile
            && entry.Default.Stroke == new KeyStroke(KeyboardKey.O, KeyModifiers.Ctrl));
    }

    /// <summary>The dialog commands ask for a folder or a file, accept any existing path and open the answer.</summary>
    [Fact]
    public void OpenCommandsShowTheDialogAndOpenTheAnswer()
    {
        var dialog = Substitute.For<IFileDialogService>();
        var opener = Substitute.For<IWorkspaceOpener>();
        using var app = PluginHost.Load([], NullLogger.Instance, services =>
        {
            services.AddSingleton(dialog);
            services.AddSingleton(opener);
        });
        var requests = new List<FileDialogRequest>();
        dialog.When(static d => d.Show(Arg.Any<FileDialogRequest>())).Do(call => requests.Add(call.Arg<FileDialogRequest>()));

        app.Commands.Find(ShellCommands.OpenFolder)!.Execute(app.Services);
        app.Commands.Find(ShellCommands.OpenFile)!.Execute(app.Services);

        Assert.Equal([FileDialogMode.SelectFolder, FileDialogMode.OpenFile], requests.Select(static r => r.Mode));
        var folderRequest = requests[0];
        Assert.Null(folderRequest.Validate!(root));
        Assert.Contains("missing", folderRequest.Validate!(Path.Combine(root, "missing")));
        folderRequest.OnComplete!(root);
        folderRequest.OnComplete!(null);
        opener.Received(1).Open(root);
        opener.ReceivedWithAnyArgs(1).Open(default!);
    }
}
