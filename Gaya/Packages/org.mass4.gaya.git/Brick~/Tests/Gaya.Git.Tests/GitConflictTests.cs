namespace Gaya.Git.Tests;

/// <summary>Stopped merges, rebases, cherry-picks and reverts: detection, taking a side, finishing and aborting.</summary>
public sealed class GitConflictTests : IDisposable
{
    readonly GitTestRepository repo = new();
    readonly WorkspaceContext workspace = new();
    readonly List<GitModel> models = [];

    /// <inheritdoc />
    public void Dispose()
    {
        models.ForEach(static model => model.Dispose());
        repo.Dispose();
    }

    static CancellationToken Token => TestContext.Current.CancellationToken;

    async Task<GitModel> Open(IUnsavedDocuments? unsaved = null)
    {
        var model = new GitModel(workspace, NullLogger.Instance, GitTestRepository.Runner, unsaved, watch: false);
        models.Add(model);
        workspace.Set(repo.Root, new Dictionary<string, string>());
        await Eventually.Until(() => model.State.Status is not null);
        return model;
    }

    static GitSelection Conflicts(GitModel model) => new(model.State.Root!, model.State.Status!.In(GitArea.Conflict));

    string Read(string relative) => File.ReadAllText(repo.PathOf(relative));

    // Main and "other" change the same files in different ways; a null text deletes the file on that side.
    async Task Diverge(string name, string? ours, string? theirs)
    {
        repo.Write(name, "base\n");
        await repo.Commit("base");
        await repo.Git("checkout", "--quiet", "-b", "other");
        Change(name, theirs);
        await repo.Commit("theirs");
        await repo.Git("checkout", "--quiet", "main");
        Change(name, ours);
        await repo.Commit("ours");
    }

    void Change(string name, string? text)
    {
        if (text is null)
        {
            File.Delete(repo.PathOf(name));
        }
        else
        {
            repo.Write(name, text);
        }
    }

    async Task Stop(params string[] arguments) =>
        Assert.False((await GitTestRepository.Runner.RunAsync(repo.Root, arguments, Token)).Succeeded);

    /// <summary>Each stopped command is reported, and aborting it restores the files and history.</summary>
    [Theory]
    [InlineData(GitOperation.Merge, "merge", "other")]
    [InlineData(GitOperation.Rebase, "rebase", "other")]
    [InlineData(GitOperation.Rebase, "rebase", "--apply", "other")]
    [InlineData(GitOperation.CherryPick, "cherry-pick", "other")]
    [InlineData(GitOperation.Revert, "revert", "--no-edit", "HEAD~1")]
    public async Task StoppedCommandsAreDetectedAndAborted(GitOperation expected, params string[] command)
    {
        await Diverge("c.txt", "ours\n", "theirs\n");
        if (expected == GitOperation.Revert)
        {
            repo.Write("c.txt", "later\n");
            await repo.Commit("later");
        }

        var head = await repo.Git("rev-parse", "HEAD");
        var before = Read("c.txt");
        await Stop(command);
        var model = await Open();
        Assert.Equal(expected, model.State.Status!.Operation);

        var aborted = await model.AbortAsync();

        Assert.True(aborted.Succeeded, aborted.Message);
        Assert.Equal(GitOperation.None, model.State.Status!.Operation);
        Assert.Empty(model.State.Status!.Changes);
        Assert.Equal(before, Read("c.txt"));
        Assert.Equal(head, await repo.Git("rev-parse", "HEAD"));
        Assert.Equal("main", model.State.Status!.Branch);
    }

    /// <summary>Taking a side writes that side's text and resolves the file, also for awkward names.</summary>
    [Theory]
    [InlineData(GitConflictSide.Current, "c.txt", "ours\n")]
    [InlineData(GitConflictSide.Incoming, "c.txt", "theirs\n")]
    [InlineData(GitConflictSide.Incoming, "dir/a b é [1].txt", "theirs\n")]
    public async Task TakingASideResolvesTheFile(GitConflictSide side, string name, string expected)
    {
        await Diverge(name, "ours\n", "theirs\n");
        await Stop("merge", "other");
        var model = await Open();

        var resolved = await model.ResolveAsync(Conflicts(model), side);

        Assert.True(resolved.Succeeded, resolved.Message);
        Assert.Equal(expected, Read(name));
        Assert.Empty(await repo.Git("ls-files", "--unmerged"));
        Assert.Equal(expected, await repo.Git("show", $":{name}"));
    }

