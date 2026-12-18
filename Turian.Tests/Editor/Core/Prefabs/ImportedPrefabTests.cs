namespace Turian.Tests;

/// <summary>A model dropped into a scene is a linked instance of its imported prefab, which is never written.</summary>
[Collection(SerialTests.Name)]
public sealed class ImportedPrefabTests : IDisposable
{
    const string RigGraph = """
        "nodes":[
          {"name":"Rig","children":[1]},
          {"name":"Body","mesh":0}],
        "scenes":[{"nodes":[0]}]
        """;

    const string ExtendedGraph = """
        "nodes":[
          {"name":"Rig","children":[1,2]},
          {"name":"Body","mesh":0},
          {"name":"Antenna"}],
        "scenes":[{"nodes":[0]}]
        """;

    readonly string root = Directory.CreateTempSubdirectory("turian-imported-prefab-").FullName;
    readonly string modelPath;
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly AssetManager assets = new();
    readonly IAssetLoader loader = Substitute.For<IAssetLoader>();
    readonly SceneTreeController sceneTree;
    readonly UndoService undo;
    readonly PrefabOverrideOperations operations;
    readonly Guid sceneId = Guid.NewGuid();
    readonly Guid modelId;
    readonly Guid prefabId;
    readonly Node scene = new() { Name = "Scene" };

    /// <summary>Imports a small model into a throwaway project and opens a scene over it.</summary>
    public ImportedPrefabTests()
    {
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        var directory = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        modelPath = Path.Combine(directory, "Statue.glb");
        SaveModel(RigGraph);
        importer = new AssetImporter(NullLogger.Instance, database, settings);
        settings.Set(new AppSettings { ProjectAbsoluteDir = root });
        importer.StartMonitoring();
        importer.StopMonitoring();
        modelId = database.GetAssetsSnapshot().Single(static record => record.ParentAssetId == Guid.Empty
            && record.SourceRelativePath.EndsWith("Statue.glb", StringComparison.Ordinal)).AssetId;
        prefabId = AssetIdFactory.Derive(modelId, "prefab");
        sceneTree = new SceneTreeController(assets, settings, importer, loader, Substitute.For<ISceneManager>(), database);
        undo = new UndoService(sceneTree, new NodeInspectorController(assets), assets, loader);
        operations = new PrefabOverrideOperations(sceneTree, undo, importer, database, loader);
        sceneTree.ReplaceSceneRoot(sceneId, scene);
    }

    /// <summary>Removes the project.</summary>
    public void Dispose()
    {
        undo.Dispose();
        importer.Dispose();
        Directory.Delete(root, recursive: true);
    }

    void SaveModel(string graph)
    {
        Vertex[] vertices =
        [
            new(Vector3.Zero, Vector3.One) { Normal = Vector3.UnitY },
            new(Vector3.UnitX, Vector3.One) { Normal = Vector3.UnitY },
            new(Vector3.UnitZ, Vector3.One) { Normal = Vector3.UnitY },
        ];
        GltfGeometryFixture.Save(modelPath, vertices, [0, 1, 2], graph);
    }

    Node Place()
    {
        var node = ModelPlacement.CreateModelNode(database, modelId, "Statue");
        scene.Children.Add(node);
        scene.Awake(null);
        return node;
    }

    string? Load(Guid id) => PrefabInstances.ReadPrefabJson(database, id);

    static IEnumerable<string> Names(Node node) => [node.Name, .. node.Children.SelectMany(Names)];

    static ModelComponent ModelOf(Node instance) => instance.GetComponentsInChildren<ModelComponent>().First();

    /// <summary>A placed model is a link to its imported prefab, and the guard exposes it as read-only.</summary>
    [Fact]
    public void PlacedModelIsALinkedInstanceOfTheImportedPrefab()
    {
        var instance = Place();

        Assert.Equal(prefabId, instance.PrefabInstance!.Source.AssetId);
        Assert.True(PrefabOverrideOperations.IsImported(database, prefabId));
        Assert.True(operations.IsImportedInstance(instance));
        Assert.False(operations.CanApply(instance));
        Assert.False(operations.CanApply(ModelOf(instance)));
    }

