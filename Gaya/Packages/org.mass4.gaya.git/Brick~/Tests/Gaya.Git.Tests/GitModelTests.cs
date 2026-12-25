namespace Gaya.Git.Tests;

/// <summary>The unsaved paths a test says the editors hold.</summary>
sealed class FakeUnsavedDocuments(params string[] paths) : IUnsavedDocuments
{
    /// <summary>The paths reported; a test may change them between operations.</summary>
    public List<string> Paths { get; } = [.. paths];

    /// <inheritdoc />
    public IReadOnlyCollection<string> UnsavedPaths => [.. Paths];
}

/// <summary>Discovery, refresh, comparisons, stale-result rejection and the plain operations of the model.</summary>
public sealed class GitModelTests : IDisposable
{
    readonly GitTestRepository repo = new();
    readonly WorkspaceContext workspace = new();
    readonly List<GitModel> models = [];

    /// <summary>
    /// Staged content is read and replaced without touching the file, keeps its mode, and can be taken out.
    /// </summary>
    [Fact]
    public async Task StagedContentIsWrittenWithoutTouchingTheFile()
    {
        repo.Write("dir/run.sh", "one\n");
        await repo.Git("add", "--all");
        await repo.Git("update-index", "--chmod=+x", "dir/run.sh");
        await repo.Git("commit", "--quiet", "--message", "first");
        repo.Write("dir/run.sh", "one\ntwo\nthree\n");
        repo.Write("new.txt", "a\nb\n");
        var model = await Open();
        var (script, added) = (repo.PathOf("dir/run.sh"), repo.PathOf("new.txt"));
        var token = TestContext.Current.CancellationToken;

        Assert.Equal("one\n"u8.ToArray(), await model.ReadStagedAsync(script, token));
        Assert.Null(await model.ReadStagedAsync(added, token));
        await model.WriteStagedAsync(script, "one\ntwo\n"u8.ToArray(), token);
        await model.WriteStagedAsync(added, "a\n"u8.ToArray(), token);

        Assert.Equal("one\ntwo\n", await repo.Git("show", ":dir/run.sh"));
        Assert.StartsWith("100755", await repo.Git("ls-files", "--stage", "dir/run.sh"), StringComparison.Ordinal);
        Assert.Equal("a\n"u8.ToArray(), await model.ReadStagedAsync(added, token));
        Assert.Equal("one\ntwo\nthree\n", await File.ReadAllTextAsync(script, token));
        Assert.Equal(2, model.State.Status!.In(GitArea.Staged).Count);

        await model.WriteStagedAsync(added, null, token);
        Assert.Null(await model.ReadStagedAsync(added, token));
        Assert.True(File.Exists(added));

        var outside = Path.Combine(Path.GetTempPath(), "elsewhere.txt");
        Assert.Null(await model.ReadStagedAsync(outside, token));
        await Assert.ThrowsAsync<GitException>(() => model.WriteStagedAsync(outside, [], token));
    }

    /// <summary>The files of a folder leave out ignored ones; a folder git knows nothing in is not answered.</summary>
    [Fact]
    public async Task WorkspaceFilesLeaveOutIgnoredOnes()
    {
        repo.Write(".gitignore", "out/\n");
        repo.Write("src/a[1] é.txt", "a\n");
        await repo.Git("add", "--all");
        await repo.Git("commit", "--quiet", "--message", "first");
        repo.Write("src/new.txt", "b\n");
        repo.Write("out/built.txt", "c\n");
        var model = await Open();
        var token = TestContext.Current.CancellationToken;

        async Task<IEnumerable<string>?> Names(string folder) =>
            (await model.ListAsync(folder, token))?.Select(Path.GetFileName).Order(StringComparer.Ordinal)!;

        Assert.Equal([".gitignore", "a[1] é.txt", "new.txt"], await Names(repo.Root));
        Assert.Equal(["a[1] é.txt", "new.txt"], await Names(repo.PathOf("src")));
        Assert.All((await model.ListAsync(repo.Root, token))!, path => Assert.True(File.Exists(path)));
        Assert.Null(await Names(repo.PathOf("out")));
        Assert.Null(await Names(Path.GetTempPath()));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        models.ForEach(static model => model.Dispose());
        repo.Dispose();
    }

    static Task Until(Func<bool> condition) => Eventually.Until(condition);

    GitModel Model(GitRunner? runner = null, IUnsavedDocuments? unsaved = null, bool watch = false)
    {
        var model = new GitModel(workspace, NullLogger.Instance, runner ?? GitTestRepository.Runner, unsaved, watch);
        models.Add(model);
        return model;
    }

