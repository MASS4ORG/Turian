namespace Turian.Tests;

/// <summary>An open scene keeps user component values, unsaved edits and node references across user-code loads.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class SceneRebindUserCodeTests
{
    const string GearV1 = """
        namespace Usercode;
        public sealed class Gear : Component
        {
            public int Teeth { get; set; }
            public string Label { get; set; } = "";
            public Node? Target { get; set; }
        }
        """;

    const string GearV2 = """
        namespace Usercode;
        public sealed class Gear : Component
        {
            public int Teeth { get; set; }
            public string Label { get; set; } = "";
            public Node? Target { get; set; }
            public float Speed { get; set; } = 2.5f;
        }
        """;

    /// <summary>A prefab opened before its user assembly loads keeps the values and node reference of its missing component.</summary>
    [Fact]
    public async Task MissingUserComponentKeepsItsValuesAndReferenceWhenItsAssemblyLoads()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-rebind-a-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var gearTypeId = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "Gear.cs", gearTypeId, GearV1);
            using var build = CreateBuild(project, appHost);
            var prefabId = Guid.NewGuid();
            var tree = OpenScene(prefabId, gearTypeId);

            Assert.Null(build.ActiveUserAssembly);
            var missing = Assert.IsType<MissingComponent>(Assert.Single(NodeNamed(tree.CurrentSceneRoot!, "gear").Components));
            Assert.Equal(gearTypeId, missing.UnresolvedTypeId);

            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            tree.RebindLoadedScenes();

            var gear = Assert.Single(NodeNamed(tree.CurrentSceneRoot!, "gear").Components);
            Assert.Same(build.ActiveUserAssembly!.GetType("Usercode.Gear"), gear.GetType());
            Assert.Equal(7, Get<int>(gear, "Teeth"));
            Assert.Equal("front", Get<string>(gear, "Label"));
            Assert.Same(NodeNamed(tree.CurrentSceneRoot!, "partner"), Get<Node>(gear, "Target"));
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>
    /// A scene with a live user component is rebuilt when the assembly is swapped: it saves before and after, and
    /// keeps its unsaved edits on a component of the new type.
    /// </summary>
    [Fact]
    public async Task SwapWithLiveUserComponentRebuildsTheOpenSceneWithItsEdits()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-rebind-b-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var gearTypeId = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "Gear.cs", gearTypeId, GearV1);
            using var build = CreateBuild(project, appHost);
            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            var prefabId = Guid.NewGuid();
            var tree = OpenScene(prefabId, gearTypeId);
            var openRoot = tree.CurrentSceneRoot!;
            var gear = Assert.Single(NodeNamed(openRoot, "gear").Components);
            Assert.IsNotType<MissingComponent>(gear);
            using var services = new ServiceCollection().BuildServiceProvider();
            openRoot.Awake(null, services, allowMissingServices: true);
            Set(gear, "Teeth", 12);
            Set(gear, "Label", "edited");

            StudioPlayE2E.WriteScript(project, "Gear.cs", gearTypeId, GearV2);
            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            Assert.Contains("\"edited\"", Serializer.Serialize(openRoot), StringComparison.Ordinal);
            tree.RebindLoadedScenes();

            var rebuilt = Assert.Single(NodeNamed(tree.CurrentSceneRoot!, "gear").Components);
            Assert.Same(build.ActiveUserAssembly!.GetType("Usercode.Gear"), rebuilt.GetType());
            Assert.Equal(gear.Id, rebuilt.Id);
            Assert.Same(services, NodeNamed(tree.CurrentSceneRoot!, "gear").Services);
            Assert.Equal(12, Get<int>(rebuilt, "Teeth"));
            Assert.Equal("edited", Get<string>(rebuilt, "Label"));
            Assert.Equal(2.5f, Get<float>(rebuilt, "Speed"), 3);
            Assert.Same(NodeNamed(tree.CurrentSceneRoot!, "partner"), Get<Node>(rebuilt, "Target"));
            Assert.Contains(gearTypeId.ToString(), Serializer.Serialize(tree.CurrentSceneRoot!), StringComparison.Ordinal);
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>
    /// A missing user component is rebuilt against the assembly that loads after an unsaved edit: it has the new type,
    /// its values, the edit to another node and the reference, and the scene serializes with all of them.
    /// </summary>
    [Fact]
    public async Task UnsavedEditSurvivesTheRebuildOfAMissingUserComponent()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-rebind-c-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var gearTypeId = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "Gear.cs", gearTypeId, GearV2);
            using var build = CreateBuild(project, appHost);
            var prefabId = Guid.NewGuid();
            var tree = OpenScene(prefabId, gearTypeId);
            NodeNamed(tree.CurrentSceneRoot!, "partner").Name = "renamed";

            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            tree.RebindLoadedScenes();

            var gear = Assert.Single(NodeNamed(tree.CurrentSceneRoot!, "gear").Components);
            Assert.Same(build.ActiveUserAssembly!.GetType("Usercode.Gear"), gear.GetType());
            Assert.Equal(7, Get<int>(gear, "Teeth"));
            Assert.Equal("front", Get<string>(gear, "Label"));
            Assert.Equal(2.5f, Get<float>(gear, "Speed"), 3);
            var partner = NodeNamed(tree.CurrentSceneRoot!, "renamed");
            Assert.Same(partner, Get<Node>(gear, "Target"));

            var saved = JsonNode.Parse(Serializer.Serialize(tree.CurrentSceneRoot!))!;
            var savedGear = saved["Children"]!.AsArray().Single(static node => node!["Name"]!.GetValue<string>() == "gear")!
                ["Components"]!.AsArray().Single()!;
            Assert.Equal(gearTypeId, Guid.Parse(savedGear["__TypeId"]!.GetValue<string>()));
            Assert.Equal(7, savedGear["Teeth"]!.GetValue<int>());
            Assert.Equal("front", savedGear["Label"]!.GetValue<string>());
            Assert.Equal(2.5f, savedGear["Speed"]!.GetValue<float>(), 3);
            Assert.Equal(partner.Id, Guid.Parse(savedGear["Target"]!["$ref"]!.GetValue<string>()));
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>Opens a scene whose JSON holds a gear component of <paramref name="gearTypeId"/> and a partner node it references.</summary>
    static SceneTreeController OpenScene(Guid prefabId, Guid gearTypeId)
    {
        var sceneManager = Substitute.For<ISceneManager>();
        sceneManager.LoadNodeAsync(prefabId).Returns(_ => Task.FromResult(
            Serializer.LoadData<Node>(SceneJson(gearTypeId)) ?? throw new InvalidOperationException("The test scene did not load.")));
        var tree = new SceneTreeController(new AssetManager(), new SettingsService(), null!,
            Substitute.For<IAssetLoader>(), sceneManager, new AssetDatabase());
        tree.OpenAsset(new Prefab { Id = prefabId, RelativePath = "Assets/Scene.prefab" });
        return tree;
    }

    static string SceneJson(Guid gearTypeId)
    {
        var nodeTypeId = TypeRegistry.GetIdOrThrow(typeof(Node));
        var partnerId = Guid.NewGuid();
        return $$$"""
            {"__TypeId":"{{{nodeTypeId:D}}}","Id":"{{{Guid.NewGuid():D}}}","Name":"Scene","Children":[
              {"__TypeId":"{{{nodeTypeId:D}}}","Id":"{{{partnerId:D}}}","Name":"partner"},
              {"__TypeId":"{{{nodeTypeId:D}}}","Id":"{{{Guid.NewGuid():D}}}","Name":"gear","Components":[
                {"__TypeId":"{{{gearTypeId:D}}}","Id":"{{{Guid.NewGuid():D}}}","Teeth":7,"Label":"front",
                 "Target":{"$ref":"{{{partnerId:D}}}"}}]}]}
            """;
    }

    static Node NodeNamed(Node parent, string name) =>
        parent.Children.Single(child => child.Name == name);

    static T Get<T>(object target, string property) =>
        (T)target.GetType().GetProperty(property)!.GetValue(target)!;

    static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    static BuildManager CreateBuild(string project, string appHost)
    {
        var logger = LogBuffer.Provider.CreateLogger("Project.Build");
        var loaded = SettingsService.Load(project)
            ?? throw new InvalidOperationException("The test project settings could not be loaded.");
        ProjectSettingsLoader.LoadFromSources(loaded);
        return new BuildManager(loaded, logger)
        {
            Probe = new UserCodeProbe(appHost, logger) { Timeout = TimeSpan.FromSeconds(60) }.ProbeAsync,
        };
    }

    static void DeleteTree(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
