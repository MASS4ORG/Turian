using System.Text;
using System.Text.RegularExpressions;

namespace Gaya.Git;

/// <summary>Why a git command did not do what was asked, in words for the user.</summary>
/// <param name="message">What git said, or what the client checked before calling it.</param>
public sealed class GitException(string message) : Exception(message);

/// <summary>Which versions of a file a diff compares.</summary>
public enum GitDiffSource
{
    /// <summary>The working copy against HEAD.</summary>
    Uncommitted,

    /// <summary>The index against HEAD.</summary>
    Staged,

    /// <summary>The working copy against the index.</summary>
    Unstaged,

    /// <summary>A commit against its first parent.</summary>
    Commit,
}

/// <summary>Two versions of one file to compare; equal targets show the same diff.</summary>
/// <param name="Source">Which versions are compared.</param>
/// <param name="Path">The path relative to the repository root.</param>
/// <param name="OriginalPath">The path of the older version after a rename, or null.</param>
/// <param name="Commit">The commit hash for <see cref="GitDiffSource.Commit"/>.</param>
public sealed record GitDiffTarget(GitDiffSource Source, string Path, string? OriginalPath = null,
    string? Commit = null);

/// <summary>
/// The Git operations of one repository, each a single git run. Failures are <see cref="GitException"/>s with git's own
/// message; cancelling kills the git process. Paths are relative to the repository root and are never parsed as
/// pathspecs, whatever characters they hold.
/// </summary>
/// <param name="git">Starts git.</param>
/// <param name="root">The repository's top-level folder, where every command runs.</param>
public sealed partial class GitClient(GitRunner git, string root)
{
    static readonly string[] DiffOptions = ["--no-color", "--no-ext-diff", "--no-textconv"];

    /// <summary>The repository's top-level folder.</summary>
    public string Root { get; } = root;

    GitRunner Runner { get; } = git;

    /// <summary>
    /// Reads branch, upstream and every change with its line counts, with renames detected and untracked files listed
    /// one by one.
    /// </summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The status.</returns>
    public async Task<GitStatus> StatusAsync(CancellationToken cancellation = default)
    {
        var result = await Run(["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"], cancellation)
            .ConfigureAwait(false);
        var status = GitStatusParser.Parse(result.Output, result.OutputTruncated);
        var counts = LineCountsAsync(status, cancellation);
        var operation = await OperationAsync(cancellation).ConfigureAwait(false);
        return status with { Operation = operation, Lines = await counts.ConfigureAwait(false) };
    }

    /// <summary>Adds paths to the index, including removals, so the next commit takes them.</summary>
    /// <param name="paths">The paths to stage.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public Task StageAsync(IReadOnlyList<string> paths, CancellationToken cancellation = default) =>
        Run(["add", "--all", "--", .. Checked(paths)], cancellation);

    /// <summary>Removes paths from the index and leaves the working copy alone.</summary>
    /// <param name="paths">The paths to unstage, including the old name of a rename.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public Task UnstageAsync(IReadOnlyList<string> paths, CancellationToken cancellation = default) =>
        Run(["reset", "--quiet", "--", .. Checked(paths)], cancellation);

    /// <summary>Throws away the working-copy changes of tracked paths and deletes untracked ones.</summary>
    /// <param name="tracked">Tracked paths, restored from the index.</param>
    /// <param name="untracked">Untracked files, deleted.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task DiscardAsync(IReadOnlyList<string> tracked, IReadOnlyList<string> untracked,
        CancellationToken cancellation = default)
    {
        if (tracked.Count > 0)
        {
            await Run(["restore", "--worktree", "--", .. Checked(tracked)], cancellation).ConfigureAwait(false);
        }

        if (untracked.Count > 0)
        {
            await Run(["clean", "--force", "--", .. Checked(untracked)], cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Records the index as a commit with the user's own name and email from the Git configuration.</summary>
    /// <param name="message">The commit message, passed through standard input.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <param name="amend">Whether to replace the last commit instead of adding one.</param>
    /// <returns>What was committed, for the user.</returns>
    public async Task<string> CommitAsync(string message, CancellationToken cancellation = default, bool amend = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new GitException(L("Write a commit message first."));
        }

        string[] args = amend ? ["commit", "--amend", "--file=-"] : ["commit", "--file=-"];
        await Run(args, cancellation, input: Encoding.UTF8.GetBytes(message)).ConfigureAwait(false);
        return $"{(amend ? L("Amended:") : L("Committed:"))} {FirstLine(message.Trim())}";
    }

    /// <summary>Reads the whole message of the last commit.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The message without trailing line breaks.</returns>
    public async Task<string> LastMessageAsync(CancellationToken cancellation = default) =>
        (await Run(["log", "-1", "--format=%B"], cancellation).ConfigureAwait(false)).Text.TrimEnd();

    /// <summary>Runs <c>git fetch</c> for the current branch's remote.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report.</returns>
    public async Task<string> FetchAsync(CancellationToken cancellation = default) =>
        Summary(await Run(["fetch"], cancellation).ConfigureAwait(false), L("Fetched."));

    /// <summary>Runs <c>git pull</c>, which merges or rebases as the user's Git configuration says.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report; a conflict is a failure whose files then show in the conflict group.</returns>
    public async Task<string> PullAsync(CancellationToken cancellation = default) =>
        Summary(await Run(["pull", "--no-edit"], cancellation).ConfigureAwait(false), L("Pulled."));

    /// <summary>Pushes the current branch, setting its upstream first when the repository has a single remote.</summary>
    /// <param name="status">The status, which names the branch and whether it has an upstream.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Git's report.</returns>
    public async Task<string> PushAsync(GitStatus status, CancellationToken cancellation = default)
    {
        if (status.IsDetached)
        {
            throw new GitException(L("Switch to a branch before pushing."));
        }

        if (status.Upstream is not null)
        {
            return Summary(await Run(["push"], cancellation).ConfigureAwait(false), L("Pushed."));
        }

        var remotes = (await Run(["remote"], cancellation).ConfigureAwait(false)).Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (remotes.Length != 1)
        {
            throw new GitException(L("The branch has no upstream and the repository does not have exactly one remote."));
        }

        return Summary(await Run(["push", "--set-upstream", remotes[0], status.Branch!], cancellation)
            .ConfigureAwait(false), L("Pushed."));
    }

    internal async Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken cancellation, int maxOutput =
        GitRunner.MaxOutputBytes, byte[]? input = null, int acceptExitCodes = 0)
    {
        var result = await Runner.RunAsync(Root, args, cancellation, input, maxOutput).ConfigureAwait(false);
        if (!result.Started)
        {
            throw new GitException(L("Git could not be started: ") + result.Error);
        }

        if (result.ExitCode != 0 && result.ExitCode != acceptExitCodes)
        {
            throw new GitException(result.Message);
        }

        return result;
    }

    static string CheckedCommit(string? hash) => hash is not null && CommitHash().IsMatch(hash)
        ? hash : throw new GitException(L("Not a commit id."));

    static string[] Checked(IReadOnlyList<string> paths) =>
        paths.Count > 0 ? [.. paths] : throw new GitException(L("Nothing is selected."));

    // Git reports progress and the final summary on standard error; the last line is the one worth showing.
    static string Summary(GitResult result, string fallback) =>
        $"{result.Error}\n{result.Text}".Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            is { Length: > 0 } lines ? lines[^1] : fallback;

    static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    [GeneratedRegex("^[0-9a-fA-F]{7,64}$")]
    private static partial Regex CommitHash();
}