    async Task<GitModel> Open(string? folder = null, IUnsavedDocuments? unsaved = null)
    {
        var model = Model(unsaved: unsaved);
        workspace.Set(folder ?? repo.Root, new Dictionary<string, string>());
        await Until(() => model.State.Status is not null);
        return model;
    }

    static GitSelection Pick(GitModel model, GitArea area, string path) =>
        new(model.State.Root!, [model.State.Status!.In(area).Single(change => change.Path == path)]);

    /// <summary>With no folder, a plain folder or no git there is a phase that says so and nothing throws.</summary>
    [Fact]
    public async Task PhasesDescribeWhyThereIsNoRepository()
    {
        var model = Model();
        Assert.Equal(GitPhase.NoWorkspace, model.State.Phase);

        using var plain = new GitTestRepository(initialize: false);
        workspace.Set(plain.Root, new Dictionary<string, string>());
        await Until(() => model.State.Phase == GitPhase.NoRepository);

        var missing = Model(new GitRunner("gaya-no-such-git-executable"));
        await Until(() => missing.State.Phase == GitPhase.GitMissing);
        Assert.NotNull(missing.State.Message);
        Assert.Null(missing.State.Status);
        Assert.False((await missing.StageAllAsync()).Succeeded);
    }

    /// <summary>A workspace folder below the top level and a repository inside a plain workspace folder both resolve.</summary>
    [Fact]
    public async Task DiscoveryFindsTheRepositoryAroundOrInsideTheFolder()
    {
        repo.Write("sub/f.txt", "f\n");
        var below = await Open(repo.PathOf("sub"));
        Assert.Equal(Path.GetFullPath((await repo.Client()).Root), below.State.Root);

        using var outer = new GitTestRepository(initialize: false);
        var inner = Path.Combine(outer.Root, "nested", "app");
        Directory.CreateDirectory(inner);
        Assert.True((await GitTestRepository.Runner.RunAsync(inner, ["init", "--quiet"], TestContext.Current.CancellationToken)).Succeeded);
        var inside = await Open(outer.Root);
        Assert.EndsWith("app", inside.State.Root, StringComparison.Ordinal);
    }

    /// <summary>A refresh shows what another program changed, and the version moves so panels redraw.</summary>
    [Fact]
    public async Task RefreshShowsExternalChanges()
    {
        var model = await Open();
        var version = model.Version;

        repo.Write("external.txt", "x\n");
        await model.RefreshAsync();
        Assert.Equal("external.txt", Assert.Single(model.State.Status!.In(GitArea.Untracked)).Path);
        Assert.True(model.Version > version);

        await repo.Commit();
        await model.RefreshAsync();
        Assert.Empty(model.State.Status!.Changes);
        Assert.NotNull(model.State.Status.Oid);
    }

    /// <summary>A switch drops the old repository's status, history and commit message, and a late answer cannot return.</summary>
    [Fact]
    public async Task WorkspaceSwitchRejectsEverythingOfTheOldRepository()
    {
        repo.Write("old.txt", "old\n");
        var model = await Open();
        await model.LoadHistoryAsync();
        await model.LoadBranchesAsync();
        model.CommitMessage = "draft";
        var late = model.RefreshAsync();
        using var other = new GitTestRepository();
        other.Write("new.txt", "new\n");

        workspace.Set(other.Root, new Dictionary<string, string>());
        await late;
        var otherRoot = (await other.Client()).Root;
        await Until(() => model.State.Status is not null
            && string.Equals(model.State.Root, otherRoot, StringComparison.OrdinalIgnoreCase));

        Assert.Equal("new.txt", Assert.Single(model.State.Status!.Changes).Path);
        Assert.Empty(model.Branches.Worktrees);
        Assert.Empty(model.History.Commits);
        Assert.Equal(string.Empty, model.CommitMessage);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal("new.txt", Assert.Single(model.State.Status.Changes).Path);
    }

