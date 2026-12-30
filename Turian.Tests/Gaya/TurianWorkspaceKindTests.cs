namespace Turian.Tests;

/// <summary>The Turian project kind claims project folders above every general kind and opens them through the session.</summary>
[Collection(SerialTests.Name)]
public sealed class TurianWorkspaceKindTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-kind-{Guid.NewGuid():N}");
    readonly ProjectChromeTests.Harness harness = new();

    /// <summary>Creates the scratch folder and the services the plugin registers.</summary>
    public TurianWorkspaceKindTests() => Directory.CreateDirectory(root);

    /// <inheritdoc />
    public void Dispose()
    {
        harness.Dispose();
        Directory.Delete(root, true);
    }

    IWorkspaceKind Kind => harness.Services.GetServices<IWorkspaceKind>().Single(static kind => kind.Id == "turian.project");

    string Project(string name)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(folder, "Assets"));
        return folder;
    }

    /// <summary>
    /// A project with a brick manifest scores 100, a bare Assets folder 60, and a Unity, plain or missing folder
    /// nothing.
    /// </summary>
    [Fact]
    public void DetectScoresProjectsOnly()
    {
        var plain = Directory.CreateDirectory(Path.Combine(root, "plain")).FullName;
        var manifested = Project("manifested");
        Directory.CreateDirectory(Path.Combine(manifested, "Bricks"));
        File.WriteAllText(Path.Combine(manifested, "Bricks", "manifest.json"), "{}");
        var unity = Project("unity");
        Directory.CreateDirectory(Path.Combine(unity, "ProjectSettings"));
        File.WriteAllText(Path.Combine(unity, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 6000.0.0f1");

        Assert.Equal(100, Kind.Detect(manifested));
        Assert.Equal(60, Kind.Detect(Project("game")));
        Assert.Equal(0, Kind.Detect(unity));
        Assert.Equal(0, Kind.Detect(plain));
        Assert.Equal(0, Kind.Detect(Path.Combine(root, "missing")));
        Assert.Equal("Turian Project", Kind.DisplayName);
    }

    /// <summary>The project kind outbids the folder kind, so the opener picks it for a project folder.</summary>
    [Fact]
    public void ProjectOutbidsThePlainFolder()
    {
        var folder = new FolderWorkspaceKind(new WorkspaceContext());

        Assert.True(Kind.Detect(Project("game")) > folder.Detect(Project("game")));
    }

    /// <summary>A project opens in this window, queued so the work does not run inside a draw callback.</summary>
    [Fact]
    public void OpenQueuesTheProject()
    {
        var opener = harness.Services.GetRequiredService<IWorkspaceOpener>();
        var session = harness.Services.GetRequiredService<ProjectSession>();

        opener.Open(Project("game"));

        Assert.True(session.IsOpening);
        Assert.Empty(harness.Launched);
    }

    /// <summary>A plain folder that is not a project is the folder kind's, so the Turian kind stays out of it.</summary>
    [Fact]
    public void PlainFolderIsNotQueuedAsAProject()
    {
        var plain = Directory.CreateDirectory(Path.Combine(root, "plain")).FullName;

        harness.Services.GetRequiredService<IWorkspaceOpener>().Open(plain);

        Assert.False(harness.Services.GetRequiredService<ProjectSession>().IsOpening);
        Assert.Equal(plain, harness.Services.GetRequiredService<IWorkspaceContext>().RootPath);
    }

    /// <summary>
    /// The files open on a plain folder are named and closed together; a project keeps its own session.
    /// </summary>
    [Fact]
    public void OpenFilesBelongToThePlainFolder()
    {
        var files = harness.Services.GetRequiredService<IOpenFiles>();
        using var kind = harness.Services.GetRequiredService<WorkspaceDocumentKindRegistry>()
            .Add(new FakeDocumentKind());
        var path = Path.Combine(root, "a.fake");
        File.WriteAllText(path, "");
        var closed = 0;

        files.Open(path);
        Assert.Equal([path], files.Files);
        Assert.Equal(path, files.Active);
        files.CloseAll(() => closed++);
        Assert.Empty(files.Files!);
        Assert.Null(files.Active);
        Assert.Equal(1, closed);

        harness.Services.GetRequiredService<SettingsService>()
            .Set(new AppSettings { ProjectAbsoluteDir = Project("game") });
        Assert.Null(files.Files);
    }

    /// <summary>What only a project can use is drawn only while one is open.</summary>
    [Fact]
    public void ProjectChromeNeedsAProject()
    {
        var item = Substitute.For<IChromeItem>();
        var settings = new SettingsService();
        var chrome = new ProjectOnlyChrome(settings, item);

        chrome.Render(harness.Gui);
        item.DidNotReceive().Render(Arg.Any<Gui>());
        settings.Set(new AppSettings { ProjectAbsoluteDir = root });
        chrome.Render(harness.Gui);
        item.Received(1).Render(harness.Gui);
    }

    /// <summary>
    /// A folder that is not a project takes the window of an open project, which leaves nothing behind and opens again.
    /// </summary>
    [Fact]
    [Trait("Category", "E2E")]
    public async Task AFolderReplacesTheOpenProjectInThisWindow()
    {
        var game = await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "game"));
        Assert.NotNull(game);
        ProjectPackages.OptOutOfDefault(game, ProjectPackages.RenderBrick);
        var plain = Directory.CreateDirectory(Path.Combine(root, "plain")).FullName;
        var context = harness.Services.GetRequiredService<IWorkspaceContext>();
        var session = harness.Services.GetRequiredService<ProjectSession>();
        var build = harness.Services.GetRequiredService<BuildManager>();
        var database = harness.Services.GetRequiredService<AssetDatabase>();
        var workspace = harness.Services.GetRequiredService<AssetWorkspace>();
        harness.Services.GetRequiredService<WorkspaceContextPublisher>().Start();
        Assert.True(session.Open(game));
        Assert.True(build.IsAssemblyLoaded);
        workspace.Open(database.GetAssetsSnapshot().Select(AssetReferenceQuery.CreateAsset).OfType<Prefab>().First());

        harness.Services.GetRequiredService<IWorkspaceOpener>().Open(plain);

        Assert.Empty(harness.Launched);
        Assert.Equal(plain, context.RootPath);
        Assert.Null(session.Settings);
        Assert.False(harness.Services.GetRequiredService<SettingsService>().HasSettings);
        Assert.False(build.IsAssemblyLoaded);
        Assert.Empty(database.Assets);
        Assert.Empty(session.EnabledBricks);
        Assert.Empty(workspace.Documents);

        Assert.True(session.Open(game));
        Assert.Equal(game, context.RootPath);
        Assert.True(build.IsAssemblyLoaded);
        Assert.Single(workspace.Documents);
        ProjectPackages.Invalidate(game);
    }

    /// <summary>A project that is still opening cannot be closed under its import.</summary>
    [Fact]
    public void AnOpeningProjectCannotClose()
    {
        var session = harness.Services.GetRequiredService<ProjectSession>();
        session.Close();
        session.QueueOpen(Project("game"));

        Assert.Throws<InvalidOperationException>(session.Close);
    }

    /// <summary>Another project replaces the open one in this window.</summary>
    [Fact]
    public void OpenProjectThenAnotherProjectStaysInThisWindow()
    {
        ((IWorkspaceContextWriter)harness.Services.GetRequiredService<IWorkspaceContext>())
            .Set(Project("first"), new Dictionary<string, string>());

        harness.Services.GetRequiredService<IWorkspaceOpener>().Open(Project("second"));

        Assert.Empty(harness.Launched);
        Assert.True(harness.Services.GetRequiredService<ProjectSession>().IsOpening);
    }

    /// <summary>A script or frame dump opens the project before startup returns, where a window queues it.</summary>
    [Fact]
    public void HeadlessRunOpensSynchronouslyWhereAWindowQueues()
    {
        var notProject = new WorkspaceOpenRequest(Directory.CreateDirectory(Path.Combine(root, "plain")).FullName);
        using var headless = new ProjectChromeTests.Harness(interactive: false);

        Kind.Open(notProject);
        headless.Services.GetServices<IWorkspaceKind>().Single(static kind => kind.Id == "turian.project").Open(notProject);

        Assert.True(harness.Services.GetRequiredService<ProjectSession>().IsOpening);
        Assert.False(headless.Services.GetRequiredService<ProjectSession>().IsOpening);
        Assert.Null(headless.Services.GetRequiredService<ProjectSession>().Settings);
    }
}
