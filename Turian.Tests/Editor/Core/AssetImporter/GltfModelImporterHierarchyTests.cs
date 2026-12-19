namespace Turian.Tests;

/// <summary>Tests the mesh and prefab children <see cref="GltfModelImporter"/> derives from a glTF scene graph.</summary>
public sealed class GltfModelImporterHierarchyTests : IDisposable
{
    static readonly Guid modelId = Guid.NewGuid();

    // Mesh 0: one triangle. Mesh 1: a zero-index primitive, then a triangle whose POSITION has no min/max.
    // Mesh 2: only a zero-index primitive, so it draws nothing.
    const string meshesJson = """
        "meshes":[
          {"primitives":[{"attributes":{"POSITION":0},"indices":1}]},
          {"primitives":[{"attributes":{"POSITION":0},"indices":2},{"attributes":{"POSITION":3},"indices":1}]},
          {"primitives":[{"attributes":{"POSITION":0},"indices":2}]}]
        """;

    const string nodesJson = """
        "nodes":[
          {"name":"Parent","scale":[0.01,0.01,0.01],"rotation":[-0.70710678,0,0,0.70710678],"children":[1,2]},
          {"mesh":0,"translation":[1,2,3]},
          {"name":"Matrix","matrix":[2,0,0,0,0,2,0,0,0,0,2,0,4,5,6,1],"mesh":0,"children":[3]},
          {"name":"Instance","mesh":1,"children":[4]},
          {"name":"Flat","matrix":[1,0,0,0.5,0,1,0,0,0,0,1,0,7,8,9,1],"mesh":2}]
        """;

    readonly string folder = Directory.CreateTempSubdirectory("turian-gltf-hierarchy-").FullName;
    readonly GltfModelImporter importer = new();

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Every mesh-bearing node gets a mesh whose submesh range matches what the reader builds.</summary>
    [Fact]
    public void CreateChildAssets_EmitsOneMeshPerMeshBearingNodeMatchingTheReader()
    {
        var path = Write($"{nodesJson},\"scenes\":[{{\"nodes\":[0]}}]");

        var meshes = Children(path).OfType<MeshAsset>().ToArray();
        var submeshes = GltfModelReader.Load(path).SubMeshes;

        Assert.Equal([0u, 1u, 2u], meshes.Select(static mesh => mesh.SubMeshStart));
        Assert.Equal([1u, 1u, 1u], meshes.Select(static mesh => mesh.SubMeshCount));
        Assert.Equal(meshes.Sum(static mesh => (int)mesh.SubMeshCount), submeshes.Count);
        Assert.Equal(new Bounds(Vector3.Zero, new Vector3(1f, 1f, 0f)), meshes[0].Bounds);
        Assert.Equal(meshes[0].Bounds, meshes[1].Bounds);
        Assert.Equal(meshes[0].Bounds, submeshes[0].Bounds);
        Assert.True(meshes[2].Bounds.IsEmpty);
        Assert.All(meshes, static mesh => Assert.Equal(modelId, mesh.Model!.AssetId));
        Assert.Equal(AssetIdFactory.Derive(modelId, "mesh:2"), meshes[2].Id);
    }

