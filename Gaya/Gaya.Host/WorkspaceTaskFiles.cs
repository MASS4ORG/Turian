namespace Gaya.Host;

/// <summary>
/// Keeps the task file of the open workspace read: it reads the file when asked, watches the three possible task folders
/// and raises <see cref="Changed"/> after a saved change or a switch of workspace, once the burst of file events settled.
/// A read that began before the workspace switched or the service was disposed is never published.
/// </summary>
public sealed class WorkspaceTaskFiles : IDisposable
{
    static readonly TimeSpan DefaultSettle = TimeSpan.FromMilliseconds(200);

    readonly IWorkspaceContext workspace;
    readonly ILogger logger;
    readonly TimeSpan settle;
    readonly Lock gate = new();
    readonly List<FileSystemWatcher> watchers = [];
    readonly Timer timer;
    WorkspaceTaskFileResult current = WorkspaceTaskFileResult.None;
    int generation;
    bool rewatch;
    bool disposed;

    /// <summary>Starts following the workspace.</summary>
    /// <param name="workspace">The open folder; the task file is looked for in it.</param>
    /// <param name="logger">Where a file system watcher that cannot start is reported.</param>
    /// <param name="settleTime">How long file events must stay quiet before the file is read again; 200 ms when null.</param>
    public WorkspaceTaskFiles(IWorkspaceContext workspace, ILogger logger, TimeSpan? settleTime = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(logger);

        this.workspace = workspace;
        this.logger = logger;
        settle = settleTime ?? DefaultSettle;
        timer = new Timer(static state => ((WorkspaceTaskFiles)state!).OnSettled(), this,
            Timeout.Infinite, Timeout.Infinite);
        workspace.Changed += OnWorkspaceChanged;
        lock (gate)
        {
            Watch();
        }
    }

    /// <summary>What the file held when it was last read for the open workspace; nothing right after a switch.</summary>
    public WorkspaceTaskFileResult Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>Raised, from any thread, after the file or the open workspace changed and the file was read again.</summary>
    public event Action? Changed;

    /// <summary>Reads the file now.</summary>
    /// <returns>
    /// The tasks and issues of the file that applies to the open workspace. It becomes <see cref="Current"/> only when the
    /// workspace is still the one the read began in.
    /// </returns>
    public WorkspaceTaskFileResult Reload()
    {
        int started;
        lock (gate)
        {
            started = generation;
        }

        var result = WorkspaceTaskFile.Read(workspace.RootPath);
        lock (gate)
        {
            if (!disposed && started == generation)
            {
                current = result;
            }
        }

        return result;
    }

    /// <summary>The file Edit Tasks opens, created from the native template when the workspace has no task file.</summary>
    /// <returns>The path, or null when no folder is open or the file cannot be created.</returns>
    public string? EnsureEditable()
    {
        if (workspace.RootPath is not { } root)
        {
            return null;
        }

        try
        {
            var path = WorkspaceTaskFile.EnsureEditable(root);
            Reload();
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not create the task file in {Folder}", root);
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            generation++;
            Unwatch();
        }

        workspace.Changed -= OnWorkspaceChanged;
        timer.Dispose();
    }

    void OnWorkspaceChanged()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            generation++;
            current = WorkspaceTaskFileResult.None;
            Watch();
        }

        // The file is read away from the thread that switched the workspace.
        ThreadPool.QueueUserWorkItem(static files => files.ReloadAndNotify(), this, preferLocal: false);
    }

    void OnFileEvent(object? sender, EventArgs arguments)
    {
        try
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                // The root watcher only reports the task folders appearing or disappearing; the folder watchers report the file.
                var inRoot = sender is FileSystemWatcher { Filter: "*" };
                var folderEvent = arguments is FileSystemEventArgs { Name: ".gaya" or ".zed" or ".vscode" };
                if (inRoot && !folderEvent && arguments is not ErrorEventArgs)
                {
                    return;
                }

                rewatch |= inRoot || arguments is ErrorEventArgs;
                timer.Change(settle, Timeout.InfiniteTimeSpan);
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            logger.LogDebug(exception, "A task file event arrived while shutting down");
        }
    }

    void OnSettled()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (rewatch)
            {
                rewatch = false;
                Watch();
            }
        }

        ReloadAndNotify();
    }

    void ReloadAndNotify()
    {
        int started;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            started = generation;
        }

        try
        {
            Reload();
            lock (gate)
            {
                if (disposed || started != generation)
                {
                    return;
                }
            }

            Changed?.Invoke();
        }
        catch (Exception exception)
        {
            // Runs on a thread-pool or timer thread, where an escaping exception would end the process.
            logger.LogWarning(exception, "Reading the workspace task file failed");
        }
    }

    // Callers hold the gate.
    void Watch()
    {
        Unwatch();
        if (workspace.RootPath is not { } root || !Directory.Exists(root))
        {
            return;
        }

        AddWatcher(root, "*", NotifyFilters.DirectoryName);
        foreach (var format in WorkspaceTaskFile.Formats)
        {
            var folder = Path.Combine(root, WorkspaceTaskFile.FolderOf(format));
            if (Directory.Exists(folder))
            {
                AddWatcher(folder, "tasks.json",
                    NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime);
            }
        }
    }

    void AddWatcher(string folder, string filter, NotifyFilters notify)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder, filter) { NotifyFilter = notify };
            watcher.Created += OnFileEvent;
            watcher.Changed += OnFileEvent;
            watcher.Deleted += OnFileEvent;
            watcher.Renamed += OnFileEvent;
            watcher.Error += OnFileEvent;
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or PlatformNotSupportedException
                                              or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Not watching {Folder} for task file changes", folder);
        }
    }

    void Unwatch()
    {
        foreach (var watcher in watchers)
        {
            watcher.Dispose();
        }

        watchers.Clear();
    }
}
