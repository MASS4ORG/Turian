namespace Gaya.Git;

/// <summary>What looking for a repository in a workspace found.</summary>
public enum GitDiscoveryKind
{
    /// <summary>A repository was found; <see cref="GitDiscovery.Root"/> is its top-level folder.</summary>
    Found,

    /// <summary>The workspace is not in a repository and holds none within the search depth.</summary>
    NoRepository,

    /// <summary>The git executable could not be started.</summary>
    GitMissing,

    /// <summary>Git refused, such as for a repository owned by another user.</summary>
    Failed,
}

/// <summary>The result of <see cref="GitDiscoverer.DiscoverAsync"/>.</summary>
/// <param name="Kind">What was found.</param>
/// <param name="Root">The repository's top-level folder when found.</param>
/// <param name="Message">Git's or the system's message for <see cref="GitDiscoveryKind.Failed"/> and missing git.</param>
public sealed record GitDiscovery(GitDiscoveryKind Kind, string? Root = null, string? Message = null);

/// <summary>Finds the repository a workspace folder belongs to.</summary>
public static class GitDiscoverer
{
    /// <summary>How deep below the workspace folder a repository is looked for when the folder is not inside one.</summary>
    public const int MaxSearchDepth = 2;

    static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".vs", ".idea",
    };

    /// <summary>
    /// Asks git for the repository containing the folder; when there is none, takes the first repository found up to
    /// <see cref="MaxSearchDepth"/> folders below, in name order.
    /// </summary>
    /// <param name="git">Starts git.</param>
    /// <param name="folder">The workspace folder.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The outcome, never an exception for a missing git or repository.</returns>
    public static async Task<GitDiscovery> DiscoverAsync(GitRunner git, string folder,
        CancellationToken cancellation = default)
    {
        if (!Directory.Exists(folder))
        {
            return new GitDiscovery(GitDiscoveryKind.NoRepository);
        }

        var found = await AskAsync(git, folder, cancellation).ConfigureAwait(false);
        if (found.Kind != GitDiscoveryKind.NoRepository)
        {
            return found;
        }

        foreach (var candidate in Nested(folder, 1))
        {
            var nested = await AskAsync(git, candidate, cancellation).ConfigureAwait(false);
            if (nested.Kind != GitDiscoveryKind.NoRepository)
            {
                return nested;
            }
        }

        return found;
    }

    static async Task<GitDiscovery> AskAsync(GitRunner git, string folder, CancellationToken cancellation)
    {
        var result = await git.RunAsync(folder, ["rev-parse", "--show-toplevel", "--show-prefix"], cancellation)
            .ConfigureAwait(false);
        if (!result.Started)
        {
            return new GitDiscovery(GitDiscoveryKind.GitMissing, Message: result.Error);
        }

        var lines = result.Text.Split('\n');
        if (result.Succeeded && lines[0].Trim().Length > 0 && lines.Length > 1)
        {
            return new GitDiscovery(GitDiscoveryKind.Found, TopAsOpened(folder, lines[0].Trim(), lines[1].Trim()));
        }

        return result.Error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
            || result.Error.Contains("work tree", StringComparison.OrdinalIgnoreCase)
            ? new GitDiscovery(GitDiscoveryKind.NoRepository)
            : new GitDiscovery(GitDiscoveryKind.Failed, Message: result.Message);
    }

    // git names the top by its real path, which differs from the opened one through a symlink (macOS /var is
    // /private/var). When the opened folder ends with git's prefix, cutting it off keeps the spelling the user chose;
    // a link that jumps into the middle of a repository does not, so git's path stands.
    static string TopAsOpened(string folder, string top, string prefix)
    {
        var opened = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Replace('\\', '/') + "/";
        var spelled = opened.EndsWith("/" + prefix, StringComparison.Ordinal) ? opened[..^prefix.Length] : top;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(spelled));
    }

    // Folders that hold a .git entry, shallowest first, in name order, without descending into build output.
    static IEnumerable<string> Nested(string folder, int depth)
    {
        List<string> children;
        try
        {
            children = [.. Directory.EnumerateDirectories(folder).Where(static child => !Skipped.Contains(Path.GetFileName(child)))
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var child in children.Where(static child => Exists(Path.Combine(child, ".git"))))
        {
            yield return child;
        }

        if (depth < MaxSearchDepth)
        {
            foreach (var deeper in children.SelectMany(child => Nested(child, depth + 1)))
            {
                yield return deeper;
            }
        }
    }

    static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);
}