    /// <summary>No apply variant writes the model file or records an undo step.</summary>
    [Fact]
    public void ApplyNeverWritesTheModelFile()
    {
        var instance = Place();
        var before = File.ReadAllBytes(modelPath);
        var body = instance.Children[0];
        body.Name = "Renamed";
        ModelOf(instance).Color = Color.Red;

        Assert.False(operations.ApplyMember(body, nameof(Node.Name)));
        operations.ApplyComponent(ModelOf(instance));
        Assert.False(operations.ApplyAll(instance));

        Assert.Equal(before, File.ReadAllBytes(modelPath));
        Assert.False(undo.CanUndo);
    }

    /// <summary>Revert and Unpack keep working for an imported instance.</summary>
    [Fact]
    public void RevertAndUnpackStillWork()
    {
        var instance = Place();
        var body = instance.Children[0];
        var original = body.Name;
        body.Name = "Renamed";

        operations.RevertAll(instance);
        Assert.Equal(original, body.Name);

        operations.Unpack(instance, completely: false);
        Assert.Null(instance.PrefabInstance);
    }

    /// <summary>Applying what belongs to the user's prefab works; what would land in the nested imported prefab is refused.</summary>
    [Fact]
    public void NestedInAUserPrefabOnlyItsOwnOverridesApply()
    {
        var holder = new Node { Name = "Holder", Children = { new Node { Name = "Marker" } } };
        var nested = ModelPlacement.CreateModelNode(database, modelId, "Statue");
        holder.Children.Add(nested);
        var holderPath = Path.Combine(root, "Assets", "Holder.prefab");
        File.WriteAllText(holderPath, PrefabAuthoring.Serialize(holder, Load));
        importer.ReimportNow(holderPath, overwriteExisting: false);
        var holderId = Asset.Load($"{holderPath}.meta")!.Id;
        var instance = Serializer.LoadData<Node>(PrefabInstances.Expand(
            PrefabInstances.CreateInstanceJson(holderId, Guid.NewGuid()), Load))!;
        scene.Children.Add(instance);
        scene.Awake(null);
        var marker = instance.Children.Single(static child => child.Name == "Marker");
        var inner = instance.Children.Single(static child => child.Name == "Statue");
        var model = File.ReadAllBytes(modelPath);
        var holderBefore = File.ReadAllText(holderPath);

        Assert.True(operations.CanApply(marker));
        Assert.False(operations.CanApply(ModelOf(inner)));
        ModelOf(inner).Color = Color.Red;
        operations.ApplyComponent(ModelOf(inner));
        Assert.Equal(holderBefore, File.ReadAllText(holderPath));
        Assert.False(undo.CanUndo);

        marker.Name = "Renamed";
        Assert.True(operations.ApplyMember(marker, nameof(Node.Name)));

        Assert.Contains("Renamed", File.ReadAllText(holderPath));
        Assert.Equal(model, File.ReadAllBytes(modelPath));
    }

    /// <summary>An imported prefab is never opened as a document nor saved as one.</summary>
    [Fact]
    public void ImportedPrefabIsNeverOpenedOrSaved()
    {
        var instance = Place();
        using var workspace = new AssetWorkspace(assets, settings);
        using var stage = new PrefabStage(workspace, database);
        var before = File.ReadAllBytes(modelPath);

        Assert.False(stage.OpenPrefab(instance));
        Assert.Empty(workspace.Documents);

        var record = database.TryGetAsset(prefabId, out var found) ? found! : throw new InvalidOperationException();
        sceneTree.ReplaceSceneRoot(prefabId, new Node { Name = "Overwritten" });
        sceneTree.SaveAsset(new Prefab { Id = prefabId, RelativePath = record.SourceRelativePath });

        Assert.Equal(before, File.ReadAllBytes(modelPath));
    }

