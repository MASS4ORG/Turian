namespace Gaya.Git.Tests;

/// <summary>Every client operation against a disposable repository: odd paths, an unborn branch, renames and binaries.</summary>
public sealed class GitClientTests : IDisposable
{
    readonly GitTestRepository repo = new();

    static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <inheritdoc />
    public void Dispose() => repo.Dispose();

    /// <summary>Status lists every group, with spaces and non-ASCII characters in the paths and the old name of a rename.</summary>
    [Fact]
    public async Task StatusListsGroupsForUnusualPaths()
    {
        repo.Write("tracked.txt", "one\n");
        repo.Write("space dir/ünï file.txt", "x\n");
        await repo.Commit();
        repo.Write("tracked.txt", "two\n");
        repo.Write("staged new.txt", "n\n");
        await repo.Git("add", "staged new.txt");
        repo.Write("untracked dir/z ü.txt", "z\n");
        await repo.Git("mv", "space dir/ünï file.txt", "moved ü.txt");
        var client = await repo.Client();

        var status = await client.StatusAsync(Token);

        Assert.Equal("main", status.Branch);
        Assert.Equal(["moved ü.txt", "staged new.txt"], status.In(GitArea.Staged).Select(static change => change.Path).Order(StringComparer.Ordinal));
        var rename = status.In(GitArea.Staged).Single(static change => change.Kind == GitChangeKind.Renamed);
        Assert.Equal("space dir/ünï file.txt", rename.OriginalPath);
        Assert.Equal("tracked.txt", Assert.Single(status.In(GitArea.Unstaged)).Path);
        Assert.Equal("untracked dir/z ü.txt", Assert.Single(status.In(GitArea.Untracked)).Path);
    }

    /// <summary>Before the first commit there is no HEAD to reset to, yet staging and unstaging still work.</summary>
    [Fact]
    public async Task UnbornRepositoryStagesAndUnstages()
    {
        repo.Write("a.txt", "a\n");
        var client = await repo.Client();

        await client.StageAsync(["a.txt"], Token);
        var staged = await client.StatusAsync(Token);
        await client.UnstageAsync(["a.txt"], Token);
        var unstaged = await client.StatusAsync(Token);

        Assert.Null(staged.Oid);
        Assert.Equal(GitChangeKind.Added, Assert.Single(staged.In(GitArea.Staged)).Kind);
        Assert.Empty(unstaged.In(GitArea.Staged));
        Assert.Equal("a.txt", Assert.Single(unstaged.In(GitArea.Untracked)).Path);
    }

    /// <summary>Unstaging a rename under both names puts the old file back and leaves the new one untracked.</summary>
    [Fact]
    public async Task UnstagingARenameNeedsBothNames()
    {
        repo.Write("old.txt", "content\n");
        await repo.Commit();
        await repo.Git("mv", "old.txt", "new.txt");
        var client = await repo.Client();

        await client.UnstageAsync(["new.txt", "old.txt"], Token);
        var status = await client.StatusAsync(Token);

        Assert.Empty(status.In(GitArea.Staged));
        Assert.Equal(GitChangeKind.Deleted, Assert.Single(status.In(GitArea.Unstaged)).Kind);
        Assert.Equal("new.txt", Assert.Single(status.In(GitArea.Untracked)).Path);
    }

