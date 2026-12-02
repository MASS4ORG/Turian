namespace Turian.Tests;

/// <summary>Verifies one FBX import loads the file with Assimp once and keeps the converted output unchanged.</summary>
[Collection(SerialTests.Name)]
public sealed class FbxSingleLoadTests : IDisposable
{
    const string LoadStage = "fbx.assimp_load";
    const string GlbLoadStage = "glb.assimp_load";
    static readonly Guid ParentAssetId = Guid.Parse("22222222-3333-4444-8555-666666666666");
    static readonly string CubePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "cube.fbx");

    readonly bool timingWasEnabled = ImportTiming.Enabled;
    readonly GeneratedFbxFixture fixture = new();
    readonly FbxModelImporter importer = new();

    /// <summary>Initializes a new instance of the <see cref="FbxSingleLoadTests"/> class and enables stage counting.</summary>
    public FbxSingleLoadTests() => ImportTiming.SetEnabled(true);

    /// <inheritdoc/>
    public void Dispose()
    {
        ImportTiming.SetEnabled(timingWasEnabled);
        fixture.Dispose();
    }

    sealed class Context : IAssetImportContext
    {
        public Guid EnsureAsset(string absolutePath) =>
            AssetIdFactory.Derive(ParentAssetId, Path.GetFileName(absolutePath));

        public void ConfigureTexture(string absolutePath, bool isSrgb, bool flipGreenChannel)
        {
        }
    }

    static int Loads() => ImportTiming.CallsOnThisThread(LoadStage) + ImportTiming.CallsOnThisThread(GlbLoadStage);

    string Import(string source, string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Directory, name)).FullName;
        return Path.Combine(directory, Assert.Single(importer.ImportToCache(new ModelAsset(), source, directory)));
    }

    string ConvertByPath(string source, string name)
    {
        var path = Path.Combine(fixture.Directory, $"{name}.path.glb");
        AssimpModelConverter.ConvertToGlb(source, path);
        return path;
    }

    /// <summary>The fixture has the hierarchy, shared mesh and two textured materials the tests rely on.</summary>
    [Fact]
    public void GeneratedFixture_HasHierarchyAndTexturedMaterials()
    {
        var children = importer.CreateChildAssets(ParentAssetId, fixture.FbxPath, new Context()).ToList();

        Assert.Equal(2, children.OfType<MaterialAsset>().Count());
        Assert.Equal(4, children.OfType<MeshAsset>().Count());
        Assert.All(children.OfType<MaterialAsset>(), static material => Assert.NotNull(material.BaseColorTexture));
        Assert.All(GeneratedFbxFixture.TextureFiles, texture =>
            Assert.True(File.Exists(Path.Combine(fixture.Directory, texture))));
        Assert.Equal(6, CountNodes(importer.BuildPrefabRoot(ParentAssetId, fixture.FbxPath)));
    }

    static int CountNodes(Node node) => 1 + node.Children.Sum(CountNodes);

    /// <summary>Importing to the cache loads the file with Assimp exactly once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportToCache_LoadsTheFileOnce(bool useCube)
    {
        var before = Loads();
        var glbBefore = ImportTiming.CallsOnThisThread(GlbLoadStage);

        _ = Import(useCube ? CubePath : fixture.FbxPath, "once");

        Assert.Equal(1, Loads() - before);
        Assert.Equal(glbBefore, ImportTiming.CallsOnThisThread(GlbLoadStage));
    }

    /// <summary>The path-based conversion keeps loading the file itself, once.</summary>
    [Fact]
    public void ConvertToGlb_ByPath_LoadsTheFileOnce()
    {
        var before = ImportTiming.CallsOnThisThread(GlbLoadStage);

        _ = ConvertByPath(fixture.FbxPath, "bypath");

        Assert.Equal(1, ImportTiming.CallsOnThisThread(GlbLoadStage) - before);
    }

    /// <summary>Child assets, prefab content and prefab nodes right after the import reuse the single load.</summary>
    [Fact]
    public void ChildAssetsAfterImport_DoNotLoadAgain()
    {
        _ = Import(fixture.FbxPath, "children");
        var afterImport = Loads();

        var children = importer.CreateChildAssets(ParentAssetId, fixture.FbxPath, new Context()).ToList();
        var content = importer.CreateChildAssetContent(ParentAssetId, children.OfType<Prefab>().Single(), fixture.FbxPath);
        var root = importer.BuildPrefabRoot(ParentAssetId, fixture.FbxPath);

        Assert.Equal(afterImport, Loads());
        Assert.NotNull(content);
        Assert.Equal(6, CountNodes(root));
    }

    /// <summary>A changed source is parsed again, so the read cache never serves stale data.</summary>
    [Fact]
    public void ChildAssets_AfterSourceChange_LoadAgain()
    {
        _ = Import(fixture.FbxPath, "stale");
        File.AppendAllText(fixture.FbxPath, "\n; changed\n");
        var before = Loads();

        _ = importer.CreateChildAssets(ParentAssetId, fixture.FbxPath, new Context()).ToList();

        Assert.Equal(1, Loads() - before);
    }

    /// <summary>The GLB written from the shared scene is byte-identical to the path-based conversion.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportToCache_WritesTheSameGlbAsPathConversion(bool useCube)
    {
        var source = useCube ? CubePath : fixture.FbxPath;

        var imported = Import(source, "parity");
        var converted = ConvertByPath(source, "parity");

        Assert.Equal(File.ReadAllBytes(converted), File.ReadAllBytes(imported));
    }

    /// <summary>The generated fixture converts to the recorded meshes, submeshes, materials and tangents.</summary>
    [Fact]
    public void ImportToCache_GeneratedFixture_KeepsRecordedStructure()
    {
        var path = Import(fixture.FbxPath, "golden");

        using var document = JsonDocument.Parse(ModelUtils.LoadJsonFromGlb(path));
        var root = document.RootElement;
        Assert.Equal(3, root.GetProperty("meshes").GetArrayLength());
        Assert.Equal(15, root.GetProperty("accessors").GetArrayLength());
        Assert.Equal(2, root.GetProperty("materials").GetArrayLength());
        Assert.Equal(6, root.GetProperty("nodes").GetArrayLength());

        var blob = GltfModelReader.Load(path);
        Assert.Equal(16, blob.Vertices.Length);
        Assert.Equal(24, blob.Indices.Length);
        Assert.Equal([0, 1, 0, 0], blob.SubMeshes.Select(static subMesh => subMesh.MaterialIndex).ToArray());
        Assert.Equal([0u, 6u, 12u, 18u], [.. blob.SubMeshes.Select(static subMesh => subMesh.IndexStart)]);
        Assert.All(blob.SubMeshes, static subMesh => Assert.Equal(6u, subMesh.IndexCount));
        Assert.Equal(new Vector3(3f, 1f, 0f), blob.SubMeshes[1].Bounds.Max);
        Assert.Equal(new Vector3(5f, 1f, 0f), blob.SubMeshes[2].Bounds.Max);
        Assert.All(blob.Vertices, static vertex =>
        {
            Assert.Equal(new Vector4(1f, 0f, 0f, -1f), vertex.Tangent);
            Assert.Equal(new Vector3(0f, 0f, 1f), vertex.Normal);
        });
    }

    /// <summary>The cube converts to the recorded submeshes, material slots and tangents.</summary>
    [Fact]
    public void ImportToCache_Cube_KeepsRecordedStructure()
    {
        var blob = GltfModelReader.Load(Import(CubePath, "cube"));

        Assert.Equal(9, blob.Vertices.Length);
        Assert.Equal(12, blob.Indices.Length);
        Assert.Equal([0, 1], blob.SubMeshes.Select(static subMesh => subMesh.MaterialIndex).ToArray());
        Assert.Equal(new Vector3(-0.5f, -0.5f, -0.5f), blob.SubMeshes[0].Bounds.Min);
        Assert.Equal(new Vector3(0.5f, 0.5f, -0.5f), blob.SubMeshes[0].Bounds.Max);
        var tangent = blob.Vertices[0].Tangent;
        Assert.Equal(1f, tangent.X, 4);
        Assert.Equal(0f, tangent.Y, 4);
        Assert.Equal(1f, tangent.W, 4);
        var diagonal = blob.Vertices[4].Tangent;
        Assert.Equal(0.7071068f, diagonal.X, 4);
        Assert.Equal(0.7071068f, diagonal.Y, 4);
    }

    /// <summary>Child asset ids stay derived from the parent id and match the recorded values.</summary>
    [Theory]
    [InlineData(false, "scene.fbx", 4)]
    [InlineData(true, "cube.fbx", 1)]
    public void CreateChildAssets_AfterImport_KeepsRecordedIds(bool useCube, string fileName, int meshCount)
    {
        var source = useCube ? CubePath : fixture.FbxPath;
        _ = Import(source, "ids");

        var children = importer.CreateChildAssets(ParentAssetId, source, new Context()).ToList();

        Assert.Equal(
            [AssetIdFactory.Derive(ParentAssetId, "material:0"), AssetIdFactory.Derive(ParentAssetId, "material:1")],
            children.OfType<MaterialAsset>().Select(static material => material.Id));
        Assert.Equal(
            Enumerable.Range(0, meshCount).Select(static index => AssetIdFactory.Derive(ParentAssetId, $"mesh:{index}")),
            children.OfType<MeshAsset>().Select(static mesh => mesh.Id));
        Assert.Equal(AssetIdFactory.Derive(ParentAssetId, "prefab"), children.OfType<Prefab>().Single().Id);
        Assert.Equal(Guid.Parse("b97c501b-e6b4-ba5a-b797-c96c779cd296"), children[0].Id);
        Assert.Equal(Guid.Parse("c1852926-264d-4c50-b043-3e221590852a"), children.OfType<MeshAsset>().First().Id);
        Assert.Equal(Guid.Parse("fab9baea-1fe1-0650-93e9-df9d5076fee0"), children.OfType<Prefab>().Single().Id);
        Assert.Equal($"{fileName}#prefab", children.OfType<Prefab>().Single().RelativePath);
    }
}
