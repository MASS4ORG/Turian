namespace Turian.Tests;

/// <summary>
/// Checks that a forced reimport rebuilds every project asset's import cache and indexes its children again, keeps
/// every asset id, and leaves brick bakes and read-only packages alone.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class AssetForcedReimportTests : IAsyncLifetime
{
    const string ChildStage = "import.child_assets";
    const string SentinelName = "sentinel.txt";
    static readonly Guid NotesId = Guid.Parse("4f1c2a7e-9b3d-4e5f-8a6b-1c2d3e4f5a6b");
    static readonly Guid PlainId = Guid.Parse("7a0e5d3c-2b1f-4c8d-9e6a-5f4b3c2d1e0f");

    readonly bool timingWasEnabled = ImportTiming.Enabled;
    readonly string? previousStore = Environment.GetEnvironmentVariable(PackageStore.StoreVariable);
    readonly GeneratedFbxFixture fixture = new();
    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-forced-{Guid.NewGuid():N}");
    string project = "";

    string Assets => Path.Combine(project, "Assets");

    string SceneSource => Path.Combine(Assets, "Models", "scene.fbx");

    string CubeSource => Path.Combine(Assets, "Models", "cube.fbx");

    /// <summary>Creates a project holding the generated FBX and the cube, and enables stage counting.</summary>
    public async ValueTask InitializeAsync()
    {
        ImportTiming.SetEnabled(true);
        Environment.SetEnvironmentVariable(PackageStore.StoreVariable, Path.Combine(root, "store"));
        project = (await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "project")))!;
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
        var models = Directory.CreateDirectory(Path.Combine(Assets, "Models")).FullName;
        File.Copy(fixture.FbxPath, SceneSource);
        Directory.CreateDirectory(Path.Combine(models, "Textures"));
        foreach (var texture in GeneratedFbxFixture.TextureFiles)
        {
            File.Copy(Path.Combine(fixture.Directory, texture), Path.Combine(models, texture));
        }

        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cube.fbx"), CubeSource);
    }

    /// <summary>Removes the project and the fixture, and restores the timing state and the brick store.</summary>
    public ValueTask DisposeAsync()
    {
        ImportTiming.SetEnabled(timingWasEnabled);
        Environment.SetEnvironmentVariable(PackageStore.StoreVariable, previousStore);
        fixture.Dispose();
        PrecastBrickFixture.DeleteTree(root);
        return ValueTask.CompletedTask;
    }

    /// <summary>A scan that is not forced keeps the cached import and indexes no children.</summary>
    [Fact]
    public void PlainScan_KeepsTheCacheAndRegistersNoChildren()
    {
        Scan();
        var sentinel = DropSentinel(SceneSource);

        var scan = Scan();

        Assert.True(File.Exists(sentinel));
        Assert.Equal(0, scan.ChildCalls);
    }

    /// <summary>A forced scan clears each import directory, imports again and registers the children again.</summary>
    [Fact]
    public void ForcedScan_RebuildsEveryAssetAndItsChildren()
    {
        Scan();
        var sentinel = DropSentinel(SceneSource);
        var before = ImportedAt(SceneSource);

        var scan = Scan(force: true);

        Assert.False(File.Exists(sentinel));
        Assert.True(ImportedAt(SceneSource) > before);
        Assert.True(scan.ChildCalls >= TopLevelCount(scan.Database));
        Assert.Contains(scan.Database.GetAssetsSnapshot(), static record => record.ParentAssetId != Guid.Empty);
    }

    /// <summary>A forced scan never deletes the project's cache folder as a whole.</summary>
    [Fact]
    public void ForcedScan_KeepsTheRestOfTheCache()
    {
        Scan();
        var other = Path.Combine(project, ".Cache", "Other", SentinelName);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "kept");

        Scan(force: true);

        Assert.True(File.Exists(other));
    }

    /// <summary>The command line's <c>--reimport</c> rebuilds the cache, and every asset and child id stays the same.</summary>
    [Fact]
    public async Task CliReimport_RebuildsTheCacheAndKeepsEveryGuid()
    {
        Scan();
        var sentinel = DropSentinel(SceneSource);
        var before = ImportedAt(SceneSource);
        var guids = CatalogIds();
        Assert.Contains(guids, id => id != AssetId(SceneSource));

        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Forced reimport" };
        ProjectSettingsLoader.LoadFromSources(settings);
        using var preparation = await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: true, loadUserCode: false);

        Assert.False(File.Exists(sentinel));
        Assert.True(ImportedAt(SceneSource) > before);
        Assert.Equal(guids, CatalogIds());
    }

    /// <summary>A forced scan from an unchanged source keeps every asset id and every child id.</summary>
    [Fact]
    public void ForcedScan_KeepsEveryGuid()
    {
        Scan();
        var sentinel = DropSentinel(SceneSource);
        var guids = CatalogIds();

        var scan = Scan(force: true);

        Assert.False(File.Exists(sentinel));
        Assert.Equal(guids, scan.Database.GetAssetsSnapshot().Select(static record => record.AssetId).Order().ToArray());
        Assert.Equal(guids, CatalogIds());
    }

    /// <summary>Reimporting one asset by force rebuilds that asset only.</summary>
    [Fact]
    public void ForceReimport_RebuildsOnlyThatAsset()
    {
        var database = new AssetDatabase();
        var settings = Settings();
        using var importer = new AssetImporter(NullLogger.Instance, database, settings);
        importer.GenerateMetaFiles(Assets, cancellationToken: TestContext.Current.CancellationToken);
        var scene = DropSentinel(SceneSource);
        var cube = DropSentinel(CubeSource);
        var before = ImportedAt(SceneSource);
        var childrenBefore = ImportTiming.CallsOnThisThread(ChildStage);

        importer.ForceReimport(SceneSource);

        Assert.False(File.Exists(scene));
        Assert.True(File.Exists(cube));
        Assert.True(ImportedAt(SceneSource) > before);
        Assert.Equal(1, ImportTiming.CallsOnThisThread(ChildStage) - childrenBefore);
    }

    /// <summary>The forced scan reports each file as checked, up to the total.</summary>
    [Fact]
    public void ForcedScan_ReportsUnitsUpToTheTotal()
    {
        Scan();
        var total = Directory.GetFiles(Assets, "*", SearchOption.AllDirectories).Length;
        var progress = Substitute.For<IProgressSink>();
        var checking = Substitute.For<IProgressScope>();
        progress.BeginChild(BackgroundTaskKind.Scan, "Checking assets").Returns(checking);

        Scan(force: true, progress: progress);

        checking.Received().Units(0, total);
        checking.Received().Units(total, total);
    }

    /// <summary>The Reimport Assets command forces the rebuild and shows how many assets are done.</summary>
    [Fact]
    public async Task StudioCommand_ForcesTheRebuildAndReportsUnits()
    {
        Scan();
        var sentinel = DropSentinel(SceneSource);
        var total = Directory.GetFiles(Assets, "*", SearchOption.AllDirectories).Length;
        var settings = Settings();
        var tasks = new BackgroundTaskManager { Retention = TimeSpan.FromMinutes(5) };
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), settings);
        await using var services = new ServiceCollection().AddSingleton(settings).AddSingleton(importer)
            .AddSingleton(new BackgroundTaskRunner(tasks, NullLogger.Instance)).BuildServiceProvider();
        var context = Substitute.For<IPluginContext>();
        StudioCommands.Register(context);
        var command = context.Commands.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ICommandRegistry.Register))
            .Select(static call => (CommandDescriptor)call.GetArguments()[0]!)
            .Last(static candidate => candidate.Id == "gaya.turian.reimportAssets");

        command.Execute(services);
        while (tasks.Snapshot().Count == 0 || tasks.ActiveCount > 0)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.False(File.Exists(sentinel));
        var checking = tasks.Snapshot().Single(static task => task.Label == "Checking assets");
        Assert.Equal((total, total), (checking.UnitsDone, checking.UnitsTotal));
    }

    /// <summary>A forced scan reimports project assets but not a verified brick bake or a read-only brick's asset.</summary>
    [Fact]
    public async Task ForcedScan_SkipsBrickBakesAndReadOnlyPackages()
    {
        var brick = CreateAssetBrick("notes", NotesId);
        var (exitCode, output) = await PrecastBrickFixture.RunCli(root, "brick", "bake", brick);
        Assert.True(exitCode == 0, output);
        var (_, twin) = BrickService.PackWithTwin(brick, Path.Combine(root, "out"));
        var plain = BrickService.Pack(CreateAssetBrick("plain", PlainId), Path.Combine(root, "out"));
        _ = BrickService.Add(project, twin.Manifest.Name, $"file:{twin.Path}");
        _ = BrickService.Add(project, plain.Manifest.Name, $"file:{plain.Path}");
        Scan();
        var baked = DropSentinel(NotesId);
        var readOnly = DropSentinel(PlainId);
        var projectAsset = DropSentinel(SceneSource);

        Scan(force: true);

        Assert.True(File.Exists(baked));
        Assert.True(File.Exists(readOnly));
        Assert.False(File.Exists(projectAsset));
    }

    /// <summary>
    /// The Play worker's preparation reuses a current import cache, yet still imports an asset whose source changed.
    /// </summary>
    [Fact]
    public async Task PlayPreparation_ReusesCurrentCacheAndReimportsEditedSources()
    {
        var notes = Path.Combine(Assets, "notes.txt");
        File.WriteAllText(notes, "first");
        Scan();
        var sentinel = DropSentinel(Asset.Load(notes + ".meta")!.Id);
        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Play input" };
        ProjectSettingsLoader.LoadFromSources(settings);

        using (await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings, reimport: true, loadUserCode: false,
                   forceImport: false))
        {
            Assert.True(File.Exists(sentinel));
        }

        File.WriteAllText(notes, "second");
        using (await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings, reimport: true, loadUserCode: false,
                   forceImport: false))
        {
            Assert.False(File.Exists(sentinel));
        }
    }

    string CreateAssetBrick(string name, Guid id)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(folder, "Runtime"));
        new PackageManifest { Name = $"user.mateo.{name}", Version = SemanticVersion.Parse("1.0.0") }.Save(folder);
        File.WriteAllText(Path.Combine(folder, "Runtime", $"{name}.txt"), $"The {name} brick's asset.");
        File.WriteAllText(Path.Combine(folder, "Runtime", $"{name}.txt.meta"), Serializer.Serialize(new Asset { Id = id }));
        return folder;
    }

    string DropSentinel(string source) => DropSentinel(AssetId(source));

    string DropSentinel(Guid id)
    {
        var path = Path.Combine(AssetImporter.ImportDirectoryOf(project, id), SentinelName);
        File.WriteAllText(path, "gone after a rebuild");
        return path;
    }

    static Guid AssetId(string source) => Asset.Load(source + ".meta")!.Id;

    DateTimeOffset ImportedAt(string source) => Serializer.Load<ImportedAssetManifest>(
        Path.Combine(AssetImporter.ImportDirectoryOf(project, AssetId(source)), AssetImporter.ImportManifestFileName))!
        .ImportedAtUtc;

    Guid[] CatalogIds()
    {
        var database = new AssetDatabase();
        Assert.Equal(AssetCatalogLoadStatus.Loaded, database.LoadCatalogFromProject(project));
        return [.. database.GetAssetsSnapshot().Select(static record => record.AssetId).Order()];
    }

    static int TopLevelCount(AssetDatabase database) =>
        database.GetAssetsSnapshot().Count(static record => record.ParentAssetId == Guid.Empty);

    SettingsService Settings()
    {
        var settings = new SettingsService();
        settings.Set(SettingsService.Load(project)!);
        return settings;
    }

    (AssetDatabase Database, int ChildCalls) Scan(bool force = false, IProgressSink? progress = null)
    {
        var childBefore = ImportTiming.CallsOnThisThread(ChildStage);
        var database = new AssetDatabase();
        using var importer = new AssetImporter(NullLogger.Instance, database, Settings());
        importer.GenerateMetaFiles(Assets, progress, force, TestContext.Current.CancellationToken);
        return (database, ImportTiming.CallsOnThisThread(ChildStage) - childBefore);
    }
}
