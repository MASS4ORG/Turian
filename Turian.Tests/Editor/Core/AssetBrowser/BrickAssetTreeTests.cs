namespace Turian.Tests;

/// <summary>Brick browser sources retain ids and distinguish installed sources from writable forks.</summary>
public sealed class BrickAssetTreeTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-brick-tree-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Store content is read-only, embedded content is writable, and payload folders are hidden.</summary>
    [Fact]
    public void ScanIncludesImportableAssetsWithStableIds()
    {
        var project = Path.Combine(root, "game");
        var installed = BrickService.New(root, "user.mateo.installed");
        var embedded = BrickService.New(Path.Combine(project, "Bricks"), "user.mateo.embedded");
        Directory.CreateDirectory(Path.Combine(installed, "Precast~"));
        File.WriteAllText(Path.Combine(installed, "Precast~", "Hidden.cs"), "class Hidden {}");
        var files = new AssetFileSystem(new SettingsService(), assetImporter: null!);
        var packages = new[]
        {
            Package(installed, PackageOrigin.Git),
            Package(embedded, PackageOrigin.Embedded),
        };

        var tree = new BrickAssetTree(files);
        var entries = tree.Scan(project, packages);

        Assert.DoesNotContain(entries, entry => entry.AbsolutePath.Contains("Precast~", StringComparison.Ordinal));
        var source = Assert.Single(entries, entry => !entry.IsDirectory &&
            entry.AbsolutePath.EndsWith("InstalledComponent.cs", StringComparison.Ordinal));
        Assert.True(source.IsReadOnly);
        var manifest = PackageManifest.Load(installed, ["turian"]);
        Assert.Equal(manifest.DisplayName ?? manifest.Name, tree.DisplayName(installed));
        Assert.Equal(Asset.Load(source.AbsolutePath + ".meta")!.Id, source.AssetMetadata!.Id);
        Assert.All(entries.Where(entry => entry.AbsolutePath.StartsWith(embedded, StringComparison.Ordinal)),
            entry => Assert.False(entry.IsReadOnly));
    }

    static ResolvedPackage Package(string path, PackageOrigin origin)
    {
        var manifest = PackageManifest.Load(path, ["turian"]);
        return new ResolvedPackage(manifest.Name, manifest, path, origin, "file:" + path,
            null, null, 1, false);
    }
}
