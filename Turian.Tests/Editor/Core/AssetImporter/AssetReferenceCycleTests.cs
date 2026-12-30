namespace Turian.Tests;

/// <summary>Checks that files which reference each other are each imported once.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetReferenceCycleTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-import-cycle-").FullName;

    /// <summary>Opts the project out of the renderer brick, whose packages every scan would otherwise restore.</summary>
    public AssetReferenceCycleTests() => ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Two files that name each other end the import instead of importing each other forever.</summary>
    [Fact]
    public void FilesThatReferenceEachOtherImport()
    {
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        var (first, second) = (Path.Combine(assets, "a.linked"), Path.Combine(assets, "b.linked"));
        File.WriteAllText(first, "b.linked");
        File.WriteAllText(second, "a.linked");
        var database = new AssetDatabase();
        using var importer = new AssetImporter(NullLogger.Instance, database, new SettingsService());

        LinkedImporter.Calls = 0;
        importer.GenerateMetaFiles(assets, cancellationToken: TestContext.Current.CancellationToken);
        Assert.InRange(LinkedImporter.Calls, 2, 4);

        // Both changed on disk before either is imported again, as after a checkout.
        File.WriteAllText(first, "b.linked ");
        File.WriteAllText(second, "a.linked ");
        LinkedImporter.Calls = 0;
        importer.ReimportNow(first);
        Assert.InRange(LinkedImporter.Calls, 2, 4);
        Assert.Equal(2, database.GetAssetsSnapshot().Count(static r => r.SourceRelativePath.EndsWith(".linked")));
    }

    /// <summary>A test importer whose files hold the name of another file they need.</summary>
    public sealed class LinkedImporter : IAssetImporter
    {
        /// <summary>How often a file was asked for its references.</summary>
        public static int Calls { get; set; }

        /// <inheritdoc/>
        public bool IsValid(string filePath) => filePath.EndsWith(".linked", StringComparison.Ordinal);

        /// <inheritdoc/>
        public Asset CreateAsset(string filePath) => new() { RelativePath = filePath };

        /// <inheritdoc/>
        public IReadOnlyList<string> ImportToCache(Asset asset, string sourcePath, string importDirectory)
        {
            File.Copy(sourcePath, Path.Combine(importDirectory, "primary.linked"), overwrite: true);
            return ["primary.linked"];
        }

        /// <inheritdoc/>
        public IEnumerable<Asset> CreateChildAssets(Guid parentId, string sourcePath, IAssetImportContext context)
        {
            // Endless recursion would end the test process, so it is cut off where the assertion sees it.
            if (++Calls < 50)
            {
                context.EnsureAsset(Path.Combine(Path.GetDirectoryName(sourcePath)!, File.ReadAllText(sourcePath).Trim()));
            }

            return [];
        }
    }
}
