using System.Globalization;
using System.Text;

namespace Gaya.Host;

/// <summary>The group of the Source Control panel a change belongs to.</summary>
public enum GitArea
{
    /// <summary>Recorded in the index, so the next commit takes it.</summary>
    Staged,

    /// <summary>A tracked file whose working copy differs from the index.</summary>
    Unstaged,

    /// <summary>A file git does not track yet.</summary>
    Untracked,

    /// <summary>A path a merge, rebase or stash left unresolved.</summary>
    Conflict,
}

/// <summary>What happened to a path.</summary>
public enum GitChangeKind
{
    /// <summary>The path is new.</summary>
    Added,

    /// <summary>The content changed.</summary>
    Modified,

    /// <summary>The path was removed.</summary>
    Deleted,

    /// <summary>The path was renamed; <see cref="GitChange.OriginalPath"/> holds the old name.</summary>
    Renamed,

    /// <summary>The path was copied from <see cref="GitChange.OriginalPath"/>.</summary>
    Copied,

    /// <summary>The file type changed, such as a file replaced by a link.</summary>
    TypeChanged,

    /// <summary>The path is not tracked.</summary>
    Untracked,

    /// <summary>The path has conflicting changes.</summary>
    Conflicted,
}

/// <summary>A command that stopped part way and waits to be continued or aborted.</summary>
public enum GitOperation
{
    /// <summary>Nothing is waiting.</summary>
    None,

    /// <summary>A merge, including the one a pull runs.</summary>
    Merge,

    /// <summary>A rebase, including the one a pull runs.</summary>
    Rebase,

    /// <summary>A cherry-pick.</summary>
    CherryPick,

    /// <summary>A revert.</summary>
    Revert,
}

/// <summary>Which version of a conflicted file to keep.</summary>
public enum GitConflictSide
{
    /// <summary>The version at HEAD, git's "ours"; during a rebase that is the branch being rebased onto.</summary>
    Current,

    /// <summary>The version being brought in, git's "theirs".</summary>
    Incoming,
}

/// <summary>One path in one group of the status.</summary>
/// <param name="Path">The path relative to the repository root, with forward slashes.</param>
/// <param name="OriginalPath">The old path of a rename or copy, else null.</param>
/// <param name="Area">The group the change is listed in.</param>
/// <param name="Kind">What happened to the path.</param>
public sealed record GitChange(string Path, string? OriginalPath, GitArea Area, GitChangeKind Kind)
{
    /// <summary>The label shown for a rename, such as <c>old → new</c>; the path otherwise.</summary>
    public string Display => OriginalPath is null ? Path : $"{OriginalPath} → {Path}";

    /// <summary>The one-letter code of the kind, as git abbreviates it.</summary>
    public char Letter => Kind switch
    {
        GitChangeKind.Added => 'A',
        GitChangeKind.Modified => 'M',
        GitChangeKind.Deleted => 'D',
        GitChangeKind.Renamed => 'R',
        GitChangeKind.Copied => 'C',
        GitChangeKind.TypeChanged => 'T',
        GitChangeKind.Untracked => 'U',
        _ => '!',
    };
}

/// <summary>The repository state the Source Control panel shows.</summary>
/// <param name="Branch">The current branch, or null when HEAD is detached.</param>
/// <param name="Oid">The commit HEAD points at, or null before the first commit.</param>
/// <param name="Upstream">The branch the current one tracks, or null.</param>
/// <param name="Ahead">Commits the branch has that its upstream lacks.</param>
/// <param name="Behind">Commits the upstream has that the branch lacks.</param>
/// <param name="Changes">Every changed path, once per group it appears in.</param>
/// <param name="IsTruncated">Whether git reported more changes than the status keeps.</param>
/// <param name="Operation">The stopped command that waits to be continued or aborted.</param>
/// <param name="Lines">The changed lines by path, or null when they were not counted.</param>
public sealed record GitStatus(string? Branch, string? Oid, string? Upstream, int Ahead, int Behind,
    IReadOnlyList<GitChange> Changes, bool IsTruncated = false, GitOperation Operation = GitOperation.None,
    GitLineCounts? Lines = null)
{
    /// <summary>Whether HEAD points at a commit instead of a branch.</summary>
    public bool IsDetached => Branch is null;

    /// <summary>The changes of one group, in git's order.</summary>
    /// <param name="area">The group.</param>
    /// <returns>The changes.</returns>
    public IReadOnlyList<GitChange> In(GitArea area) => [.. Changes.Where(change => change.Area == area)];
}

