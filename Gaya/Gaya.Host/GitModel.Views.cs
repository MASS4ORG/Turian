namespace Gaya.Host;

/// <summary>The commits listed so far.</summary>
/// <param name="Commits">Newest first.</param>
/// <param name="HasMore">Whether older commits can be loaded.</param>
/// <param name="IsLoading">Whether a read is running.</param>
/// <param name="Error">Why the last read failed.</param>
/// <param name="Path">The file whose history is listed, or null for the whole branch.</param>
/// <param name="Files">The changed files by commit hash, for the commits they were asked for.</param>
public sealed record GitHistoryView(IReadOnlyList<GitCommit> Commits, bool HasMore, bool IsLoading, string? Error,
    string? Path, IReadOnlyDictionary<string, IReadOnlyList<GitCommitFile>> Files);

/// <summary>What the working copy can be switched to.</summary>
/// <param name="Branches">The local branches, the one with the newest commit first.</param>
/// <param name="Worktrees">The repository's worktrees.</param>
/// <param name="Stashes">The stashes, newest first.</param>
/// <param name="IsLoading">Whether a read is running.</param>
/// <param name="Error">Why the last read failed.</param>
public sealed record GitBranchesView(IReadOnlyList<GitBranch> Branches, IReadOnlyList<GitWorktree> Worktrees,
    IReadOnlyList<GitStash> Stashes, bool IsLoading, string? Error);

public sealed partial class GitModel
{
    /// <summary>How many commits one history read adds.</summary>
    public const int HistoryPageSize = 100;

    static readonly GitBranchesView NoBranches = new([], [], [], false, null);

    List<GitCommit> history = [];
    Dictionary<string, IReadOnlyList<GitCommitFile>> commitFiles = [];
    string? historyPath;
    bool historyMore;
    bool historyLoading;
    bool historyLoaded;
    string? historyError;
    int historySerial;
    GitBranchesView branches = NoBranches;
    int branchesSerial;

    /// <summary>The history read so far.</summary>
    public GitHistoryView History
    {
        get
        {
            lock (gate)
            {
                return new GitHistoryView([.. history], historyMore, historyLoading, historyError, historyPath,
                    commitFiles);
            }
        }
    }

    /// <summary>The branches, worktrees and stashes read so far.</summary>
    public GitBranchesView Branches
    {
        get
        {
            lock (gate)
            {
                return branches;
            }
        }
    }

    /// <summary>Lists the commits of one file, or of the whole branch again.</summary>
    /// <param name="path">The path relative to the repository root, or null for every commit.</param>
    /// <returns>Completes when the first page is listed, or when a newer read took its place.</returns>
    public Task ShowHistoryOfAsync(string? path)
    {
        lock (gate)
        {
            (historyPath, history, historyMore) = (path, [], false);
        }

        return LoadHistoryAsync();
    }

    /// <summary>Reads a page of the history: the newest commits, or the ones after those already listed.</summary>
    /// <param name="more">Whether to add older commits to the list instead of starting over.</param>
    /// <returns>Completes when the page is listed, or when a newer read took its place.</returns>
    public async Task LoadHistoryAsync(bool more = false)
    {
        GitClient? current;
        int gen, serial, skip;
        string? path;
        CancellationToken token;
        lock (gate)
        {
            current = client;
            if (current is null)
            {
                return;
            }

            gen = generation;
            serial = ++historySerial;
            skip = more ? history.Count : 0;
            path = historyPath;
            (historyLoading, historyLoaded, historyError) = (true, true, null);
            token = scope.Token;
            version++;
        }

        Raise();
        IReadOnlyList<GitCommit> page = [];
        string? error = null;
        try
        {
            page = await current.LogAsync(skip, HistoryPageSize + 1, token, path).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (GitException failure)
        {
            error = failure.Message;
        }

        lock (gate)
        {
            if (!IsCurrent(gen) || serial != historySerial)
            {
                return;
            }

            history = error is not null ? history : [.. (more ? history : []), .. page.Take(HistoryPageSize)];
            (historyMore, historyLoading, historyError) = (page.Count > HistoryPageSize, false, error);
            version++;
        }

        Raise();
    }

    /// <summary>Reads the files a commit changed into <see cref="GitHistoryView.Files"/>, once per commit.</summary>
    /// <param name="commit">The commit hash.</param>
    /// <returns>Completes when the files are listed.</returns>
    public async Task LoadCommitFilesAsync(string commit)
    {
        GitClient? current;
        int gen;
        CancellationToken token;
        lock (gate)
        {
            current = client;
            if (current is null || commitFiles.ContainsKey(commit))
            {
                return;
            }

            (gen, token) = (generation, scope.Token);
        }

        IReadOnlyList<GitCommitFile> files = [];
        string? error = null;
        try
        {
            files = await current.CommitFilesAsync(commit, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (GitException failure)
        {
            error = failure.Message;
        }

        lock (gate)
        {
            if (!IsCurrent(gen))
            {
                return;
            }

            // Replaced, never changed, because a panel may still be reading the old one.
            commitFiles = error is null ? new(commitFiles) { [commit] = files } : commitFiles;
            historyError = error ?? historyError;
            version++;
        }

        Raise();
    }

    /// <summary>Reads the local branches, the worktrees and the stashes.</summary>
    /// <returns>Completes when they are listed, or when a newer read took its place.</returns>
    public async Task LoadBranchesAsync()
    {
        GitClient? current;
        int gen, serial;
        CancellationToken token;
        lock (gate)
        {
            current = client;
            if (current is null)
            {
                return;
            }

            gen = generation;
            serial = ++branchesSerial;
            branches = branches with { IsLoading = true, Error = null };
            token = scope.Token;
            version++;
        }

        Raise();
        GitBranchesView? found = null;
        string? error = null;
        try
        {
            var listed = current.BranchesAsync(token);
            var worktrees = current.WorktreesAsync(token);
            var stashes = current.StashesAsync(token);
            await Task.WhenAll(listed, worktrees, stashes).ConfigureAwait(false);
            found = new GitBranchesView(await listed.ConfigureAwait(false), await worktrees.ConfigureAwait(false),
                await stashes.ConfigureAwait(false), false, null);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (GitException failure)
        {
            error = failure.Message;
        }

        lock (gate)
        {
            if (!IsCurrent(gen) || serial != branchesSerial)
            {
                return;
            }

            branches = found ?? branches with { IsLoading = false, Error = error };
            version++;
        }

        Raise();
    }

    // Everything a view holds belongs to one repository; called under the lock when the workspace changes.
    void ClearViews()
    {
        refresh?.Cancel();
        (history, historyMore, historyLoading, historyLoaded, historyError) = ([], false, false, false, null);
        (historyPath, commitFiles, branches) = (null, [], NoBranches);
        historySerial++;
        branchesSerial++;
        refreshSerial++;
        operation = null;
        operationRead?.Cancel();
        (notice, commitMessage, amending, branchPickerRequested) = (null, string.Empty, false, false);
    }

    Task ReloadHistoryIfShownAsync()
    {
        bool shown;
        lock (gate)
        {
            shown = historyLoaded;
        }

        return shown ? LoadHistoryAsync() : Task.CompletedTask;
    }
}
