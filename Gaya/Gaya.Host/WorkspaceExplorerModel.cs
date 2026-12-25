namespace Gaya.Host;

/// <summary>A cached explorer branch, including asynchronous loading and recoverable provider failures.</summary>
/// <param name="Nodes">The immediate children currently available.</param>
/// <param name="IsLoading">Whether a provider request is still pending.</param>
/// <param name="Error">A provider failure shown beside this branch, or null.</param>
public sealed record WorkspaceTreeListing(IReadOnlyList<WorkspaceTreeNode> Nodes, bool IsLoading, string? Error);

/// <summary>Caches lazy explorer branches and discards answers from stale workspaces or views.</summary>
public sealed class WorkspaceExplorerModel : IAsyncDisposable
{
    const string RootKey = "";
    readonly Lock gate = new();
    readonly IWorkspaceContext workspace;
    readonly IReadOnlyList<IWorkspaceTreeProvider> providers;
    readonly ILogger logger;
    readonly Dictionary<string, WorkspaceTreeListing> branches = new(StringComparer.Ordinal);
    readonly Dictionary<string, Task> requests = new(StringComparer.Ordinal);
    readonly List<Task> pending = [];
    CancellationTokenSource lifetime = new();
    WorkspaceTreeContext context;
    IWorkspaceTreeProvider? provider;
    int generation;
    bool disposed;

    /// <summary>Uses registered tree views, retaining the ordinary folder view as the default.</summary>
    /// <param name="workspace">The workspace whose changes invalidate the cache.</param>
    /// <param name="providers">Views registered by the host and its plugins.</param>
    /// <param name="logger">Where provider failures are reported.</param>
    public WorkspaceExplorerModel(IWorkspaceContext workspace, IEnumerable<IWorkspaceTreeProvider> providers,
        ILogger logger)
    {
        this.workspace = workspace;
        this.providers = providers.ToArray();
        this.logger = logger;
        context = Snapshot();
        provider = AvailableViews.FirstOrDefault();
        workspace.Changed += Refresh;
    }

    /// <summary>The currently selected view, or null when none applies to this workspace.</summary>
    public IWorkspaceTreeProvider? SelectedView
    {
        get { lock (gate) { return provider; } }
    }

    /// <summary>The views which can browse the current workspace.</summary>
    public IReadOnlyList<IWorkspaceTreeProvider> AvailableViews
    {
        get
        {
            lock (gate)
            {
                return [.. providers.Where(candidate => candidate.IsAvailable(context))];
            }
        }
    }

    /// <summary>Chooses a contributed view and cancels every pending request from the old view.</summary>
    /// <param name="id">The view identity.</param>
    /// <returns>Whether the view was available and selected.</returns>
    public bool SelectView(string id)
    {
        lock (gate)
        {
            if (disposed || AvailableViews.FirstOrDefault(view => view.Id == id) is not { } selected)
            {
                return false;
            }
            if (!ReferenceEquals(provider, selected))
            {
                provider = selected;
                Reset();
            }
            return true;
        }
    }

    /// <summary>Invalidates cached branches and snapshots the current workspace.</summary>
    public void Refresh()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            context = Snapshot();
            if (provider is null || !provider.IsAvailable(context))
            {
                provider = AvailableViews.FirstOrDefault();
            }
            Reset();
        }
    }

    /// <summary>Returns a branch immediately, requesting it once if it has not yet been read.</summary>
    /// <param name="parent">The expanded item, or null for roots.</param>
    /// <returns>A stable branch snapshot, safe to enumerate while a request completes.</returns>
    public WorkspaceTreeListing GetChildren(WorkspaceTreeNode? parent = null)
    {
        lock (gate)
        {
            _ = LoadAsync(parent);
            return branches.GetValueOrDefault(parent?.Id ?? RootKey) ?? new([], false, null);
        }
    }

    /// <summary>Waits for one branch to finish loading, reusing a pending or completed request.</summary>
    /// <param name="parent">The expanded item, or null for roots.</param>
    public Task LoadAsync(WorkspaceTreeNode? parent = null)
    {
        lock (gate)
        {
            if (disposed || provider is null || parent is { HasChildren: false })
            {
                return Task.CompletedTask;
            }
            return RequestChildren(parent, provider);
        }
    }

    Task RequestChildren(WorkspaceTreeNode? parent, IWorkspaceTreeProvider view)
    {
        var key = parent?.Id ?? RootKey;
        if (requests.TryGetValue(key, out var existing))
        {
            return existing;
        }
        branches[key] = new([], true, null);
        var request = ReadAsync(key, parent, view, context, generation, lifetime.Token);
        requests.Add(key, request);
        pending.RemoveAll(static task => task.IsCompleted);
        pending.Add(request);
        return request;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task[] remaining;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            workspace.Changed -= Refresh;
            lifetime.Cancel();
            generation++;
            remaining = [.. pending];
        }
        await Task.WhenAll(remaining).ConfigureAwait(false);
        lifetime.Dispose();
    }

    async Task ReadAsync(string key, WorkspaceTreeNode? parent, IWorkspaceTreeProvider view,
        WorkspaceTreeContext snapshot, int revision, CancellationToken cancellation)
    {
        WorkspaceTreeListing result;
        try
        {
            var children = await view.GetChildrenAsync(snapshot, parent, cancellation).ConfigureAwait(false);
            result = new(children.ToArray(), false, null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Explorer view {View} could not load {Item}", view.Id, parent?.Id);
            result = new([], false, error.Message);
        }

        lock (gate)
        {
            if (!disposed && revision == generation)
            {
                branches[key] = result;
            }
        }
    }

    WorkspaceTreeContext Snapshot() => new(workspace.RootPath,
        new Dictionary<string, string>(workspace.Properties, StringComparer.Ordinal).AsReadOnly());

    void Reset()
    {
        generation++;
        lifetime.Cancel();
        lifetime.Dispose();
        lifetime = new();
        branches.Clear();
        requests.Clear();
    }
}