    /// <summary>Stage, unstage, commit and history work through the model, and a commit clears the message.</summary>
    [Fact]
    public async Task StageUnstageAndCommit()
    {
        repo.Write("a.txt", "a\n");
        repo.Write("b.txt", "b\n");
        var model = await Open();

        Assert.True((await model.StageAsync(Pick(model, GitArea.Untracked, "a.txt"))).Succeeded);
        Assert.Equal("a.txt", Assert.Single(model.State.Status!.In(GitArea.Staged)).Path);
        Assert.True((await model.UnstageAllAsync()).Succeeded);
        Assert.Empty(model.State.Status!.In(GitArea.Staged));
        Assert.True((await model.StageAllAsync()).Succeeded);
        Assert.False((await model.CommitAsync("  ")).Succeeded);
        model.CommitMessage = "first";
        var committed = await model.CommitAsync(model.CommitMessage);
        await model.LoadHistoryAsync();

        Assert.True(committed.Succeeded);
        Assert.Equal(string.Empty, model.CommitMessage);
        Assert.Empty(model.State.Status!.Changes);
        Assert.Equal("first", Assert.Single(model.History.Commits).Subject);
        Assert.False((await model.CommitAsync("nothing staged")).Succeeded);
    }

    /// <summary>Discard confirms by exact selection: it restores tracked files, and deletes untracked ones.</summary>
    [Fact]
    public async Task DiscardRestoresAndDeletes()
    {
        repo.Write("tracked.txt", "one\n");
        await repo.Commit();
        repo.Write("tracked.txt", "two\n");
        repo.Write("junk.txt", "junk\n");
        var model = await Open();
        var both = new GitSelection(model.State.Root!, [.. model.State.Status!.Changes]);

        Assert.False((await model.DiscardAsync(both with { Changes = [.. both.Changes, both.Changes[0] with { Path = "ghost.txt" }] })).Succeeded);
        Assert.True((await model.DiscardAsync(both)).Succeeded);

        Assert.Equal("one\n", File.ReadAllText(repo.PathOf("tracked.txt")));
        Assert.False(File.Exists(repo.PathOf("junk.txt")));
        Assert.False((await model.DiscardAsync(both)).Succeeded);
    }

    /// <summary>A selection made for another repository or one that no longer lists the change is refused and touches nothing.</summary>
    [Fact]
    public async Task StaleSelectionsAreRefused()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        repo.Write("f.txt", "unsaved elsewhere\n");
        var model = await Open();
        var picked = Pick(model, GitArea.Unstaged, "f.txt");
        await repo.Git("checkout", "--", "f.txt");
        await model.RefreshAsync();

        var stale = await model.DiscardAsync(picked);
        var wrongRoot = await model.StageAsync(picked with { Root = Path.Combine(repo.Root, "elsewhere") });

