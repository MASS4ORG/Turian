namespace Turian.Tests;

/// <summary>Checks that a scan types a meta saved before its file had an importer.</summary>
[Collection(SerialTests.Name)]
public sealed class UntypedMetaUpgradeTests : IDisposable
{
    static readonly Guid Id = Guid.Parse("1b9d6a40-3c2e-4a57-8f10-6e4d2c9b7a35");

    readonly string root = Directory.CreateTempSubdirectory("turian-untyped-").FullName;
    readonly AssetDatabase database = new();
    readonly SettingsService settings = new();
    readonly string project;
    readonly string assets;

    /// <summary>Creates an empty project.</summary>
    public UntypedMetaUpgradeTests()
    {
        project = Path.Combine(root, "project");
        assets = Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName;
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(root, recursive: true);

    static string WriteUntyped(string folder)
    {
        var source = Path.Combine(folder, "Level.prefab");
        File.WriteAllText(source, Serializer.Serialize(new Node { Name = "Level" }));
        File.WriteAllText(source + ".meta", Serializer.Serialize(new Asset { Id = Id }));
        return source;
    }

    void Scan()
    {
        settings.Set(new AppSettings { Title = "Game", ProjectAbsoluteDir = project });
        using var importer = new AssetImporter(NullLogger.Instance, database, settings);
        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>The meta is saved as its importer's type and keeps its id.</summary>
    [Fact]
    public void AScanUpgradesAnUntypedMetaAndKeepsItsId()
    {
        var source = WriteUntyped(assets);

        Scan();

        Assert.Equal(Id, Assert.IsType<Prefab>(Asset.Load(source + ".meta")).Id);
        Assert.True(database.TryGetAsset(Id, out var record));
        Assert.Equal(typeof(Prefab).FullName, record!.AssetTypeName);
    }

    /// <summary>An import made by an older importer version is redone by the next scan.</summary>
    [Fact]
    public void AnOlderImporterVersionIsImportedAgain()
    {
        var source = WriteUntyped(assets);
        Scan();
        var manifestPath = Path.Combine(AssetImporter.ImportDirectoryOf(project, Id), AssetImporter.ImportManifestFileName);
        var manifest = Serializer.Load<ImportedAssetManifest>(manifestPath)!;
        var current = manifest.ImporterVersion;
        manifest.ImporterVersion = current - 1;
        Serializer.Save(manifestPath, manifest);

        Scan();

        Assert.Equal(current, Serializer.Load<ImportedAssetManifest>(manifestPath)!.ImporterVersion);
        Assert.True(File.Exists(source));
    }
}
