namespace Turian.Tests;

/// <summary>Patch generation and explicitly selected runtime mounts.</summary>
[Collection(SerialTests.Name)]
public sealed class BuildPatchGeneratorTests : IDisposable
{
    [TypeId("a5afc593-2523-42a5-98aa-6f9e843c858f")]
    sealed class PatchData : DataAsset
    {
        public int Value { get; [UsedImplicitly] set; }
    }

    const string contentKey = "patch test";

    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-patch-{Guid.NewGuid():N}");
    readonly Guid changed = Guid.NewGuid();
    readonly Guid added = Guid.NewGuid();
    readonly Guid stable = Guid.NewGuid();

    /// <summary>Creates separate release roots.</summary>
    public BuildPatchGeneratorTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "base"));
        Directory.CreateDirectory(Path.Combine(root, "current"));
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>An encrypted patch carries the catalog of what it changes and adds, and loads in a fresh session.</summary>
    [Fact]
    public async Task PatchLoadsChangedAndAddedThroughRuntime()
    {
        var baseline = Release("base", (changed, 1), (stable, 3));
        var current = Release("current", (changed, 2), (stable, 3), (added, 4));
        var output = Path.Combine(root, "patch.oap");
        Assert.Equal(2, BuildPatchGenerator.Generate(baseline, Path.Combine(root, "base"), current,
            Path.Combine(root, "current"), output));
        using (var patch = OapReader.OpenFile(output))
        {
            Assert.Equal(3, patch.Entries.Count);
            Assert.All(patch.Entries, static entry => Assert.Equal(OapEncryption.ChaCha20, entry.Encryption));
            Assert.Null(patch.FindById(stable));
        }

        var content = new MemoryContentDirectory();
        content.Add("Content/game.oap", File.ReadAllBytes(Path.Combine(root, "base", "game.oap")));
        content.Add("Content/patch.oap", File.ReadAllBytes(output));
        content.Add("Content/overlays/unselected.oap", [1, 2, 3]);
        string[] selected = ["Content/game.oap", "Content/patch.oap"];
        try
        {
            OapRuntimeKey.SetPassphrase(contentKey);
            var database = new AssetDatabase();
            database.LoadRuntimeCatalog(content, selected);
            using var mounts = OapMountSet.ForPackages(content, selected);
            var loader = new RuntimeAssetLoader(database, "Content/game.oap", mounts);
            Assert.Equal(2, (await loader.LoadContentAsync<PatchData>(changed))!.Value);
            Assert.Equal(4, (await loader.LoadContentAsync<PatchData>(added))!.Value);
            Assert.Equal(3, (await loader.LoadContentAsync<PatchData>(stable))!.Value);
        }
        finally
        {
            OapRuntimeKey.Set(null);
        }
    }

    /// <summary>Missing project edges and unsupported deletions prevent patch publication.</summary>
    [Fact]
    public void RejectsMissingReferencesAndDeletions()
    {
        var baseline = Release("base", (changed, 1), (stable, 3));
        var current = Release("current", (changed, 2), (stable, 3));
        current.Assets.Single(asset => asset.Id == changed).DirectDependencies.Add(added);
        var output = Path.Combine(root, "patch.oap");
        Assert.Throws<InvalidDataException>(() => BuildPatchGenerator.Generate(baseline, Path.Combine(root, "base"),
            current, Path.Combine(root, "current"), output));
        Assert.False(File.Exists(output));
        current = Release("current", (changed, 2));
        Assert.Throws<NotSupportedException>(() => BuildPatchGenerator.Generate(baseline, Path.Combine(root, "base"),
            current, Path.Combine(root, "current"), output));
        Assert.False(File.Exists(output));
    }

    BuildManifest Release(string folder, params (Guid Id, int Value)[] items)
    {
        var writer = new OapWriter();
        writer.SetKey(OapCrypto.DeriveKey(contentKey));
        var manifest = new BuildManifest
        {
            ContentKey = contentKey,
            Packages = [new BuildManifestPackage { PackageId = "game", FileName = "game.oap" }]
        };
        var catalog = new RuntimeCatalog();
        var type = TypeRegistry.GetIdOrThrow(typeof(PatchData));
        foreach (var (id, value) in items)
        {
            var bytes = Encoding.UTF8.GetBytes($$"""{ "__TypeId": "{{type}}", "Id": "{{id}}", "Value": {{value}} }""");
            writer.Add(id, bytes, encryption: OapEncryption.ChaCha20);
            manifest.Assets.Add(new BuildManifestAsset
            {
                Id = id,
                ContentDigest = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                Packages = ["game"]
            });
            catalog.Add(new AssetRecord
            {
                AssetId = id,
                AssetTypeName = typeof(DataAssetAsset).FullName!,
                DataAssetPayloadTypeId = type,
            }, $"Assets/{id:N}.dataasset");
        }
        writer.Add(RuntimeCatalog.EntryId, catalog.ToBytes(), encryption: OapEncryption.ChaCha20);
        writer.SetManifest("""{"name":"game"}""");
        writer.WriteToFile(Path.Combine(root, folder, "game.oap"));
        return manifest;
    }
}
