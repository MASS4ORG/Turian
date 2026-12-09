namespace Turian.Tests;

/// <summary>Release gate: user code that fails fast while input is held ends the session once; Play restarts.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlayFatalExitTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    const string Source = """
        using System.Text.Json.Serialization;
        namespace Usercode;
        public sealed class FatalProbe : Component
        {
            [InjectService, JsonIgnore]
            public IInputSource? Input { get; private set; }

            public override void OnUpdate(float deltaTime)
            {
                if (Input?.WasMouseButtonPressed(Silk.NET.Input.MouseButton.Left) == true)
                {
                    Log.Logger.LogInformation("Probe fails fast on a mouse press");
                    Environment.FailFast("Probe fatal from user code");
                }
            }
        }
        """;

    /// <summary>The worker's FailFast ends the session with one error record; Play starts again afterwards.</summary>
    [Fact]
    public async Task FatalExitWhileInputIsHeldEndsTheSessionOnceAndPlayRestarts()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-fatal-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var probe = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "FatalProbe.cs", probe, Source);
            var sceneJson = StudioPlayE2E.SceneJson("Fatal scene", probe);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await StudioPlayE2E.StartAsync(session, project, sceneJson, token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            await session.SendInputAsync(key: "A", down: true);
            await session.SendInputAsync(button: "Left", down: true);

            await StudioPlayE2E.WaitUntilAsync(() => StudioPlayE2E.UnexpectedExitRecords().Count > 0
                && session.State == PlayState.Stopped, token);
            Assert.False(session.IsActive);
            var record = Assert.Single(StudioPlayE2E.UnexpectedExitRecords()).Text;
            Assert.Contains("exit code", record, StringComparison.Ordinal);
            Assert.Contains("Probe fatal from user code", record, StringComparison.Ordinal);
            Assert.Contains("FatalProbe", record, StringComparison.Ordinal);
            Assert.Contains(LogBuffer.Snapshot(), static line => line.Category == "Project.Play"
                && line.Text.Contains("Probe fails fast on a mouse press", StringComparison.Ordinal));

            await StudioPlayE2E.StartAsync(session, project, sceneJson, token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            Assert.True(session.IsActive);
            Assert.Single(StudioPlayE2E.UnexpectedExitRecords());
            await session.StopAsync();
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            var exitRecords = string.Join(Environment.NewLine,
                StudioPlayE2E.UnexpectedExitRecords().Select(static line => line.Text));
            throw new InvalidOperationException($"Fatal exit gate failed: {error.Message}{Environment.NewLine}"
                + $"Exit records:{Environment.NewLine}{exitRecords}{Environment.NewLine}"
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
