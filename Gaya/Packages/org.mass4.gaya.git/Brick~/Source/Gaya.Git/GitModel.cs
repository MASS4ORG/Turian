namespace Gaya.Git;

/// <summary>Where the Git integration stands for the open workspace.</summary>
public enum GitPhase
{
    /// <summary>No folder is open.</summary>
    NoWorkspace,

    /// <summary>The folder is being searched for a repository.</summary>
    Discovering,

    /// <summary>The git executable could not be started.</summary>
    GitMissing,

    /// <summary>The folder is not in a repository.</summary>
    NoRepository,

    /// <summary>A repository is open; the status may still be loading.</summary>
    Ready,

    /// <summary>Git refused to work with the folder; see <see cref="GitState.Message"/>.</summary>
    Failed,
}

/// <summary>An immutable snapshot of the Git integration, safe to read from any thread.</summary>
/// <param name="Phase">Where the integration stands.</param>
/// <param name="Workspace">The workspace folder the snapshot belongs to.</param>
/// <param name="Root">The repository's top-level folder when <see cref="GitPhase.Ready"/>.</param>
/// <param name="Status">The latest status, or null until it was read.</param>
/// <param name="Message">Why the phase is failed, or why the last status read failed; otherwise null.</param>
public sealed record GitState(GitPhase Phase, string? Workspace = null, string? Root = null, GitStatus? Status = null,
    string? Message = null);

/// <summary>The result of a Git operation and the sentence to show for it.</summary>
/// <param name="Succeeded">Whether the operation did what was asked.</param>
/// <param name="Message">What to tell the user; may be empty after a success.</param>
public sealed record GitOutcome(bool Succeeded, string Message);

/// <summary>
/// The Git state of the open workspace: the repository found in it, its status, the history and the branches, and the
/// operations on them. Work runs off the UI thread; every result is checked against the workspace and the request it was
/// started for, so an answer that arrives after a switch or a newer read is dropped.
/// </summary>
public sealed partial class GitModel : IDisposable
{
    readonly IWorkspaceContext workspace;
    readonly GitRunner runner;
    readonly IUnsavedDocuments? unsaved;
    readonly ILogger logger;
    readonly INotifications? notifications;
    readonly bool watch;
    readonly Lock gate = new();
    GitState state = new(GitPhase.NoWorkspace);
    GitClient? client;
    CancellationTokenSource scope = new();
    CancellationTokenSource? refresh;
    int generation;
    int refreshSerial;
    int version;
    bool disposed;
    string commitMessage = string.Empty;
    bool branchPickerRequested;
    GitTab? requestedTab;

    /// <summary>Starts looking for a repository in the workspace's folder, and again whenever the workspace changes.</summary>
    /// <param name="workspace">The open folder.</param>
    /// <param name="logger">Where unexpected failures are reported.</param>
    /// <param name="runner">Starts git; null uses <c>git</c> from the path.</param>
    /// <param name="unsaved">The editors with unsaved edits, so operations that rewrite files can refuse; may be null.</param>
    /// <param name="watch">Whether to refresh when files in the repository change.</param>
    /// <param name="notifications">Tells the user how an operation ended; may be null.</param>
    public GitModel(IWorkspaceContext workspace, ILogger logger, GitRunner? runner = null,
        IUnsavedDocuments? unsaved = null, bool watch = true, INotifications? notifications = null)
    {
        this.workspace = workspace;
        this.logger = logger;
        this.runner = runner ?? new GitRunner();
        this.unsaved = unsaved;
        this.watch = watch;
        this.notifications = notifications;
        workspace.Changed += Reset;
        Reset();
    }

    /// <summary>The integration's current snapshot.</summary>
    public GitState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>A number that changes whenever anything a panel shows changed.</summary>
    public int Version
    {
        get
        {
            lock (gate)
            {
                return version;
            }
        }
    }

    /// <summary>Raised from the thread that made a change, after <see cref="Version"/> changed.</summary>
    public event Action? Changed;

    /// <summary>The commit message being written; a successful commit clears it and a workspace switch resets it.</summary>
    public string CommitMessage
    {
        get
        {
            lock (gate)
            {
                return commitMessage;
            }
        }

        set
        {
            lock (gate)
            {
                commitMessage = value ?? string.Empty;
            }
        }
    }

