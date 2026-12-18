namespace Turian.Tests;

/// <summary>A material assigned on a linked imported instance is a prefab override that survives save and reload.</summary>
[Collection(SerialTests.Name)]
public sealed class MaterialAssignmentPrefabTests : IDisposable
{
    const string RigGraph = """
        "nodes":[
          {"name":"Rig","children":[1]},
          {"name":"Body","mesh":0}],
        "scenes":[{"nodes":[0]}]
        """;

    readonly string root = Directory.CreateTempSubdirectory("turian-material-override-").FullName;
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly AssetManager assets = new();
    readonly SceneTreeController sceneTree;
    readonly UndoService undo;
    readonly Guid sceneId = Guid.NewGuid();
    readonly Guid modelId;
    readonly Guid materialId = Guid.NewGuid();
    readonly Node scene = new() { Name = "Scene" };

    /// <summary>Imports a small rigged model into a throwaway project and opens a scene over it.</summary>
    public MaterialAssignmentPrefabTests()
    {
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        var directory = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        Vertex[] vertices =
        [
            new(Vector3.Zero, Vector3.One) { Normal = Vector3.UnitY },
            new(Vector3.UnitX, Vector3.One) { Normal = Vector3.UnitY },
            new(Vector3.UnitZ, Vector3.One) { Normal = Vector3.UnitY },
        ];
        GltfGeometryFixture.Save(Path.Combine(directory, "Statue.glb"), vertices, [0, 1, 2], RigGraph);
        importer = new AssetImporter(NullLogger.Instance, database, settings);
        settings.Set(new AppSettings { ProjectAbsoluteDir = root });
        importer.StartMonitoring();
        importer.StopMonitoring();
        modelId = database.GetAssetsSnapshot().Single(static record => record.ParentAssetId == Guid.Empty
            && record.SourceRelativePath.EndsWith("Statue.glb", StringComparison.Ordinal)).AssetId;
        var loader = Substitute.For<IAssetLoader>();
        sceneTree = new SceneTreeController(assets, settings, importer, loader, Substitute.For<ISceneManager>(), database);
        undo = new UndoService(sceneTree, new NodeInspectorController(assets), assets, loader);
        sceneTree.ReplaceSceneRoot(sceneId, scene);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        undo.Dispose();
        importer.Dispose();
        Directory.Delete(root, recursive: true);
    }

    string? Load(Guid id) => PrefabInstances.ReadPrefabJson(database, id);

    /// <summary>The overridden slot shows in the instance's diff, is stored in the compact scene, and comes back on load.</summary>
    [Fact]
    public void AssignedMaterialIsAPrefabOverrideThatSurvivesReload()
    {
        var instance = ModelPlacement.CreateModelNode(database, modelId, "Statue");
        scene.Children.Add(instance);
        scene.Awake(null);
        var model = instance.GetComponentsInChildren<ModelComponent>().First();
        Assert.True(PrefabInstances.Diff(Serializer.Serialize(instance), Load).IsEmpty);

        new MaterialAssignment(sceneTree, undo, new SceneSurfacePicker(_ => null)).Assign(model, 0, materialId);

        var diff = PrefabInstances.Diff(Serializer.Serialize(instance), Load);
        Assert.Contains(diff.Overrides, entry => entry.Object == model.Id && entry.Member == nameof(ModelComponent.Materials));
        var reloaded = Serializer.LoadData<Node>(PrefabInstances.Expand(sceneTree.SerializeScene(sceneId)!, Load))!;
        var again = reloaded.Children.Single().GetComponentsInChildren<ModelComponent>().First();
        Assert.Equal(materialId, again.Materials.Single()!.AssetId);
    }
}
