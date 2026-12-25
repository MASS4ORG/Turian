namespace Gaya.Git.Tests;

/// <summary>
/// Unsaved editor edits, conflicts, remotes and external changes: the paths where Git can lose work or fall out of date.
/// </summary>
public sealed class GitModelSafetyTests : IDisposable
{
    readonly GitTestRepository repo = new();
    readonly WorkspaceContext workspace = new();
    readonly List<GitModel> models = [];
    readonly List<GitTestRepository> others = [];

    /// <inheritdoc />
    public void Dispose()
    {
        models.ForEach(static model => model.Dispose());
        repo.Dispose();
        others.ForEach(static other => other.Dispose());
    }

    readonly INotifications notifications = Substitute.For<INotifications>();

    static CancellationToken Token => TestContext.Current.CancellationToken;

    async Task<GitModel> Open(IUnsavedDocuments? unsaved = null, bool watch = false, string? folder = null)
    {
        var model = new GitModel(workspace, NullLogger.Instance, GitTestRepository.Runner, unsaved, watch,
            notifications);
        models.Add(model);
        workspace.Set(folder ?? repo.Root, new Dictionary<string, string>());
        await Eventually.Until(() => model.State.Status is not null);
        return model;
    }

    static GitSelection Pick(GitModel model, GitArea area) => new(model.State.Root!, model.State.Status!.In(area));

    /// <summary>Discarding is refused while an editor has unsaved edits of the file, and the file on disk is not touched.</summary>
    [Fact]
    public async Task DiscardIsRefusedForUnsavedFiles()
    {
        repo.Write("f.txt", "one\n");
        repo.Write("g.txt", "g\n");
        await repo.Commit();
        repo.Write("f.txt", "disk edit\n");
        repo.Write("g.txt", "g2\n");
        var model = await Open(new FakeUnsavedDocuments(repo.PathOf("f.txt")));

        var refused = await model.DiscardAsync(Pick(model, GitArea.Unstaged));
        var allowed = await model.DiscardAsync(new GitSelection(model.State.Root!,
            [model.State.Status!.In(GitArea.Unstaged).Single(static change => change.Path == "g.txt")]));

        Assert.False(refused.Succeeded);
        Assert.Contains("f.txt", refused.Message, StringComparison.Ordinal);
        Assert.Contains("unsaved", refused.Message, StringComparison.Ordinal);
        Assert.Equal("disk edit\n", File.ReadAllText(repo.PathOf("f.txt")));
        Assert.True(allowed.Succeeded);
        Assert.Equal("g\n", File.ReadAllText(repo.PathOf("g.txt")));
    }

    /// <summary>Switching and pulling are refused while any file of the repository is unsaved; files outside it do not matter.</summary>
    [Fact]
    public async Task SwitchAndPullAreRefusedWhileAnythingInTheRepositoryIsUnsaved()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        await repo.Git("branch", "other");
        var outside = Path.Combine(Path.GetTempPath(), "gaya-unrelated", "x.txt");
        var guarded = await Open(new FakeUnsavedDocuments(repo.PathOf("f.txt")));

        var switched = await guarded.SwitchBranchAsync("other");
        var pulled = await guarded.PullAsync();
        var stashed = await guarded.StashAsync("work");

        Assert.False(switched.Succeeded);
        Assert.False(stashed.Succeeded);
        Assert.False(pulled.Succeeded);
        Assert.Contains("f.txt", pulled.Message, StringComparison.Ordinal);
        Assert.Equal("main", guarded.State.Status!.Branch);

