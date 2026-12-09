namespace Turian.Tests;

/// <summary>Release gate: a warmed standby worker is the process Play starts, so Play does not launch a second one.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlayStandbyTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    /// <summary>A warmed worker idles without a playing session, then Play starts that same process and streams a frame.</summary>
    [Fact]
    public async Task WarmedWorkerIsStartedByPlay()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-standby-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var settings = StudioPlayE2E.LoadSettings(project);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            // The first call only records the fingerprint; the second sees it unchanged and launches the standby.
            await session.WarmAsync(settings);
            await session.WarmAsync(settings);
            Assert.False(session.IsActive);
            var standby = StudioPlayE2E.WorkerProcess(session).Id;

            await StudioPlayE2E.StartAsync(session, project, StudioPlayE2E.SceneJson("Standby scene"), token);
            Assert.Equal(standby, StudioPlayE2E.WorkerProcess(session).Id);
            await StudioPlayE2E.WaitForFrameAsync(session, token);
            Assert.True(session.IsActive);
            await session.StopAsync();
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            throw new InvalidOperationException($"Standby Play worker gate failed: {error.Message}{Environment.NewLine}"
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

    /// <summary>Disposing while a standby is still launching returns promptly and leaves no worker process behind.</summary>
    [Fact]
    public async Task DisposeDuringLaunchReturnsPromptlyAndLeavesNoWorker()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-standby-dispose-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            var settings = StudioPlayE2E.LoadSettings(project);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            var session = new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));

            await session.WarmAsync(settings);
            var warming = session.WarmAsync(settings);
            var pid = await WaitForWorkerPidAsync(session, token);

            var stopwatch = Stopwatch.StartNew();
            await session.DisposeAsync();
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Dispose took {stopwatch.Elapsed}.");
            await warming;
            Assert.False(IsProcessAlive(pid));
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

    static async Task<int> WaitForWorkerPidAsync(StudioPlayProcessSession session, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return StudioPlayE2E.WorkerProcess(session).Id;
            }
            catch (InvalidOperationException)
            {
                await Task.Delay(25, cancellationToken);
            }
        }
    }

    static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
