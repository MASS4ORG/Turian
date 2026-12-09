namespace Turian.Tests;

/// <summary>Release gate: a user script that does not compile fails Play's start; Play starts once it is fixed.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlayStartupTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    const string BrokenSource = """
        namespace Usercode;
        public sealed class StartupProbe : Component
        {
            public override void OnUpdate(float deltaTime)
            {
                var value = ;
            }
        }
        """;

    const string FixedSource = """
        namespace Usercode;
        public sealed class StartupProbe : Component
        {
            public override void OnUpdate(float deltaTime)
            {
            }
        }
        """;

    /// <summary>A compile error stops Play's start with the compiler text logged; the fixed script then plays.</summary>
    [Fact]
    public async Task CompileErrorFailsTheStartAndFixedScriptPlays()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-startup-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var probe = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "StartupProbe.cs", probe, BrokenSource);
            var sceneJson = StudioPlayE2E.SceneJson("Startup scene", probe);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await Assert.ThrowsAnyAsync<Exception>(() => StudioPlayE2E.StartAsync(session, project, sceneJson, token));
            Assert.False(session.IsActive);
            Assert.Equal(PlayState.Stopped, session.State);
            Assert.Contains(LogBuffer.Snapshot(), static line => line.Category == "Project.Play"
                && line.Text.Contains("error CS", StringComparison.Ordinal));

            StudioPlayE2E.WriteScript(project, "StartupProbe.cs", probe, FixedSource);
            await StudioPlayE2E.StartAsync(session, project, sceneJson, token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            Assert.True(session.IsActive);
            await session.StopAsync();
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            throw new InvalidOperationException($"Startup failure gate failed: {error.Message}{Environment.NewLine}"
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
