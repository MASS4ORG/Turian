namespace Turian.Tests;

/// <summary>Project → Regenerate C# Solution rewrites the solution and tells the workspace context where it is.</summary>
public sealed class RegenerateCSharpSolutionCommandTests : IDisposable
{
    const string commandId = "gaya.turian.regenerateCSharpSolution";

    readonly string root = Directory.CreateTempSubdirectory("turian-regenerate-").FullName;
    readonly BackgroundTaskManager tasks = new();
    readonly SettingsService project = new();
    readonly WorkspaceContext context = new();
    readonly StudioContributionsTests.Contributions contributions = StudioContributionsTests.Configure();
    readonly ServiceProvider provider;
    readonly WorkspaceContextPublisher publisher;

    /// <summary>Wires the command to the host's default workspace context.</summary>
    public RegenerateCSharpSolutionCommandTests()
    {
        provider = new ServiceCollection()
            .AddSingleton(project)
            .AddSingleton<ILogger>(NullLogger.Instance)
            .AddSingleton<IWorkspaceContext>(context)
            .AddSingleton(new BackgroundTaskRunner(tasks, NullLogger.Instance))
            .AddSingleton(sp => new WorkspaceContextPublisher(project, sp))
            .BuildServiceProvider();
        publisher = provider.GetRequiredService<WorkspaceContextPublisher>();
        publisher.Start();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        provider.Dispose();
        PrecastBrickFixture.DeleteTree(root);
    }

    /// <summary>The regenerated solution is published, once it exists on disk.</summary>
    [Fact]
    public async Task TheRegeneratedSolutionIsPublished()
    {
        var created = (await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "My Game é")))!;
        var settings = SettingsService.Load(created)!;
        ProjectSettingsLoader.LoadFromSources(new BuildAppSettings().Load(settings));
        project.Set(settings);
        var solution = ProjectRegeneration.SolutionPath((IBuildAppSettings)new BuildAppSettings().Load(settings));
        Assert.False(context.Properties.ContainsKey(WorkspaceProperties.DotnetSolution));

        Assert.Single(contributions.Commands, static item => item.Id == commandId).Execute(provider);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (tasks.Snapshot().SingleOrDefault() is not { Status: BackgroundTaskStatus.Completed or BackgroundTaskStatus.Failed }
               && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(BackgroundTaskStatus.Completed, Assert.Single(tasks.Snapshot()).Status);
        Assert.Equal(solution, context.Properties[WorkspaceProperties.DotnetSolution]);
    }
}