        Assert.False(stale.Succeeded);
        Assert.False(wrongRoot.Succeeded);
        Assert.Contains("out of date", stale.Message, StringComparison.Ordinal);
        Assert.Equal("one\n", File.ReadAllText(repo.PathOf("f.txt")));
    }

    /// <summary>Discarding staged work returns renames, additions and removals to the last commit.</summary>
    [Fact]
    public async Task DiscardReachesStagedChanges()
    {
        repo.Write("old.txt", "content\nmore\n");
        repo.Write("removed.txt", "r\n");
        await repo.Commit();
        await repo.Git("mv", "old.txt", "new.txt");
        await repo.Git("rm", "--cached", "--quiet", "removed.txt");
        repo.Write("added.txt", "a\n");
        await repo.Git("add", "added.txt");
        repo.Write("added.txt", "edited again\n");
        var model = await Open();

        var outcome = await model.DiscardAsync(new GitSelection(model.State.Root!, model.State.Status!.Changes));

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Empty(model.State.Status!.Changes);
        Assert.Equal("content\nmore\n", File.ReadAllText(repo.PathOf("old.txt")));
        Assert.Equal(["old.txt", "removed.txt"], Directory.GetFiles(repo.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>A comparison names itself, reads the current versions and tells when they may have changed.</summary>
    [Fact]
    public async Task ComparisonsFollowTheFile()
    {
        repo.Write("dir/f.txt", "one\n");
        await repo.Commit();
        repo.Write("dir/f.txt", "two\n");
        var model = await Open();
        var comparison = model.Compare(new GitDiffTarget(GitDiffSource.Uncommitted, "dir/f.txt"))!;
        var changes = 0;
        comparison.Changed += () => changes++;

        Assert.Equal("f.txt", comparison.Title);
        Assert.Equal(Path.GetFullPath(Path.Combine(model.State.Root!, "dir/f.txt")), comparison.Path);
        repo.Write("dir/f.txt", "three\n");
        await model.RefreshAsync();
        Assert.Equal(1, changes);
        var versions = await comparison.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("one\n"u8.ToArray(), "three\n"u8.ToArray()), (versions.Before, versions.After), Same);
        ICommittedFiles committed = model;
        Assert.Equal("one\n"u8.ToArray(), await committed.ReadAsync(comparison.Path, TestContext.Current.CancellationToken));
        Assert.Null(await committed.ReadAsync(Path.GetTempFileName(), TestContext.Current.CancellationToken));
        Assert.Null(model.Compare(new GitDiffTarget(GitDiffSource.Uncommitted, "../outside.txt")));

        static bool Same((byte[]?, byte[]?) left, (byte[]?, byte[]?) right) =>
            left.Item1!.SequenceEqual(right.Item1!) && left.Item2!.SequenceEqual(right.Item2!);
    }

    /// <summary>Amending needs no staged change, starts from the last message and turns itself off after the commit.</summary>
    [Fact]
    public async Task AmendingRewordsTheLastCommit()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit("frist");
        var model = await Open();
        Assert.False(model.CanCommit("text"));

        await model.SetAmendingAsync(true);
        Assert.Equal("frist", model.CommitMessage);
        Assert.True(model.CanCommit("first"));
        Assert.True((await model.CommitAsync("first")).Succeeded);
        await model.LoadHistoryAsync();

        Assert.False(model.IsAmending);
        Assert.Equal("first", Assert.Single(model.History.Commits).Subject);
    }

    /// <summary>Stashing, ignoring and the history of one file work through the model.</summary>
    [Fact]
    public async Task StashIgnoreAndFileHistory()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit("one");
        repo.Write("g.txt", "g\n");
        await repo.Commit("two");
        repo.Write("f.txt", "changed\n");
        repo.Write("junk.txt", "junk\n");
        var model = await Open();

        Assert.True((await model.IgnoreAsync(Pick(model, GitArea.Untracked, "junk.txt"), GitIgnoreFile.Local)).Succeeded);
        Assert.Empty(model.State.Status!.In(GitArea.Untracked));
        Assert.True((await model.StashAsync("later")).Succeeded);
        Assert.Empty(model.State.Status!.Changes);
        await model.LoadBranchesAsync();
        Assert.True((await model.StashAsync(Assert.Single(model.Branches.Stashes), GitStashAction.Pop)).Succeeded);
        Assert.Equal("f.txt", Assert.Single(model.State.Status!.Changes).Path);

        await model.ShowHistoryOfAsync("f.txt");
        var commit = Assert.Single(model.History.Commits);
        Assert.Equal(("one", "f.txt"), (commit.Subject, model.History.Path));
        await model.LoadCommitFilesAsync(commit.Hash);
        Assert.Equal("f.txt", Assert.Single(model.History.Files[commit.Hash]).Path);
        await model.LoadCommitFilesAsync("0000000");
        Assert.NotNull(model.History.Error);
        await model.ShowHistoryOfAsync(null);
        Assert.Equal(2, model.History.Commits.Count);
    }

    /// <summary>Branches are listed, created and switched through the model; history follows the branch.</summary>
    [Fact]
    public async Task BranchesAndHistoryFollowTheBranch()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit("on main");
        var model = await Open();
        await model.LoadHistoryAsync();
        Assert.Equal("on main", Assert.Single(model.History.Commits).Subject);

        Assert.True((await model.CreateBranchAsync("topic")).Succeeded);
        Assert.Equal("topic", model.State.Status!.Branch);
        repo.Write("g.txt", "g\n");
        await model.RefreshAsync();
        await model.StageAllAsync();
        await model.CommitAsync("on topic");
        await model.LoadBranchesAsync();
        await model.LoadHistoryAsync();
        Assert.Equal(2, model.History.Commits.Count);
        Assert.Equal(["main", "topic"], model.Branches.Branches.Select(static branch => branch.Name).Order(StringComparer.Ordinal));

        Assert.True((await model.SwitchBranchAsync("main")).Succeeded);
        await Until(() => model.History.Commits.Count == 1);
        Assert.False((await model.CreateBranchAsync("bad..name")).Succeeded);
        Assert.False((await model.SwitchBranchAsync("nope")).Succeeded);
    }

    /// <summary>One operation runs at a time, and disposing the model ends its work without exceptions.</summary>
    [Fact]
    public async Task OperationsAreSerializedAndDisposalIsQuiet()
    {
        repo.Write("a.txt", "a\n");
        var model = await Open();

        var first = model.StageAllAsync();
        var second = await model.StageAllAsync();
        var firstOutcome = await first;
        model.Dispose();

        Assert.True(firstOutcome.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("still running", second.Message, StringComparison.Ordinal);
        await model.RefreshAsync();
        Assert.False((await model.FetchAsync()).Succeeded);
    }
}
