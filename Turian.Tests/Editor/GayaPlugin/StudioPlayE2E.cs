using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Builds throwaway Studio projects whose user code runs in the real Play worker.</summary>
static class StudioPlayE2E
{
    /// <summary>The TypeId of the engine's node type in scene files.</summary>
    const string NodeTypeId = "f7cc675d-54f2-510b-8e5d-807281e3012d";

    /// <summary>Returns the Release Studio apphost that launches the Play worker; fails when it is not built.</summary>
    public static string? AppHost()
    {
        var appHost = typeof(StudioPlayE2E).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(static metadata => metadata.Key == "TurianStudioAppHost").Value;
        Assert.True(File.Exists(appHost), $"Build the Studio apphost in Release before running this test: {appHost}");
        return appHost;
    }

    /// <summary>Creates a bootstrapped project under <paramref name="root"/> and returns its folder.</summary>
    public static async Task<string> CreateProjectAsync(string root) =>
        await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "project"))
        ?? throw new InvalidOperationException("The test project could not be created.");

    /// <summary>Loads the project settings the way Studio does before it starts Play.</summary>
    public static SettingsService LoadSettings(string project)
    {
        var loaded = SettingsService.Load(project)
            ?? throw new InvalidOperationException("The test project settings could not be loaded.");
        ProjectSettingsLoader.LoadFromSources(loaded);
        var settings = new SettingsService();
        settings.Set(loaded);
        return settings;
    }

    /// <summary>Writes a user script and the .cs.meta that gives its component the TypeId scenes reference.</summary>
    public static void WriteScript(string project, string fileName, Guid typeId, string source)
    {
        var script = Path.Combine(project, "Assets", fileName);
        File.WriteAllText(script, source);
        File.WriteAllText($"{script}.meta", $$"""{ "Id": "{{typeId:D}}" }""");
    }

    /// <summary>Writes a scene file and registers it as an asset, so scenes can load it by id.</summary>
    public static void WriteScene(string project, string fileName, Guid sceneId, string json)
    {
        var scene = Path.Combine(project, "Assets", fileName);
        File.WriteAllText(scene, json);
        Serializer.Save($"{scene}.meta", new Prefab { Id = sceneId, RelativePath = $"Assets/{fileName}" });
    }

    /// <summary>The JSON of a scene file whose single root node is named <paramref name="name"/>.</summary>
    public static string SceneJson(string name, params Guid[] componentTypes)
    {
        var components = string.Join(", ", componentTypes.Select(static id =>
            $$"""{ "__TypeId": "{{id:D}}", "Id": "{{Guid.NewGuid():D}}" }"""));
        return $$"""
            { "__TypeId": "{{NodeTypeId}}", "Name": "{{name}}", "Components": [{{components}}] }
            """;
    }

    /// <summary>Loads the project's settings and starts Play from the given scene JSON.</summary>
    public static Task StartAsync(StudioPlayProcessSession session, string project, string sceneJson,
        CancellationToken cancellationToken) =>
        session.StartFromEditorAsync(LoadSettings(project), sceneJson, "play-e2e", width: 64, height: 64,
            cancellationToken: cancellationToken);

    /// <summary>Waits for the next frame the child streamed and returns it.</summary>
    public static async Task<StudioPlayFrame> WaitForFrameAsync(StudioPlayProcessSession session,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            if (session.TakeLatestFrame() is { } frame)
            {
                return frame;
            }
            await WaitAsync(cancellationToken);
        }
    }

    /// <summary>Polls until <paramref name="condition"/> holds.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await WaitAsync(cancellationToken);
        }
    }

    /// <summary>Asks the worker for its running scene, as serialized.</summary>
    public static async Task<JsonObject> RunningSceneAsync(StudioPlayProcessSession session,
        CancellationToken cancellationToken)
    {
        var reply = await session.SyncRuntimeAsync(null).WaitAsync(cancellationToken);
        return reply is null
            ? []
            : Serializer.ParseNode(Encoding.UTF8.GetString(reply).Split('\n', 2)[1]) as JsonObject ?? [];
    }

    /// <summary>A value of the running root's component that has <paramref name="member"/>, or the fallback.</summary>
    public static T Member<T>(JsonObject scene, string member, T fallback)
    {
        var component = scene["Components"]?.AsArray().Select(static item => item!.AsObject())
            .FirstOrDefault(item => item.ContainsKey(member));
        return component is null ? fallback : component[member]!.GetValue<T>();
    }

    /// <summary>Asks for the running scene until its root is named <paramref name="rootName"/>.</summary>
    public static async Task WaitForRootAsync(StudioPlayProcessSession session, string rootName,
        CancellationToken cancellationToken)
    {
        while ((string?)(await RunningSceneAsync(session, cancellationToken))["Name"] != rootName)
        {
            await Task.Delay(100, cancellationToken);
        }
    }

    /// <summary>Returns the worker process a session currently owns, read through its supervisor.</summary>
    public static Process WorkerProcess(StudioPlayProcessSession session)
    {
        var supervisor = typeof(StudioPlayProcessSession).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(session) ?? throw new InvalidOperationException("The Play worker supervisor was not retained.");
        return typeof(PlayProcessSupervisor).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)
                   ?.GetValue(supervisor) as Process
               ?? throw new InvalidOperationException("The Play worker process was not retained.");
    }

    /// <summary>The unexpected-exit error records Studio logged for Play.</summary>
    public static IReadOnlyList<LogLine> UnexpectedExitRecords() => LogBuffer.Snapshot()
        .Where(static line => line.Category == "Project.Play"
            && line.Text.Contains("Play child exited unexpectedly", StringComparison.Ordinal))
        .ToArray();

    static Task WaitAsync(CancellationToken cancellationToken) => Task.Delay(25, cancellationToken);
}
