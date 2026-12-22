namespace Gaya.Host;

/// <summary>How much of a file's changes the next commit takes.</summary>
public enum GitStaging
{
    /// <summary>Nothing is staged.</summary>
    None,

    /// <summary>Only a part is staged.</summary>
    Partial,

    /// <summary>Everything is staged.</summary>
    All,
}

/// <summary>Everything that changed in one file since the last commit, however it is spread over the index.</summary>
/// <param name="Path">The path relative to the repository root.</param>
/// <param name="OriginalPath">The path in the last commit after a rename, or null.</param>
/// <param name="Kind">What happened to the file since the last commit.</param>
/// <param name="Changes">The entries of the status that belong to the file.</param>
public sealed record GitFile(string Path, string? OriginalPath, GitChangeKind Kind, IReadOnlyList<GitChange> Changes)
{
    /// <summary>How much of the file is staged.</summary>
    public GitStaging Staging => StagingOf(Changes);

    /// <summary>Whether the last commit or the index holds the file.</summary>
    public bool IsTracked => Changes.Any(static change => change.Area != GitArea.Untracked);

    /// <summary>Joins the entries of a status that are about the same path.</summary>
    /// <param name="status">The status.</param>
    /// <returns>One entry per path, ordered by path.</returns>
    public static IReadOnlyList<GitFile> From(GitStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return [.. status.Changes.GroupBy(static change => change.Path, StringComparer.Ordinal)
            .OrderBy(static group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static group => Join(group.Key, [.. group]))];
    }

    /// <summary>How much of a set of changes is staged.</summary>
    /// <param name="changes">The changes.</param>
    /// <returns>The state a check box over all of them shows.</returns>
    public static GitStaging StagingOf(IEnumerable<GitChange> changes)
    {
        bool staged = false, rest = false;
        foreach (var change in changes)
        {
            staged |= change.Area == GitArea.Staged;
            rest |= change.Area != GitArea.Staged;
        }

        return staged && rest ? GitStaging.Partial : staged ? GitStaging.All : GitStaging.None;
    }

    static GitFile Join(string path, List<GitChange> changes)
    {
        var staged = changes.Find(static change => change.Area == GitArea.Staged);
        var other = changes.Find(static change => change.Area != GitArea.Staged);
        var renamed = changes.Find(static change => change.Kind == GitChangeKind.Renamed);
        var kind = staged is null ? other!.Kind
            : other is null || (staged.Kind != GitChangeKind.Deleted && other.Kind != GitChangeKind.Deleted) ? staged.Kind
            : other.Kind == GitChangeKind.Deleted ? GitChangeKind.Deleted

            // Removed from the index only, so the file on disk still replaces the committed one.
            : GitChangeKind.Modified;
        return new GitFile(path, renamed?.OriginalPath, kind, changes);
    }
}

/// <summary>What discarding a set of changes does to the index and the files.</summary>
/// <param name="Unstage">Paths to take out of the index first.</param>
/// <param name="Restore">Paths to read back from the index.</param>
/// <param name="Delete">Files the repository does not hold, which are deleted.</param>
public sealed record GitDiscardPlan(IReadOnlyList<string> Unstage, IReadOnlyList<string> Restore,
    IReadOnlyList<string> Delete)
{
    /// <summary>Plans the discard of changes; staged ones go back to the last commit.</summary>
    /// <param name="changes">The changes to discard.</param>
    /// <returns>The plan.</returns>
    public static GitDiscardPlan For(IReadOnlyList<GitChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        HashSet<string> unstage = new(StringComparer.Ordinal), restore = new(StringComparer.Ordinal),
            delete = new(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change.Area == GitArea.Staged)
            {
                unstage.Add(change.Path);
                (IsNew(change.Kind) ? delete : restore).Add(change.Path);
                if (change is { Kind: GitChangeKind.Renamed, OriginalPath: { } original })
                {
                    unstage.Add(original);
                    restore.Add(original);
                }
            }
            else
            {
                (change.Area == GitArea.Untracked ? delete : restore).Add(change.Path);
            }
        }

        // A file that is new in the index stays new when it was also edited, and one only removed from the index is
        // still held by the last commit.
        foreach (var change in changes.Where(static change => change.Area == GitArea.Staged))
        {
            (IsNew(change.Kind) ? restore : delete).Remove(change.Path);
        }

        return new GitDiscardPlan([.. unstage], [.. restore], [.. delete]);
    }

    static bool IsNew(GitChangeKind kind) => kind is GitChangeKind.Added or GitChangeKind.Renamed or GitChangeKind.Copied;
}
