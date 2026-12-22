using System.Globalization;

namespace Gaya.Host;

/// <summary>
/// Changes the user picked in the panel, together with the repository they were listed for, so an operation started
/// from an old list is refused instead of touching a different repository or a changed list.
/// </summary>
/// <param name="Root">The repository root the changes were listed from.</param>
/// <param name="Changes">The picked changes, as listed.</param>
public sealed record GitSelection(string Root, IReadOnlyList<GitChange> Changes);

/// <summary>
/// The operations that change the repository. Each one is refused with an outcome, not an exception, when its input is
/// out of date; the ones that read the editors' unsaved state must be called from the thread that owns the editors.
/// </summary>
public sealed partial class GitModel
{
    string? operation;
    bool amending;
    CancellationTokenSource? operationRead;
    GitOutcome? notice;

    /// <summary>What the running operation is doing, such as "Pushing…"; null when idle.</summary>
    public string? Activity
    {
        get
        {
            lock (gate)
            {
                return operation;
            }
        }
    }

    /// <summary>The result of the last operation, or null; a failure has <see cref="GitOutcome.Succeeded"/> false.</summary>
    public GitOutcome? Notice
    {
        get
        {
            lock (gate)
            {
                return notice;
            }
        }
    }

    /// <summary>Stops the running operation's git process.</summary>
    public void CancelOperation()
    {
        lock (gate)
        {
            operationRead?.Cancel();
        }
    }

    /// <summary>Hides the last operation's result.</summary>
    public void ClearNotice()
    {
        lock (gate)
        {
            notice = null;
            version++;
        }

        Raise();
    }

