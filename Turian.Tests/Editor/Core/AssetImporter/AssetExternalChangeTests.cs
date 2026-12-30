namespace Turian.Tests;

/// <summary>Checks that a data asset written by something else is read again, or kept from being overwritten.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetExternalChangeTests : IDisposable
{
    readonly DocumentProject project = new();
    readonly BuildManager build;
    readonly AssetImporter importer;
    readonly AssetInspectionService inspections;
    readonly UndoService undo;
    readonly AssetAutoSave autoSave;
    readonly ObjectReferencesTests.Stats stats = new() { Health = 10 };
    readonly AssetInspection inspection;

    /// <summary>Inspects one data asset whose payload the loader already shares.</summary>
    public AssetExternalChangeTests()
    {
        var path = Path.Combine(project.Root, "stats.dataasset");
        var metadata = new DataAssetAsset { Id = Guid.NewGuid(), RelativePath = "stats.dataasset" };
        stats.Id = metadata.Id;
        File.WriteAllText(path, Serializer.Serialize<DataAsset>(stats));
        File.WriteAllText(path + ".meta", AssetImporter.SerializeAssetMetadata(metadata));

        var loader = Substitute.For<IAssetLoader>();
        loader.LoadContentAsync<DataAsset>(metadata.Id).Returns(Task.FromResult<DataAsset?>(stats));
        build = new BuildManager(new AppSettings { ProjectAbsoluteDir = project.Root }, NullLogger.Instance);
        importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), new SettingsService(), build);
        inspections = new AssetInspectionService(importer, new AssetTypeCatalog(), project.Settings, loader,
            NullLogger.Instance);
        var tree = new SceneTreeController(project.Assets, project.Settings, null!, loader,
            Substitute.For<ISceneManager>(), new AssetDatabase());
        var inspector = new NodeInspectorController(project.Assets);
        undo = new UndoService(tree, inspector, project.Assets, loader);
        autoSave = new AssetAutoSave(inspections, TimeSpan.Zero, undo);
        inspection = inspections.Inspect(path)!;
        inspector.Select(inspection);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        undo.Dispose();
        importer.Dispose();
        build.Dispose();
        project.Dispose();
    }

    int HealthOnDisk() =>
        ((ObjectReferencesTests.Stats)DataAsset.LoadContent(inspection.AbsolutePath, null)!).Health;

    void Edit(int health)
    {
        undo.RecordInspections([inspection], "Edit Stats");
        stats.Health = health;
        autoSave.MarkChanged(inspection);
        undo.Flush();
    }

    void WriteOutside(int health) => File.WriteAllText(inspection.AbsolutePath,
        Serializer.Serialize<DataAsset>(new ObjectReferencesTests.Stats { Id = stats.Id, Health = health }));

    /// <summary>With nothing unsaved, the shared payload takes the file's values and its steps are dropped.</summary>
    [Fact]
    public void AnOutsideChangeIsReadAgainAndDropsTheHistory()
    {
        Edit(20);
        Assert.True(autoSave.Flush());

        WriteOutside(999);
        autoSave.Flush();

        Assert.Equal(999, stats.Health);
        Assert.Empty(undo.History.UndoSteps);
        Assert.Null(autoSave.ConflictOf(inspection.AbsolutePath));
    }

    /// <summary>The studio's own writes keep the history.</summary>
    [Fact]
    public void OwnWritesAreNotOutsideChanges()
    {
        Edit(20);
        Assert.True(autoSave.Flush());
        Edit(30);
        Assert.True(autoSave.Flush());
        autoSave.Flush();

        Assert.NotEmpty(undo.History.UndoSteps);
        Assert.Equal(30, HealthOnDisk());
    }

    /// <summary>Unsaved edits do not replace an outside change until the user says which to keep.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsavedEditsOverAnOutsideChangeAreAConflict(bool overwrite)
    {
        Edit(20);
        WriteOutside(999);

        Assert.False(autoSave.Flush());
        Assert.False(autoSave.Flush(force: true));
        Assert.Equal(999, HealthOnDisk());
        Assert.Equal(20, stats.Health);
        Assert.NotNull(autoSave.ConflictOf(inspection.AbsolutePath));
        using var services = new ServiceCollection().AddSingleton(autoSave).BuildServiceProvider();
        using var workspace = new AssetWorkspace(project.Assets, project.Settings, services: services);
        var tab = workspace.Open(inspection.Metadata);
        Assert.NotNull(tab.Conflict);
        Assert.False(workspace.Save(tab).Succeeded);

        if (overwrite)
        {
            Assert.True(workspace.Save(tab, overwrite: true).Succeeded);
        }
        else
        {
            Assert.True(workspace.Reload(tab));
        }

        Assert.False(autoSave.HasPending);
        Assert.Null(autoSave.ConflictOf(inspection.AbsolutePath));
        Assert.Equal(overwrite ? 20 : 999, HealthOnDisk());
        Assert.Equal(overwrite ? 20 : 999, stats.Health);
    }

    /// <summary>A payload the loader read before an outside change is brought up to date when first inspected.</summary>
    [Fact]
    public void AFirstInspectionReadsAStalePayloadAgain()
    {
        WriteOutside(555);
        var other = new AssetInspectionService(importer, new AssetTypeCatalog(), project.Settings, Loader(),
            NullLogger.Instance);

        _ = other.Inspect(inspection.AbsolutePath);

        Assert.Equal(555, stats.Health);
    }

    IAssetLoader Loader()
    {
        var loader = Substitute.For<IAssetLoader>();
        loader.LoadContentAsync<DataAsset>(stats.Id).Returns(Task.FromResult<DataAsset?>(stats));
        return loader;
    }
}
