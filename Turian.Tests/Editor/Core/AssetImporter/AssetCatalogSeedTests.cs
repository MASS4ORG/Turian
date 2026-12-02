namespace Turian.Tests;

/// <summary>Checks that a new process reuses the cached import and index of an unchanged project.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetCatalogSeedTests : IDisposable
{
    const string ChildStage = "import.child_assets";
    const string LoadStage = "fbx.assimp_load";

    readonly bool timingWasEnabled = ImportTiming.Enabled;
    readonly GeneratedFbxFixture fixture = new();
    readonly string root = Directory.CreateTempSubdirectory("turian-catalog-seed-").FullName;

    /// <summary>Creates a project holding the generated FBX and the cube, and enables stage counting.</summary>
    public AssetCatalogSeedTests()
    {
        ImportTiming.SetEnabled(true);
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        var models = Directory.CreateDirectory(Path.Combine(root, "Assets", "Models")).FullName;
        File.Copy(fixture.FbxPath, Path.Combine(models, "scene.fbx"));
        Directory.CreateDirectory(Path.Combine(models, "Textures"));
        foreach (var texture in GeneratedFbxFixture.TextureFiles)
        {
            File.Copy(Path.Combine(fixture.Directory, texture), Path.Combine(models, texture));
        }

        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cube.fbx"), Path.Combine(models, "cube.fbx"));
    }

    string CatalogPath => Path.Combine(root, ".Cache", "assetCatalog.json");

    string SceneSource => Path.Combine(root, "Assets", "Models", "scene.fbx");

    /// <summary>Removes the isolated project and the fixture, and restores the timing state.</summary>
    public void Dispose()
    {
        ImportTiming.SetEnabled(timingWasEnabled);
        fixture.Dispose();
        Directory.Delete(root, true);
    }

    /// <summary>An unchanged project reopened in a new process loads no model and registers no children.</summary>
    [Fact]
    public void UnchangedReopen_LoadsNothingAndRewritesNothing()
    {
        var first = Scan().Database;
        var children = ChildRecords(first);
        var times = children.ToDictionary(static record => record.AssetId,
            static record => File.GetLastWriteTimeUtc(record.ResolveContentPath()));
        Assert.NotEmpty(children);

        var reopened = Scan();

        Assert.Equal(0, reopened.Loads);
        Assert.Equal(0, reopened.ChildCalls);
        Assert.Equal(children.Select(static record => record.AssetId).Order(),
            ChildRecords(reopened.Database).Select(static record => record.AssetId).Order());
        Assert.All(ChildRecords(reopened.Database), record =>
            Assert.Equal(times[record.AssetId], File.GetLastWriteTimeUtc(record.ResolveContentPath())));
    }

    /// <summary>A changed source is imported and indexed again, and nothing else is.</summary>
    [Fact]
    public void ChangedSource_ReindexesThatAssetOnly()
    {
        var first = Scan();
        var cube = ParentRecord(first.Database, "cube.fbx");
        var cubeTimes = ChildRecords(first.Database).Where(record => record.ParentAssetId == cube.AssetId)
            .ToDictionary(static record => record.AssetId, static record => File.GetLastWriteTimeUtc(record.ResolveContentPath()));
        File.AppendAllText(SceneSource, "\n; changed\n");

        var reopened = Scan();

        Assert.Equal(1, reopened.ChildCalls);
        Assert.Equal(1, reopened.Loads);
        Assert.All(cubeTimes, pair =>
            Assert.Equal(pair.Value, File.GetLastWriteTimeUtc(reopened.Database.Assets[pair.Key].ResolveContentPath())));
    }

    /// <summary>Edited import settings reimport the asset even though the catalog seed is valid.</summary>
    [Fact]
    public void ChangedImportSettings_ReimportWithAValidCatalog()
    {
        var source = Path.Combine(root, "Assets", "albedo.dds");
        File.WriteAllBytes(source, DdsFixture.Build("DXT1", 16, 16, 5, 8));
        Scan();
        var texture = Assert.IsType<TextureAsset>(Asset.Load(source + ".meta"));
        var manifestFile = Path.Combine(root, ".Cache", "Assets", "by-guid", texture.Id.ToString("N"), "import.json");
        var importedAt = Serializer.Load<ImportedAssetManifest>(manifestFile)!.ImportedAtUtc;
        texture.ImportSettings.MaxResolution = 4;
        Serializer.Save(source + ".meta", texture);

        var reopened = Scan();

        Assert.NotEqual(importedAt, Serializer.Load<ImportedAssetManifest>(manifestFile)!.ImportedAtUtc);
        Assert.Equal(1, reopened.ChildCalls);
    }

    /// <summary>A damaged catalog logs a warning and falls back to a full reindex that rewrites it.</summary>
    [Fact]
    public void CorruptCatalog_WarnsAndReindexesEverything()
    {
        var first = Scan();
        var expected = ChildRecords(first.Database).Select(static record => record.AssetId).Order().ToArray();
        File.WriteAllBytes(CatalogPath, [0x7B, 0xFF, 0x00, 0x01, 0x02]);
        var logger = Substitute.For<ILogger>();

        var reopened = Scan(logger);

        Assert.True(Logged(logger, LogLevel.Warning) > 0);
        Assert.Equal(TopLevelCount(first.Database), reopened.ChildCalls);
        AssertConsistent(expected);
    }

    /// <summary>A catalog of another format version is not used for the seed, and every asset is indexed again.</summary>
    [Fact]
    public void CatalogOfAnotherVersion_IsNotUsedAndReindexesEverything()
    {
        var first = Scan();
        var expected = ChildRecords(first.Database).Select(static record => record.AssetId).Order().ToArray();
        var catalog = JsonSerializer.Deserialize(File.ReadAllText(CatalogPath), AssetCatalogJsonContext.Default.AssetCatalog)!;
        catalog.Version = AssetCatalog.CurrentVersion + 1;
        File.WriteAllText(CatalogPath, JsonSerializer.Serialize(catalog, AssetCatalogJsonContext.Default.AssetCatalog));
        var logger = Substitute.For<ILogger>();

        var reopened = Scan(logger);

        Assert.True(Logged(logger, LogLevel.Warning) > 0);
        Assert.Equal(TopLevelCount(first.Database), reopened.ChildCalls);
        AssertConsistent(expected);
    }

    /// <summary>The records of a catalog of another format version never reach the database or the rewritten catalog.</summary>
    [Fact]
    public void CatalogOfAnotherVersion_ContributesNoRecords()
    {
        var first = Scan();
        var cube = ParentRecord(first.Database, "cube.fbx");
        var template = ChildRecords(first.Database).First(record => record.ParentAssetId == cube.AssetId);
        var bogus = new AssetRecord
        {
            AssetId = Guid.NewGuid(),
            AssetTypeName = template.AssetTypeName,
            SourceRelativePath = template.SourceRelativePath,
            ImportedRelativePath = template.ImportedRelativePath,
            StorageKind = template.StorageKind,
        };
        var catalog = JsonSerializer.Deserialize(File.ReadAllText(CatalogPath), AssetCatalogJsonContext.Default.AssetCatalog)!;
        catalog.Version = AssetCatalog.CurrentVersion + 1;
        catalog.Records.Add(bogus);
        File.WriteAllText(CatalogPath, JsonSerializer.Serialize(catalog, AssetCatalogJsonContext.Default.AssetCatalog));

        var reopened = Scan();

        Assert.DoesNotContain(bogus.AssetId, reopened.Database.Assets.Keys);
        Assert.DoesNotContain(bogus.AssetId.ToString(), File.ReadAllText(CatalogPath), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A missing catalog is logged as information and every asset is indexed again.</summary>
    [Fact]
    public void MissingCatalog_ReindexesEverything()
    {
        var first = Scan();
        var expected = ChildRecords(first.Database).Select(static record => record.AssetId).Order().ToArray();
        File.Delete(CatalogPath);
        var logger = Substitute.For<ILogger>();

        var reopened = Scan(logger);

        Assert.True(Logged(logger, LogLevel.Information) > 0);
        Assert.Equal(0, Logged(logger, LogLevel.Warning));
        Assert.Equal(TopLevelCount(first.Database), reopened.ChildCalls);
        AssertConsistent(expected);
    }

    /// <summary>A deleted child content file is restored by indexing only the asset that owns it.</summary>
    [Fact]
    public void DeletedChildContent_RepairsThatAsset()
    {
        var first = Scan();
        var child = ChildRecords(first.Database).First(static record => record.AssetTypeName == typeof(Prefab).FullName);
        var content = child.ResolveContentPath();
        File.Delete(content);

        var reopened = Scan();

        Assert.Equal(1, reopened.ChildCalls);
        Assert.True(File.Exists(content));
        Assert.True(reopened.Database.Assets.ContainsKey(child.AssetId));
    }

    /// <summary>A database a caller already loaded is not loaded again, so its records stay as they were.</summary>
    [Fact]
    public void PreloadedDatabase_IsNotLoadedAgain()
    {
        Scan();
        var database = new AssetDatabase();
        database.LoadCatalogFromProject(root);
        File.WriteAllBytes(CatalogPath, [0x7B]);
        var logger = Substitute.For<ILogger>();

        var reopened = Scan(logger, database);

        Assert.Equal(0, reopened.ChildCalls);
        Assert.Equal(0, Logged(logger, LogLevel.Warning));
    }

    static int Logged(ILogger logger, LogLevel level) => logger.ReceivedCalls().Count(call =>
        call.GetMethodInfo().Name == nameof(ILogger.Log) && (LogLevel)call.GetArguments()[0]! == level);

    static AssetRecord[] ChildRecords(AssetDatabase database) =>
        [.. database.GetAssetsSnapshot().Where(static record => record.ParentAssetId != Guid.Empty)];

    static int TopLevelCount(AssetDatabase database) =>
        database.GetAssetsSnapshot().Count(static record => record.ParentAssetId == Guid.Empty);

    static AssetRecord ParentRecord(AssetDatabase database, string fileName) => database.GetAssetsSnapshot().Single(
        record => record.ParentAssetId == Guid.Empty && record.SourceRelativePath.EndsWith(fileName, StringComparison.Ordinal));

    void AssertConsistent(Guid[] expected)
    {
        var database = new AssetDatabase();
        Assert.Equal(AssetCatalogLoadStatus.Loaded, database.LoadCatalogFromProject(root));
        var children = ChildRecords(database);
        Assert.Equal(expected, children.Select(static record => record.AssetId).Order());
        Assert.All(children, static record => Assert.True(File.Exists(record.ResolveContentPath())));
    }

    (AssetDatabase Database, int ChildCalls, int Loads) Scan(ILogger? logger = null, AssetDatabase? database = null)
    {
        var childBefore = ImportTiming.CallsOnThisThread(ChildStage);
        var loadBefore = ImportTiming.CallsOnThisThread(LoadStage);
        database ??= new AssetDatabase();
        var settings = new SettingsService();
        using var importer = new AssetImporter(logger ?? NullLogger.Instance, database, settings);
        settings.Set(new AppSettings { ProjectAbsoluteDir = root });
        importer.StartMonitoring();
        importer.StopMonitoring();
        return (database, ImportTiming.CallsOnThisThread(ChildStage) - childBefore,
            ImportTiming.CallsOnThisThread(LoadStage) - loadBefore);
    }
}
