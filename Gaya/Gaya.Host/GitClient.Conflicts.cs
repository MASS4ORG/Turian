using System.Globalization;

namespace Gaya.Host;

public sealed partial class GitClient
{
    // The working tree's own git folder; it does not move while the client lives, and every status read needs it.
    string? gitFolder;

    /// <summary>Keeps one side of each conflicted path and marks it resolved; a deleting side deletes it.</summary>
    /// <param name="paths">Conflicted paths; nothing is changed unless all of them are.</param>
    /// <param name="side">The side to keep.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task ResolveAsync(IReadOnlyList<string> paths, GitConflictSide side,
        CancellationToken cancellation = default)
    {
        var (stage, option) = side == GitConflictSide.Current ? ("2", "--ours") : ("3", "--theirs");
        List<(string Path, bool Kept)> resolutions = [];
        foreach (var path in Checked(paths))
        {
            var result = await Run(["ls-files", "--unmerged", "-z", "--", path], cancellation).ConfigureAwait(false);

            // Records are "mode object stage<TAB>path"; a folder's pathspec also lists the files under it.
            var stages = result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(static record => record.Split('\t', 2))
                .Where(parts => parts.Length == 2 && parts[1] == path)
                .Select(static parts => parts[0].Split(' ')[^1])
                .ToList();
            if (stages.Count == 0)
            {
                throw new GitException(string.Format(CultureInfo.CurrentCulture, L("{0} has no conflict."), path));
            }

            resolutions.Add((path, stages.Contains(stage)));
        }

        foreach (var (path, kept) in resolutions)
        {
            if (kept)
            {
                await Run(["checkout", option, "--", path], cancellation).ConfigureAwait(false);
                await Run(["add", "--", path], cancellation).ConfigureAwait(false);
            }
            else
            {
                await Run(["rm", "--quiet", "--force", "--", path], cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Finishes a stopped command with the message git prepared.</summary>
    /// <param name="operation">The stopped command.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report.</returns>
    public async Task<string> ContinueAsync(GitOperation operation, CancellationToken cancellation = default) =>
        Summary(await Run([Command(operation), "--continue"], cancellation).ConfigureAwait(false), L("Continued."));

    /// <summary>Gives up a stopped command and restores the state before it.</summary>
    /// <param name="operation">The stopped command.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report.</returns>
    public async Task<string> AbortAsync(GitOperation operation, CancellationToken cancellation = default) =>
        Summary(await Run([Command(operation), "--abort"], cancellation).ConfigureAwait(false), L("Aborted."));

    static string Command(GitOperation operation) => operation switch
    {
        GitOperation.Merge => "merge",
        GitOperation.Rebase => "rebase",
        GitOperation.CherryPick => "cherry-pick",
        GitOperation.Revert => "revert",
        _ => throw new GitException(L("No merge, rebase, cherry-pick or revert is in progress.")),
    };

    // A rebase comes first because it can leave the other markers behind while it replays a commit.
    // "rebase-apply" with an "applying" file belongs to "git am", which is not a rebase.
    async Task<GitOperation> OperationAsync(CancellationToken cancellation)
    {
        var folder = gitFolder ??= (await MetadataFoldersAsync(cancellation).ConfigureAwait(false))[0];
        bool Has(string name) => File.Exists(Path.Combine(folder, name));
        var applying = Path.Combine(folder, "rebase-apply");
        return Directory.Exists(Path.Combine(folder, "rebase-merge"))
            || (Directory.Exists(applying) && !Has(Path.Combine("rebase-apply", "applying"))) ? GitOperation.Rebase
            : Has("MERGE_HEAD") ? GitOperation.Merge
            : Has("CHERRY_PICK_HEAD") ? GitOperation.CherryPick
            : Has("REVERT_HEAD") ? GitOperation.Revert
            : GitOperation.None;
    }
}
