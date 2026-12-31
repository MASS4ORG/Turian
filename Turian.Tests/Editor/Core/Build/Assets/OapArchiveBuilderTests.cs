namespace Turian.Tests;

/// <summary>Tests for <see cref="OapArchiveBuilder"/> packing a project's imported cache.</summary>
[Collection(SerialTests.Name)]
public sealed class OapArchiveBuilderTests : IDisposable
{
    /// <summary>Delivery planning and actual archives agree on selection, duplication and catalog paths.</summary>
    [Fact]
    public void DeliveryBuildMatchesInventoryPlanAndCatalog()
    {
        var first = AddCachedAsset("Assets/first.bin", "one.bin", "Asset", [1, 2, 3]);
        var second = AddCachedAsset("Assets/second.bin", "two.bin", "Asset", [4, 5, 6]);
        var excluded = AddCachedAsset("Assets/unused.bin", "three.bin", "Asset", [7]);
        first.Labels.Add("chosen");
        WriteCatalog(first, second, excluded);
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages =
        [
            new BuildPackageDefinition { Id = "a", Labels = ["chosen"], Roots = [second.AssetId] },
            new BuildPackageDefinition { Id = "b", Roots = [second.AssetId] },
        ]
        };
        var options = new OapPackOptions { Delivery = delivery };
        var builder = new OapArchiveBuilder(logger);
        var plan = BuildPackagePlanner.Plan(builder.Inventory(projectRoot, options), delivery, "game");
        var result = builder.Build(projectRoot, Path.Combine(projectRoot, "Export"), options);
        var manifest = result.Manifest!;
        Assert.Contains(excluded.AssetId, plan.ExcludedAssetIds);
        foreach (var package in plan.Packages)
        {
            using var reader = OapReader.OpenFile(Path.Combine(projectRoot, "Export", "Content", package.PackageId + ".oap"));
            Assert.Equal(package.AssetIds.Order(), RuntimeCatalog.Read(reader)!.Assets.Select(static a => a.Id).Order());
            Assert.Equal(package.AssetIds.Count + 1, reader.Count);
            Assert.All(package.AssetIds, id => Assert.NotNull(reader.FindById(id)));
            Assert.Equal(package.AssetIds.Count, manifest.Packages.Single(p => p.PackageId == package.PackageId).AssetCount);
        }
        var game = new AssetDatabase();
        game.LoadRuntimeCatalog(Path.Combine(projectRoot, "Export"));
        Assert.Equal(new[] { first.AssetId, second.AssetId }.Order(), game.Assets.Keys.Order());
        Assert.Equal(["chosen"], game.Assets[first.AssetId].Labels);
        Assert.All(game.Assets.Values, record => Assert.True(File.Exists(Path.Combine(projectRoot, "Export", record.ImportedRelativePath))));
        Assert.Equal(2, manifest.Assets.Single(a => a.Id == second.AssetId).PackageMetrics!.Count);
        delivery.Packages.RemoveAt(1);
        builder.Build(projectRoot, Path.Combine(projectRoot, "Export"), options);
        Assert.False(File.Exists(Path.Combine(projectRoot, "Export", "Content", "b.oap")));
        delivery.Packages.Add(new BuildPackageDefinition { Id = "optional", Role = BuildPackageRole.Expansion });
        Assert.Throws<NotSupportedException>(() => builder.Build(projectRoot, Path.Combine(projectRoot, "Export"), options));
        Assert.True(File.Exists(Path.Combine(projectRoot, "Export.build-manifest.json")));
        Assert.True(File.Exists(Path.Combine(projectRoot, "Export", "Content", "a.oap")));
        delivery.Packages.RemoveAt(1);
        var archive = Path.Combine(projectRoot, "Export", "Content", "a.oap");
        var before = File.ReadAllBytes(archive);
        delivery.Gate = BuildValidationGate.Fail;
        delivery.Budgets.TotalBytes = 1;
        Assert.Throws<InvalidOperationException>(() => builder.Build(projectRoot, Path.Combine(projectRoot, "Export"), options));
        Assert.Equal(before, File.ReadAllBytes(archive));
    }

    readonly string projectRoot =
        Path.Combine(Path.GetTempPath(), $"TurianOapTest_{Guid.NewGuid():N}");

    readonly ILogger logger = Substitute.For<ILogger>();

    /// <summary>Runtime geometry extensions and asset metadata retain their archive type categories.</summary>
    [Theory]
    [InlineData("ModelImportAsset", "primary.GLB", OapAssetType.Mesh)]
    [InlineData("ModelImportAsset", "primary.gltf", OapAssetType.Mesh)]
    [InlineData("MeshAsset", "primary.bin", OapAssetType.Mesh)]
    [InlineData("Asset", "primary.ktx2", OapAssetType.Texture)]
    [InlineData("TextureAsset", "primary.bin", OapAssetType.Texture)]
    [InlineData("MaterialAsset", "primary.bin", OapAssetType.Material)]
    [InlineData("Prefab", "primary.bin", OapAssetType.Prefab)]
    [InlineData("SceneAsset", "primary.bin", OapAssetType.Scene)]
    [InlineData("AudioAsset", "primary.bin", OapAssetType.Audio)]
    [InlineData("SoundAsset", "primary.bin", OapAssetType.Audio)]
    [InlineData("Asset", "primary.bin", OapAssetType.Other)]
    [InlineData("", "primary.bin", OapAssetType.Unknown)]
    public void BuildPackageClassifiesGeometryAndMetadata(string typeName, string artifact, OapAssetType expected)
    {
        var asset = AddCachedAsset("Assets/source", artifact, typeName, [1, 2, 3]);
        WriteCatalog(asset);
        var path = Path.Combine(projectRoot, "types.oap");
        new OapArchiveBuilder(logger).BuildPackage(projectRoot, path);
        Assert.Equal(expected, (OapAssetType)OapReader.OpenFile(path).EntryAt(0).AssetType);
    }

    /// <summary>Ordinary data can fall back to its source while unconverted model sources cannot ship.</summary>
    [Theory]
    [InlineData("Turian.Engine.Core.Asset", true)]
    [InlineData("Turian.Engine.Core.ModelAsset", false)]
    [InlineData("Turian.Editor.Core.ModelAssetMeta", false)]
    [InlineData("Turian.Editor.Core.ModelImportAsset", false)]
    public void BuildPackageSkipsUnconvertedModels(string typeName, bool included)
    {
        Directory.CreateDirectory(Path.Combine(projectRoot, "Assets"));
        File.WriteAllBytes(Path.Combine(projectRoot, "Assets", "source.fbx"), [1, 2, 3]);
        var record = new AssetRecord
        {
            AssetId = Guid.NewGuid(),
            AssetTypeName = typeName,
            SourceRelativePath = "Assets/source.fbx",
        };
        WriteCatalog(record);
        var path = Path.Combine(projectRoot, "source-only.oap");
        var output = new OapArchiveBuilder(logger).BuildPackage(projectRoot, path);
        Assert.Equal(included ? 1 : 0, output.EntryCount);
        Assert.Equal(included, OapReader.OpenFile(path).FindById(record.AssetId).HasValue);
    }

    /// <summary>Every catalog asset is packed and verifies through the reader.</summary>
    [Fact]
    public void BuildPackage_PacksEveryAsset()
    {
        var texture = AddCachedAsset("Assets/hero.png", "primary.pc.ktx2", "Turian.Engine.Core.TextureAsset",
            [1, 2, 3, 4, 5]);
        var mesh = AddCachedAsset("Assets/ship.glb", "primary.glb", "Turian.Engine.Core.MeshAsset",
            [.. Enumerable.Repeat((byte)0xAB, 300)]);
        WriteCatalog(texture, mesh);

        var outputPath = Path.Combine(projectRoot, "out.oap");
        var result = new OapArchiveBuilder(logger).BuildPackage(projectRoot, outputPath);

        Assert.Equal(2, result.EntryCount);
        Assert.Null(RuntimeCatalog.Read(OapReader.OpenFile(outputPath)));

        var reader = OapReader.OpenFile(outputPath);
        Assert.Equal(2, reader.Count);

        var textureEntry = reader.FindById(texture.AssetId);
        Assert.NotNull(textureEntry);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, reader.ReadAsset(textureEntry.Value, verify: true));
        Assert.Equal(OapAssetType.Texture, (OapAssetType)textureEntry.Value.AssetType);

        var meshEntry = reader.FindById(mesh.AssetId);
        Assert.NotNull(meshEntry);
        Assert.Equal(OapAssetType.Mesh, (OapAssetType)meshEntry.Value.AssetType);
    }

    /// <summary>Source-code records are never packed.</summary>
    [Fact]
    public void BuildPackage_SkipsSourceCodeRecords()
    {
        var asset = AddCachedAsset("Assets/hero.png", "primary.bin", "Turian.Engine.Core.TextureAsset", [.. "\t\t\t"u8]);
        var script = new AssetRecord
        {
            AssetId = Guid.NewGuid(),
            SourceRelativePath = "Assets/Player.cs",
            ImportedRelativePath = "Assets/Player.cs",
            AssetTypeName = "UserScript"
        };
        WriteCatalog(asset, script);

        var outputPath = Path.Combine(projectRoot, "out.oap");
        var result = new OapArchiveBuilder(logger).BuildPackage(projectRoot, outputPath);

        Assert.Equal(1, result.EntryCount);
        Assert.Null(OapReader.OpenFile(outputPath).FindById(script.AssetId));
    }

    /// <summary>Editor-only assets stay out of the package without a warning about a missing payload.</summary>
    [Fact]
    public void BuildPackage_SkipsEditorOnlyAssetsQuietly()
    {
        var source = AddCachedAsset("Assets/land.terrain", "primary.bin", "Turian.Engine.Core.Asset", [1]);
        source.Labels.Add(OapArchiveBuilder.EditorOnlyAssetLabel);
        WriteCatalog(source);

        var result = new OapArchiveBuilder(logger).BuildPackage(projectRoot, Path.Combine(projectRoot, "out.oap"));

        Assert.Equal(0, result.EntryCount);
        Assert.DoesNotContain(logger.ReceivedCalls(), static call => call.GetArguments() is [LogLevel.Warning, ..]);
    }

    /// <summary>The <c>Build</c> form writes a runtime catalog whose records target the package.</summary>
    [Fact]
    public void Build_WritesRuntimeCatalogWithOapStorageKind()
    {
        var asset = AddCachedAsset("Assets/hero.png", "primary.bin", "Turian.Engine.Core.TextureAsset", [1, 1, 1]);
        asset.DataAssetPayloadTypeId = Guid.NewGuid();
        WriteCatalog(asset);

        var outputRoot = Path.Combine(projectRoot, "Export");
        var result = new OapArchiveBuilder(logger).Build(projectRoot, outputRoot, new OapPackOptions { Name = "game" });

        Assert.True(File.Exists(result.OapFilePath));
        Assert.True(File.Exists(outputRoot + ".build-manifest.json"));
        Assert.False(File.Exists(Path.Combine(outputRoot, "build-manifest.json")));
        Assert.EndsWith(Path.Combine("Content", "game.oap"), result.OapFilePath, StringComparison.Ordinal);

        var runtime = new AssetDatabase();
        runtime.LoadRuntimeCatalog(outputRoot);
        var record = Assert.Single(runtime.Assets.Values);
        Assert.Equal(AssetStorageKind.Oap, record.StorageKind);
        Assert.Equal(asset.DataAssetPayloadTypeId, record.DataAssetPayloadTypeId);
        Assert.Equal("Content/game.oap", record.ImportedRelativePath);
    }

    /// <summary>
    /// An export names no file or folder of the project or the build machine, in clear or once decrypted, and removes
    /// the readable catalog of an earlier version; the game still finds assets by path.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportShipsNoPaths(bool delivery)
    {
        var menu = AddCachedAsset("Assets/UI/menu.ui", "menu.bin", "Document", [1, 1, 1]);
        var sheet = AddCachedAsset("Assets/UI/menu.pss", "sheet.bin", "Sheet", [2, 2, 2]);
        var sound = AddCachedAsset("Assets/Sounds/hit.wav", "hit.bin", "Sound", [3, 3, 3]);
        var part = AddCachedAsset("Assets/UI/menu.ui", "part.bin", "Part", [4, 4, 4]);
        part.ParentAssetId = menu.AssetId;
        WriteCatalog(menu, sheet, sound, part);
        var output = Path.Combine(projectRoot, "Export");
        Directory.CreateDirectory(Path.Combine(output, "Content"));
        File.WriteAllText(Path.Combine(output, "Content", "assetCatalog.json"), projectRoot);

        var result = new OapArchiveBuilder(logger).Build(projectRoot, output, new OapPackOptions
        {
            Name = "game",
            Passphrase = "sealed",
            Delivery = delivery ? new BuildDelivery { LegacyShipUntracked = true } : null,
        });

        Assert.Equal([result.OapFilePath], Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal("sealed", BuildManifest.Load(output + ".build-manifest.json").ContentKey);
        var secrets = new[] { projectRoot, ".Cache", "by-guid", "menu", "Sounds", "Turian" };
        var shipped = Encoding.Latin1.GetString(File.ReadAllBytes(result.OapFilePath));
        using (var reader = OapReader.OpenFile(result.OapFilePath))
        {
            Assert.All(reader.Entries, static entry => Assert.Equal(OapEncryption.ChaCha20, entry.Encryption));
            Assert.Throws<OapKeyRequiredException>(() => RuntimeCatalog.Read(reader));
            reader.SetKey(OapCrypto.DeriveKey("sealed"));
            shipped += Encoding.UTF8.GetString(reader.ReadAsset(reader.FindById(RuntimeCatalog.EntryId)!.Value));
        }

        Assert.All(secrets, secret => Assert.DoesNotContain(secret, shipped, StringComparison.OrdinalIgnoreCase));
        try
        {
            OapRuntimeKey.SetPassphrase("sealed");
            var game = new AssetDatabase();
            game.LoadRuntimeCatalog(output);
            Assert.Equal(menu.AssetId, game.FindByPath("assets\\ui\\MENU.ui")!.AssetId);
            Assert.Equal(sheet.AssetId, game.FindBeside(menu.AssetId, "menu.pss")!.AssetId);
            Assert.Null(game.FindByPath("menu.pss"));
            Assert.Null(game.FindBeside(sound.AssetId, "menu.pss"));
            Assert.Equal(".wav", game.Assets[sound.AssetId].SourceRelativePath);
            Assert.True(game.TryGetAssetProvider(sound.AssetId, out var provider));
            using var stream = provider!.GetAssetStream();
            Assert.Equal(3, stream.ReadByte());
        }
        finally
        {
            OapRuntimeKey.Set(null);
        }
    }

    /// <summary>An encrypted package cannot be read without the passphrase, and can with it.</summary>
    [Fact]
    public void BuildPackage_WithPassphrase_EncryptsEveryAsset()
    {
        var asset = AddCachedAsset("Assets/level.dat", "primary.bin", "LevelData",
            [.. Enumerable.Repeat((byte)0x7F, 128)]);
        WriteCatalog(asset);

        var outputPath = Path.Combine(projectRoot, "secret.oap");
        new OapArchiveBuilder(logger).BuildPackage(
            projectRoot, outputPath, new OapPackOptions { Passphrase = "hunter2" });

        var reader = OapReader.OpenFile(outputPath);
        var entry = reader.EntryAt(0);
        Assert.Equal(OapEncryption.ChaCha20, entry.Encryption);
        Assert.Throws<OapKeyRequiredException>(() => reader.ReadAsset(entry));

        reader.SetKey(OapCrypto.DeriveKey("hunter2"));
        Assert.Equal(Enumerable.Repeat((byte)0x7F, 128).ToArray(), reader.ReadAsset(entry));
    }

    /// <summary>
    /// Packages default to Zstandard and aligned blobs; large audio and custom types are chunked for streaming, and children are
    /// written right after their parent.
    /// </summary>
    [Fact]
    public void BuildPackage_ChunksLargeStreamedAssetsAndGroupsChildrenWithTheirParent()
    {
        var music = AddCachedAsset("Assets/music.wav", "primary.bin", "AudioAsset",
            [.. Enumerable.Range(0, 300_000).Select(static i => (byte)(i % 7))]);
        var model = AddCachedAsset("Assets/ship.glb", "primary.glb", "Turian.Engine.Core.MeshAsset",
            [.. Enumerable.Repeat((byte)0x11, 500)]);
        var child = AddCachedAsset("Assets/ship.glb", "child.bin", "MaterialAsset",
            [.. Enumerable.Repeat((byte)0x22, 500)]);
        child.ParentAssetId = model.AssetId;
        var other = AddCachedAsset("Assets/other.txt", "primary.bin", "Asset", [.. Enumerable.Repeat((byte)0x33, 500)]);
        byte[] landBytes = [.. Enumerable.Range(0, 300_000).Select(static i => (byte)(i % 11))];
        var land = AddCachedAsset("Assets/land.bake", "primary.bin", "Turian.Terrain.TerrainBakeAsset", landBytes);
        WriteCatalog(music, model, child, other, land);

        var outputPath = Path.Combine(projectRoot, "stream.oap");
        new OapArchiveBuilder(logger).BuildPackage(projectRoot, outputPath,
            new OapPackOptions { StreamingChunkThreshold = 100_000 });

        using var reader = OapReader.OpenFile(outputPath);
        var musicEntry = reader.FindById(music.AssetId)!.Value;
        Assert.True(musicEntry.IsChunked);
        Assert.Equal(OapCompression.Zstd, musicEntry.Compression);
        var landEntry = reader.FindById(land.AssetId)!.Value;
        Assert.True(landEntry.IsChunked);
        using var landStream = reader.OpenAssetStream(landEntry);
        landStream.Position = 200_000;
        Assert.Equal(landBytes[200_000], landStream.ReadByte());
        Assert.All(reader.Entries, entry => Assert.Equal(0ul, entry.DataOffset % 16));
        Assert.Equal(OapCompression.Zstd, reader.FindById(other.AssetId)!.Value.Compression);
        Assert.False(reader.FindById(other.AssetId)!.Value.IsChunked);

        var modelEntry = reader.FindById(model.AssetId)!.Value;
        var childEntry = reader.FindById(child.AssetId)!.Value;
        var between = reader.Entries.Where(e =>
            e.DataOffset > modelEntry.DataOffset && e.DataOffset < childEntry.DataOffset);
        Assert.True(childEntry.DataOffset > modelEntry.DataOffset);
        Assert.Empty(between);
    }

    /// <summary>Packing fails clearly without a project folder or without an imported asset cache.</summary>
    [Fact]
    public void BuildPackage_RequiresProjectAndImportedCache()
    {
        var builder = new OapArchiveBuilder(logger);
        var output = Path.Combine(projectRoot, "out.oap");

        Assert.Throws<DirectoryNotFoundException>(() => builder.BuildPackage(projectRoot, output));
        Directory.CreateDirectory(projectRoot);
        Assert.Throws<FileNotFoundException>(() => builder.BuildPackage(projectRoot, output));
    }

    /// <summary>The sidecar reflects actual index sizes, references, roots and deterministic ordering.</summary>
    [Fact]
    public void BuildPackageWritesDeterministicManifestWithPackageAndProjectEdges()
    {
        var root = AddCachedAsset("Assets/root.prefab", "root.json", "Prefab", [1, 2, 3]);
        var child = AddCachedAsset("Assets/child.prefab", "child.json", "Prefab", [4, 5, 6]);
        var missing = Guid.NewGuid();
        var unpacked = new AssetRecord { AssetId = Guid.NewGuid(), SourceRelativePath = "Assets/missing.prefab" };
        child.ParentAssetId = root.AssetId;
        Directory.CreateDirectory(Path.Combine(projectRoot, "Assets"));
        File.WriteAllText(Path.Combine(projectRoot, root.SourceRelativePath),
            $$"""{ "Next": { "AssetId": "{{child.AssetId}}" }, "Missing": { "$ref": "{{missing}}" } }""");
        WriteCatalog(child, unpacked, root);
        var path = Path.Combine(projectRoot, "game.oap");
        var options = new OapPackOptions { Name = "game", Passphrase = "test" };
        options.StartupRoots.Add(root.AssetId);
        var builder = new OapArchiveBuilder(logger);
        builder.BuildPackage(projectRoot, path, options);
        var manifestPath = Path.ChangeExtension(path, ".build-manifest.json");
        var first = File.ReadAllBytes(manifestPath);
        var manifest = BuildManifest.Load(manifestPath);
        using (var reader = OapReader.OpenFile(path))
        {
            var package = Assert.Single(manifest.Packages);
            Assert.Equal(new FileInfo(path).Length, package.TotalPackagedBytes);
            Assert.Equal(reader.Count, package.AssetCount);
            var actual = Assert.Single(manifest.Assets, a => a.Id == root.AssetId);
            var entry = reader.FindById(root.AssetId)!.Value;
            Assert.Equal((long)entry.StoredSize, actual.PackagedBytes);
            Assert.Equal(entry.ContentCrc32, actual.Crc32);
            Assert.True(actual.Encrypted);
            var expectedDigest = SHA256.HashData([1, 2, 3]);
            Assert.Equal(Convert.ToHexStringLower(expectedDigest), actual.ContentDigest);
            Assert.Equal(new[] { child.AssetId }, actual.OapDependencies);
            Assert.Contains(child.AssetId, actual.DirectDependencies);
            Assert.Contains(missing, actual.DirectDependencies);
            var dependency = Assert.Single(manifest.Assets, a => a.Id == child.AssetId);
            Assert.Equal(BuildIncludeReason.DependencyOf, dependency.Reason);
            Assert.Equal(new[] { root.AssetId, child.AssetId }, dependency.WitnessPath);
            Assert.Contains(root.AssetId, dependency.DirectDependents);
            Assert.Empty(Assert.Single(manifest.Assets, a => a.Id == unpacked.AssetId).Packages);
        }
        builder.BuildPackage(projectRoot, path, options);
        Assert.Equal(first, File.ReadAllBytes(manifestPath));
    }

    /// <summary>Any mention of an asset in a text source is a reference, and code keeps what it names.</summary>
    [Fact]
    public void ManifestFindsReferencesInTextAndScripts()
    {
        var scene = AddCachedAsset("Assets/scene.prefab", "scene.json", "Prefab", "{}"u8.ToArray());
        var material = AddCachedAsset("Assets/a.mat", "a.json", "Material", [1]);
        var marker = AddCachedAsset("Assets/b.prefab", "b.json", "Prefab", [2]);
        var icon = AddCachedAsset("Assets/c.png", "c.bin", "Texture", [3]);
        var coded = AddCachedAsset("Assets/d.mat", "d.json", "Material", [4]);
        var unused = AddCachedAsset("Assets/e.mat", "e.json", "Material", [5]);
        var menu = AddCachedAsset("Assets/menu.ui", "menu.ui", "Document", "<i/>"u8.ToArray());
        var script = AddCachedAsset("Assets/Game.cs", "game.bin", "Script", [6]);
        var idle = AddCachedAsset("Assets/Idle.cs", "idle.bin", "Script", [7]);
        var assembly = AddCachedAsset("Assets/Assembly.dataasset", "assembly.json", "DataAssetAsset", [8]);
        assembly.DataAssetPayloadTypeId = Guid.Parse(AssemblyDefinition.TypeIdValue);
        var sheet = AddCachedAsset("Assets/UI/menu.pss", "menu.pss", "UiStyleSheetAsset", [11]);
        var picture = AddCachedAsset("Assets/UI/logo.png", "logo.bin", "Texture", [12]);
        var table = AddCachedAsset("Assets/pt.l10n.json", "pt.json", "Turian.Engine.Localization.StringTableAsset",
            "{}"u8.ToArray());
        var profile = AddCachedAsset("Assets/Client.dataasset", "profile.json", "DataAssetAsset", [13]);
        profile.DataAssetPayloadTypeId = Guid.Parse(BuildProfile.TypeIdValue);
        menu.SourceRelativePath = "Assets/UI/menu.ui";
        var brick = AddCachedAsset(
            "../../store/org.sample.ui@sha256-0123456789abcdef/Runtime/Font.ttf", "font.bin", "Font", [9]);
        var outside = AddCachedAsset("../../elsewhere/Loose.ttf", "loose.bin", "Font", [10]);
        Directory.CreateDirectory(Path.Combine(projectRoot, "Assets", "UI"));
        File.WriteAllText(Path.Combine(projectRoot, scene.SourceRelativePath),
            $$"""
            { "SceneId": "{{menu.AssetId}}", "Looks": { "park": "{{material.AssetId:N}}" },
              "{{marker.AssetId}}": 1, "Script": "{{script.AssetId}}", "Asm": "{{assembly.AssetId}}" }
            """);
        File.WriteAllText(Path.Combine(projectRoot, menu.SourceRelativePath),
            $"<Style src=\"menu.pss\"/><img src=\"asset://{icon.AssetId}\" image=\"Assets/UI/logo.png\"/>");
        File.WriteAllText(Path.Combine(projectRoot, script.SourceRelativePath),
            $"var a = \"{coded.AssetId}\"; var b = \"{material.AssetId}\";");
        File.WriteAllText(Path.Combine(projectRoot, idle.SourceRelativePath), "class Idle;");
        WriteCatalog(scene, material, marker, icon, coded, unused, menu, script, idle, assembly, brick, outside,
            sheet, picture, table, profile);
        var options = new OapPackOptions { Name = "game" };
        options.StartupRoots.Add(scene.AssetId);
        var path = Path.Combine(projectRoot, "game.oap");

        new OapArchiveBuilder(logger).BuildPackage(projectRoot, path, options);
        var manifest = BuildManifest.Load(Path.ChangeExtension(path, ".build-manifest.json"));
        var assets = manifest.Assets.ToDictionary(static a => a.Id);

        Assert.Equal(BuildIncludeReason.ShippedRoot, assets[table.AssetId].Reason);
        Assert.DoesNotContain(profile.AssetId, assets.Keys);
        Assert.All([menu, material, marker, icon, sheet, picture],
            record => Assert.Equal(BuildIncludeReason.DependencyOf, assets[record.AssetId].Reason));
        Assert.Equal(BuildIncludeReason.ShippedRoot, assets[coded.AssetId].Reason);
        Assert.Equal([script.AssetId, coded.AssetId], assets[coded.AssetId].WitnessPath);
        Assert.Equal(BuildIncludeReason.Untracked, assets[unused.AssetId].Reason);
        Assert.Empty(assets[script.AssetId].Packages);
        Assert.Contains(coded.AssetId, assets[script.AssetId].DirectDependencies);
        Assert.DoesNotContain(idle.AssetId, assets.Keys);
        Assert.DoesNotContain(assembly.AssetId, assets.Keys);
        Assert.DoesNotContain(script.AssetId, assets[scene.AssetId].DirectDependencies);
        Assert.DoesNotContain(assembly.AssetId, assets[scene.AssetId].DirectDependencies);
        Assert.Equal("Packages/org.sample.ui/Runtime/Font.ttf", assets[brick.AssetId].ProjectRelativePath);
        Assert.Equal("Loose.ttf", assets[outside.AssetId].ProjectRelativePath);
        using var reader = OapReader.OpenFile(path);
        Assert.Null(reader.FindById(assembly.AssetId));

        var inventory = new OapArchiveBuilder(logger).Inventory(projectRoot, options);
        Assert.Equal(assets.Keys.Order(), inventory.Assets.Select(static a => a.Id));
        Assert.Empty(inventory.Assets.Single(a => a.Id == script.AssetId).Packages);
    }

    /// <summary>Missing and unsupported schema versions cannot be interpreted as current manifests.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"FormatVersion\":999}")]
    [InlineData("{\"FormatVersion\":1,\"Assets\":null}")]
    public void LoadRejectsInvalidManifest(string json)
    {
        Directory.CreateDirectory(projectRoot);
        var path = Path.Combine(projectRoot, "bad.json");
        File.WriteAllText(path, json);
        Assert.ThrowsAny<Exception>(() => BuildManifest.Load(path));
    }

    AssetRecord AddCachedAsset(string sourceRelative, string artifactName, string typeName, byte[] payload)
    {
        var id = Guid.NewGuid();
        var importDir = Path.Combine(projectRoot, ".Cache", "Assets", "by-guid", id.ToString("N"));
        Directory.CreateDirectory(importDir);
        var artifactPath = Path.Combine(importDir, artifactName);
        File.WriteAllBytes(artifactPath, payload);

        return new AssetRecord
        {
            AssetId = id,
            ProjectRootPath = projectRoot,
            AssetTypeName = typeName,
            SourceRelativePath = sourceRelative,
            MetaRelativePath = sourceRelative + ".meta",
            PrimaryContentKey = AssetRecord.CreatePrimaryContentKey(id),
            ImportedRelativePath = Path.GetRelativePath(projectRoot, artifactPath),
            StorageKind = AssetStorageKind.LooseFile
        };
    }

    void WriteCatalog(params AssetRecord[] records)
    {
        var catalog = new AssetCatalog { Records = [.. records] };
        var path = Path.Combine(projectRoot, ".Cache", "assetCatalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Serializer.Save(path, catalog);
    }

    /// <summary>Removes the temporary project tree.</summary>
    public void Dispose()
    {
        if (Directory.Exists(projectRoot))
        {
            Directory.Delete(projectRoot, recursive: true);
        }
    }
}
