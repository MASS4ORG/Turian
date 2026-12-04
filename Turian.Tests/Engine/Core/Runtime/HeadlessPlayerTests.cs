// ReSharper disable AccessToDisposedClosure
// Closures here run only while the test drives their owner, before its using scope ends.

namespace Turian.Tests;

/// <summary>The renderer-free game runtime: the headless player, its loop and how a launcher picks a player.</summary>
[Collection(SerialTests.Name)]
public sealed class HeadlessPlayerTests : IDisposable
{
    readonly string project = Directory.CreateTempSubdirectory("turian-headless-player-").FullName;

    /// <summary>Creates an empty project.</summary>
    public HeadlessPlayerTests() => Directory.CreateDirectory(Path.Combine(project, "Assets"));

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(project, recursive: true);

    GamePlayerContext Context() =>
        new(project, NullLogger.Instance, static services => services.BuildServiceProvider());

    /// <summary>The headless player runs until <see cref="Application.Quit"/> and returns its exit code.</summary>
    [Fact]
    public void RunsUntilQuitAndReturnsTheExitCode()
    {
        using var quit = new Timer(static _ => Application.Quit(7), null, 100, Timeout.Infinite);

        var exitCode = new HeadlessPlayer().Run(Context());

        Assert.Equal(7, exitCode);
        Assert.True(Application.IsHeadless);
        Application.BeginSession(headless: false);
        Assert.False(Application.QuitToken.IsCancellationRequested);
        Assert.Equal(0, Application.ExitCode);
    }

    /// <summary>The loop ticks the scenes on a monotonic clock until its token is cancelled.</summary>
    [Fact]
    public void LoopTicksUntilCancelled()
    {
        var ticker = new SceneTicker(new SceneManager(new AssetDatabase()));
        using var scheduler = ticker.Async;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ticks = StopAfterTicks();

        HeadlessPlayer.Loop(ticker, stop.Token);

        Assert.True(ticks.IsCompletedSuccessfully, "The loop did not complete two fixed ticks before the timeout.");
        Assert.True(ticker.ElapsedSeconds > 0);
        Assert.True(ticker.Clock.TickIndex >= 2);

        async Task StopAfterTicks()
        {
            // Cancel from observed simulation progress; runner scheduling must not decide whether ticks occur.
            await scheduler.FixedUpdate();
            await scheduler.FixedUpdate();
            stop.Cancel();
        }
    }

    /// <summary>
    /// A runtime opens a project without a catalog by scanning it, then reads the catalog the editor saved; it binds
    /// the scene services, including the player's own, and names the window after the project.
    /// </summary>
    [Fact]
    public void RuntimeOpensProjectsWithAndWithoutACatalog()
    {
        var scanned = GameRuntime.Start(Context(), new BufferedInputSource());
        scanned.Assets.SaveCatalog(project);
        var device = Substitute.For<IRenderDevice>();

        var cached = GameRuntime.Start(Context(), new BufferedInputSource(), services => services.AddSingleton(device));
        cached.LoadStartupScene();

        Assert.Equal(Path.GetFileName(project), cached.ProductName);
        Assert.Null(cached.StartupRoot);
        Assert.Same(device, cached.Services.GetService(typeof(IRenderDevice)));
        Assert.Same(cached.Scenes, cached.Services.GetService(typeof(ISceneManager)));
        Assert.Same(cached.Actions, cached.Services.GetService(typeof(IInputActions)));
    }

    /// <summary>Starting a runtime logs the engine build and the loaded time settings.</summary>
    [Theory]
    [InlineData(8, false)]
    [InlineData(3, true)]
    public void RuntimeLogsItsBuildAndTimeSettings(int maxTicks, bool dropBacklog)
    {
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var time = new TimeSettings { MaxTicksPerFrame = maxTicks, DropBacklog = dropBacklog };
        var source = Path.Combine(project, "Assets", "TimeSettings.dataasset");
        Serializer.Save(source, time);
        Serializer.Save(source + ".meta", new DataAssetAsset { Id = time.Id, RelativePath = "Assets/TimeSettings.dataasset" });

        GameRuntime.Start(new GamePlayerContext(project, logger, static services => services.BuildServiceProvider()),
            new BufferedInputSource());

        var engine = GameRuntime.BuildVersion(typeof(GameRuntime).Assembly);
        var line = logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(static call => call.GetArguments()[2]?.ToString())
            .Single(static message => message?.StartsWith("Engine ", StringComparison.Ordinal) == true);
        Assert.Contains(engine, line);
        Assert.Contains($"at most {maxTicks} tick(s) per frame, drop backlog {dropBacklog}", line);
        Assert.Equal("none", GameRuntime.BuildVersion(null));
    }

    /// <summary>A launcher runs the player its loaded render brick declares, and the headless one without any.</summary>
    [Fact]
    public void LaunchersFindTheBrickPlayer()
    {
        Assert.IsType<ClientPlayer>(GamePlayers.Find([typeof(VulkanRuntimeHost).Assembly]));
        Assert.Null(GamePlayers.Find([typeof(Node).Assembly]));
        Assert.IsType<ClientPlayer>(GamePlayers.FindOrHeadless());
    }
}
