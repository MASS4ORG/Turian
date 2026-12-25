namespace Gaya.Git.Tests;

/// <summary>How a status becomes rows, and what staging and discarding a file means.</summary>
public sealed class GitChangeTreeTests
{
    static GitStatus Status(params GitChange[] changes) => new("main", "abc", null, 0, 0, changes)
    {
        Lines = new GitLineCounts(
            new Dictionary<string, GitLines> { ["src/ui/a.cs"] = new(3, 1), ["src/b.cs"] = new(2, 0) },
            new Dictionary<string, GitLines> { ["src/ui/a.cs"] = new(1, 1) },
            new Dictionary<string, GitLines> { ["src/ui/a.cs"] = new(2, 0) }),
    };

    static readonly GitStatus Sample = Status(
        new GitChange("src/ui/a.cs", null, GitArea.Staged, GitChangeKind.Modified),
        new GitChange("src/ui/a.cs", null, GitArea.Unstaged, GitChangeKind.Modified),
        new GitChange("src/b.cs", null, GitArea.Staged, GitChangeKind.Added),
        new GitChange("z.txt", null, GitArea.Untracked, GitChangeKind.Untracked));

    static IReadOnlyList<GitChangeRow> Build(GitGrouping grouping, bool folders, GitStatus? status = null) =>
        GitChangeTree.Build(status ?? Sample, grouping, folders, static text => text);

    /// <summary>Ungrouped, every file is listed once with its whole change and how much of it is staged.</summary>
    [Fact]
    public void TheDefaultIsOneRowPerFile()
    {
        var rows = Build(GitGrouping.None, folders: false);

        Assert.Equal(["src/b.cs", "src/ui/a.cs", "z.txt"], rows.Select(static row => row.Path));
        Assert.Equal([GitStaging.All, GitStaging.Partial, GitStaging.None], rows.Select(static row => row.Staging));
        Assert.Equal(new GitLines(3, 1), rows[1].Lines);
        Assert.Equal(new GitDiffTarget(GitDiffSource.Uncommitted, "src/ui/a.cs"), rows[1].Diff);
        Assert.Equal("a.cs  src/ui", rows[1].Label);
        Assert.All(rows, static row => Assert.Equal(0, row.Depth));
    }

    /// <summary>The tree nests files under their folders, which sum the lines and changes below them.</summary>
    [Fact]
    public void FoldersNestAndSum()
    {
        var rows = Build(GitGrouping.None, folders: true);

        Assert.Equal([("src", 0), ("ui", 1), ("a.cs", 2), ("b.cs", 1), ("z.txt", 0)],
            rows.Select(static row => (row.Label, row.Depth)));
        Assert.Equal(new GitLines(5, 1), rows[0].Lines);
        Assert.Equal((3, GitStaging.Partial, true), (rows[0].Changes.Count, rows[0].Staging, rows[0].IsFolder));
        Assert.Null(rows[0].Diff);
    }

    /// <summary>Grouping by staging lists a partly staged file twice, each with its own counts and versions.</summary>
    [Fact]
    public void StagingGroupsSplitAFile()
    {
        var rows = Build(GitGrouping.Staging, folders: false);

        Assert.Equal(["Staged (2)", "b.cs  src", "a.cs  src/ui", "Unstaged (2)", "a.cs  src/ui", "z.txt"],
            rows.Select(static row => row.Label));
        Assert.Equal((new GitLines(1, 1), GitDiffSource.Staged), (rows[2].Lines, rows[2].Diff!.Source));
        Assert.Equal((new GitLines(2, 0), GitDiffSource.Unstaged), (rows[4].Lines, rows[4].Diff!.Source));
        Assert.Equal(rows.Count, rows.Select(static row => row.Id).Distinct().Count());
    }

    /// <summary>Grouping by tracking separates new files, and conflicts always have their own group first.</summary>
    [Fact]
    public void TrackingAndConflictGroups()
    {
        Assert.Equal(["Tracked (2)", "Untracked (1)"], Build(GitGrouping.Tracking, folders: false)
            .Where(static row => row is { Path: null }).Select(static row => row.Label));

        var conflict = Build(GitGrouping.None, folders: false, Status(
            new GitChange("x.txt", null, GitArea.Conflict, GitChangeKind.Conflicted),
            new GitChange("y.txt", null, GitArea.Untracked, GitChangeKind.Untracked)));
        Assert.Equal(["Merge Conflicts (1)", "x.txt", "Changes (1)", "y.txt"], conflict.Select(static row => row.Label));
        Assert.Empty(Build(GitGrouping.Staging, folders: true, Status()));
    }

    /// <summary>A file's kind is what happened since the last commit, whatever the index holds in between.</summary>
    [Theory]
    [InlineData(GitChangeKind.Added, GitChangeKind.Modified, GitChangeKind.Added)]
    [InlineData(GitChangeKind.Modified, GitChangeKind.Deleted, GitChangeKind.Deleted)]
    [InlineData(GitChangeKind.Deleted, GitChangeKind.Untracked, GitChangeKind.Modified)]
    [InlineData(GitChangeKind.Renamed, GitChangeKind.Modified, GitChangeKind.Renamed)]
    public void KindsJoin(GitChangeKind staged, GitChangeKind other, GitChangeKind expected)
    {
        var area = other == GitChangeKind.Untracked ? GitArea.Untracked : GitArea.Unstaged;

        var file = Assert.Single(GitFile.From(Status(new GitChange("f", "old", GitArea.Staged, staged),
            new GitChange("f", null, area, other))));

        Assert.Equal((expected, GitStaging.Partial, true), (file.Kind, file.Staging, file.IsTracked));
        Assert.Equal(staged == GitChangeKind.Renamed ? "old" : null, file.OriginalPath);
    }

    /// <summary>Discarding deletes only files the last commit does not hold, and brings back both sides of a rename.</summary>
    [Fact]
    public void DiscardPlansSeparateRestoreAndDelete()
    {
        var plan = GitDiscardPlan.For([
            new GitChange("new.txt", "old.txt", GitArea.Staged, GitChangeKind.Renamed),
            new GitChange("new.txt", null, GitArea.Unstaged, GitChangeKind.Modified),
            new GitChange("kept.txt", null, GitArea.Staged, GitChangeKind.Deleted),
            new GitChange("kept.txt", null, GitArea.Untracked, GitChangeKind.Untracked),
            new GitChange("junk.txt", null, GitArea.Untracked, GitChangeKind.Untracked)]);

        Assert.Equal(["new.txt", "old.txt", "kept.txt"], plan.Unstage);
        Assert.Equal(["kept.txt", "old.txt"], plan.Restore.Order(StringComparer.Ordinal));
        Assert.Equal(["junk.txt", "new.txt"], plan.Delete.Order(StringComparer.Ordinal));
    }
}
