using Turian.BuildInsights.Studio;

namespace Turian.Tests;

/// <summary>Exercises the Studio menu, manifest picker, dependency inspector and live asset reveal.</summary>
[Collection(SerialTests.Name)]
public sealed class BuildInsightsPanelTests : IDisposable
{
    const string panelId = "gaya.turian.buildInsights";
    const string openId = "buildInsights/open-manifest";
    const string jumpId = "buildInsights/jump-to-asset";
    readonly string directory = Directory.CreateTempSubdirectory("turian-insights-panel-").FullName;
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1280, 1100));
    readonly Font font = Font.FromFamilyName("sans-serif", 14);
    readonly IInputHandler input = Substitute.For<IInputHandler>();

    /// <summary>Loads a real manifest and follows a two-hop link before revealing its live source asset.</summary>
    [Fact]
    public void OpensManifestAndRevealsSourceFromDependencyInspector()
    {
        var projectFolder = Directory.CreateDirectory(Path.Combine(directory, "Assets"));
        var manifestPath = Path.Combine(directory, "example.build-manifest.json");
        var root = Asset("Scene.prefab", BuildIncludeReason.ShippedRoot);
        var model = Asset("Model.glb", BuildIncludeReason.DependencyOf);
        var mesh = Asset("Model.glb", BuildIncludeReason.DependencyOf);
        root.Packages = ["base.oap"];
        model.Packages = ["base.oap"];
        mesh.Packages = ["base.oap"];
        root.WitnessPath = [root.Id];
        root.DirectDependencies = [model.Id];
        model.WitnessPath = [root.Id, model.Id];
        model.DirectDependents = [root.Id];
        model.DirectDependencies = [mesh.Id];
        mesh.SourceGuid = model.Id;
        mesh.WitnessPath = [root.Id, model.Id, mesh.Id];
        mesh.DirectDependents = [model.Id];
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new BuildManifest { Assets = [root, model, mesh] }));

        var panels = new PanelRegistry();
        var commands = new CommandRegistry();
        var menus = new MenuRegistry();
        var context = Substitute.For<IPluginContext>();
        context.Panels.Returns(panels);
        context.Commands.Returns(commands);
        context.Menus.Returns(menus);
        new BuildInsightsPlugin().Configure(context);
        var descriptor = Assert.Single(panels.All, static candidate => candidate.Id == panelId);
        Assert.False(descriptor.OpenByDefault);

        var settings = new SettingsService();
        settings.Set(new AppSettings { ProjectAbsoluteDir = directory });
        var database = new AssetDatabase();
        Assert.True(database.RegisterAsset(new Prefab
        {
            Id = model.Id,
            RelativePath = Path.Combine(projectFolder.FullName, "Model.glb"),
        }));
        Assert.True(database.RegisterChildAsset(model.Id, new Prefab { Id = mesh.Id }));
        var reveal = new AssetRevealService();
        var revealed = new List<Guid>();
        reveal.Requested += revealed.Add;
        var shell = Substitute.For<IShellHost>();
        var accessor = Substitute.For<IPanelAccessor>();
        var picker = Substitute.For<IFileDialogService>();
        FileDialogRequest? request = null;
        picker.When(dialogs => dialogs.Show(Arg.Any<FileDialogRequest>()))
            .Do(call => request = call.Arg<FileDialogRequest>());

        using var services = new ServiceCollection().AddSingleton(settings).AddSingleton(database)
            .AddSingleton(reveal).AddSingleton(shell).AddSingleton(accessor).AddSingleton(picker).BuildServiceProvider();
        Assert.Empty(menus.ItemsFor(MenuIds.View));
        Assert.True(commands.TryGet(panelId, out var command));
        command.Execute(services);
        shell.Received(1).ShowPanel(panelId);
        var panel = descriptor.Factory(services);
        using var cleanup = panel as IDisposable;
        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns(string.Empty);
        var gui = new Gui { Input = input };
        void Frame() => WorkbenchFrame.Render(gui, surface, font, panel.Render);
        LayoutNode? Find(string id) => WorkbenchFrame.Descendants(gui.RootNode!).FirstOrDefault(node => node.Id == id);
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
            Frame();
        }

        Frame();
        Frame();
        Click(openId);
        Assert.NotNull(request);
        Assert.Equal(FileDialogMode.OpenFile, request.Mode);
        request.OnComplete!(manifestPath);
        Frame();
        Frame();
        Click("buildInsights/report-details");
        Assert.NotNull(Find("buildInsights/report-details/content"));
        Click("buildInsights/report-details");
        Click($"table/row{root.Id:D}");
        Assert.Null(Find("buildInsights/assets"));
        Assert.NotNull(Find("buildInsights/close"));
        Assert.Null(Find($"buildInsights/callees/{model.Id:D}"));
        Click("buildInsights/references");
        Assert.NotNull(Find($"buildInsights/callees/{model.Id:D}"));
        Assert.Null(Find($"buildInsights/callees/{mesh.Id:D}"));
        Click("buildInsights/Callees/depth/2");
        Click($"buildInsights/callees/{mesh.Id:D}");
        Assert.NotNull(Find($"buildInsights/witness/{root.Id:D}"));
        Assert.NotNull(Find($"buildInsights/callers/{model.Id:D}"));
        Assert.NotNull(Find($"buildInsights/callers/{root.Id:D}"));
        Click("buildInsights/all-roots");
        Assert.NotNull(Find($"buildInsights/root/{root.Id:D}"));
        Click(jumpId);
        Assert.Equal([model.Id], revealed);
        accessor.Received(1).Panel(GayaPlugin.AssetsPanelId);
        shell.Received(1).ShowPanel(GayaPlugin.AssetsPanelId);

        Click("buildInsights/close");
        Assert.Null(Find(jumpId));
        Assert.NotNull(Find("buildInsights/assets"));
        Click($"table/row{root.Id:D}");
        Assert.NotNull(Find(jumpId));
        input.IsKeyPressed(GKey.Escape).Returns(true);
        Frame();
        input.IsKeyPressed(GKey.Escape).Returns(false);
        Assert.NotNull(Find("buildInsights/assets"));
        Click("buildInsights/manage-packages");
        shell.Received(1).ShowPanel(GayaPlugin.BuildProfilesPanelId);

        settings.Set(new AppSettings { ProjectAbsoluteDir = Path.Combine(directory, "another-project") });
        Frame();
        Assert.Null(Find(jumpId));
    }

    static BuildManifestAsset Asset(string name, BuildIncludeReason reason)
    {
        var id = Guid.NewGuid();
        return new BuildManifestAsset { Id = id, SourceGuid = id, ProjectRelativePath = $"Assets/{name}", Reason = reason };
    }

    /// <summary>Releases the offscreen drawing surface and removes the manifest fixture.</summary>
    public void Dispose()
    {
        font.Dispose();
        surface.Dispose();
        Directory.Delete(directory, recursive: true);
    }
}
