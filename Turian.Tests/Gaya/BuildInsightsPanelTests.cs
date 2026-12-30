using Turian.BuildInsights.Studio;

namespace Turian.Tests;

/// <summary>Exercises the Build Insights window over a real project, its exported builds and its build profile.</summary>
[Collection(SerialTests.Name)]
public sealed class BuildInsightsPanelTests : IDisposable
{
    const string panelId = "gaya.turian.buildInsights";
    readonly string root = Directory.CreateTempSubdirectory("turian-insights-panel-").FullName;
    readonly SettingsService settings = new();
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly BuildManager build;
    readonly AssetAutoSave autoSave;
    readonly BuildDeliverySession deliveries;
    readonly ServiceProvider services;
    readonly AssetRevealService reveal = new();
    readonly IShellHost shell = Substitute.For<IShellHost>();
    readonly ICommandCatalog catalog = Substitute.For<ICommandCatalog>();
    readonly IFileDialogService dialogs = Substitute.For<IFileDialogService>();
    readonly IPanel panel;
    readonly Gui gui;
    readonly IInputHandler input = Substitute.For<IInputHandler>();
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1280, 720));
    readonly Font font = Font.FromFamilyName("sans-serif", 14);
    readonly BuildManifestAsset scene = Asset("scene.prefab", "Prefab", BuildIncludeReason.ShippedRoot, 900);
    readonly BuildManifestAsset model = Asset("Models/Tree.gltf", "ModelImportAsset", BuildIncludeReason.DependencyOf, 400);
    readonly BuildManifestAsset mesh = Asset("Models/Tree.gltf", "MeshAsset", BuildIncludeReason.DependencyOf, 3000);
    readonly BuildManifestAsset unused = Asset("Old/Unused.material", "MaterialAsset", BuildIncludeReason.Untracked, 200);
    readonly BuildManifestAsset nameless = Asset("", "DataAssetAsset", BuildIncludeReason.DependencyOf, 100);
    int command;

    /// <summary>Creates a project with one build profile and the panel as the plugin registers it.</summary>
    public BuildInsightsPanelTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "Assets", "Models"));
        File.WriteAllText(Path.Combine(root, "Assets", "Models", "Tree.gltf"), "{}");
        var project = new AppSettings { Title = "Insights", ProjectAbsoluteDir = root };
        settings.Set(project);
        ProjectSettingsFiles.CreateProjectAsset(project, [], []);
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        ProjectSettingsFiles.CreateBuildProfile(project, new BuildProfile { Name = "Client" });
        build = new BuildManager(project, NullLogger.Instance);
        importer = new AssetImporter(NullLogger.Instance, database, settings, build);
        importer.StopMonitoring();
        var loader = Substitute.For<IAssetLoader>();
        loader.LoadContentAsync<DataAsset>(Arg.Any<Guid>()).Returns(call =>
            Task.FromResult(new AssetSourceIndex(root).Load(call.Arg<Guid>())));
        var assets = new AssetManager();
        var tree = new SceneTreeController(assets, settings, importer, loader, Substitute.For<ISceneManager>(),
            database);
        var undo = new UndoService(tree, new NodeInspectorController(assets), assets, loader);
        var inspections = new AssetInspectionService(importer, new AssetTypeCatalog(), settings, loader,
            NullLogger.Instance);
        autoSave = new AssetAutoSave(inspections, TimeSpan.FromHours(1));
        deliveries = new BuildDeliverySession(settings, inspections, autoSave, undo);

        Link(scene, model);
        Link(model, mesh);
        Link(scene, nameless);
        mesh.SourceGuid = model.Id;

        catalog.Find("gaya.turian.export").Returns(new CommandDescriptor("gaya.turian.export", "Export",
            _ => command++));
        var panels = new PanelRegistry();
        var context = Substitute.For<IPluginContext>();
        context.Panels.Returns(panels);
        context.Commands.Returns(new CommandRegistry());
        new BuildInsightsPlugin().Configure(context);
        var descriptor = Assert.Single(panels.All, static candidate => candidate.Id == panelId);
        Assert.False(descriptor.OpenByDefault);
        services = new ServiceCollection().AddSingleton(settings).AddSingleton(database).AddSingleton(reveal)
            .AddSingleton(shell).AddSingleton(Substitute.For<IPanelAccessor>()).AddSingleton(dialogs)
            .AddSingleton(catalog).AddSingleton(deliveries).BuildServiceProvider();
        panel = descriptor.Factory(services);

        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns(string.Empty);
        gui = new Gui { Input = input };
    }

    /// <summary>With no export the window says so and offers to build, then loads the build by itself.</summary>
    [Fact]
    public void LoadsTheNewestBuildByItself()
    {
        Frame();
        Assert.Null(Find("buildInsights/tabs"));
        Click("buildInsights/empty-build");
        Assert.Equal(1, command);

        Export("Older", DateTime.UtcNow.AddHours(-2), [scene]);
        Export("Client", DateTime.UtcNow.AddMinutes(-1), [scene, model, mesh, unused, nameless]);
        Thread.Sleep(1100);
        Frame();
        Frame();

        Assert.NotNull(Find($"buildInsights/large/{scene.Id:D}"));
        Assert.NotNull(Find($"buildInsights/large/{unused.Id:D}"));
    }

    /// <summary>Imported parts fold into their source file, which always has a name.</summary>
    [Fact]
    public void FoldsPartsAndNamesEveryRow()
    {
        Open();
        Click("buildInsights/tile/assets");

        Assert.NotNull(Find($"table/row{model.Id:D}"));
        Assert.Null(Find($"table/row{mesh.Id:D}"));
        Assert.NotNull(Find($"table/row{nameless.Id:D}"));
        var report = new BuildReport(Manifest([scene, model, mesh, unused, nameless]));
        Assert.Equal(4, report.Rows.Count);
        Assert.Equal(("Tree.gltf", 1, 3400L), Folded(report.Find(model.Id)!));
        Assert.Equal($"Data asset {nameless.Id.ToString("N")[..8]}", report.Find(nameless.Id)!.Name);
        Assert.Equal([scene.Id, model.Id], report.Why(model.Id));
        Assert.Equal([scene.Id], report.UsedBy(model.Id));
    }

    /// <summary>A link selects its file beside the list, and back returns to the file shown before.</summary>
    [Fact]
    public void FollowsLinksAndGoesBack()
    {
        Open();
        Click($"buildInsights/large/{scene.Id:D}");
        Assert.NotNull(Find("buildInsights/assets"));
        Assert.Null(Find($"buildInsights/used-by/{scene.Id:D}"));

        Click($"buildInsights/uses/{model.Id:D}");
        Assert.NotNull(Find("buildInsights/assets"));
        Assert.NotNull(Find($"buildInsights/used-by/{scene.Id:D}"));
        var revealed = new List<Guid>();
        reveal.Requested += revealed.Add;
        var source = Path.Combine(root, "Assets", "Models", "Tree.gltf");
        Assert.True(database.RegisterAsset(new Prefab { Id = model.Id, RelativePath = source }));
        Click("buildInsights/reveal");
        Assert.Equal([model.Id], revealed);

        Click("buildInsights/back");
        Assert.NotNull(Find($"buildInsights/uses/{model.Id:D}"));
    }

    /// <summary>A fix button on an issue writes the choice to the build profile the build came from.</summary>
    [Fact]
    public void LeavesUnusedAssetsOutOfTheProfile()
    {
        Open();
        Click("buildInsights/tile/savable");
        Click("buildInsights/issue/Unreferenced/leave-all");

        var delivery = Assert.Single(BuildProfiles.List(settings.Settings!)).Profile.Profile.Delivery;
        Assert.Equal([unused.Id], delivery!.Exclude);
        Assert.Null(Find("buildInsights/issue/Unreferenced/leave-all"));
        Assert.Null(Find($"buildInsights/issue/Unreferenced/item/{unused.Id:D}/leave"));
    }

    /// <summary>Leaving out is only offered when nothing that stays in the build needs the asset.</summary>
    [Fact]
    public void NeededAssetsCannotBeLeftOut()
    {
        var part = Asset("Old/Part.png", "TextureAsset", BuildIncludeReason.Untracked, 50);
        unused.DirectDependencies.Add(part.Id);
        part.DirectDependents.Add(unused.Id);
        Export("Client", DateTime.UtcNow, [scene, model, mesh, unused, nameless, part]);
        Frame();
        Frame();
        Click("buildInsights/tile/savable");
        Assert.Null(Find($"buildInsights/issue/Unreferenced/item/{part.Id:D}/leave"));
        Click($"buildInsights/issue/Unreferenced/item/{unused.Id:D}/keep");
        Click("buildInsights/issue/Unreferenced/leave-all");
        var delivery = Assert.Single(BuildProfiles.List(settings.Settings!)).Profile.Profile.Delivery;
        Assert.Equal([unused.Id], delivery!.AlwaysInclude);
        Assert.Empty(delivery.Exclude);

        Click($"buildInsights/issue/Unreferenced/item/{unused.Id:D}");
        Assert.NotNull(Find("buildInsights/leave-out"));
        Click($"table/row{model.Id:D}");
        Assert.NotNull(Find("buildInsights/reveal"));
        Assert.Null(Find("buildInsights/leave-out"));
    }

    /// <summary>The other buttons open the Asset Packages window and a manifest from elsewhere.</summary>
    [Fact]
    public void OpensAssetPackagesAndOtherManifests()
    {
        FileDialogRequest? request = null;
        dialogs.When(d => d.Show(Arg.Any<FileDialogRequest>())).Do(call => request = call.Arg<FileDialogRequest>());
        Frame();
        Click("buildInsights/packages");
        shell.Received(1).ShowPanel("gaya.turian.assetPackages");

        Click("buildInsights/open");
        var elsewhere = Path.Combine(root, "ci.build-manifest.json");
        File.WriteAllText(elsewhere, JsonSerializer.Serialize(Manifest([scene], profile: false)));
        request!.OnComplete!(elsewhere);
        Frame();
        Frame();
        Assert.NotNull(Find($"buildInsights/large/{scene.Id:D}"));
    }

    static (string, int, long) Folded(AssetRow row) => (row.Name, row.Parts, row.Stored);

    void Open()
    {
        Export("Client", DateTime.UtcNow, [scene, model, mesh, unused, nameless]);
        Frame();
        Frame();
    }

    BuildManifest Manifest(List<BuildManifestAsset> assets, bool profile = true) => new()
    {
        ProfileId = profile ? BuildProfiles.List(settings.Settings!)[0].Id.ToString("D") : string.Empty,
        Packages = [new BuildManifestPackage { PackageId = "base", FileName = "base.oap", TotalPackagedBytes = 5000 }],
        Assets = assets,
    };

    void Export(string name, DateTime written, List<BuildManifestAsset> assets)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Output", name)).FullName,
            "Game.build-manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(Manifest(assets)));
        File.SetLastWriteTimeUtc(path, written);
    }

    static void Link(BuildManifestAsset from, BuildManifestAsset to)
    {
        from.DirectDependencies.Add(to.Id);
        to.DirectDependents.Add(from.Id);
        to.WitnessPath = [.. from.WitnessPath, to.Id];
    }

    static BuildManifestAsset Asset(string path, string type, BuildIncludeReason reason, long bytes)
    {
        var id = Guid.NewGuid();
        return new BuildManifestAsset
        {
            Id = id,
            SourceGuid = id,
            ProjectRelativePath = path.Length > 0 ? $"Assets/{path}" : string.Empty,
            AssetType = $"Turian.Engine.Core.{type}",
            Reason = reason,
            RawBytes = bytes,
            PackagedBytes = bytes,
            Packages = ["base"],
            WitnessPath = reason == BuildIncludeReason.ShippedRoot ? [id] : [],
        };
    }

    void Frame()
    {
        surface.Canvas.Clear(new SKColor(24, 25, 29));
        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
    }

    LayoutNode? Find(string id) => Walk(gui.RootNode!).FirstOrDefault(node => node.Id == id);

    static IEnumerable<LayoutNode> Walk(LayoutNode node) => new[] { node }.Concat(node.Children.SelectMany(Walk));

    void Click(string id)
    {
        var node = Find(id);
        Assert.NotNull(node);
        input.MousePosition.Returns(node.Rect.Center);
        Frame();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
        Frame();
        input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
        input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
        Frame();
        input.MousePosition.Returns(new Vector2(-1));
        Frame();
    }

    /// <summary>Releases the drawing surface and removes the project.</summary>
    public void Dispose()
    {
        services.Dispose();
        deliveries.Dispose();
        importer.Dispose();
        build.Dispose();
        font.Dispose();
        surface.Dispose();
        Directory.Delete(root, recursive: true);
    }
}
