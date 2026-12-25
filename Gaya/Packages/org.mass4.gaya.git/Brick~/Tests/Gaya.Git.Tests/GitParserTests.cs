using System.Text;

namespace Gaya.Git.Tests;

/// <summary>The status and file-list parsers read git's machine formats, including paths no text format could quote.</summary>
public sealed class GitParserTests
{
    const string Hash = "1111111111111111111111111111111111111111";

    static byte[] Bytes(params string[] fields) => Encoding.UTF8.GetBytes(string.Join('\0', fields) + "\0");

    static string Ordinary(string xy, string path) => $"1 {xy} N... 100644 100644 100644 {Hash} {Hash} {path}";

    static string Renamed(string xy, string path) => $"2 {xy} N... 100644 100644 100644 {Hash} {Hash} R100 {path}";

    /// <summary>Branch, upstream and ahead/behind come from the header lines; an unborn branch has no object id.</summary>
    [Fact]
    public void HeadersDescribeTheBranch()
    {
        var status = GitStatusParser.Parse(Bytes("# branch.oid " + Hash, "# branch.head main", "# branch.upstream origin/main",
            "# branch.ab +2 -3"));

        Assert.Equal(("main", Hash, "origin/main", 2, 3), (status.Branch, status.Oid, status.Upstream, status.Ahead, status.Behind));

        var unborn = GitStatusParser.Parse(Bytes("# branch.oid (initial)", "# branch.head main"));
        Assert.Null(unborn.Oid);
        Assert.Equal("main", unborn.Branch);
        Assert.True(GitStatusParser.Parse(Bytes("# branch.oid " + Hash, "# branch.head (detached)")).IsDetached);
    }

    /// <summary>One path can be staged and modified again, which lists it in both groups.</summary>
    [Fact]
    public void AStagedAndModifiedPathIsListedInBothGroups()
    {
        var status = GitStatusParser.Parse(Bytes(Ordinary("MM", "a.txt"), Ordinary("A.", "b.txt"), Ordinary(".D", "c.txt")));

        Assert.Equal(["a.txt", "b.txt"], status.In(GitArea.Staged).Select(static change => change.Path));
        Assert.Equal(["a.txt", "c.txt"], status.In(GitArea.Unstaged).Select(static change => change.Path));
        Assert.Equal(GitChangeKind.Deleted, status.In(GitArea.Unstaged)[1].Kind);
        Assert.Equal(GitChangeKind.Added, status.In(GitArea.Staged)[1].Kind);
    }

    /// <summary>Paths with spaces, new lines and non-ASCII characters arrive unquoted and whole, and a rename carries its old path.</summary>
    [Fact]
    public void PathsAreNotQuotedAndRenamesKeepTheirOldName()
    {
        var status = GitStatusParser.Parse(Bytes(Renamed("R.", "new name.txt"), "old\nname ü.txt", "? untracked file.txt",
            Ordinary(".M", "line\nbreak.txt")));

        var rename = Assert.Single(status.In(GitArea.Staged));
        Assert.Equal(("new name.txt", "old\nname ü.txt", GitChangeKind.Renamed), (rename.Path, rename.OriginalPath, rename.Kind));
        Assert.Equal("old\nname ü.txt → new name.txt", rename.Display);
        Assert.Equal("untracked file.txt", Assert.Single(status.In(GitArea.Untracked)).Path);
        Assert.Equal("line\nbreak.txt", Assert.Single(status.In(GitArea.Unstaged)).Path);
    }

    /// <summary>An unmerged entry is a conflict, listed once.</summary>
    [Fact]
    public void UnmergedPathsAreConflicts()
    {
        var status = GitStatusParser.Parse(Bytes($"u UU N... 100644 100644 100644 100644 {Hash} {Hash} {Hash} conflict file.txt"));

        var conflict = Assert.Single(status.Changes);
        Assert.Equal((GitArea.Conflict, GitChangeKind.Conflicted, "conflict file.txt"), (conflict.Area, conflict.Kind, conflict.Path));
    }

    /// <summary>A cut output drops its last token, so a rename whose old name is missing or partial never becomes a change.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATruncatedRenameIsDropped(bool partialOldPath)
    {
        var text = Ordinary(".M", "kept.txt") + "\0" + Renamed("R.", "new.txt") + "\0" + (partialOldPath ? "old-par" : string.Empty);

        var status = GitStatusParser.Parse(Encoding.UTF8.GetBytes(text), truncated: true);

        Assert.True(status.IsTruncated);
        Assert.Equal("kept.txt", Assert.Single(status.Changes).Path);
    }

    /// <summary>A complete rename at the end of a cut output is kept only when its old name was fully read.</summary>
    [Fact]
    public void ACompleteRenameBeforeTheCutIsKept()
    {
        var text = Renamed("R.", "new.txt") + "\0old.txt\0" + Ordinary(".M", "part");

        var status = GitStatusParser.Parse(Encoding.UTF8.GetBytes(text), truncated: true);

        Assert.Equal("old.txt", Assert.Single(status.Changes).OriginalPath);
    }

    /// <summary>Line counts are keyed by the new path of a rename, and a binary file has none.</summary>
    [Fact]
    public void NumstatCountsLinesPerPath()
    {
        var counts = GitFileListParser.Numstat("3\t1\ta b.txt\0-\t-\tblob.bin\00\t2\t\0old\tname\0new name\0");

        Assert.Equal(new GitLines(3, 1), counts["a b.txt"]);
        Assert.Equal(new GitLines(0, 2), counts["new name"]);
        Assert.Equal(2, counts.Count);
        Assert.Empty(GitFileListParser.Numstat(string.Empty));
        Assert.Empty(GitFileListParser.Numstat("1\t1\t\0cut off"));
    }

    /// <summary>A commit's files carry their kind, old name and line counts.</summary>
    [Fact]
    public void CommitFilesJoinKindsAndCounts()
    {
        var files = GitFileListParser.CommitFiles(":100644 100644 1 2 M\0a.txt\0:100644 100644 1 1 R100\0old\0new\0"
            + ":100644 000000 1 0 D\0gone\0:000000 100644 0 1 A\0blob\05\t4\ta.txt\00\t0\t\0old\0new\00\t7\tgone\0-\t-\tblob\0");

        Assert.Equal([new GitCommitFile("a.txt", null, GitChangeKind.Modified, new GitLines(5, 4)),
            new GitCommitFile("new", "old", GitChangeKind.Renamed, new GitLines(0, 0)),
            new GitCommitFile("gone", null, GitChangeKind.Deleted, new GitLines(0, 7)),
            new GitCommitFile("blob", null, GitChangeKind.Added, null)], files);
    }
}
