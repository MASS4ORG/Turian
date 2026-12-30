namespace Turian.Tests.Editor;

/// <summary>
/// Checks that an open scene whose file something else wrote or removed is read again, or kept from being overwritten.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SceneExternalChangeTests : IDisposable
{
    static readonly Guid ChildId = Guid.Parse("2f0c5b1a-6d3e-4f8a-9c21-7b5e4d3a2c10");

    readonly string project = Directory.CreateTempSubdirectory("turian-scene-disk-").FullName;
    readonly AssetManager assets = new();
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly SceneTreeController tree;
    readonly NodeInspectorController inspector;
    readonly SceneDocumentBinder binder;
    readonly UndoService undo;
    readonly ServiceProvider services;
    readonly AssetWorkspace workspace;
    readonly string path;
    readonly Prefab prefab;
    readonly AssetWrapper scene;

    /// <summary>Opens a project scene with one child node, selected.</summary>
    public SceneExternalChangeTests()
    {
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
        var folder = Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName;
        path = Path.Combine(folder, "Level.prefab");
        File.WriteAllText(path, SceneText("Original"));

        settings.Set(new AppSettings { Title = "Game", ProjectAbsoluteDir = project });
        importer = new AssetImporter(NullLogger.Instance, database, settings);
        importer.GenerateMetaFiles(folder, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(database.TryGetAsset(Asset.Load(path + ".meta")!.Id, out var record));
        prefab = Assert.IsType<Prefab>(AssetReferenceQuery.CreateAsset(record!));

        var loader = new RuntimeAssetLoader(database);
        var manager = new SceneManager(database);
        manager.BindAssetLoader(loader);
        tree = new SceneTreeController(assets, settings, importer, loader, manager, database);
        inspector = new NodeInspectorController(assets);
        binder = new SceneDocumentBinder(assets, tree, inspector);
        binder.Attach();
        undo = new UndoService(tree, inspector, assets, loader);
        services = new ServiceCollection().AddSingleton(tree).AddSingleton(undo).BuildServiceProvider();
        workspace = new AssetWorkspace(assets, settings, services: services);
        scene = workspace.Open(prefab);
        inspector.Select(Child());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        workspace.Dispose();
        services.Dispose();
        undo.Dispose();
        binder.Dispose();
        importer.Dispose();
        Directory.Delete(project, recursive: true);
    }

    static string SceneText(string childName)
    {
        var root = new Node { Id = Guid.Parse("8a1f2c3d-4e5b-4a6c-8d7e-9f0a1b2c3d4e"), Name = "Level" };
        root.Children.Add(new Node { Id = ChildId, Name = childName, Parent = root });
        return Serializer.Serialize(root);
    }

    Node Child() => tree.FindNodeById(ChildId)!;

    void Edit(string name)
    {
        undo.RecordObject(Child(), "Rename");
        Child().Name = name;
        tree.MarkAssetModified();
        undo.Flush();
    }

    // A different length, so the change shows even within the file system's time resolution.
    void WriteOutside(string name) => File.WriteAllText(path, SceneText(name));

    /// <summary>A clean scene is read again in place, keeping its tab and selection and dropping its steps.</summary>
    [Fact]
    public void ACleanSceneIsReadAgain()
    {
        Edit("Saved edit");
        Assert.True(workspace.Save(scene).Succeeded);

        WriteOutside("Outside");
        tree.CheckSceneFiles();

        Assert.Equal("Outside", Child().Name);
        Assert.Same(Child(), inspector.SelectedNode);
        Assert.Same(scene, workspace.Active);
        Assert.False(scene.IsDirty);
        Assert.Null(scene.Conflict);
        Assert.False(undo.CanUndo);
    }

    /// <summary>Neither Studio's own save nor a write that leaves the content as it was replaces the scene.</summary>
    [Fact]
    public void OwnSavesAndIdenticalWritesAreNotChanges()
    {
        Edit("Saved edit");
        Assert.True(workspace.Save(scene).Succeeded);
        var root = tree.CurrentSceneRoot;

        tree.CheckSceneFiles();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        tree.CheckSceneFiles();

        Assert.Same(root, tree.CurrentSceneRoot);
        Assert.Null(scene.Conflict);
        Assert.True(undo.CanUndo);
    }

    /// <summary>Unsaved edits are never written over an outside change without the explicit overwrite.</summary>
    [Fact]
    public void ADirtySceneIsInConflictUntilOverwritten()
    {
        Edit("Mine");
        WriteOutside("Outside version");

        // Before the poll noticed, the save itself refuses.
        Assert.False(workspace.SaveAll());
        tree.CheckSceneFiles();

        Assert.NotNull(scene.Conflict);
        Assert.False(workspace.Save(scene).Succeeded);
        Assert.Equal(SceneText("Outside version"), File.ReadAllText(path));
        Assert.Equal("Mine", Child().Name);

        Assert.True(workspace.Save(scene, overwrite: true).Succeeded);
        Assert.Contains("Mine", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Null(scene.Conflict);
        Assert.False(scene.IsDirty);
    }

    /// <summary>Reload takes the file's version and drops the edits and their steps.</summary>
    [Fact]
    public void ReloadTakesTheFileVersion()
    {
        Edit("Mine");
        WriteOutside("Outside version");
        tree.CheckSceneFiles();

        Assert.True(workspace.Reload(scene));

        Assert.Equal("Outside version", Child().Name);
        Assert.False(scene.IsDirty);
        Assert.Null(scene.Conflict);
        Assert.False(undo.CanUndo);
    }

    /// <summary>A deleted scene stays open as unsaved work, and saving writes it again under the same id.</summary>
    [Fact]
    public void ADeletedSceneIsWrittenAgainBySave()
    {
        File.Delete(path);
        File.Delete(path + ".meta");

        tree.CheckSceneFiles();

        Assert.True(scene.IsDirty);
        Assert.Same(scene, workspace.Active);

        Assert.True(workspace.Save(scene).Succeeded);
        Assert.True(File.Exists(path));
        Assert.Equal(prefab.Id, Asset.Load(path + ".meta")!.Id);
        Assert.False(scene.IsDirty);
    }

    /// <summary>Undoing back to the saved step does not call a deleted scene saved.</summary>
    [Fact]
    public void UndoDoesNotCleanADeletedScene()
    {
        Edit("Saved edit");
        Assert.True(workspace.Save(scene).Succeeded);
        Edit("Unsaved edit");
        File.Delete(path);
        tree.CheckSceneFiles();

        undo.Undo();

        Assert.Equal("Saved edit", Child().Name);
        Assert.True(scene.IsDirty);
    }

    /// <summary>A file moved with its metadata is followed instead of counted as deleted.</summary>
    [Fact]
    public void AMovedSceneIsFollowed()
    {
        var moved = Path.Combine(Path.GetDirectoryName(path)!, "Renamed.prefab");
        File.Move(path, moved);
        File.Move(path + ".meta", moved + ".meta");
        importer.ReimportNow(moved);

        tree.CheckSceneFiles();
        tree.CheckSceneFiles();

        Assert.EndsWith("Renamed.prefab", prefab.RelativePath, StringComparison.Ordinal);
        Assert.False(scene.IsDirty);
        Assert.Null(scene.Conflict);
    }

    /// <summary>A file that cannot be read keeps the open scene, with the reason, until it changes again.</summary>
    [Fact]
    public void AnUnreadableFileKeepsTheSceneAndIsReadOnceItChanges()
    {
        File.WriteAllText(path, "{ not a scene");
        tree.CheckSceneFiles();

        Assert.Equal("Original", Child().Name);
        Assert.StartsWith("The file changed on disk. It cannot be read:", scene.Conflict, StringComparison.Ordinal);
        Assert.False(workspace.Save(scene).Succeeded);
        Assert.Equal("{ not a scene", File.ReadAllText(path));

        WriteOutside("Fixed");
        tree.CheckSceneFiles();

        Assert.Equal("Fixed", Child().Name);
        Assert.Null(scene.Conflict);
    }

    /// <summary>The scene under a running game is replaced only once it stops.</summary>
    [Fact]
    public void AChangeDuringPlayIsAppliedAfterItStops()
    {
        var edited = tree.CurrentSceneRoot;
        tree.ShowRuntimeScene(new Node { Name = "Running" });
        WriteOutside("Outside version");

        tree.CheckSceneFiles();
        Assert.Same(edited, tree.EditorSceneRoot);

        tree.ShowEditorScene();
        tree.CheckSceneFiles();
        Assert.Equal("Outside version", Child().Name);
    }
}
