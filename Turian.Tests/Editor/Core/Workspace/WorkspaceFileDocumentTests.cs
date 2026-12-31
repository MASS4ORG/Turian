namespace Turian.Tests.Editor;

/// <summary>
/// Files without asset metadata open as documents under a path id, read-only when they belong to a dependency.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceFileDocumentTests : IDisposable
{
    readonly DocumentProject project = new(liveKinds: true);
    readonly string outside = Directory.CreateTempSubdirectory("turian-outside-").FullName;
    readonly IDisposable registration;

    /// <summary>Offers the fake kind to the workspace.</summary>
    public WorkspaceFileDocumentTests() => registration = project.Registry.Add(project.Kind);

    AssetWorkspace Workspace => project.Workspace;

    /// <inheritdoc />
    public void Dispose()
    {
        registration.Dispose();
        project.Dispose();
        Directory.Delete(outside, recursive: true);
    }

    string Inside(string name)
    {
        var path = Path.Combine(project.Root, "Assets", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    string Outside(string name)
    {
        var path = Path.Combine(outside, name);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    /// <summary>A claimed file without metadata opens, and its id is its normalized path.</summary>
    [Fact]
    public void AFileWithoutMetadataOpensUnderItsPathId()
    {
        var path = Inside("notes.fake");

        var tab = Workspace.Open(path)!;

        var document = Assert.Single(project.Kind.Opened);
        Assert.Same(document, tab.Document);
        Assert.Equal(DocumentIds.ForFile(path), tab.Id);
        Assert.StartsWith(DocumentIds.FilePrefix, tab.Id, StringComparison.Ordinal);
        Assert.Equal(new DocumentOpenContext(path, tab.Id, false, tab.History), document.Context);
        Assert.False(tab.IsReadOnly);
        Assert.Same(tab, Workspace.Find(tab.Id));
        Assert.Same(tab, Workspace.Active);
    }

    /// <summary>The same file opens once, however its path is spelled where the file system ignores case.</summary>
    [Fact]
    public void ReopeningAFileActivatesTheSameTab()
    {
        var path = Inside("notes.fake");
        var tab = Workspace.Open(path);
        var other = Workspace.Open(Inside("other.fake"));
        Assert.Same(other, Workspace.Active);

        Assert.Same(tab, Workspace.Open(path));
        Assert.Same(tab, Workspace.Active);
        Assert.Equal(2, project.Kind.Opened.Count);
        Assert.Equal(2, Workspace.Documents.Count);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(DocumentIds.ForFile(path), DocumentIds.ForFile(path.ToUpperInvariant()));
            Assert.Equal(DocumentIds.ForFile(path), DocumentIds.ForFile(path.Replace('\\', '/')));
        }
    }

    /// <summary>A solution's projects can be outside the open folder, so a file there is editable.</summary>
    [Fact]
    public void AFileOutsideTheProjectIsEditable() =>
        Assert.False(Workspace.Open(Outside("elsewhere.fake"))!.IsReadOnly);

    /// <summary>The source of a tool or of a restored package opens read-only, and refuses to be saved.</summary>
    [Fact]
    public void ADependencysFileIsReadOnly()
    {
        var folder = Directory.CreateDirectory(Path.Combine(GayaConfig.Directory, "tools", Guid.NewGuid().ToString("N")));
        try
        {
            var path = Path.Combine(folder.FullName, "decompiled.fake");
            File.WriteAllText(path, string.Empty);
            var tab = Workspace.Open(path)!;

            var document = Assert.Single(project.Kind.Opened);
            Assert.True(tab.IsReadOnly);
            Assert.True(document.Context.IsReadOnly);

            document.Edit();
            Assert.Equal($"{tab.Title} is read-only.", Workspace.Save(tab).Error);
            Assert.Empty(document.Saves);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A folder without a project is as editable as a project, and so is a file opened on its own.</summary>
    [Fact]
    public void WithoutAProjectTheFilesOfTheOpenFolderAreEditable()
    {
        var context = new WorkspaceContext();
        using var services = new ServiceCollection().AddSingleton<IWorkspaceContext>(context).BuildServiceProvider();
        using var workspace = new AssetWorkspace(new AssetManager(), new SettingsService(), [project.Kind], services);

        Assert.False(workspace.Open(Outside("loose.fake"))!.IsReadOnly);
        context.Set(outside, new Dictionary<string, string>());
        Assert.False(workspace.Open(Outside("mine.fake"))!.IsReadOnly);
        Assert.False(workspace.Open(Inside("other.fake"))!.IsReadOnly);
    }

    /// <summary>The caller can still ask for read-only inside the project.</summary>
    [Fact]
    public void AReadOnlyRequestIsKeptInsideTheProject()
    {
        var tab = Workspace.Open(Inside("locked.fake"), readOnly: true)!;

        Assert.True(tab.IsReadOnly);
    }

    /// <summary>A file that is not there, and one no kind claims, open nothing.</summary>
    [Fact]
    public void MissingAndUnclaimedFilesOpenNothing()
    {
        Assert.Null(Workspace.Open(Path.Combine(project.Root, "Assets", "missing.fake")));
        Assert.Null(Workspace.Open(Inside("plain.txt")));
        Assert.Empty(Workspace.Documents);
        Assert.Empty(project.Reported());
    }

    /// <summary>A file with metadata keeps its asset id, so sessions and references still find it.</summary>
    [Fact]
    public void AFileWithMetadataKeepsItsAssetId()
    {
        var (path, asset) = project.Source("menu.fake");

        Assert.Equal(DocumentIds.ForAsset(asset.Id), Workspace.Open(path)!.Id);
    }

    /// <summary>
    /// A session keeps the asset documents by id and the ones opened by path relative to the project.
    /// </summary>
    [Fact]
    public void CaptureKeepsAssetsAndFiles()
    {
        var (_, first) = project.OpenFake("first");
        var scene = Workspace.Open(project.Source("level.prefab").Path)!;
        var file = Workspace.Open(Outside("loose.fake"))!;
        Assert.Same(file, Workspace.Active);

        var session = Workspace.Capture();

        Assert.Equal([Guid.Parse(first.Id), Guid.Parse(scene.Id)], session.OpenAssetIds);
        Assert.Null(session.ActiveAssetId);
        Assert.Equal([Path.GetRelativePath(project.Root, Outside("loose.fake"))], session.OpenFiles);
        Assert.Equal(session.OpenFiles![0], session.ActiveFile);
    }

    /// <summary>A file document comes back with its kind, under the same id and read-only state.</summary>
    [Fact]
    public void AFileDocumentReturnsWithItsKind()
    {
        var path = Outside("loose.fake");
        var tab = Workspace.Open(path, readOnly: true)!;
        var id = tab.Id;

        registration.Dispose();
        Assert.Empty(Workspace.Documents);

        var returning = new FakeDocumentKind();
        project.Registry.Add(returning);

        var reopened = Assert.Single(Workspace.Documents);
        Assert.Equal(id, reopened.Id);
        Assert.True(reopened.IsReadOnly);
        Assert.Same(reopened, Workspace.Active);
        Assert.Equal(path, Assert.Single(returning.Opened).Context.SourcePath);
    }

    /// <summary>Undo and redo reach a file document's edits, showing its tab only when the document asks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoActivatesTheFileDocumentWhenItAsks(bool activate)
    {
        var loader = Substitute.For<IAssetLoader>();
        var inspector = new NodeInspectorController(project.Assets);
        var tree = new SceneTreeController(project.Assets, project.Settings, null!, loader,
            Substitute.For<ISceneManager>(), new AssetDatabase());
        using var undo = new UndoService(tree, inspector, project.Assets, loader);
        project.Undo = undo;
        var scene = Workspace.Open(project.Source("level.prefab").Path)!;
        var file = Workspace.Open(Inside("notes.fake"))!;
        var document = Assert.Single(project.Kind.Opened, static opened => opened.Context.DocumentId.StartsWith(
            DocumentIds.FilePrefix, StringComparison.Ordinal));
        document.ActivateOnUndo = activate;
        document.Edit();
        Workspace.Activate(scene);

        Workspace.History.Undo();

        Assert.Equal(0, document.Value);
        Assert.Same(activate ? file : scene, Workspace.Active);

        Workspace.Activate(scene);
        Workspace.History.Redo();

        Assert.Equal(1, document.Value);
        Assert.Same(activate ? file : scene, Workspace.Active);
    }
}
