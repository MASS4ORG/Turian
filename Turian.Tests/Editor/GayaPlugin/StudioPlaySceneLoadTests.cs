using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Release gate: a scene change from input-driven user code keeps the session alive; latency is sampled.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlaySceneLoadTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    static string SceneProbeSource(Guid secondSceneId) => $$"""
        using System.Text.Json.Serialization;
        namespace Usercode;
        public sealed class SceneLoadProbe : Component
        {
            [InjectService, JsonIgnore]
            public IInputSource? Input { get; private set; }

            [InjectService, JsonIgnore]
            public ISceneManager? Scenes { get; private set; }

            public override void OnUpdate(float deltaTime)
            {
                if (Input?.WasKeyPressed(Silk.NET.Input.Key.A) == true)
                {
                    _ = Scenes?.LoadSceneAsync(new Guid("{{secondSceneId:D}}"), LoadSceneMode.Single);
                }
            }
        }
        """;

    /// <summary>Loading a second scene from an input callback keeps frames flowing and shows the new root.</summary>
    [Fact]
    public async Task SceneChangeFromInputCallbackKeepsThePlaySessionAlive()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-scene-change-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var probe = Guid.NewGuid();
            var second = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "SceneLoadProbe.cs", probe, SceneProbeSource(second));
            StudioPlayE2E.WriteScene(project, "scene-02.prefab", second, StudioPlayE2E.SceneJson("Second Scene"));
            var sceneJson = StudioPlayE2E.SceneJson("First Scene", probe);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await StudioPlayE2E.StartAsync(session, project, sceneJson, token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            await StudioPlayE2E.WaitForRootAsync(session, "First Scene", token);

            await session.SendInputAsync(key: "A", down: true);
            await StudioPlayE2E.WaitForRootAsync(session, "Second Scene", token);
            Assert.True(session.IsActive);
            Assert.Equal(PlayState.Playing, session.State);
            for (var frame = 0; frame < 3; frame++)
            {
                await StudioPlayE2E.WaitForFrameAsync(session, token);
            }
            Assert.True(session.IsActive);
            Assert.Empty(StudioPlayE2E.UnexpectedExitRecords());
            await session.StopAsync();
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            throw new InvalidOperationException($"Scene change gate failed: {error.Message}{Environment.NewLine}"
                + $"Output:{Environment.NewLine}{childOutput}", error);
        }
        finally
        {
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // Studio's stand-in for the user component: the same TypeId and members, but the game never runs on it.
    [TypeId("5b1f0d3a-8c57-4d8e-9a57-6f4d1c2b7e12")]
    sealed class LiveProbe : Component
    {
        public int Score { get; private set; }
        int ticks;
        [Show] public int Ticks => ticks;
        [Show] public int[] Rounds => [ticks, ticks];
        // Never called; it keeps both members assignable, as in the script.
        public void Play(int value) => (Score, ticks) = (value, value);
    }

    const string LiveProbeSource = """
        namespace Usercode;
        public sealed class LiveProbe : Component
        {
            public int Score { get; private set; }
            int ticks;
            [Show] public int Ticks => ticks;
            [Show] public int[] Rounds => [ticks, ticks];
            [Show] public object Self => this;
            [Show] public int Broken => throw new System.InvalidOperationException();
            public override void OnUpdate(float deltaTime) => (Score, ticks) = (7, 42);
        }
        """;

    /// <summary>
    /// The Inspector form of the running scene's mirror shows what the game holds: a member the scene carries as in
    /// edit mode, one it does not carry read-only. The edited scene's form is left as it was.
    /// </summary>
    [Fact]
    public async Task RunningValuesReachTheInspectorForm()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-live-values-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var probe = new Guid("5b1f0d3a-8c57-4d8e-9a57-6f4d1c2b7e12");
            StudioPlayE2E.WriteScript(project, "LiveProbe.cs", probe, LiveProbeSource);
            var edited = new Node { Name = "Live" };
            edited.AddComponent(new LiveProbe());
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            var assets = new AssetManager();
            var tree = new SceneTreeController(assets, new SettingsService(), null!, Substitute.For<IAssetLoader>(),
                Substitute.For<ISceneManager>(), new AssetDatabase());
            var scene = new Prefab { Id = Guid.NewGuid(), RelativePath = "Assets/scene.asset" };
            assets.OpenAsset(scene);
            tree.OpenAsset(scene);
            tree.ReplaceSceneRoot(scene.Id, edited);
            var inspector = new NodeInspectorController(assets);
            inspector.Select(edited);
            var documents = Substitute.For<IDocumentService>();
            documents.Active.Returns(new Gaya.Sdk.DocumentInfo("play-e2e", "scene", "Scene"));
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));
            using var mirror = new RuntimeSceneMirror(session, tree, inspector, assets, documents);

            await StudioPlayE2E.StartAsync(session, project, Serializer.Serialize(edited), token);
            await StudioPlayE2E.WaitUntilAsync(() =>
            {
                mirror.Tick();
                return !ReferenceEquals(tree.CurrentSceneRoot, edited) && Field("Ticks").GetValue() is 42;
            }, token);

            Assert.True(Field("Ticks").IsReadOnly);
            Assert.Equal([42, 42], Assert.IsType<int[]>(Field("Rounds").GetValue()));
            Assert.Equal(7, Field("Score").GetValue());
            Assert.False(Field("Score").IsReadOnly);
            var shown = inspector.SelectedNode!.GetComponent<LiveProbe>()!;
            var values = LiveValues.Read(inspector.SelectedNode, [edited.Id])[shown.Id.ToString()]!.AsObject();
            Assert.Equal(["Ticks", "Rounds"], values.Select(static value => value.Key));

            await session.StopAsync();
            mirror.Tick();

            Assert.Same(edited, inspector.SelectedNode);
            Assert.Equal(0, Field("Ticks").GetValue());
            Assert.True(Field("Ticks").IsReadOnly);
            Assert.False(Field("Score").IsReadOnly);

            FormField Field(string name) => InspectorForms.BuildForNode(inspector.SelectedNode!).Sections[1].Fields
                .Single(field => field.Name == name);
        }
        finally
        {
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>Input sent to the worker and drawn back is sampled, and its p95 is reported.</summary>
    [Fact]
    public async Task InputToDrawnFrameLatencyIsSampled()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-latency-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await StudioPlayE2E.StartAsync(session, project, StudioPlayE2E.SceneJson("Latency scene"), token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            for (var round = 0; round < 30; round++)
            {
                await session.SendInputAsync(key: "A", down: round % 2 == 0);
                var frame = await StudioPlayE2E.WaitForFrameAsync(session, token);
                session.InputLatency.Drawn(frame.AppliedInputSequence);
            }

            Assert.True(session.InputLatency.Count > 0);
            TestContext.Current.SendDiagnosticMessage("Play input latency p95 {0:F1} ms over {1} samples",
                session.InputLatency.P95Milliseconds(), session.InputLatency.Count);
            await session.StopAsync();
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            throw new InvalidOperationException($"Latency gate failed: {error.Message}{Environment.NewLine}"
                + $"Output:{Environment.NewLine}{childOutput}", error);
        }
        finally
        {
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
