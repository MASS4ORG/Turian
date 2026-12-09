namespace Turian.Tests.Editor;

/// <summary>
/// Checks that modified scenes are copied to the project's recovery folder, that saving, discarding and clean state
/// remove the copy, and that a surviving copy is restored as unsaved work without touching the asset file.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class SceneRecoveryTests : IDisposable
{
    readonly AssetManager assets = new();
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetWorkspace workspace;
    readonly SceneTreeController tree;
    readonly SceneDocumentBinder binder;
    readonly SceneRecovery recovery;
    readonly DirectoryInfo project = Directory.CreateTempSubdirectory("turian-recovery-");
    readonly Prefab prefab;

    /// <summary>Opens a registered project scene with a copy interval of zero, so every tick copies.</summary>
    public SceneRecoveryTests()
    {
        var assetPath = Path.Combine(project.CreateSubdirectory("Assets").FullName, "Level.prefab");
        File.WriteAllText(assetPath, Serializer.Serialize(new Node { Name = "Level" }));
        prefab = new Prefab { RelativePath = assetPath };
        Assert.True(database.RegisterAsset(prefab));

        settings.Set(new AppSettings { ProjectAbsoluteDir = project.FullName });
        workspace = new AssetWorkspace(assets, settings);
        var loader = new RuntimeAssetLoader(database);
        var manager = new SceneManager(database);
        manager.BindAssetLoader(loader);
        tree = new SceneTreeController(assets, settings, null!, loader, manager, database);
        binder = new SceneDocumentBinder(assets, tree, new NodeInspectorController(assets));
        binder.Attach();
        recovery = new SceneRecovery(workspace, assets, tree, manager, database, settings, TimeSpan.Zero);
    }

    string CopyPath => Path.Combine(project.FullName, ".Cache", "recovery", $"{prefab.Id:D}.asset");

    /// <inheritdoc />
    public void Dispose()
    {
        workspace.Dispose();
        binder.Dispose();
        project.Delete(recursive: true);
    }

    /// <summary>An edited scene is copied, and an unchanged one is not written again.</summary>
    [Fact]
    public void AnEditedSceneIsCopiedOnceUntilItChanges()
    {
        workspace.Open(prefab);
        tree.CurrentSceneRoot!.Name = "Edited";
        tree.MarkAssetModified();

        recovery.Tick();
        Assert.Equal(tree.SerializeScene(prefab.Id), File.ReadAllText(CopyPath));

        File.WriteAllText(CopyPath, "sentinel");
        recovery.Tick();
        Assert.Equal("sentinel", File.ReadAllText(CopyPath));
    }

    /// <summary>Saving the scene removes its copy.</summary>
    [Fact]
    public void SavingTheSceneDeletesItsCopy()
    {
        workspace.Open(prefab);
        tree.CurrentSceneRoot!.Name = "Edited";
        tree.MarkAssetModified();
        recovery.Tick();
        Assert.True(File.Exists(CopyPath));

        // The asset manager reports the save; the scene writer's import step is not part of this harness.
        _ = assets.SaveAsset(prefab);

        Assert.False(File.Exists(CopyPath));
    }

    /// <summary>Closing the scene with its edits discarded removes its copy.</summary>
    [Fact]
    public void DiscardingTheSceneDeletesItsCopy()
    {
        var document = workspace.Open(prefab);
        tree.CurrentSceneRoot!.Name = "Edited";
        tree.MarkAssetModified();
        recovery.Tick();
        Assert.True(File.Exists(CopyPath));

        Assert.True(workspace.Close(document, UnsavedChanges.Discard));

        Assert.False(File.Exists(CopyPath));
    }

    /// <summary>Leaving a project closes its scenes without removing their copies, so the next start can restore them.</summary>
    [Fact]
    public void CloseAllKeepsTheCopies()
    {
        workspace.Open(prefab);
        tree.CurrentSceneRoot!.Name = "Edited";
        tree.MarkAssetModified();
        recovery.Tick();

        workspace.CloseAll();

        Assert.True(File.Exists(CopyPath));
    }

    /// <summary>A copy that survives an abnormal end opens its scene with the copied content, marked as modified.</summary>
    [Fact]
    public void RestoreOpensTheCopyAsModifiedAndLeavesTheAssetFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CopyPath)!);
        File.WriteAllText(CopyPath, Serializer.Serialize(new Node { Name = "Recovered" }));

        recovery.Restore();

        var document = Assert.Single(workspace.Documents);
        Assert.True(document.IsDirty);
        Assert.Equal("Recovered", tree.CurrentSceneRoot!.Name);
        Assert.Equal("Level", Serializer.Load<Node>(prefab.RelativePath)!.Name);
    }

    /// <summary>A copy that cannot be loaded is kept, and its scene is not marked as modified.</summary>
    [Fact]
    public void AnUnloadableCopyIsKept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CopyPath)!);
        File.WriteAllText(CopyPath, "{ not a scene");

        recovery.Restore();

        Assert.True(File.Exists(CopyPath));
        Assert.False(Assert.Single(workspace.Documents).IsDirty);
    }
}