    /// <summary>Adds changes to the index; a conflict is marked resolved once its markers are gone and its editor saved.</summary>
    /// <param name="selection">Unstaged, untracked or conflicted changes.</param>
    /// <returns>The outcome; nothing is staged when the list is out of date.</returns>
    public Task<GitOutcome> StageAsync(GitSelection selection)
    {
        var conflicts = selection.Changes.Where(static change => change.Area == GitArea.Conflict).ToList();
        var refusal = Reject(selection, GitArea.Unstaged, GitArea.Untracked, GitArea.Conflict)
            ?? Blocked(selection.Root, conflicts.Select(static change => change.Path));
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Staging…"), selection.Root, async (client, _, token) =>
            {
                var marked = await Task.Run(() => conflicts.Find(change => GitConflictMarkers.IsPresent(
                    Full(selection.Root, change.Path))), token).ConfigureAwait(false);
                if (marked is not null)
                {
                    throw new GitException(string.Format(CultureInfo.CurrentCulture,
                        L("{0} still contains conflict markers."), marked.Path));
                }

                await client.StageAsync([.. selection.Changes.Select(static change => change.Path).Distinct()], token)
                    .ConfigureAwait(false);
                return string.Empty;
            });
    }

    /// <summary>Stages every unstaged, untracked and conflicted change currently listed.</summary>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> StageAllAsync() => State is { Root: { } root, Status: { } status }
        ? StageAsync(new GitSelection(root, [.. status.Changes.Where(static change => change.Area != GitArea.Staged)]))
        : Task.FromResult(NoRepository);

    /// <summary>Removes changes from the index and keeps the working copy.</summary>
    /// <param name="selection">Staged changes; a rename is unstaged under both names.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> UnstageAsync(GitSelection selection) =>
        Reject(selection, GitArea.Staged) is { } refusal ? Task.FromResult(refusal)
            : OperateAsync(L("Unstaging…"), selection.Root, async (client, _, token) =>
            {
                await client.UnstageAsync([.. selection.Changes.SelectMany(static change =>
                    new[] { change.Path, change.OriginalPath }.OfType<string>()).Distinct()], token).ConfigureAwait(false);
                return string.Empty;
            });

    /// <summary>Unstages every staged change currently listed.</summary>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> UnstageAllAsync() => State is { Root: { } root, Status: { } status }
        ? UnstageAsync(new GitSelection(root, status.In(GitArea.Staged)))
        : Task.FromResult(NoRepository);

    /// <summary>
    /// Throws away changes and deletes new files, as <see cref="GitDiscardPlan"/> lists them. Refused while an editor
    /// holds unsaved edits of any of the files, because saving them later would write the discarded text back.
    /// </summary>
    /// <param name="selection">The changes, without conflicts; the caller confirms exactly these paths first.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> DiscardAsync(GitSelection selection)
    {
        var plan = GitDiscardPlan.For(selection.Changes);
        var refusal = Reject(selection, GitArea.Staged, GitArea.Unstaged, GitArea.Untracked)
            ?? Blocked(selection.Root, plan.Restore.Concat(plan.Delete));
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Discarding…"), selection.Root, async (client, _, token) =>
            {
                if (plan.Unstage.Count > 0)
                {
                    await client.UnstageAsync(plan.Unstage, token).ConfigureAwait(false);
                }

                await client.DiscardAsync(plan.Restore, plan.Delete, token).ConfigureAwait(false);
                return string.Empty;
            });
    }

    /// <summary>Whether the next commit replaces the last one instead of adding to it.</summary>
    public bool IsAmending
    {
        get
        {
            lock (gate)
            {
                return amending;
            }
        }
    }

    /// <summary>Turns amending on or off; turning it on with no message written loads the last commit's.</summary>
    /// <param name="on">Whether the next commit replaces the last one.</param>
    /// <returns>Completes when the message is loaded.</returns>
    public async Task SetAmendingAsync(bool on)
    {
        GitClient? current;
        int gen;
        CancellationToken token;
        lock (gate)
        {
            amending = on && state.Status?.Oid is not null;
            current = amending && string.IsNullOrWhiteSpace(commitMessage) ? client : null;
            (gen, token) = (generation, scope.Token);
            version++;
        }

        Raise();
        if (current is null)
        {
            return;
        }

        try
        {
            var last = await current.LastMessageAsync(token).ConfigureAwait(false);
            lock (gate)
            {
                commitMessage = IsCurrent(gen) && amending && string.IsNullOrWhiteSpace(commitMessage) ? last
                    : commitMessage;
                version++;
            }

            Raise();
        }
        catch (Exception error) when (error is GitException or OperationCanceledException)
        {
            // The box stays empty and the user writes the message.
        }
    }

    /// <summary>Whether <see cref="CommitAsync"/> would accept the message with the current status.</summary>
    /// <param name="message">The commit message.</param>
    /// <returns>False when a message, something staged or a resolved conflict is missing.</returns>
    public bool CanCommit(string message) => State.Status is { } status && Refusal(status, message) is null;

    string? Refusal(GitStatus status, string message) =>
        status.In(GitArea.Conflict).Count > 0 ? L("Resolve the conflicts first.")
            : status.In(GitArea.Staged).Count == 0 && !IsAmending ? L("Nothing is staged.")
            : string.IsNullOrWhiteSpace(message) ? L("Write a commit message first.") : null;

    /// <summary>Commits the staged changes, into the last commit while <see cref="IsAmending"/>.</summary>
    /// <param name="message">The commit message.</param>
    /// <returns>The outcome; its message is git's one-line summary.</returns>
    public Task<GitOutcome> CommitAsync(string message)
    {
        if (State.Status is not { } status)
        {
            return Task.FromResult(NoRepository);
        }

        return Refusal(status, message) is { } refusal ? Task.FromResult(new GitOutcome(false, refusal))
            : CommitStagedAsync(message, IsAmending);
    }

    async Task<GitOutcome> CommitStagedAsync(string message, bool amend)
    {
        var outcome = await OperateAsync(L("Committing…"), null, (client, _, token) =>
            client.CommitAsync(message, token, amend)).ConfigureAwait(false);
        if (outcome.Succeeded)
        {
            lock (gate)
            {
                commitMessage = commitMessage == message ? string.Empty : commitMessage;
                amending = false;
                version++;
            }

            Raise();
        }

        return outcome;
    }

    /// <summary>Downloads new commits from the remote.</summary>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> FetchAsync() => OperateAsync(L("Fetching…"), null, static (client, _, token) =>
        client.FetchAsync(token));

    /// <summary>Integrates the upstream branch; refused while any file of the repository has unsaved edits.</summary>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> PullAsync() => State.Root is { } root && Blocked(root, null) is { } refusal
        ? Task.FromResult(refusal)
        : OperateAsync(L("Pulling…"), null, static (client, _, token) => client.PullAsync(token));

    /// <summary>Uploads the current branch.</summary>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> PushAsync() => OperateAsync(L("Pushing…"), null,
        static (client, status, token) => client.PushAsync(status, token));

    /// <summary>Creates a branch at HEAD and switches to it.</summary>
    /// <param name="name">The new branch's name.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> CreateBranchAsync(string name) => OperateAsync(L("Creating branch…"), null,
        async (client, _, token) =>
        {
            await client.CreateBranchAsync(name, token).ConfigureAwait(false);
            return string.Empty;
        });

    /// <summary>Switches to a local branch; refused while any file of the repository has unsaved edits.</summary>
    /// <param name="name">The branch's name.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> SwitchBranchAsync(string name) => State.Root is { } root && Blocked(root, null) is { } refusal
        ? Task.FromResult(refusal)
        : OperateAsync(L("Switching branch…"), null, async (client, _, token) =>
        {
            await client.SwitchBranchAsync(name, token).ConfigureAwait(false);
            return string.Empty;
        });

    /// <summary>Puts every change aside in a new stash; refused while any file of the repository has unsaved edits.</summary>
    /// <param name="message">What to call the stash, or empty for git's own description.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> StashAsync(string message) => State.Root is { } root && Blocked(root, null) is { } refusal
        ? Task.FromResult(refusal)
        : OperateAsync(L("Stashing…"), null, (client, _, token) => client.StashAsync(message, token));

    /// <summary>Applies, pops or drops a stash; restoring is refused while the repository has unsaved edits.</summary>
    /// <param name="stash">The stash as listed.</param>
    /// <param name="action">What to do.</param>
    /// <returns>The outcome.</returns>
    public Task<GitOutcome> StashAsync(GitStash stash, GitStashAction action) =>
        action != GitStashAction.Drop && State.Root is { } root && Blocked(root, null) is { } refusal
            ? Task.FromResult(refusal)
            : OperateAsync(L("Working on the stash…"), null, async (client, _, token) =>
            {
                await client.StashAsync(stash, action, token).ConfigureAwait(false);
                return string.Empty;
            });

    /// <summary>Makes git ignore untracked files.</summary>
    /// <param name="selection">Untracked changes.</param>
    /// <param name="file">The ignore list to add them to.</param>
    /// <returns>The outcome; refused while an editor has unsaved edits of the shared list.</returns>
    public Task<GitOutcome> IgnoreAsync(GitSelection selection, GitIgnoreFile file)
    {
        var refusal = Reject(selection, GitArea.Untracked)
            ?? (file == GitIgnoreFile.Shared ? Blocked(selection.Root, [".gitignore"]) : null);
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Ignoring…"), selection.Root, async (client, _, token) =>
            {
                await client.IgnoreAsync([.. selection.Changes.Select(static change => change.Path)], file, token)
                    .ConfigureAwait(false);
                return string.Empty;
            });
    }

    /// <summary>Settles conflicts by keeping one side; a side that deleted the file deletes it.</summary>
    /// <param name="selection">Conflicted changes.</param>
    /// <param name="side">The side to keep.</param>
    /// <returns>The outcome; refused while an editor has unsaved edits of the files.</returns>
    public Task<GitOutcome> ResolveAsync(GitSelection selection, GitConflictSide side)
    {
        var refusal = Reject(selection, GitArea.Conflict)
            ?? Blocked(selection.Root, selection.Changes.Select(static change => change.Path));
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Resolving…"), selection.Root, async (client, _, token) =>
            {
                await client.ResolveAsync([.. selection.Changes.Select(static change => change.Path).Distinct()], side,
                    token).ConfigureAwait(false);
                return string.Empty;
            });
    }

    /// <summary>Finishes the stopped merge, rebase, cherry-pick or revert once no conflict remains.</summary>
    /// <returns>The outcome; a rebase that stops on the next conflict is a failure with git's message.</returns>
    public Task<GitOutcome> ContinueAsync()
    {
        if (State is not { Root: { } root, Status: { } status })
        {
            return Task.FromResult(NoRepository);
        }

        var refusal = status.Operation == GitOperation.None ? NothingInProgress
            : status.In(GitArea.Conflict).Count > 0 ? new GitOutcome(false, L("Resolve the conflicts first."))
            : Blocked(root, null);
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Continuing…"), root,
                static (client, current, token) => client.ContinueAsync(current.Operation, token));
    }

    /// <summary>Gives up the stopped command and returns to the state before it.</summary>
    /// <returns>The outcome; refused while any file of the repository has unsaved edits.</returns>
    public Task<GitOutcome> AbortAsync()
    {
        if (State is not { Root: { } root, Status: { } status })
        {
            return Task.FromResult(NoRepository);
        }

        var refusal = status.Operation == GitOperation.None ? NothingInProgress : Blocked(root, null);
        return refusal is not null ? Task.FromResult(refusal)
            : OperateAsync(L("Aborting…"), root,
                static (client, current, token) => client.AbortAsync(current.Operation, token));
    }

    static GitOutcome NothingInProgress => new(false, L("No merge, rebase, cherry-pick or revert is in progress."));

    static GitOutcome NoRepository => new(false, L("No repository is open."));

    // The selection must come from this repository and consist of changes the current status still lists.
    GitOutcome? Reject(GitSelection selection, params GitArea[] allowed)
    {
        var current = State;
        if (current.Root is null || current.Status is not { } status)
        {
            return NoRepository;
        }

        if (selection.Changes.Count == 0 || selection.Changes.Any(change => !allowed.Contains(change.Area)))
        {
            return new GitOutcome(false, L("This action does not apply to the selection."));
        }

        if (!string.Equals(selection.Root, current.Root, StringComparison.Ordinal)
            || selection.Changes.Any(change => !status.Changes.Contains(change)))
        {
            _ = RefreshAsync();
            return new GitOutcome(false, L("The list of changes was out of date and has been refreshed. Select again."));
        }

        return null;
    }

    // Refuses when editors hold unsaved edits of the given files, or of any file in the repository when null.
    GitOutcome? Blocked(string root, IEnumerable<string>? relative)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var targets = relative?.Select(path => Full(root, path)).ToList();
        var folder = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var blocked = (unsaved?.UnsavedPaths ?? [])
            .Select(static path => Path.GetFullPath(path))
            .Where(path => targets is null ? path.StartsWith(folder, comparison)
                : targets.Exists(target => string.Equals(target, path, comparison)))
            .Select(path => Path.GetRelativePath(root, path))
            .Order(StringComparer.Ordinal)
            .ToList();
        return blocked.Count == 0 ? null : new GitOutcome(false, string.Format(CultureInfo.CurrentCulture,
            L("Save or close these files first, they have unsaved changes: {0}"),
            string.Join(", ", blocked.Take(5)) + (blocked.Count > 5 ? ", …" : string.Empty)));
    }

    async Task<GitOutcome> OperateAsync(string activity, string? expectedRoot,
        Func<GitClient, GitStatus, CancellationToken, Task<string>> action)
    {
        GitClient current;
        GitStatus status;
        int gen;
        CancellationTokenSource own;
        lock (gate)
        {
            if (client is null || state.Status is null)
            {
                return NoRepository;
            }

            if (operation is not null)
            {
                return new GitOutcome(false, L("Another Git operation is still running."));
            }

            if (expectedRoot is not null && !string.Equals(expectedRoot, state.Root, StringComparison.Ordinal))
            {
                return new GitOutcome(false, L("The repository changed. Select again."));
            }

            (current, status, gen, operation, notice) = (client, state.Status, generation, activity, null);
            own = Begin(ref operationRead);
            version++;
        }

        Raise();
        var outcome = await RunAsync(current, status, action, own.Token).ConfigureAwait(false);
        bool apply;
        lock (gate)
        {
            apply = IsCurrent(gen);
        }

        if (apply)
        {
            await RefreshAsync().ConfigureAwait(false);
            await ReloadHistoryIfShownAsync().ConfigureAwait(false);
        }

        lock (gate)
        {
            End(ref operationRead, own);
            if (IsCurrent(gen))
            {
                operation = null;
                notice = outcome.Message.Length > 0 || !outcome.Succeeded ? outcome : null;
                version++;
            }
        }

        if (apply)
        {
            Raise();
        }

        return outcome;
    }

    async Task<GitOutcome> RunAsync(GitClient current, GitStatus status,
        Func<GitClient, GitStatus, CancellationToken, Task<string>> action, CancellationToken token)
    {
        try
        {
            return new GitOutcome(true, await action(current, status, token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return new GitOutcome(false, L("Cancelled."));
        }
        catch (GitException error)
        {
            return new GitOutcome(false, error.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "A Git operation failed");
            return new GitOutcome(false, error.Message);
        }
    }
}
