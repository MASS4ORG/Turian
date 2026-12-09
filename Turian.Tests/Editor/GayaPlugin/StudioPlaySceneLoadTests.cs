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