/// <summary>Parses <c>git status --porcelain=v2 -z --branch</c>, which never quotes or escapes a path.</summary>
public static class GitStatusParser
{
    /// <summary>Reads the NUL-separated output; lines it does not know are skipped.</summary>
    /// <param name="output">The raw standard output.</param>
    /// <param name="truncated">Whether the output was cut, so the last entry may be incomplete and is dropped.</param>
    /// <returns>The status.</returns>
    public static GitStatus Parse(ReadOnlySpan<byte> output, bool truncated = false)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        var count = truncated ? fields.Length - 1 : fields.Length;
        string? branch = null, oid = null, upstream = null;
        int ahead = 0, behind = 0;
        List<GitChange> changes = [];
        for (var index = 0; index < count; index++)
        {
            var entry = fields[index];
            if (entry.Length < 2)
            {
                continue;
            }

            switch (entry[0])
            {
                case '#':
                    Header(entry, ref branch, ref oid, ref upstream, ref ahead, ref behind);
                    break;
                case '1':
                    Ordinary(entry.Split(' ', 9), null, changes);
                    break;
                case '2' when index + 1 < count:
                    Ordinary(entry.Split(' ', 10), fields[++index], changes);
                    break;
                case 'u':
                    Unmerged(entry.Split(' ', 11), changes);
                    break;
                case '?':
                    changes.Add(new GitChange(entry[2..], null, GitArea.Untracked, GitChangeKind.Untracked));
                    break;
            }
        }

        return new GitStatus(branch, oid, upstream, ahead, behind, changes, truncated);
    }

    static void Header(string line, ref string? branch, ref string? oid, ref string? upstream, ref int ahead,
        ref int behind)
    {
        var space = line.IndexOf(' ', 2);
        if (space < 0)
        {
            return;
        }

        var name = line[2..space];
        var value = line[(space + 1)..];
        switch (name)
        {
            case "branch.oid":
                oid = value == "(initial)" ? null : value;
                break;
            case "branch.head":
                branch = value == "(detached)" ? null : value;
                break;
            case "branch.upstream":
                upstream = value;
                break;
            case "branch.ab":
                var parts = value.Split(' ');
                if (parts.Length == 2)
                {
                    ahead = Count(parts[0]);
                    behind = Count(parts[1]);
                }

                break;
        }
    }

    static int Count(string signed) =>
        int.TryParse(signed.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    // Ordinary and renamed entries: the staged letter comes first and the working-tree letter second; '.' is none.
    static void Ordinary(string[] parts, string? original, List<GitChange> changes)
    {
        if (parts.Length < 9 || parts[1].Length != 2)
        {
            return;
        }

        var path = parts[^1];
        if (Kind(parts[1][0]) is { } staged)
        {
            changes.Add(new GitChange(path, original, GitArea.Staged, staged));
        }

        if (Kind(parts[1][1]) is { } unstaged)
        {
            changes.Add(new GitChange(path, original, GitArea.Unstaged, unstaged));
        }
    }

    static void Unmerged(string[] parts, List<GitChange> changes)
    {
        if (parts.Length == 11)
        {
            changes.Add(new GitChange(parts[10], null, GitArea.Conflict, GitChangeKind.Conflicted));
        }
    }

    internal static GitChangeKind? Kind(char letter) => letter switch
    {
        'A' => GitChangeKind.Added,
        'M' => GitChangeKind.Modified,
        'D' => GitChangeKind.Deleted,
        'R' => GitChangeKind.Renamed,
        'C' => GitChangeKind.Copied,
        'T' => GitChangeKind.TypeChanged,
        _ => null,
    };
}
