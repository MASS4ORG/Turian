using System.Globalization;

namespace Gaya.Host;

/// <summary>A local branch.</summary>
/// <param name="Name">The short name.</param>
/// <param name="IsCurrent">Whether HEAD is on it.</param>
/// <param name="Upstream">The branch it tracks, or null.</param>
/// <param name="Author">Who wrote its last commit.</param>
/// <param name="Date">When its last commit was made.</param>
/// <param name="Subject">The first line of its last commit's message.</param>
public sealed record GitBranch(string Name, bool IsCurrent, string? Upstream, string Author, DateTimeOffset Date,
    string Subject);

/// <summary>One commit of the history list.</summary>
/// <param name="Hash">The full commit id.</param>
/// <param name="ShortHash">The abbreviated id.</param>
/// <param name="Author">The author's name.</param>
/// <param name="Date">When it was authored.</param>
/// <param name="Subject">The first line of the message.</param>
/// <param name="Refs">Branch and tag names that point at it, as git decorates them.</param>
public sealed record GitCommit(string Hash, string ShortHash, string Author, DateTimeOffset Date, string Subject,
    string Refs);

public sealed partial class GitClient
{
    const char FieldSeparator = '\u001f';

    /// <summary>Lists the local branches, the one with the newest commit first.</summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The branches; empty before the first commit.</returns>
    public async Task<IReadOnlyList<GitBranch>> BranchesAsync(CancellationToken cancellation = default)
    {
        var result = await Run(["for-each-ref", "--sort=-committerdate", "--format=%(HEAD)%00%(refname:short)%00"
            + "%(upstream:short)%00%(authorname)%00%(committerdate:iso-strict)%00%(contents:subject)", "refs/heads"],
            cancellation).ConfigureAwait(false);
        List<GitBranch> branches = [];
        foreach (var line in result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\0');
            if (parts.Length == 6 && DateTimeOffset.TryParse(parts[4], CultureInfo.InvariantCulture, out var date))
            {
                branches.Add(new GitBranch(parts[1], parts[0] == "*", parts[2].Length > 0 ? parts[2] : null, parts[3],
                    date, parts[5]));
            }
        }

        return branches;
    }

    /// <summary>Creates a branch at HEAD and switches to it; the working tree stays as it is.</summary>
    /// <param name="name">The new branch's name, checked against git's naming rules.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task CreateBranchAsync(string name, CancellationToken cancellation = default)
    {
        await CheckBranchNameAsync(name, cancellation).ConfigureAwait(false);
        await Run(["switch", "--create", name], cancellation).ConfigureAwait(false);
    }

    /// <summary>Switches to an existing local branch; git refuses when changes would be overwritten.</summary>
    /// <param name="name">The branch's name.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task SwitchBranchAsync(string name, CancellationToken cancellation = default)
    {
        await CheckBranchNameAsync(name, cancellation).ConfigureAwait(false);
        await Run(["switch", name], cancellation).ConfigureAwait(false);
    }

    /// <summary>Reads a page of the current branch's history, newest first.</summary>
    /// <param name="skip">How many commits to leave out.</param>
    /// <param name="count">The most commits to read.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <param name="path">Lists only the commits that changed this file, also under its earlier names; null for all.</param>
    /// <returns>The commits; empty for a repository without commits.</returns>
    public async Task<IReadOnlyList<GitCommit>> LogAsync(int skip, int count, CancellationToken cancellation = default,
        string? path = null)
    {
        string[] file = path is null ? [] : ["--follow", "--", path];
        string[] args =
        [
            "log", "-z", $"--skip={skip.ToString(CultureInfo.InvariantCulture)}",
            $"--max-count={count.ToString(CultureInfo.InvariantCulture)}", "--format=%H%x1f%h%x1f%an%x1f%aI%x1f%s%x1f%D",
            .. file,
        ];
        GitResult result;
        try
        {
            result = await Run(args, cancellation).ConfigureAwait(false);
        }
        catch (GitException error) when (error.Message.Contains("does not have any commits", StringComparison.Ordinal))
        {
            return [];
        }

        List<GitCommit> commits = [];
        foreach (var record in result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Trim('\n').Split(FieldSeparator);
            if (fields.Length == 6 && DateTimeOffset.TryParse(fields[3], CultureInfo.InvariantCulture, out var date))
            {
                commits.Add(new GitCommit(fields[0], fields[1], fields[2], date, fields[4], fields[5]));
            }
        }

        return commits;
    }

    /// <summary>
    /// The folders git keeps this working tree's metadata in: its own and the one shared with the main worktree, which
    /// are the same inside <c>.git</c> but differ for a linked worktree.
    /// </summary>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Absolute folder paths without duplicates.</returns>
    public async Task<IReadOnlyList<string>> MetadataFoldersAsync(CancellationToken cancellation = default)
    {
        var result = await Run(["rev-parse", "--git-dir", "--git-common-dir"], cancellation).ConfigureAwait(false);
        return [.. result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => Path.GetFullPath(Path.Combine(Root, line))).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    async Task CheckBranchNameAsync(string name, CancellationToken cancellation)
    {
        var result = await Runner.RunAsync(Root, ["check-ref-format", "--branch", name], cancellation)
            .ConfigureAwait(false);
        if (!result.Succeeded || name.StartsWith('-'))
        {
            throw new GitException(string.Format(CultureInfo.CurrentCulture, L("“{0}” is not a valid branch name."), name));
        }
    }
}
