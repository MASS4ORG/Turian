namespace Turian.Tests;

/// <summary>Exercises the source-watch lifecycle used when a Studio project opens.</summary>
[Trait("Category", "E2E")]
public sealed class ProjectSessionHotReloadTests
{
    /// <summary>Opening a project begins watching its Assets directory after the initial compile attempt.</summary>
    [Fact]
    public async Task OpeningProject_SchedulesRecompileForEditedUserScript()
    {
        var root = Path.Combine(Path.GetTempPath(), $"turian-hot-reload-{Guid.NewGuid():N}");
        try
        {
            var project = await new ProjectBootstrapper().CreateAsync(root);
            Assert.NotNull(project);
            ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
            using var services = new ServiceCollection().AddEditorServices(NullLogger.Instance).BuildServiceProvider();
            var session = new ProjectSession(services, NullLogger.Instance);
            Assert.True(session.Open(project));

            var build = services.GetRequiredService<BuildManager>();
            var completed = new TaskCompletionSource<BuildTaskStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            build.TaskRunner.TaskCompleted += status =>
            {
                if (status.TaskName == "Compile & Load")
                {
                    completed.TrySetResult(status);
                }
            };

            var source = Path.Combine(project, "Assets", "Game.cs");
            await File.AppendAllTextAsync(source, "\n// Changed after opening the project.\n",
                TestContext.Current.CancellationToken);

            var status = await completed.Task.WaitAsync(TimeSpan.FromSeconds(30),
                TestContext.Current.CancellationToken);
            Assert.Equal("Compile & Load", status.TaskName);
        }
        finally
        {
            PrecastBrickFixture.DeleteTree(root);
        }
    }

    /// <summary>
    /// A settings asset whose type the scripts define is skipped by the open, which reads before they compile; the
    /// host reads again on the UI thread once the assembly swaps in.
    /// </summary>
    [Fact]
    public async Task ReloadingReadsSettingsOfTypesTheScriptsDefine()
    {
        var root = Path.Combine(Path.GetTempPath(), $"turian-settings-reload-{Guid.NewGuid():N}");
        try
        {
            var project = await new ProjectBootstrapper().CreateAsync(root);
            Assert.NotNull(project);
            ProjectPackages.OptOutOfDefault(project, ProjectPackages.RenderBrick);
            const string typeId = "5c0c5a0e-3a7b-4f0e-8d0e-6a3b2f1d9c10";
            var assetId = Guid.NewGuid();
            File.WriteAllText(Path.Combine(project, "Assets", "ScriptSettings.cs"), $$"""
                using MASS4.Attributes;
                using Turian.Engine.Core;
                namespace Usercode;
                [TypeId("{{typeId}}")]
                public sealed class ScriptSettings : ProjectSettingsAsset
                {
                    public string Greeting { get; set; } = "default";
                }
                """);
            var directory = Directory.CreateDirectory(Path.Combine(project, "Assets", "Settings")).FullName;
            File.WriteAllText(Path.Combine(directory, "ScriptSettings.dataasset"), $$"""
                {"__TypeId":"{{typeId}}","Greeting":"hola","SchemaVersion":1,"Id":"{{assetId}}"}
                """);
            File.WriteAllText(Path.Combine(directory, "ScriptSettings.dataasset.meta"), $$"""
                {"__TypeId":"aab4f92b-7216-52d8-b722-7399613c929c","RelativePath":"Assets/Settings/ScriptSettings.dataasset","Labels":[],"Id":"{{assetId}}"}
                """);
            var projectAsset = Path.Combine(project, "Assets", ProjectAsset.FileName);
            var json = JsonNode.Parse(File.ReadAllText(projectAsset))!;
            json["Settings"]!.AsArray().Add(new JsonObject { ["AssetId"] = assetId.ToString() });
            File.WriteAllText(projectAsset, json.ToJsonString());
            using var services = new ServiceCollection().AddEditorServices(NullLogger.Instance).BuildServiceProvider();
            var session = new ProjectSession(services, NullLogger.Instance);
            Assert.True(session.Open(project));
            Assert.True(TypeRegistry.TryGetType("Usercode.ScriptSettings", out var type));
            string Greeting() => (string)type!.GetProperty("Greeting")!.GetValue(
                typeof(ProjectSettingsSet).GetMethod(nameof(ProjectSettingsSet.Get))!.MakeGenericMethod(type)
                    .Invoke(session.Settings!.Loaded, null))!;
            Assert.Equal("default", Greeting());

            session.ReloadSettings();

            Assert.Equal("hola", Greeting());
        }
        finally
        {
            PrecastBrickFixture.DeleteTree(root);
        }
    }
}
