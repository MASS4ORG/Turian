namespace Gaya.App;

/// <summary>
/// Wakes the window when a service the workbench draws changes outside input handling. An idle window draws no frames,
/// so a change from a background thread would otherwise stay invisible until the next key or mouse event. Services a
/// panel creates on first use (Git, task files) are not subscribed, so that watching them costs nothing until they
/// exist; a slow heartbeat covers them and whatever bricks change without any of these services knowing.
/// </summary>
sealed class FrameRequests : IDisposable
{
    /// <summary>How often an otherwise idle window is woken.</summary>
    internal static readonly TimeSpan Heartbeat = TimeSpan.FromMilliseconds(500);

    readonly Lock gate = new();
    readonly IEditorSettings settings;
    readonly IWorkspaceContext workspace;
    readonly IDocumentService documents;
    readonly WorkspaceDocuments? workspaceDocuments;
    readonly TaskRunner? tasks;
    readonly Timer heartbeat;
    Action? request;

    /// <summary>Connects the window to the host services until it closes.</summary>
    /// <param name="request">Asks for one more frame; safe to call from any thread.</param>
    /// <param name="services">The host's services.</param>
    public FrameRequests(Action request, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(services);

        this.request = request;
        settings = services.GetRequiredService<IEditorSettings>();
        workspace = services.GetRequiredService<IWorkspaceContext>();
        documents = services.GetRequiredService<IDocumentService>();
        workspaceDocuments = services.GetService<WorkspaceDocuments>();
        tasks = services.GetService<TaskRunner>();

        settings.Changed += Wake;
        workspace.Changed += Wake;
        documents.ActiveChanged += OnActiveChanged;
        documents.Closed += OnClosed;
        if (workspaceDocuments is not null)
        {
            workspaceDocuments.Changed += Wake;
        }

        if (tasks is not null)
        {
            tasks.Changed += Wake;
        }

        heartbeat = new Timer(static state => ((FrameRequests)state!).Wake(), this, Heartbeat, Heartbeat);
    }

    // Runs under the lock, so Dispose returns only after a request in flight finished and none starts afterwards.
    void Wake()
    {
        lock (gate)
        {
            request?.Invoke();
        }
    }

    void OnActiveChanged(IDocument? _) => Wake();

    void OnClosed(IDocument _) => Wake();

    /// <summary>Disconnects every callback before the window and its services are disposed.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (request is null)
            {
                return;
            }

            request = null;
        }

        heartbeat.Dispose();
        settings.Changed -= Wake;
        workspace.Changed -= Wake;
        documents.ActiveChanged -= OnActiveChanged;
        documents.Closed -= OnClosed;
        if (workspaceDocuments is not null)
        {
            workspaceDocuments.Changed -= Wake;
        }

        if (tasks is not null)
        {
            tasks.Changed -= Wake;
        }
    }
}
