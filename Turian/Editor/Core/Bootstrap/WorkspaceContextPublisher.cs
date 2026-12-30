namespace Turian.Editor.Core;

/// <summary>
/// Tells the host's <see cref="IWorkspaceContext"/> which project is open and where its generated solution is, so
/// bricks that never reference the editor can find both. It does nothing when the host's context cannot be written.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class WorkspaceContextPublisher(SettingsService project, IServiceProvider services) : IDisposable
{
    IWorkspaceContextWriter? Writer => services.GetService<IWorkspaceContext>() as IWorkspaceContextWriter;

    /// <summary>Publishes the open project now and again whenever it closes or another one is opened.</summary>
    public void Start()
    {
        Dispose();
        project.SettingsLoaded += OnSettingsLoaded;
        project.SettingsCleared += Publish;
        Publish();
    }

    /// <summary>Publishes the open project, with its generated solution when that exists on disk.</summary>
    public void Publish()
    {
        if (Writer is not { } writer)
        {
            return;
        }

        var properties = new Dictionary<string, string>();
        if (project.Settings is not { } settings)
        {
            writer.Set(null, properties);
            return;
        }

        if (CodeOpener.ContextFor(settings).Solution is { } solution)
        {
            properties[WorkspaceProperties.DotnetSolution] = solution;
        }

        writer.Set(settings.ProjectAbsoluteDir, properties);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        project.SettingsLoaded -= OnSettingsLoaded;
        project.SettingsCleared -= Publish;
    }

    void OnSettingsLoaded(AppSettings _) => Publish();
}
