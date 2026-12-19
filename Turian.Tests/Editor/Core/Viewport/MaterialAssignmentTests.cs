namespace Turian.Tests;

/// <summary>Tests the submesh the surface picker reports and the undoable material assignment built on it.</summary>
public sealed class MaterialAssignmentTests : IDisposable
{
    static readonly Ray front = new(new Vector3(0f, 0f, -5f), Vector3.UnitZ);
    static readonly Ray back = new(new Vector3(0f, 0f, 10f), -Vector3.UnitZ);

    readonly string root = Directory.CreateTempSubdirectory("turian-material-assign-").FullName;
    readonly Guid modelId = Guid.NewGuid();
    readonly Guid materialId = Guid.NewGuid();
    readonly AssetManager assets = new();
    readonly AssetDatabase database = new();
    readonly SceneSurfacePicker picker;
    readonly SceneTreeController tree;
    readonly UndoService undo;
    readonly Prefab scene = new() { Id = Guid.NewGuid(), RelativePath = "Assets/scene.prefab" };
    readonly MaterialAssignment assignment;
    readonly Node sceneRoot = new() { Name = "scene" };

    /// <summary>Opens an empty scene with undo.</summary>
    public MaterialAssignmentTests()
    {
        picker = new SceneSurfacePicker(id => id == modelId ? TwoSubMeshes() : null);
        var loader = Substitute.For<IAssetLoader>();
        tree = new SceneTreeController(assets, new SettingsService(), null!, loader, Substitute.For<ISceneManager>(),
            database);
        undo = new UndoService(tree, new NodeInspectorController(assets), assets, loader);
        assets.OpenAsset(scene);
        tree.OpenAsset(scene);
        tree.ReplaceSceneRoot(scene.Id, sceneRoot);
        assignment = new MaterialAssignment(tree, undo, picker);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        undo.Dispose();
        Directory.Delete(root, recursive: true);
    }

    // Two triangles facing +Z: submesh 0 at z = 0 and submesh 1 at z = 5.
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

    ModelComponent AddModel(string name, AssetReference<MeshAsset>? mesh = null, Node? parent = null)
    {
        var node = new Node { Name = name, Parent = parent ?? sceneRoot };
        var model = mesh is null ? new ModelComponent { Model = new AssetReference<ModelAsset>(modelId) }
            : new ModelComponent { Mesh = mesh };
        node.AddComponent(model);
        (parent ?? sceneRoot).Children.Add(node);
        return model;
    }

    AssetReference<MeshAsset> RegisterMesh(uint start, uint count)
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
        var path = Path.Combine(root, $"Part{start}.mesh.json");
        File.WriteAllText(path, Serializer.Serialize(mesh));
        Assert.True(database.RegisterAsset(mesh, path));
        return new AssetReference<MeshAsset>(mesh.Id);
    }

    /// <summary>A whole-model component reports the model's own submesh index and the component that was hit.</summary>
    [Fact]
    public void PickReportsComponentAndSubMeshOfAWholeModel()
    {
        var model = AddModel("part");

        var near = picker.Pick(sceneRoot, front)!.Value;
        var far = picker.Pick(sceneRoot, back)!.Value;

        Assert.Same(model, near.Component);
        Assert.Equal(0, near.SubMesh);
        Assert.Equal(1, far.SubMesh);
    }

    /// <summary>A Mesh range reports the index relative to the component, so it indexes the component's Materials.</summary>
    [Fact]
    public void PickReportsTheSubMeshRelativeToAMeshRange()
    {
        var services = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
        var model = AddModel("part", RegisterMesh(start: 1, count: 1));
        sceneRoot.Awake(null, services);

        var hit = picker.Pick(sceneRoot, back)!.Value;

        Assert.Same(model, hit.Component);
        Assert.Equal(0, hit.SubMesh);
        Assert.Equal(1, picker.SubMeshCount(model));
    }

    /// <summary>One slot is set, the list grows with empty entries, and the other slots keep their imported material.</summary>
    [Fact]
    public void AssignSetsOnlyTheSlotAndGrowsTheList()
    {
        var model = AddModel("part");

        assignment.Assign(model, 1, materialId);

        Assert.Equal(2, model.Materials.Count);
        Assert.Null(model.Materials[0]);
        Assert.Equal(materialId, model.Materials[1]!.AssetId);
    }

    /// <summary>Every slot of the component is set when no slot is given.</summary>
    [Fact]
    public void AssignToAllSetsEverySlot()
    {
        var model = AddModel("part");

        assignment.Assign(model, -1, materialId);

        Assert.All(model.Materials, reference => Assert.Equal(materialId, reference!.AssetId));
        Assert.Equal(2, model.Materials.Count);
    }

    /// <summary>The assignment is one undo step that marks the scene modified, and redo reapplies it.</summary>
    [Fact]
    public void AssignIsOneUndoStep()
    {
        var model = AddModel("part");

        assignment.Assign(model, -1, materialId);
        undo.Flush();

        Assert.Equal("Assign Material", undo.UndoLabel);
        Assert.True(scene.IsModified);
        undo.Undo();
        Assert.Empty(model.Materials);
        Assert.False(undo.CanUndo);
        undo.Redo();
        Assert.Equal(2, model.Materials.Count);
    }

    /// <summary>A node drop sets every model on the node itself, not its children, in one step.</summary>
    [Fact]
    public void AssignToANodeSetsItsOwnModelsOnly()
    {
        var first = AddModel("part");
        var second = new ModelComponent { Model = new AssetReference<ModelAsset>(modelId) };
        first.Node!.AddComponent(second);
        var child = AddModel("child", parent: first.Node);

        Assert.True(assignment.Assign(first.Node, materialId));
        undo.Flush();

        Assert.Equal(2, first.Materials.Count);
        Assert.Equal(2, second.Materials.Count);
        Assert.Empty(child.Materials);
        undo.Undo();
        Assert.Empty(first.Materials);
        Assert.Empty(second.Materials);
        Assert.False(undo.CanUndo);
    }

    /// <summary>A node with no model refuses, changing and recording nothing.</summary>
    [Fact]
    public void AssignToANodeWithoutAModelRefuses()
    {
        var empty = new Node { Name = "empty", Parent = sceneRoot };
        sceneRoot.Children.Add(empty);

        Assert.False(MaterialAssignment.CanAssign(empty));
        Assert.False(assignment.Assign(empty, materialId));
        undo.Flush();
        Assert.False(undo.CanUndo);
        Assert.False(scene.IsModified);
    }

    /// <summary>The first material wins, and an asset that becomes a node in the payload is placed instead.</summary>
    [Fact]
    public void FirstMaterialSkipsMixedPayloads()
    {
        var types = new AssetTypeCatalog();
        var other = new MaterialAsset { Id = Guid.NewGuid() };
        AssetEntry Entry(Asset asset) => new(Path.Combine(root, "x"), false, asset, root);
        var material = Entry(new MaterialAsset { Id = materialId });

        Assert.Equal(materialId, MaterialAssignment.FirstMaterial([material, Entry(other)], types, "panel"));
        Assert.Null(MaterialAssignment.FirstMaterial([material, Entry(new ModelImportAsset { Id = Guid.NewGuid() })], types, "panel"));
        Assert.Null(MaterialAssignment.FirstMaterial([material, Entry(new Prefab { Id = Guid.NewGuid() })], types, "panel"));
        Assert.Null(MaterialAssignment.FirstMaterial([], types, "panel"));
    }
}
