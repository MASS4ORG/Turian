namespace Turian.Tests;

/// <summary>The open project and its generated solution reach the host's workspace context.</summary>
public sealed class WorkspaceContextPublisherTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-context-").FullName;
    readonly SettingsService project = new();
    readonly WorkspaceContext context = new();
    readonly ServiceProvider services;
    readonly WorkspaceContextPublisher publisher;

    /// <summary>Wires a publisher to the host's default context.</summary>
    public WorkspaceContextPublisherTests()
    {
        services = new ServiceCollection().AddSingleton<IWorkspaceContext>(context).BuildServiceProvider();
        publisher = new WorkspaceContextPublisher(project, services);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        publisher.Dispose();
        services.Dispose();
        PrecastBrickFixture.DeleteTree(root);
    }

    AppSettings OpenProject()
    {
        var directory = Path.Combine(root, "My Project ü");
        Directory.CreateDirectory(Path.Combine(directory, "Assets"));
        return project.Set(new AppSettings { ProjectAbsoluteDir = directory, Title = "Game" });
    }

    static string SolutionPath(AppSettings settings) =>
        ProjectRegeneration.SolutionPath((IBuildAppSettings)new BuildAppSettings().Load(settings));

    static void WriteSolution(AppSettings settings)
    {
        var solution = SolutionPath(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(solution)!);
        File.WriteAllText(solution, "<Solution />");
    }

    /// <summary>Without an open project the context has no root.</summary>
    [Fact]
    public void WithoutAProjectTheRootIsEmpty()
    {
        context.Set("/stale", new Dictionary<string, string> { ["k"] = "v" });

        publisher.Start();

        Assert.Null(context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>Opening a project publishes its folder, and the solution only once it exists.</summary>
    [Fact]
    public void OpeningAProjectPublishesItsFolder()
    {
        publisher.Start();

        var settings = OpenProject();

        Assert.Equal(settings.ProjectAbsoluteDir, context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>A project that already has a generated solution publishes it when it opens.</summary>
    [Fact]
    public void AnExistingSolutionIsPublishedWithTheProject()
    {
        var settings = new AppSettings { ProjectAbsoluteDir = Path.Combine(root, "Existing"), Title = "Game" };
        Directory.CreateDirectory(Path.Combine(settings.ProjectAbsoluteDir, "Assets"));
        WriteSolution(settings);
        publisher.Start();

        project.Set(settings);

        Assert.Equal(SolutionPath(settings), context.Properties[WorkspaceProperties.DotnetSolution]);
    }

    /// <summary>A regeneration publishes the new solution once, and publishing it again changes nothing.</summary>
    [Fact]
    public void PublishingAfterARegenerationAddsTheSolutionOnce()
    {
        publisher.Start();
        var settings = OpenProject();
        var raised = 0;
        context.Changed += () => raised++;

        WriteSolution(settings);
        publisher.Publish();
        publisher.Publish();

        Assert.Equal(1, raised);
        Assert.Equal(SolutionPath(settings), context.Properties[WorkspaceProperties.DotnetSolution]);
    }

    /// <summary>Opening another project replaces the folder and drops the first one's solution.</summary>
    [Fact]
    public void AnotherProjectReplacesTheFirst()
    {
        publisher.Start();
        WriteSolution(OpenProject());
        publisher.Publish();

        var next = new AppSettings { ProjectAbsoluteDir = Path.Combine(root, "Second"), Title = "Other" };
        Directory.CreateDirectory(Path.Combine(next.ProjectAbsoluteDir, "Assets"));
        project.Set(next);

        Assert.Equal(next.ProjectAbsoluteDir, context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>After disposal a project that opens is no longer published.</summary>
    [Fact]
    public void ADisposedPublisherStopsFollowing()
    {
        publisher.Start();
        publisher.Dispose();

        OpenProject();

        Assert.Null(context.RootPath);
    }

    /// <summary>A host whose context cannot be written, or that has none, is left alone.</summary>
    [Fact]
    public void AContextThatCannotBeWrittenIsIgnored()
    {
        using var readOnly = new ServiceCollection().AddSingleton(Substitute.For<IWorkspaceContext>())
            .BuildServiceProvider();
        using var none = new ServiceCollection().BuildServiceProvider();

        foreach (var provider in new[] { readOnly, none })
        {
            using var other = new WorkspaceContextPublisher(project, provider);
            other.Start();
            OpenProject();
            other.Publish();
        }

        Assert.Null(context.RootPath);
    }

    /// <summary>Opening the C# project regenerates the solution and publishes it before the editor opens it.</summary>
    [Fact]
    public async Task OpeningTheCSharpProjectPublishesTheRegeneratedSolution()
    {
        var settings = OpenProject();
        var launcher = new ExternalEditorLauncher(new ExternalEditorRegistry(NullLogger.Instance), new EditorNotifications(),
            NullLogger.Instance)
        {
            OpenWithSystem = static _ => Task.CompletedTask,
        };
        var opener = new CodeOpener(project, launcher, new EditorNotifications(), NullLogger.Instance, publisher)
        {
            Regenerate = (_, _) =>
            {
                WriteSolution(settings);
                return new GeneratedProjectFiles(SolutionPath(settings), [], true);
            },
        };

        Assert.True(await opener.OpenProjectAsync(TestContext.Current.CancellationToken));

        Assert.Equal(SolutionPath(settings), context.Properties[WorkspaceProperties.DotnetSolution]);
    }
}