    /// <summary>A side that deleted the file removes it; the other side's text is kept otherwise.</summary>
    [Theory]
    [InlineData(null, "theirs\n", GitConflictSide.Current, null)]
    [InlineData(null, "theirs\n", GitConflictSide.Incoming, "theirs\n")]
    [InlineData("ours\n", null, GitConflictSide.Current, "ours\n")]
    [InlineData("ours\n", null, GitConflictSide.Incoming, null)]
    public async Task ModifyDeleteConflictsFollowTheChosenSide(string? ours, string? theirs, GitConflictSide side,
        string? expected)
    {
        await Diverge("m.bin", ours, theirs);
        await Stop("merge", "other");
        var model = await Open();

        var resolved = await model.ResolveAsync(Conflicts(model), side);

        Assert.True(resolved.Succeeded, resolved.Message);
        Assert.Empty(await repo.Git("ls-files", "--unmerged"));
        Assert.Equal(expected is not null, File.Exists(repo.PathOf("m.bin")));
        Assert.Equal(expected is null ? "" : "m.bin", (await repo.Git("ls-files")).Trim());
        if (expected is not null)
        {
            Assert.Equal(expected, Read("m.bin"));
        }
    }

    /// <summary>A path without a conflict is an error and nothing is deleted or resolved.</summary>
    [Fact]
    public async Task ResolvingAPathWithoutConflictChangesNothing()
    {
        await Diverge("c.txt", "ours\n", "theirs\n");
        repo.Write("keep.txt", "keep\n");
        await repo.Commit("keep");
        await Stop("merge", "other");
        var client = await repo.Client();

        await Assert.ThrowsAsync<GitException>(() =>
            client.ResolveAsync(["c.txt", "keep.txt"], GitConflictSide.Incoming, Token));

        Assert.Equal("keep\n", Read("keep.txt"));
        Assert.NotEmpty(await repo.Git("ls-files", "--unmerged"));
    }

    /// <summary>Continuing waits for the conflicts to be settled, then creates the merge or replayed commit.</summary>
    [Theory]
    [InlineData("merge", 3)]
    [InlineData("rebase", 2)]
    public async Task ContinueFinishesAResolvedCommand(string command, int commitAndParents)
    {
        await Diverge("c.txt", "ours\n", "theirs\n");
        await Stop(command, "other");
        var model = await Open();

        var early = await model.ContinueAsync();
        var resolved = await model.ResolveAsync(Conflicts(model), GitConflictSide.Incoming);
        var finished = await model.ContinueAsync();

        Assert.False(early.Succeeded);
        Assert.Contains("conflicts", early.Message, StringComparison.Ordinal);
        Assert.True(resolved.Succeeded, resolved.Message);
        Assert.True(finished.Succeeded, finished.Message);
        Assert.Equal(GitOperation.None, model.State.Status!.Operation);
        Assert.Equal("main", model.State.Status!.Branch);
        Assert.Empty(model.State.Status!.Changes);
        var parents = await repo.Git("rev-list", "--parents", "-n", "1", "HEAD");
        Assert.Equal(commitAndParents, parents.Trim().Split(' ').Length);

        // A rebase onto "other" replays main's commit; taking the incoming side there keeps main's text.
        Assert.Equal(command == "merge" ? "theirs\n" : "ours\n", Read("c.txt"));
        var log = await repo.Git("log", "--format=%s");
        Assert.Contains("theirs", log, StringComparison.Ordinal);
        Assert.Contains("ours", log, StringComparison.Ordinal);
    }

    /// <summary>Nothing runs over unsaved edits, without a stopped command, or on a non-conflicted change.</summary>
    [Fact]
    public async Task RefusalsLeaveTheRepositoryAlone()
    {
        await Diverge("c.txt", "ours\n", "theirs\n");
        repo.Write("free.txt", "free\n");
        var documents = new FakeUnsavedDocuments();
        var model = await Open(documents);

        var idleContinue = await model.ContinueAsync();
        var idleAbort = await model.AbortAsync();
        var notAConflict = await model.ResolveAsync(
            new GitSelection(model.State.Root!, model.State.Status!.In(GitArea.Untracked)), GitConflictSide.Current);
        await Stop("merge", "other");
        await model.RefreshAsync();
        var marked = Read("c.txt");
        documents.Paths.Add(repo.PathOf("c.txt"));
        var unsavedResolve = await model.ResolveAsync(Conflicts(model), GitConflictSide.Current);
        var unsavedAbort = await model.AbortAsync();
        await repo.Git("add", "c.txt");
        await model.RefreshAsync();
        var unsavedContinue = await model.ContinueAsync();

        Assert.False(idleContinue.Succeeded);
        Assert.False(idleAbort.Succeeded);
        Assert.False(notAConflict.Succeeded);
        Assert.Equal("free\n", Read("free.txt"));
        Assert.All([unsavedResolve, unsavedAbort, unsavedContinue], static outcome =>
        {
            Assert.False(outcome.Succeeded);
            Assert.Contains("unsaved", outcome.Message, StringComparison.Ordinal);
        });
        Assert.Equal(marked, Read("c.txt"));
        Assert.Equal(GitOperation.Merge, model.State.Status!.Operation);
    }
}