        workspace.Set(null, new Dictionary<string, string>());
        var unrelated = await Open(new FakeUnsavedDocuments(outside));
        Assert.True((await unrelated.SwitchBranchAsync("other")).Succeeded);
        Assert.Equal("other", unrelated.State.Status!.Branch);
    }

    /// <summary>A conflict cannot be marked resolved with markers left or unsaved edits, and then commits.</summary>
    [Fact]
    public async Task ConflictResolutionFlow()
    {
        repo.Write("c.txt", "base\n");
        await repo.Commit("base");
        await repo.Git("checkout", "--quiet", "-b", "other");
        repo.Write("c.txt", "theirs\n");
        await repo.Commit("theirs");
        await repo.Git("checkout", "--quiet", "main");
        repo.Write("c.txt", "ours\n");
        await repo.Commit("ours");
        Assert.False((await GitTestRepository.Runner.RunAsync(repo.Root, ["merge", "other"], Token)).Succeeded);
        var documents = new FakeUnsavedDocuments();
        var model = await Open(documents);

        Assert.Single(model.State.Status!.In(GitArea.Conflict));
        var withMarkers = await model.StageAsync(Pick(model, GitArea.Conflict));
        documents.Paths.Add(repo.PathOf("c.txt"));
        repo.Write("c.txt", "merged\n");
        var withUnsaved = await model.StageAsync(Pick(model, GitArea.Conflict));
        documents.Paths.Clear();
        var resolved = await model.StageAsync(Pick(model, GitArea.Conflict));
        var committed = await model.CommitAsync("merge other");

        Assert.False(withMarkers.Succeeded);
        Assert.Contains("conflict markers", withMarkers.Message, StringComparison.Ordinal);
        Assert.False(withUnsaved.Succeeded);
        Assert.Contains("unsaved", withUnsaved.Message, StringComparison.Ordinal);
        Assert.True(resolved.Succeeded, resolved.Message);
        Assert.True(committed.Succeeded, committed.Message);
        Assert.Equal(3, (await repo.Git("rev-list", "--parents", "-n", "1", "HEAD")).Trim().Split(' ').Length);
        Assert.Equal("merged\n", File.ReadAllText(repo.PathOf("c.txt")));
    }

    /// <summary>A commit is refused while conflicts remain.</summary>
    [Fact]
    public async Task CommitIsRefusedWhileConflictsRemain()
    {
        repo.Write("c.txt", "base\n");
        await repo.Commit("base");
        await repo.Git("checkout", "--quiet", "-b", "other");
        repo.Write("c.txt", "theirs\n");
        await repo.Commit("theirs");
        await repo.Git("checkout", "--quiet", "main");
        repo.Write("c.txt", "ours\n");
        await repo.Commit("ours");
        await GitTestRepository.Runner.RunAsync(repo.Root, ["merge", "other"], Token);
        var model = await Open();

        var outcome = await model.CommitAsync("too early");

        Assert.False(outcome.Succeeded);
        Assert.Contains("conflicts", outcome.Message, StringComparison.Ordinal);
    }

    /// <summary>Push sets the upstream, fetch shows what is behind, and pull brings it in, all over an ordinary Git remote.</summary>
    [Fact]
    public async Task PushFetchAndPullThroughARemote()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        var remote = new GitTestRepository(initialize: false);
        others.Add(remote);
        Assert.True((await GitTestRepository.Runner.RunAsync(remote.Root, ["init", "--quiet", "--bare", "--initial-branch=main"], Token)).Succeeded);
        await repo.Git("remote", "add", "origin", remote.Root);
        var model = await Open();

        var pushed = await model.PushAsync();
        Assert.True(pushed.Succeeded, pushed.Message);
        Assert.Equal("origin/main", model.State.Status!.Upstream);

        var clone = new GitTestRepository(initialize: false);
        others.Add(clone);
        await GitTestRepository.Runner.RunAsync(clone.Root, ["clone", "--quiet", remote.Root, "."], Token);
        var hooks = Directory.CreateDirectory(Path.Combine(clone.Root, ".git", "fixture-hooks")).FullName;
        await clone.Git("config", "core.hooksPath", hooks);
        await clone.Git("config", "user.name", "Other");
        await clone.Git("config", "user.email", "other@example.com");
        await clone.Git("config", "commit.gpgsign", "false");
        clone.Write("remote.txt", "from remote\n");
        await clone.Commit("remote change");
        await clone.Git("push", "--quiet");

        Assert.True((await model.FetchAsync()).Succeeded);
        Assert.Equal(1, model.State.Status!.Behind);
        var pulled = await model.PullAsync();
        Assert.True(pulled.Succeeded, pulled.Message);
        Assert.Equal(0, model.State.Status!.Behind);
        Assert.True(File.Exists(repo.PathOf("remote.txt")));
    }

    /// <summary>A failed push is a failure outcome with git's message and leaves the model usable.</summary>
    [Fact]
    public async Task AFailedOperationReportsGitsMessage()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        await repo.Git("remote", "add", "origin", Path.Combine(repo.Root, "does-not-exist"));
        var model = await Open();

        var outcome = await model.PushAsync();

        Assert.False(outcome.Succeeded);
        Assert.NotEmpty(outcome.Message);
        Assert.Null(model.Activity);
        notifications.Received(1).Show(outcome.Message, StatusKind.Error);
    }

    /// <summary>
    /// In a linked worktree the index and HEAD live outside the folder, so staging and committing from another program
    /// change no file in it; the metadata watcher still refreshes the status.
    /// </summary>
    [Fact]
    public async Task LinkedWorktreeMetadataChangesRefreshTheStatus()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        var tree = Path.Combine(Path.GetTempPath(), "gaya-wt-" + Guid.NewGuid().ToString("N"));
        await repo.Git("worktree", "add", "--quiet", "-b", "linked", tree);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tree, "new.txt"), "n\n", Token);
            var model = await Open(watch: true, folder: tree);
            Assert.Single(model.State.Status!.In(GitArea.Untracked));

            await GitTestRepository.Runner.RunAsync(tree, ["add", "new.txt"], Token);
            await Eventually.Until(() => model.State.Status!.In(GitArea.Staged).Count == 1);

            await GitTestRepository.Runner.RunAsync(tree, ["commit", "--quiet", "--message", "from outside"], Token);
            await Eventually.Until(() => model.State.Status!.Changes.Count == 0);
        }
        finally
        {
            await GitTestRepository.Runner.RunAsync(repo.Root, ["worktree", "remove", "--force", tree], Token);
        }
    }

    /// <summary>The working-tree watcher refreshes after a file is written by another program.</summary>
    [Fact]
    public async Task WorkingTreeWatcherRefreshesTheStatus()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        var model = await Open(watch: true);

        repo.Write("later.txt", "x\n");
        await Eventually.Until(() => model.State.Status!.In(GitArea.Untracked).Count == 1);
        await repo.Git("add", "--all");
        await Eventually.Until(() => model.State.Status!.In(GitArea.Staged).Count == 1);
    }
}
