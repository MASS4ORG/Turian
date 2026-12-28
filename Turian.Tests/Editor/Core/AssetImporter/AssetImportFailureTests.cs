namespace Turian.Tests;

/// <summary>Checks that converter failures preserve asset identity and do not stop a project scan.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetImportFailureTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-import-failure-").FullName;

    /// <summary>Opts the project out of the renderer brick, whose packages every scan would otherwise restore.</summary>
    public AssetImportFailureTests() => ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>An unexpected converter exception leaves valid metadata byte-identical while other assets import.</summary>
    [Fact]
    public void ManagedConverterFailurePreservesMetadataAndContinuesScanning()
    {
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var failingSource = Path.Combine(assets, "model.failed-model");
        File.WriteAllText(failingSource, "source");
        var model = new ModelImportAsset { Id = Guid.NewGuid(), RelativePath = "Assets/" + Path.GetFileName(failingSource) };
        Serializer.Save(failingSource + ".meta", model);
        File.AppendAllText(failingSource + ".meta", "\n");
        var metadata = File.ReadAllBytes(failingSource + ".meta");
        var healthySource = Path.Combine(assets, "healthy.txt");
        File.WriteAllText(healthySource, "healthy");
        var database = new AssetDatabase();
        using var importer = new AssetImporter(NullLogger.Instance, database, new SettingsService());

        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(metadata, File.ReadAllBytes(failingSource + ".meta"));
        Assert.Equal(model.Id, Asset.Load(failingSource + ".meta")!.Id);
        var healthy = database.GetAssetsSnapshot().Single(static record => record.SourceRelativePath.EndsWith("healthy.txt"));
        Assert.Equal("healthy", File.ReadAllText(healthy.ResolveContentPath()));
        Assert.True(File.Exists(Path.Combine(root, ".Cache", "assetCatalog.json")));
    }

    /// <summary>Cancellation stops the scan without being treated as malformed metadata.</summary>
    [Fact]
    public void CanceledImportPreservesMetadataAndStopsScanning()
    {
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var source = Path.Combine(assets, "model.failed-model");
        File.WriteAllText(source, "cancel");
        Serializer.Save(source + ".meta", new ModelImportAsset { RelativePath = "Assets/" + Path.GetFileName(source) });
        File.AppendAllText(source + ".meta", "\n");
        var metadata = File.ReadAllBytes(source + ".meta");
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), new SettingsService());

        Assert.Throws<OperationCanceledException>(() => importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(metadata, File.ReadAllBytes(source + ".meta"));
    }

    /// <summary>A malformed metadata document is repaired independently of managed converter failures.</summary>
    [Fact]
    public void MalformedMetadataIsRepairedForHealthySource()
    {
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var source = Path.Combine(assets, "healthy.txt");
        File.WriteAllText(source, "healthy");
        File.WriteAllText(source + ".meta", "{");
        var database = new AssetDatabase();
        using var importer = new AssetImporter(NullLogger.Instance, database, new SettingsService());

        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);

        var metadata = Assert.IsType<Asset>(Asset.Load(source + ".meta"));
        Assert.Equal("healthy", File.ReadAllText(database.Assets[metadata.Id].ResolveContentPath()));
    }

    /// <summary>A meta whose asset code throws while it loads is kept byte-identical, so its id keeps resolving.</summary>
    [Fact]
    public void MetaThatFailsInAssetCodeIsKeptWithItsId()
    {
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var source = Path.Combine(assets, "broken.txt");
        File.WriteAllText(source, "broken");
        File.WriteAllText(source + ".meta",
            $$"""{ "__TypeId": "{{SetterFailsOnLoadAsset.TypeIdText}}", "Id": "{{Guid.NewGuid():D}}", "Trigger": "x" }""");
        var metadata = File.ReadAllBytes(source + ".meta");
        TypeRegistry.ScanAssembly(typeof(SetterFailsOnLoadAsset).Assembly);
        using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), new SettingsService());

        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(metadata, File.ReadAllBytes(source + ".meta"));
    }

    /// <summary>An asset type whose setter throws while its metadata loads, as a bug in user code can.</summary>
    [TypeId("6b1e3c0a-2f4d-4e8b-9a7c-5d3f1e2b4a60")]
    public sealed class SetterFailsOnLoadAsset : Asset
    {
        /// <summary>The id the metadata names this type by.</summary>
        public const string TypeIdText = "6b1e3c0a-2f4d-4e8b-9a7c-5d3f1e2b4a60";

        /// <summary>Throws whenever metadata sets it.</summary>
        public string Trigger
        {
            get => string.Empty;
            set => throw new InvalidOperationException("Setter bug");
        }
    }

    /// <summary>A test importer that reports an ordinary managed converter failure.</summary>
    public sealed class FailingModelImporter : IAssetImporter
    {
        /// <inheritdoc/>
        public bool IsValid(string filePath) => filePath.EndsWith(".failed-model", StringComparison.Ordinal);

        /// <inheritdoc/>
        public Asset CreateAsset(string filePath) => new ModelImportAsset { RelativePath = filePath };

        /// <inheritdoc/>
        public IReadOnlyList<string> ImportToCache(Asset asset, string sourcePath, string importDirectory)
        {
            if (File.ReadAllText(sourcePath) == "cancel")
            {
                throw new OperationCanceledException();
            }

            throw new NullReferenceException("Converter could not read the model scene.");
        }
    }
}