    /// <summary>The prefab mirrors the node tree with local transforms under an identity root, and a mesh without geometry gets no component.</summary>
    [Fact]
    public void CreateChildAssetContent_BuildsTheNodeTreeWithLocalTransforms()
    {
        var path = Write($"{nodesJson},\"scenes\":[{{\"nodes\":[0]}}]");
        var prefab = Assert.Single(Children(path).OfType<Prefab>());

        var model = Serializer.LoadData<Node>(importer.CreateChildAssetContent(modelId, prefab, path)!)!;

        Assert.Equal("model", model.Name);
        Assert.Equal(Transform.Identity, model.Transform);
        var root = Assert.Single(model.Children);
        Assert.Equal(AssetIdFactory.Derive(modelId, "node:1"), root.Id);
        Assert.Equal(new Vector3(0.01f), root.Transform.Scale);
        Assert.True(MathF.Abs(Quaternion.Dot(root.Transform.Orientation, new Quaternion(-0.70710678f, 0f, 0f, 0.70710678f))) > 0.9999f);
        Assert.Equal(["Node", "Matrix"], root.Children.Select(static child => child.Name));
        var plain = root.Children[0];
        Assert.Equal(new Vector3(1f, 2f, 3f), plain.Transform.Position);
        Assert.Equal(AssetIdFactory.Derive(modelId, "mesh:0"), plain.GetComponent<ModelComponent>()!.Mesh!.AssetId);
        var matrix = root.Children[1];
        Assert.Equal(new Vector3(4f, 5f, 6f), matrix.Transform.Position);
        Assert.Equal(new Vector3(2f), matrix.Transform.Scale);
        Assert.Equal(AssetIdFactory.Derive(modelId, "mesh:1"), matrix.GetComponent<ModelComponent>()!.Mesh!.AssetId);
        var instance = matrix.Children.Single();
        Assert.Equal(AssetIdFactory.Derive(modelId, "mesh:2"), instance.GetComponent<ModelComponent>()!.Mesh!.AssetId);
        var flat = instance.Children.Single();
        Assert.Null(flat.GetComponent<ModelComponent>());
        Assert.Equal(new Vector3(7f, 8f, 9f), flat.Transform.Position);
        Assert.Equal(Vector3.One, flat.Transform.Scale);
    }

    /// <summary>Several scene roots hang under an identity root named after the file; the default scene is the one read.</summary>
    [Fact]
    public void CreateChildAssetContent_SeveralRootsShareAnIdentityRoot()
    {
        var path = Write($"{nodesJson},\"scene\":1,\"scenes\":[{{\"nodes\":[4]}},{{\"nodes\":[1,3]}}]");
        var prefab = Assert.Single(Children(path).OfType<Prefab>());

        var root = Serializer.LoadData<Node>(importer.CreateChildAssetContent(modelId, prefab, path)!)!;

        Assert.Equal("model", root.Name);
        Assert.Equal(Transform.Identity, root.Transform);
        Assert.Equal(["Node", "Instance"], root.Children.Select(static child => child.Name));
        Assert.Equal(2, Children(path).OfType<MeshAsset>().Count());
    }

    /// <summary>Without a scene graph there are no transforms, so neither meshes nor a prefab are emitted.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\"scenes\":[]")]
    [InlineData("\"scenes\":[{\"nodes\":[0]}]")]
    public void CreateChildAssets_WithoutASceneGraphEmitsNoMeshOrPrefab(string sceneGraph)
    {
        var path = Write(sceneGraph);

        Assert.DoesNotContain(Children(path), static child => child is MeshAsset or Prefab);
        Assert.Null(importer.CreateChildAssetContent(modelId, new Prefab(), path));
    }

    List<Asset> Children(string path) =>
        [.. importer.CreateChildAssets(modelId, path, Substitute.For<IAssetImportContext>())];

    string Write(string sceneGraph)
    {
        byte[] bytes =
        [
            .. new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f }.SelectMany(BitConverter.GetBytes),
            .. new ushort[] { 0, 1, 2 }.SelectMany(BitConverter.GetBytes),
        ];
        var path = Path.Combine(folder, "model.gltf");
        File.WriteAllText(path, $$"""
            {"asset":{"version":"2.0"},
             "buffers":[{"byteLength":42,"uri":"data:application/octet-stream;base64,{{Convert.ToBase64String(bytes)}}"}],
             "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
             "accessors":[
               {"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
               {"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"},
               {"bufferView":1,"componentType":5123,"count":0,"type":"SCALAR"},
               {"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}],
             {{meshesJson}}{{(sceneGraph.Length == 0 ? "" : "," + sceneGraph)}}}
            """);
        return path;
    }
}