    /// <summary>Create Prefab on an imported instance writes a variant of its own beside the scene, not the model.</summary>
    [Fact]
    public void CreatePrefabFromAnImportedInstanceWritesAVariant()
    {
        var instance = Place();
        var before = File.ReadAllBytes(modelPath);
        var authoring = new PrefabAuthoring(importer, new AssetFileSystem(settings, importer), undo, database);

        var path = authoring.CreatePrefab(instance, Path.Combine(root, "Assets"));

        Assert.NotNull(path);
        Assert.EndsWith(".prefab", path);
        Assert.Contains(prefabId.ToString(), File.ReadAllText(path));
        Assert.Equal(before, File.ReadAllBytes(modelPath));
    }

    /// <summary>The saved scene stores the link only, and loading it gives back the same hierarchy.</summary>
    [Fact]
    public void SavedSceneIsCompactAndReloadsTheSameHierarchy()
    {
        var instance = Place();
        var expected = Names(instance).ToList();
        var ids = instance.GetComponentsInChildren<ModelComponent>().Select(static c => c.Id).ToList();

        var json = sceneTree.SerializeScene(sceneId)!;

        var saved = ((JsonObject)JsonNode.Parse(json)!)[nameof(Node.Children)]!.AsArray().Single()!.AsObject();
        Assert.NotNull(saved[nameof(Node.PrefabInstance)]);
        Assert.Null(saved[nameof(Node.Children)]);
        var reloaded = Serializer.LoadData<Node>(PrefabInstances.Expand(json, Load))!.Children.Single();
        Assert.Equal(expected, Names(reloaded));
        Assert.Equal(ids, reloaded.GetComponentsInChildren<ModelComponent>().Select(static c => c.Id));
        Assert.Equal(prefabId, reloaded.PrefabInstance!.Source.AssetId);

        var copy = Assert.Single(sceneTree.DuplicateNodes([instance]));
        Assert.Equal(expected, Names(copy));
        Assert.Equal(prefabId, copy.PrefabInstance!.Source.AssetId);
    }

    /// <summary>A re-imported model with a changed hierarchy updates the open scene's instance and keeps its overrides.</summary>
    [Fact]
    public void ReimportRefreshesInstancesKeepingOverrides()
    {
        var instance = Place();
        instance.Children[0].Position = new Vector3(4f, 5f, 6f);

        Assert.Empty(importer.TakeChangedPrefabs());
        importer.ReimportNow(modelPath);
        sceneTree.RefreshImportedPrefabs();
        Assert.Same(instance, scene.Children.Single());

        SaveModel(ExtendedGraph);
        importer.ReimportNow(modelPath);
        sceneTree.RefreshImportedPrefabs();

        var refreshed = sceneTree.FindSceneRoot(sceneId)!.Children.Single();
        Assert.Contains("Antenna", Names(refreshed));
        Assert.Equal(new Vector3(4f, 5f, 6f), refreshed.Children[0].Position);
        sceneTree.RefreshImportedPrefabs();
        Assert.Same(refreshed, sceneTree.FindSceneRoot(sceneId)!.Children.Single());
    }

    /// <summary>A built player reads the scene's link from the archive: the child prefab and its mesh are packed.</summary>
    [Fact]
    public void PlayerLoadsTheLinkFromTheBuiltArchive()
    {
        var instance = Place();
        var json = sceneTree.SerializeScene(sceneId)!;
        var meshId = ModelOf(instance).Mesh!.AssetId;
        var output = Path.Combine(root, "Build");

        _ = new OapArchiveBuilder(NullLogger.Instance).Build(root, output);
        var player = new AssetDatabase();
        player.LoadRuntimeCatalog(output);

        Assert.True(player.TryGetAsset(prefabId, out _));
        Assert.True(player.TryGetAsset(meshId, out _));
        var loaded = Serializer.LoadData<Node>(
            PrefabInstances.Expand(json, id => PrefabInstances.ReadPrefabJson(player, id)))!.Children.Single();
        Assert.Equal(Names(instance), Names(loaded));
    }
}
