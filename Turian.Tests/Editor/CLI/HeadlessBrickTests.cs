namespace Turian.Tests;

/// <summary>Checks that source brick components remain available while headless scenes deserialize.</summary>
[Trait("Category", "E2E")]
[Collection(SerialTests.Name)]
public sealed class HeadlessBrickTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-headless-brick-").FullName;

    /// <inheritdoc/>
    public void Dispose() => PrecastBrickFixture.DeleteTree(root);

    /// <summary>Loading user code preserves a brick's component type through scene inspection, with either import mode.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SceneInspectionKeepsSourceBrickComponentsLoaded(bool reimport)
    {
        var (project, scene) = await CreateProjectAsync();
        var baseline = await PrecastBrickFixture.RunCli(root, "scene", project, "--scene", scene, "--reimport");
        Assert.True(baseline.ExitCode == 0, baseline.Output);
        Assert.Contains("MissingComponent: 1", baseline.Output, StringComparison.Ordinal);

        string[] arguments =
            ["scene", project, "--scene", scene, "--load-usercode", .. reimport ? (string[])["--reimport"] : []];
        var loaded = await PrecastBrickFixture.RunCli(root, arguments);

        Assert.True(loaded.ExitCode == 0, loaded.Output);
        Assert.Contains("HeadlessComponent: 1", loaded.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("MissingComponent", loaded.Output, StringComparison.Ordinal);
    }

    /// <summary>A play session registers a source brick's services, whatever the game's own classes are called.</summary>
    [Fact]
    public async Task PlayModeInjectsSourceBrickServices()
    {
        var (project, scene) = await CreateProjectAsync();
        File.Delete(Path.Combine(project, "Assets", "Game.cs"));
        File.WriteAllText(Path.Combine(project, "Assets", "Other.cs"), "namespace Usercode; public sealed class Other { }");
        File.WriteAllText(Path.Combine(root, "user.mateo.headless", "Runtime", "HeadlessComponent.cs"), """
            using System;
            using Microsoft.Extensions.DependencyInjection;
            using Turian.Engine.Core;
            namespace Mateo.Headless;
            public sealed class Greeter { }
            public sealed class GreeterModule : IEngineServiceModule
            {
                public void ConfigureServices(IServiceCollection services) => services.AddSingleton<Greeter>();
            }
            public sealed class HeadlessComponent : Component
            {
                [InjectService(Optional = true), System.Text.Json.Serialization.JsonIgnore]
                public Greeter Greeter { get; private set; }
                public override void OnStart() => Console.WriteLine(Greeter is null ? "greeter missing" : "greeter injected");
            }
            """);

        var played = await PrecastBrickFixture.RunCli(root, "playmode", project, "--scene", scene, "--load-usercode",
            "--reimport", "--frames", "3");

        Assert.True(played.ExitCode == 0, played.Output);
        Assert.Contains("greeter injected", played.Output, StringComparison.Ordinal);
    }

    /// <summary>The preparation owner keeps source types registered until scene processing completes.</summary>
    [Fact]
    public async Task PreparationLifetimeOwnsLoadedSourceTypes()
    {
        var (project, scene) = await CreateProjectAsync();
        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Headless brick" };
        ProjectSettingsLoader.LoadFromSources(settings);
        Assert.Null(await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: false, loadUserCode: false));
        var preparation = await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: true, loadUserCode: true);
        Assert.NotNull(preparation);
        Assert.True(preparation.IsAssemblyLoaded);
        using (var headless = global::Turian.Editor.CLI.HeadlessProject.Open(settings,
                   NullLogger.Instance, withGraphics: false))
        {
            var component = Assert.Single(headless.LoadScene(scene).Components);
            Assert.Equal("Mateo.Headless.HeadlessComponent", component.GetType().FullName);
        }

        preparation.Dispose();
        Assert.False(preparation.IsAssemblyLoaded);
        Assert.False(TypeRegistry.TryGetType("Mateo.Headless.HeadlessComponent", out _));
    }

    /// <summary>A fresh import can deserialize metadata whose asset type is supplied by a source brick.</summary>
    [Fact]
    public async Task SourceBrickAssetTypesLoadBeforeTheFirstImport()
    {
        var (project, _) = await CreateProjectAsync();
        const string typeId = "4d34c337-722d-4b6c-84b1-56a511d4ec7f";
        var assetId = Guid.NewGuid();
        var brick = Path.Combine(root, "user.mateo.headless");
        File.WriteAllText(Path.Combine(brick, "Runtime", "HeadlessPrefab.cs"), $$"""
            using MASS4.Attributes;
            using Turian.Engine.Core;
            namespace Mateo.Headless;
            [TypeId("{{typeId}}")]
            public sealed class HeadlessPrefab : Prefab { }
            """);
        var path = Path.Combine(project, "Assets", "source.prefab");
        Serializer.Save(path, new Node { Name = "Source brick asset" });
        File.WriteAllText(path + ".meta", $$"""
            {"__TypeId":"{{typeId}}","RelativePath":"Assets/source.prefab","Id":"{{assetId}}"}
            """);
        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Source asset" };
        ProjectSettingsLoader.LoadFromSources(settings);

        using var preparation = await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: true, loadUserCode: true);
        Assert.True(preparation!.IsAssemblyLoaded);
        var database = new AssetDatabase();
        database.LoadCatalogFromProject(project);

        Assert.True(database.Assets.TryGetValue(assetId, out var record));
        Assert.Equal("Mateo.Headless.HeadlessPrefab", record.AssetTypeName);
        Assert.True(File.Exists(record.ResolveContentPath()));
    }

    /// <summary>
    /// A source brick's settings asset is skipped when the project reads its settings before the brick's types exist, so
    /// opening the project reads them again.
    /// </summary>
    [Fact]
    public async Task SourceBrickSettingsAreReadOnceTheirTypesAreLoaded()
    {
        var (project, _) = await CreateProjectAsync();
        const string typeId = "0b0f3f0d-3d0e-4c53-9c36-3a1d5f0f8e11";
        var assetId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(root, "user.mateo.headless", "Runtime", "HeadlessSettings.cs"), $$"""
            using MASS4.Attributes;
            using Turian.Engine.Core;
            namespace Mateo.Headless;
            [TypeId("{{typeId}}")]
            public sealed class HeadlessSettings : ProjectSettingsAsset
            {
                public string Greeting { get; set; } = "default";
            }
            """);
        var settingsDirectory = Directory.CreateDirectory(Path.Combine(project, "Assets", "Settings")).FullName;
        File.WriteAllText(Path.Combine(settingsDirectory, "HeadlessSettings.dataasset"), $$"""
            {"__TypeId":"{{typeId}}","Greeting":"hola","SchemaVersion":1,"Id":"{{assetId}}"}
            """);
        File.WriteAllText(Path.Combine(settingsDirectory, "HeadlessSettings.dataasset.meta"), $$"""
            {"__TypeId":"aab4f92b-7216-52d8-b722-7399613c929c","RelativePath":"Assets/Settings/HeadlessSettings.dataasset","Labels":[],"Id":"{{assetId}}"}
            """);
        var projectAsset = Path.Combine(project, "Assets", ProjectAsset.FileName);
        var json = JsonNode.Parse(File.ReadAllText(projectAsset))!;
        json["Settings"]!.AsArray().Add(new JsonObject { ["AssetId"] = assetId.ToString() });
        File.WriteAllText(projectAsset, json.ToJsonString());
        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Headless settings" };
        ProjectSettingsLoader.LoadFromSources(settings);

        using var preparation = await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: true, loadUserCode: true);
        using var headless = global::Turian.Editor.CLI.HeadlessProject.Open(settings, NullLogger.Instance,
            withGraphics: false, preparation!.ActiveUserAssembly);

        Assert.True(TypeRegistry.TryGetType("Mateo.Headless.HeadlessSettings", out var type));
        var loaded = typeof(ProjectSettingsSet).GetMethod(nameof(ProjectSettingsSet.Get))!.MakeGenericMethod(type!)
            .Invoke(settings.Loaded, null)!;
        Assert.Equal("hola", type!.GetProperty("Greeting")!.GetValue(loaded));
    }

    /// <summary>The component-test project references the packages a brick declares, so tests can name its types.</summary>
    [Fact]
    public async Task TestProjectReferencesTheBricksPackages()
    {
        var (project, _) = await CreateProjectAsync();
        var manifest = Path.Combine(root, "user.mateo.headless", "package.json");
        var json = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        json["nuget"] = new JsonObject { ["Mateo.Headless.Package"] = "1.2.3" };
        File.WriteAllText(manifest, json.ToJsonString());
        ProjectPackages.Invalidate(project);
        var settings = (BuildAppSettings)new BuildAppSettings().Load(SettingsService.Load(project)!);
        ProjectSettingsLoader.LoadFromSources(settings);

        var tests = CsProjectGenerator.GenerateTests(settings, NullLogger.Instance);

        Assert.Contains(tests.Items, static item => item.ItemType == "PackageReference"
            && item.Include == "Mateo.Headless.Package");
    }

    /// <summary>A failed compilation leaves the diagnostic host able to report unavailable component placeholders.</summary>
    [Fact]
    public async Task FailedCompilationLeavesSourceComponentsUnavailable()
    {
        var (project, scene) = await CreateProjectAsync();
        File.WriteAllText(Path.Combine(project, "Assets", "Game.cs"), "invalid C# source");
        var settings = new BuildAppSettings { ProjectAbsoluteDir = project, Title = "Broken headless brick" };
        ProjectSettingsLoader.LoadFromSources(settings);

        using var preparation = await global::Turian.Editor.CLI.Program.PrepareProjectAsync(settings,
            reimport: true, loadUserCode: true);

        Assert.NotNull(preparation);
        Assert.False(preparation.IsAssemblyLoaded);
        using var headless = global::Turian.Editor.CLI.HeadlessProject.Open(settings,
            NullLogger.Instance, withGraphics: false);
        Assert.IsType<MissingComponent>(Assert.Single(headless.LoadScene(scene).Components));
    }

    async Task<(string Project, string Scene)> CreateProjectAsync()
    {
        var brick = BrickService.New(root, "user.mateo.headless");
        using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(brick, "Runtime", "HeadlessComponent.cs.meta")));
        var typeId = meta.RootElement.GetProperty("Id").GetGuid();
        var project = (await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "project")))!;
        ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
        BrickService.Add(project, "user.mateo.headless", $"file:{brick}");
        var scene = Path.Combine(project, "Assets", "headless.prefab");
        File.WriteAllText(scene, $$"""
            {
              "__TypeId": "f7cc675d-54f2-510b-8e5d-807281e3012d",
              "Name": "Brick scene",
              "Components": [{ "__TypeId": "{{typeId}}", "Id": "{{Guid.NewGuid()}}" }]
            }
            """);

        return (project, scene);
    }
}