    static string? Text(byte[]? bytes) => bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);

    /// <summary>Each comparison reads the versions its name says, and a side without the file is null.</summary>
    [Fact]
    public async Task VersionsCoverEveryKindOfChange()
    {
        repo.Write("mod.txt", "one\n");
        repo.Write("gone.txt", "bye\n");
        repo.Write("old name.txt", "same content\nmore\n");
        await repo.Commit();
        repo.Write("mod.txt", "two\n");
        await repo.Git("add", "mod.txt");
        repo.Write("mod.txt", "three\n");
        File.Delete(repo.PathOf("gone.txt"));
        await repo.Git("mv", "old name.txt", "new name.txt");
        repo.Write("fresh.txt", "line\n");
        var client = await repo.Client();
        async Task<(string?, string?)> Read(GitDiffSource source, string path, string? original = null, string? commit = null)
        {
            var versions = await client.VersionsAsync(new GitDiffTarget(source, path, original, commit), Token);
            return (Text(versions.Before), Text(versions.After));
        }

        Assert.Equal(("one\n", "three\n"), await Read(GitDiffSource.Uncommitted, "mod.txt"));
        Assert.Equal(("one\n", "two\n"), await Read(GitDiffSource.Staged, "mod.txt"));
        Assert.Equal(("two\n", "three\n"), await Read(GitDiffSource.Unstaged, "mod.txt"));
        Assert.Equal(("bye\n", null), await Read(GitDiffSource.Uncommitted, "gone.txt"));
        Assert.Equal((null, "line\n"), await Read(GitDiffSource.Uncommitted, "fresh.txt"));
        var (before, after) = await Read(GitDiffSource.Staged, "new name.txt", "old name.txt");
        Assert.Equal(before, after);
        var head = (await repo.Git("rev-parse", "HEAD")).Trim();
        Assert.Equal((null, "one\n"), await Read(GitDiffSource.Commit, "mod.txt", commit: head));
        await Assert.ThrowsAsync<GitException>(() => Read(GitDiffSource.Commit, "mod.txt", commit: "--output=oops"));
        Assert.Equal("one\n", Text(await client.CommittedAsync("mod.txt", Token)));
        Assert.Null(await client.CommittedAsync("fresh.txt", Token));
    }

    /// <summary>The status counts changed lines against HEAD, the index and for untracked files.</summary>
    [Fact]
    public async Task StatusCountsChangedLines()
    {
        repo.Write("f.txt", "a\nb\n");
        await repo.Commit();
        repo.Write("f.txt", "a\nB\n");
        await repo.Git("add", "f.txt");
        repo.Write("f.txt", "a\nB\nc\n");
        repo.Write("fresh.txt", "1\n2");
        File.WriteAllBytes(repo.PathOf("blob.bin"), [0, 1, 2]);
        var client = await repo.Client();

        var lines = (await client.StatusAsync(Token)).Lines!;

        Assert.Equal(new GitLines(2, 1), lines.Uncommitted["f.txt"]);
        Assert.Equal(new GitLines(1, 1), lines.Staged["f.txt"]);
        Assert.Equal(new GitLines(1, 0), lines.Unstaged["f.txt"]);
        Assert.Equal(new GitLines(2, 0), lines.Unstaged["fresh.txt"]);
        Assert.False(lines.Uncommitted.ContainsKey("blob.bin"));
    }

    /// <summary>Amending replaces the last commit, and its message can be read back to edit it.</summary>
    [Fact]
    public async Task AmendReplacesTheLastCommit()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit("first\n\nbody");
        repo.Write("f.txt", "two\n");
        await repo.Git("add", "f.txt");
        var client = await repo.Client();

        Assert.Equal("first\n\nbody", await client.LastMessageAsync(Token));
        await client.CommitAsync("better", Token, amend: true);

        Assert.Equal("better", Assert.Single(await client.LogAsync(0, 10, Token)).Subject);
        Assert.Equal("two\n", await repo.Git("show", "HEAD:f.txt"));
    }

    /// <summary>Ignoring escapes pattern characters, keeps an unfinished last line and works with both lists.</summary>
    [Fact]
    public async Task IgnoredPathsAreNoLongerListed()
    {
        repo.Write(".gitignore", "*.log");
        await repo.Commit();
        repo.Write("a[1].txt", "x\n");
        repo.Write("a1.txt", "x\n");
        repo.Write("dir/local.txt", "x\n");
        var client = await repo.Client();

        await client.IgnoreAsync(["a[1].txt"], GitIgnoreFile.Shared, Token);
        await client.IgnoreAsync(["dir/local.txt"], GitIgnoreFile.Local, Token);

        Assert.Equal("a1.txt", Assert.Single((await client.StatusAsync(Token)).In(GitArea.Untracked)).Path);
        Assert.Equal("*.log\n/a\\[1].txt\n", File.ReadAllText(repo.PathOf(".gitignore")));
    }

    /// <summary>Stashes take untracked files along, are restored or dropped, and an old list is refused.</summary>
    [Fact]
    public async Task StashesPutChangesAsideAndBringThemBack()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        var client = await repo.Client();
        repo.Write("f.txt", "two\n");
        repo.Write("fresh.txt", "x\n");
        await client.StashAsync("my work", Token);
        Assert.Empty((await client.StatusAsync(Token)).Changes);
        var first = Assert.Single(await client.StashesAsync(Token));
        Assert.Contains("my work", first.Message, StringComparison.Ordinal);

        await client.StashAsync(first, GitStashAction.Apply, Token);
        Assert.Equal("two\n", File.ReadAllText(repo.PathOf("f.txt")));
        Assert.True(File.Exists(repo.PathOf("fresh.txt")));
        await client.StashAsync(string.Empty, Token);

        await Assert.ThrowsAsync<GitException>(() => client.StashAsync(first, GitStashAction.Drop, Token));
        var stashes = await client.StashesAsync(Token);
        Assert.Equal(2, stashes.Count);
        await client.StashAsync(stashes[1], GitStashAction.Drop, Token);
        await client.StashAsync(stashes[0], GitStashAction.Pop, Token);
        Assert.Empty(await client.StashesAsync(Token));
        Assert.Equal(2, (await client.StatusAsync(Token)).Changes.Count);
    }

    /// <summary>Worktrees are listed with their branch, the main one first.</summary>
    [Fact]
    public async Task WorktreesAreListed()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        using var other = new GitTestRepository(initialize: false);
        var linked = other.PathOf("linked tree");
        await repo.Git("worktree", "add", "--quiet", "-b", "topic", linked);

        var worktrees = await (await repo.Client()).WorktreesAsync(Token);

        Assert.Equal([("main", true), ("topic", false)], worktrees.Select(static tree => (tree.Branch!, tree.IsCurrent)));
        Assert.EndsWith("linked tree", worktrees[1].Path, StringComparison.Ordinal);
        Assert.True((await (await At(linked)).WorktreesAsync(Token))[1].IsCurrent);

        static async Task<GitClient> At(string folder) => new(GitTestRepository.Runner,
            (await GitDiscoverer.DiscoverAsync(GitTestRepository.Runner, folder, Token)).Root!);
    }

    /// <summary>A repository opened through a directory symlink keeps the spelling of the folder, not git's real path.</summary>
    [Fact]
    public async Task ASymlinkedRepositoryKeepsTheOpenedSpelling()
    {
        repo.Write("sub/f.txt", "f\n");
        await repo.Commit();
        using var other = new GitTestRepository(initialize: false);
        var link = other.PathOf("link");
        Directory.CreateSymbolicLink(link, repo.Root);

        var found = await GitDiscoverer.DiscoverAsync(GitTestRepository.Runner, Path.Combine(link, "sub"), Token);

        Assert.Equal(GitDiscoveryKind.Found, found.Kind);
        Assert.Equal(link, found.Root);

        // A link into the middle of the repository has no spelling of the top, so git names it.
        var inner = other.PathOf("inner");
        Directory.CreateSymbolicLink(inner, repo.PathOf("sub"));
        var jumped = await GitDiscoverer.DiscoverAsync(GitTestRepository.Runner, inner, Token);
        Assert.EndsWith(Path.GetFileName(repo.Root), jumped.Root, StringComparison.Ordinal);
    }

    /// <summary>The commit message goes through standard input, so quotes, percent signs and new lines survive as written.</summary>
    [Fact]
    public async Task CommitKeepsTheMessageAsWritten()
    {
        repo.Write("f.txt", "f\n");
        var client = await repo.Client();
        await client.StageAsync(["f.txt"], Token);
        const string Message = "subject \"quoted\" & %PATH% $HOME\n\nbody line\nsecond line";

        var summary = await client.CommitAsync(Message, Token);

        Assert.Contains("subject", summary, StringComparison.Ordinal);
        Assert.Equal(Message, (await repo.Git("log", "-1", "--format=%B")).Trim());
        await Assert.ThrowsAsync<GitException>(() => client.CommitAsync("  \n ", Token));
    }

    /// <summary>Discarding restores tracked files from the index and deletes untracked ones, and nothing else.</summary>
    [Fact]
    public async Task DiscardRestoresAndDeletes()
    {
        repo.Write("keep.txt", "original\n");
        repo.Write("other.txt", "other\n");
        await repo.Commit();
        repo.Write("keep.txt", "changed\n");
        repo.Write("other.txt", "changed too\n");
        repo.Write("junk.txt", "junk\n");
        repo.Write("junk keep.txt", "stay\n");
        var client = await repo.Client();

        await client.DiscardAsync(["keep.txt"], ["junk.txt"], Token);

        Assert.Equal("original\n", File.ReadAllText(repo.PathOf("keep.txt")));
        Assert.Equal("changed too\n", File.ReadAllText(repo.PathOf("other.txt")));
        Assert.False(File.Exists(repo.PathOf("junk.txt")));
        Assert.True(File.Exists(repo.PathOf("junk keep.txt")));
        await Assert.ThrowsAsync<GitException>(() => client.StageAsync([], Token));
    }

    /// <summary>A path that looks like a pathspec or an option is a plain file name.</summary>
    [Fact]
    public async Task PathsAreNeverPathspecsOrOptions()
    {
        repo.Write("a.txt", "a\n");
        repo.Write("b.txt", "b\n");
        repo.Write("[ab].txt", "glob\n");
        repo.Write("-n.txt", "option\n");
        var client = await repo.Client();

        await client.StageAsync(["[ab].txt", "-n.txt"], Token);

        var status = await client.StatusAsync(Token);
        Assert.Equal(["-n.txt", "[ab].txt"], status.In(GitArea.Staged).Select(static change => change.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["a.txt", "b.txt"], status.In(GitArea.Untracked).Select(static change => change.Path).Order(StringComparer.Ordinal));
    }

    /// <summary>Branches are created and switched with git's own naming rules; creating one keeps uncommitted work.</summary>
    [Fact]
    public async Task BranchesCreateSwitchAndRejectBadNames()
    {
        repo.Write("f.txt", "one\n");
        await repo.Commit();
        repo.Write("f.txt", "uncommitted\n");
        var client = await repo.Client();

        await client.CreateBranchAsync("feature/x", Token);
        var created = await client.BranchesAsync(Token);
        await client.StageAsync(["f.txt"], Token);
        await client.CommitAsync("on feature", Token);
        await client.SwitchBranchAsync("main", Token);

        Assert.Equal(["feature/x", "main"], created.Select(static branch => branch.Name).Order(StringComparer.Ordinal));
        Assert.Equal("feature/x", created.Single(static branch => branch.IsCurrent).Name);
        Assert.Equal("one\n", File.ReadAllText(repo.PathOf("f.txt")));
        foreach (var bad in new[] { "bad..name", "-x", "with space", "", "ends.lock" })
        {
            await Assert.ThrowsAsync<GitException>(() => client.CreateBranchAsync(bad, Token));
        }

        await Assert.ThrowsAsync<GitException>(() => client.SwitchBranchAsync("missing", Token));
    }

    /// <summary>History pages newest first, an unborn branch is empty, a file's history follows renames, and only a commit id is accepted.</summary>
    [Fact]
    public async Task LogPagesAndCommitFiles()
    {
        var client = await repo.Client();
        Assert.Empty(await client.LogAsync(0, 10, Token));
        foreach (var name in new[] { "one", "two", "three" })
        {
            repo.Write($"{name}.txt", name + "\n");
            await repo.Commit(name);
        }

        var first = await client.LogAsync(0, 2, Token);
        var rest = await client.LogAsync(2, 2, Token);
        await repo.Git("mv", "one.txt", "renamed.txt");
        await repo.Commit("rename");
        var files = await client.CommitFilesAsync(first[0].Hash, Token);

        Assert.Equal(["three", "two"], first.Select(static commit => commit.Subject));
        Assert.Equal("one", Assert.Single(rest).Subject);
        Assert.Equal("Fixture", first[0].Author);
        Assert.Contains("main", first[0].Refs, StringComparison.Ordinal);
        Assert.Equal(new GitCommitFile("three.txt", null, GitChangeKind.Added, new GitLines(1, 0)), Assert.Single(files));
        Assert.Equal(["rename", "one"], (await client.LogAsync(0, 10, Token, "renamed.txt")).Select(static commit => commit.Subject));
        await Assert.ThrowsAsync<GitException>(() => client.CommitFilesAsync("--output=oops", Token));
    }

    /// <summary>Push sets the upstream when there is exactly one remote, and refuses a detached HEAD.</summary>
    [Fact]
    public async Task PushNeedsABranchAndAnUpstreamOrOneRemote()
    {
        repo.Write("f.txt", "f\n");
        await repo.Commit();
        var client = await repo.Client();
        var noRemote = await Assert.ThrowsAsync<GitException>(async () => await client.PushAsync(await client.StatusAsync(Token), Token));
        Assert.Contains("remote", noRemote.Message, StringComparison.Ordinal);

        await repo.Git("checkout", "--quiet", "--detach");
        await Assert.ThrowsAsync<GitException>(async () => await client.PushAsync(await client.StatusAsync(Token), Token));
    }
}
