using System.Globalization;

namespace Gaya.Git;

/// <summary>Changes put aside with <c>git stash</c>.</summary>
/// <param name="Index">The position in the stash list; 0 is the newest.</param>
/// <param name="Hash">The commit id, which stays the same while positions shift.</param>
/// <param name="Date">When the changes were put aside.</param>
/// <param name="Message">What git or the user called it.</param>
public sealed record GitStash(int Index, string Hash, DateTimeOffset Date, string Message);

/// <summary>What to do with a stash.</summary>
public enum GitStashAction
{
    /// <summary>Restores the changes and keeps the stash.</summary>
    Apply,

    /// <summary>Restores the changes and removes the stash when that worked.</summary>
    Pop,

    /// <summary>Removes the stash without restoring it.</summary>
    Drop,
}

/// <summary>A folder with a working copy of the repository.</summary>
/// <param name="Path">The folder's absolute path.</param>
/// <param name="Branch">The branch checked out in it, or null when HEAD is detached.</param>
/// <param name="IsCurrent">Whether it is the open one.</param>
public sealed record GitWorktree(string Path, string? Branch, bool IsCurrent);

public sealed partial class GitClient
{
    /// <summary>Lists the stashes, newest first.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The stashes.</returns>
    public async Task<IReadOnlyList<GitStash>> StashesAsync(CancellationToken cancellation = default)
    {
        var result = await Run(["stash", "list", "-z", "--format=%H%x1f%cI%x1f%gs"], cancellation).ConfigureAwait(false);
        List<GitStash> stashes = [];
        foreach (var record in result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Trim('\n').Split(FieldSeparator, 3);
            if (fields.Length == 3 && DateTimeOffset.TryParse(fields[1], CultureInfo.InvariantCulture, out var date))
            {
                stashes.Add(new GitStash(stashes.Count, fields[0], date, fields[2]));
            }
        }

        return stashes;
    }

    /// <summary>Puts every change aside, untracked files included, and returns the files to HEAD.</summary>
    /// <param name="message">What to call the stash, or empty for git's own description.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report.</returns>
    public async Task<string> StashAsync(string message, CancellationToken cancellation = default) => Summary(
        await Run(["stash", "push", "--include-untracked", .. message.Trim() is { Length: > 0 } text
            ? new[] { "--message", text } : []], cancellation).ConfigureAwait(false), L("Stashed."));

    /// <summary>Applies, pops or drops a stash, refusing when the list changed since it was read.</summary>
    /// <param name="stash">The stash as listed.</param>
    /// <param name="action">What to do.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task StashAsync(GitStash stash, GitStashAction action, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(stash);

        var name = string.Create(CultureInfo.InvariantCulture, $"stash@{{{stash.Index}}}");
        var found = await Run(["rev-parse", "--verify", "--quiet", name], cancellation, acceptExitCodes: 1)
            .ConfigureAwait(false);
        if (found.Text.Trim() != stash.Hash)
        {
            throw new GitException(L("The list of stashes was out of date. Select again."));
        }

        var verb = action switch
        {
            GitStashAction.Pop => "pop",
            GitStashAction.Drop => "drop",
            _ => "apply",
        };
        await Run(["stash", verb, name], cancellation).ConfigureAwait(false);
    }

    /// <summary>Lists the repository's worktrees, the main one first; missing and bare ones are left out.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The worktrees.</returns>
    public async Task<IReadOnlyList<GitWorktree>> WorktreesAsync(CancellationToken cancellation = default)
    {
        const string Folder = "worktree ";
        const string Head = "branch refs/heads/";
        var result = await Run(["worktree", "list", "--porcelain"], cancellation).ConfigureAwait(false);
        // git reports worktrees by real path, so the current one is compared with git's top, not the opened Root.
        var top = await Run(["rev-parse", "--show-toplevel"], cancellation).ConfigureAwait(false);
        var here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(top.Text.Trim()));
        List<GitWorktree> found = [];
        foreach (var record in result.Text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = record.Split('\n');
            if (!lines[0].StartsWith(Folder, StringComparison.Ordinal) || lines.Contains("bare")
                || Path.GetFullPath(lines[0][Folder.Length..]) is not { } path || !Directory.Exists(path))
            {
                continue;
            }

            var branch = lines.FirstOrDefault(static line => line.StartsWith(Head, StringComparison.Ordinal));
            found.Add(new GitWorktree(path, branch?[Head.Length..],
                WorkspacePaths.Comparer.Equals(path, here)));
        }

        return found;
    }
}
