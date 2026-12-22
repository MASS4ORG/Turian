namespace Gaya.Host;

public sealed partial class GitModel
{
    const int DebounceMilliseconds = 400;
    const int SafetyIntervalMilliseconds = 60_000;

    readonly List<FileSystemWatcher> watchers = [];
    Timer? debounce;
    Timer? safety;

    /// <summary>
    /// Whether a change at a path of the working tree can alter the status: everything except git's object store, its
    /// logs and its lock files, which git itself writes while it runs.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="fullPath">The path that changed.</param>
    /// <returns>True when the status should be read again.</returns>
    public static bool IsRelevant(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        return !(relative.StartsWith(".git/", StringComparison.Ordinal)
                && relative.EndsWith(".lock", StringComparison.Ordinal))
            && !relative.StartsWith(".git/objects", StringComparison.Ordinal)
            && !relative.StartsWith(".git/logs", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a change at a path of a git metadata folder, such as a linked worktree's folder or the common folder it
    /// shares with the main one, can alter the status.
    /// </summary>
    /// <param name="gitDirectory">The metadata folder.</param>
    /// <param name="fullPath">The path that changed.</param>
    /// <returns>True when the status should be read again.</returns>
    public static bool IsRelevantMetadata(string gitDirectory, string fullPath)
    {
        var relative = Path.GetRelativePath(gitDirectory, fullPath).Replace('\\', '/');
        return !relative.EndsWith(".lock", StringComparison.Ordinal)
            && !relative.StartsWith("objects", StringComparison.Ordinal)
            && !relative.StartsWith("logs", StringComparison.Ordinal);
    }

    // Changes other programs make end in one refresh after the burst is over: the working tree, and the metadata folders
    // that sit outside it for a linked worktree or a repository whose .git is a file, where commits, staging and
    // branch switches touch nothing in the tree. A slow timer covers what a watcher misses, such as an overflow.
    async Task StartWatchingAsync(int gen, GitClient current, CancellationToken token)
    {
        if (!watch)
        {
            return;
        }

        var folders = new List<(string Folder, bool Metadata)> { (current.Root, false) };
        try
        {
            var inside = Path.TrimEndingDirectorySeparator(current.Root) + Path.DirectorySeparatorChar;
            folders.AddRange((await current.MetadataFoldersAsync(token).ConfigureAwait(false))
                .Where(folder => !(folder + Path.DirectorySeparatorChar).StartsWith(inside, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(folder)).Select(static folder => (folder, true)));
        }
        catch (Exception error) when (error is GitException or OperationCanceledException)
        {
            // The working tree is still watched, and the timer picks up the rest.
        }

        var timer = new Timer(_ => RefreshIfCurrent(gen));
        var fallback = new Timer(_ => RefreshIfCurrent(gen), null, SafetyIntervalMilliseconds, SafetyIntervalMilliseconds);
        List<FileSystemWatcher> created = [];
        foreach (var (folder, metadata) in folders)
        {
            if (Create(folder, metadata, timer) is { } item)
            {
                created.Add(item);
            }
        }

        lock (gate)
        {
            if (IsCurrent(gen))
            {
                watchers.AddRange(created);
                (debounce, safety) = (timer, fallback);
                return;
            }
        }

        created.ForEach(static item => item.Dispose());
        timer.Dispose();
        fallback.Dispose();
    }

    FileSystemWatcher? Create(string folder, bool metadata, Timer timer)
    {
        FileSystemWatcher? created = null;
        try
        {
            created = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                    | NotifyFilters.Size,
            };
            created.Changed += (_, e) => Touched(timer, folder, metadata, e.FullPath);
            created.Created += (_, e) => Touched(timer, folder, metadata, e.FullPath);
            created.Deleted += (_, e) => Touched(timer, folder, metadata, e.FullPath);
            created.Renamed += (_, e) => Touched(timer, folder, metadata, e.FullPath);
            created.Error += (_, _) => Touched(timer, folder, metadata, null);
            created.EnableRaisingEvents = true;
            return created;
        }
        catch (Exception error) when (error is ArgumentException or IOException or PlatformNotSupportedException
            or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Watching {Folder} for Git changes failed", folder);
            created?.Dispose();
            return null;
        }
    }

    void RefreshIfCurrent(int gen)
    {
        if (IsCurrent(gen))
        {
            _ = RefreshAsync();
        }
    }

    static void Touched(Timer timer, string folder, bool metadata, string? path)
    {
        if (path is not null && !(metadata ? IsRelevantMetadata(folder, path) : IsRelevant(folder, path)))
        {
            return;
        }

        try
        {
            timer.Change(DebounceMilliseconds, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // The workspace changed and the watcher is already being replaced.
        }
    }

    void StopWatching()
    {
        FileSystemWatcher[] old;
        Timer?[] timers;
        lock (gate)
        {
            old = [.. watchers];
            timers = [debounce, safety];
            watchers.Clear();
            (debounce, safety) = (null, null);
        }

        foreach (var item in old)
        {
            item.Dispose();
        }

        foreach (var timer in timers)
        {
            timer?.Dispose();
        }
    }
}