    /// <summary>The absolute path of a path of the repository.</summary>
    /// <param name="relative">A path relative to the repository root, as in <see cref="GitChange.Path"/>.</param>
    /// <returns>The path, or null when no repository is open or the path leaves the repository.</returns>
    public string? AbsolutePath(string relative)
    {
        if (State.Root is not { } root)
        {
            return null;
        }

        var full = Full(root, relative);
        return full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.Ordinal) ? full : null;
    }

    /// <summary>
    /// Asks the Source Control panel to show one of its tabs; it takes the request with its next frame.
    /// </summary>
    /// <param name="tab">The tab.</param>
    public void RequestTab(GitTab tab)
    {
        lock (gate)
        {
            requestedTab = tab;
            version++;
        }

        Raise();
    }

    /// <summary>Takes a pending <see cref="RequestTab"/>.</summary>
    /// <returns>The tab, once per request, or null.</returns>
    public GitTab? TakeTabRequest()
    {
        lock (gate)
        {
            var requested = requestedTab;
            requestedTab = null;
            return requested;
        }
    }

    /// <summary>Asks the branch selector to open; it takes the request with its next frame.</summary>
    public void RequestBranchPicker()
    {
        lock (gate)
        {
            branchPickerRequested = true;
            version++;
        }

        Raise();
    }

    /// <summary>Takes a pending <see cref="RequestBranchPicker"/>.</summary>
    /// <returns>True once per request.</returns>
    public bool TakeBranchPickerRequest()
    {
        lock (gate)
        {
            var requested = branchPickerRequested;
            branchPickerRequested = false;
            return requested;
        }
    }

    /// <summary>Reads the status again, replacing any read still running.</summary>
    /// <returns>Completes when the new status is shown, or when a newer read took its place.</returns>
    public async Task RefreshAsync()
    {
        GitClient current;
        int gen, serial;
        CancellationTokenSource own;
        lock (gate)
        {
            if (client is null)
            {
                return;
            }

            current = client;
            gen = generation;
            serial = ++refreshSerial;
            own = Begin(ref refresh);
        }

        try
        {
            if (!Apply(gen, serial, await current.StatusAsync(own.Token).ConfigureAwait(false), null))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (GitException error)
        {
            Apply(gen, serial, null, error.Message);
            return;
        }
        finally
        {
            lock (gate)
            {
                End(ref refresh, own);
            }
        }

        StatusRead?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            generation++;
            client = null;
            ClearViews();
            scope.Cancel();
            scope.Dispose();
        }

        workspace.Changed -= Reset;
        StopWatching();
    }

    static string Full(string root, string relative) => Path.GetFullPath(Path.Combine(root, relative));

    // A request's cancellation source belongs to the request: starting a newer one only cancels the older, and the
    // older request disposes its own source when it ends. Both run under the lock.
    CancellationTokenSource Begin(ref CancellationTokenSource? slot)
    {
        slot?.Cancel();
        var next = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
        slot = next;
        return next;
    }

    static void End(ref CancellationTokenSource? slot, CancellationTokenSource own)
    {
        if (ReferenceEquals(slot, own))
        {
            slot = null;
        }

        own.Dispose();
    }

    bool IsCurrent(int gen) => gen == generation && !disposed;

    void Raise() => Changed?.Invoke();

    // Called under no lock; replaces everything the old workspace's answers could still fill in.
    void Reset()
    {
        var root = workspace.RootPath;
        int gen;
        CancellationTokenSource old;
        CancellationToken token;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            gen = ++generation;
            old = scope;
            scope = new CancellationTokenSource();
            token = scope.Token;
            client = null;
            state = new GitState(root is null ? GitPhase.NoWorkspace : GitPhase.Discovering, root);
            ClearViews();
            version++;
        }

        old.Cancel();
        old.Dispose();
        StopWatching();
        if (root is not null)
        {
            _ = DiscoverAsync(gen, root, token);
        }

        Raise();
    }

    async Task DiscoverAsync(int gen, string folder, CancellationToken token)
    {
        GitDiscovery found;
        try
        {
            found = await GitDiscoverer.DiscoverAsync(runner, folder, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (gate)
        {
            if (!IsCurrent(gen))
            {
                return;
            }

            (state, client) = found.Kind switch
            {
                GitDiscoveryKind.Found => (new GitState(GitPhase.Ready, folder, found.Root), new GitClient(runner, found.Root!)),
                GitDiscoveryKind.GitMissing => (new GitState(GitPhase.GitMissing, folder, Message: found.Message), null),
                GitDiscoveryKind.Failed => (new GitState(GitPhase.Failed, folder, Message: found.Message), null),
                _ => (new GitState(GitPhase.NoRepository, folder), null),
            };
            version++;
        }

        Raise();
        if (found.Kind == GitDiscoveryKind.Found)
        {
            GitClient? opened;
            lock (gate)
            {
                opened = IsCurrent(gen) ? client : null;
            }

            if (opened is not null)
            {
                await StartWatchingAsync(gen, opened, token).ConfigureAwait(false);
            }

            await RefreshAsync().ConfigureAwait(false);
        }
    }

    // Takes a status read in unless the workspace or a newer read replaced it; true when it was taken.
    bool Apply(int gen, int serial, GitStatus? status, string? error)
    {
        bool moved;
        lock (gate)
        {
            if (!IsCurrent(gen) || serial != refreshSerial || state.Phase != GitPhase.Ready)
            {
                return false;
            }

            var before = state.Status;
            moved = status is not null && before is not null && (before.Oid != status.Oid || before.Branch != status.Branch);
            state = state with { Status = status ?? state.Status, Message = error };
            version++;
        }

        Raise();
        if (moved)
        {
            _ = ReloadHistoryIfShownAsync();
        }

        return true;
    }
}
