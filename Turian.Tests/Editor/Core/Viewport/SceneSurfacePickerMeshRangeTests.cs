namespace Turian.Tests;

/// <summary>Tests that <see cref="SceneSurfacePicker"/> honours the submesh range a <see cref="MeshAsset"/> narrows.</summary>
public sealed class SceneSurfacePickerMeshRangeTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-picker-mesh").FullName;
    readonly Guid modelId = Guid.NewGuid();

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    // Two quads facing +Z: submesh 0 at z = 0 and submesh 1 at z = 5.
    static ModelBuilder TwoSubMeshes() => new()
    {
        Vertices =
        [
            new Vertex(new Vector3(-1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(1f, -1f, 0f), Vector3.One),
            new Vertex(new Vector3(0f, 1f, 0f), Vector3.One),
            new Vertex(new Vector3(-1f, -1f, 5f), Vector3.One),
            new Vertex(new Vector3(1f, -1f, 5f), Vector3.One),
            new Vertex(new Vector3(0f, 1f, 5f), Vector3.One),
        ],
        Indices = [0, 1, 2, 3, 4, 5],
        SubMeshes = [new SubMesh(0, 3), new SubMesh(3, 3)],
    };

    Node NodeWithMesh(uint start, uint count)
    {
        var mesh = new MeshAsset
        {
            Id = Guid.NewGuid(),
            RelativePath = Path.Combine(root, "Assets", "Part.mesh"),
            Model = new AssetReference<ModelAsset>(modelId),
            SubMeshStart = start,
            SubMeshCount = count,
        };
        Directory.CreateDirectory(Path.Combine(root, "Assets"));
        var imported = Path.Combine(root, $"Part{start}.mesh.json");
        File.WriteAllText(imported, Serializer.Serialize(mesh));
        var database = new AssetDatabase();
        Assert.True(database.RegisterAsset(mesh, imported));
        var services = new ServiceCollection().AddSingleton(database).BuildServiceProvider();

        var scene = new Node { Name = "scene" };
        var node = new Node { Name = "part", Parent = scene };
        node.AddComponent(new ModelComponent { Mesh = new AssetReference<MeshAsset>(mesh.Id) });
        scene.Awake(null, services);
        return scene;
    }

    /// <summary>A mesh that narrows the range is hit on its own submeshes only, not on the model's others.</summary>
    [Fact]
    public void Pick_MeshNarrowsRange_HitsOnlyThatMeshsSubMeshes()
    {
        var picker = new SceneSurfacePicker(id => id == modelId ? TwoSubMeshes() : null);
        var ray = new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ);

        var second = picker.Pick(NodeWithMesh(start: 1, count: 1), ray);
        var first = picker.Pick(NodeWithMesh(start: 0, count: 1), ray);

        Assert.True(Math.Abs(second!.Value.Point.Z - 5f) < 1e-4f, $"was {second.Value.Point}");
        Assert.True(Math.Abs(first!.Value.Point.Z) < 1e-4f, $"was {first.Value.Point}");
    }

    /// <summary>A range that starts past the model's submeshes hits nothing.</summary>
    [Fact]
    public void Pick_MeshRangeOutsideTheModel_Misses()
    {
        var picker = new SceneSurfacePicker(id => id == modelId ? TwoSubMeshes() : null);

        var hit = picker.Pick(NodeWithMesh(start: 2, count: 1), new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ));

        Assert.Null(hit);
    }

    /// <summary>A zero-area triangle is never a surface.</summary>
    [Fact]
    public void Pick_DegenerateTriangle_Misses()
    {
        var degenerate = new ModelBuilder
        {
            Vertices =
            [
                new Vertex(new Vector3(-1f, 0f, 0f), Vector3.One),
                new Vertex(new Vector3(0f, 0f, 0f), Vector3.One),
                new Vertex(new Vector3(1f, 0f, 0f), Vector3.One),
            ],
            SubMeshes = [new SubMesh(0, 3)],
        };
        var picker = new SceneSurfacePicker(_ => degenerate);
        var node = new Node { Name = "line", Parent = new Node { Name = "scene" } };
        node.AddComponent(new ModelComponent { Model = new AssetReference<ModelAsset>(modelId) });

        Assert.Null(picker.Pick(node.Parent, new Ray(new Vector3(0f, 0f, -5f), Vector3.UnitZ)));
    }
}
