using System.Globalization;
using System.Text;

namespace Gaya.Git;

/// <summary>How many lines a change added and removed.</summary>
/// <param name="Added">Lines only the new version has.</param>
/// <param name="Removed">Lines only the old version has.</param>
public readonly record struct GitLines(int Added, int Removed)
{
    /// <summary>Adds two counts.</summary>
    /// <param name="left">One count.</param>
    /// <param name="right">The other count.</param>
    /// <returns>The sum of both.</returns>
    public static GitLines operator +(GitLines left, GitLines right) =>
        new(left.Added + right.Added, left.Removed + right.Removed);
}

/// <summary>The changed lines of every path; a binary file has no entry.</summary>
/// <param name="Uncommitted">The working copy against HEAD, with untracked files as added lines.</param>
/// <param name="Staged">The index against HEAD.</param>
/// <param name="Unstaged">The working copy against the index, with untracked files as added lines.</param>
public sealed record GitLineCounts(IReadOnlyDictionary<string, GitLines> Uncommitted,
    IReadOnlyDictionary<string, GitLines> Staged, IReadOnlyDictionary<string, GitLines> Unstaged)
{
    /// <summary>Counts for no path.</summary>
    public static GitLineCounts Empty { get; } = new(new Dictionary<string, GitLines>(),
        new Dictionary<string, GitLines>(), new Dictionary<string, GitLines>());
}

/// <summary>A file one commit changed.</summary>
/// <param name="Path">The path relative to the repository root.</param>
/// <param name="OriginalPath">The path before a rename or copy, or null.</param>
/// <param name="Kind">What happened to the file.</param>
/// <param name="Lines">The changed lines, or null for a binary file.</param>
public sealed record GitCommitFile(string Path, string? OriginalPath, GitChangeKind Kind, GitLines? Lines);

/// <summary>Which ignore list a path is added to.</summary>
public enum GitIgnoreFile
{
    /// <summary>The <c>.gitignore</c> at the repository root, which other clones share.</summary>
    Shared,

    /// <summary>The repository's own <c>info/exclude</c>, which stays on this computer.</summary>
    Local,
}

public sealed partial class GitClient
{
    // The id every SHA-1 repository gives an empty folder, which stands in for HEAD before the first commit.
    const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
    const int MaxCountedFiles = 500;
    const int MaxCountedBytes = 1024 * 1024;
    const int BinaryProbe = 8000;

    /// <summary>Reads both versions of the file a target compares.</summary>
    /// <param name="target">What to compare.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The raw content; a side the file does not exist on is null.</returns>
    public async Task<FileVersions> VersionsAsync(GitDiffTarget target, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        var original = target.OriginalPath ?? target.Path;
        var before = target.Source switch
        {
            GitDiffSource.Unstaged => $":0:{target.Path}",
            GitDiffSource.Commit => $"{CheckedCommit(target.Commit)}^:{original}",
            _ => $"HEAD:{original}",
        };
        var after = target.Source switch
        {
            GitDiffSource.Staged => $":0:{target.Path}",
            GitDiffSource.Commit => $"{target.Commit}:{target.Path}",
            _ => null,
        };
        var older = BlobAsync(before, cancellation);
        var newer = after is null ? DiskAsync(target.Path, cancellation) : BlobAsync(after, cancellation);
        await Task.WhenAll(older, newer).ConfigureAwait(false);
        return new FileVersions(await older.ConfigureAwait(false), await newer.ConfigureAwait(false));
    }

    /// <summary>Reads a file as HEAD holds it, with the conversions a checkout applies.</summary>
    /// <param name="path">The path relative to the repository root.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The bytes, or null when HEAD does not hold the file.</returns>
    public Task<byte[]?> CommittedAsync(string path, CancellationToken cancellation = default) =>
        BlobAsync($"HEAD:{path}", cancellation);

    /// <summary>Reads a file as the index holds it, with the conversions a checkout applies.</summary>
    /// <param name="path">The path relative to the repository root.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The bytes, or null when the index does not hold the file.</returns>
    public Task<byte[]?> StagedAsync(string path, CancellationToken cancellation = default) =>
        BlobAsync($":0:{path}", cancellation);

    /// <summary>Puts content into the index in place of a file's, and leaves the file on disk alone.</summary>
    /// <param name="path">The path relative to the repository root.</param>
    /// <param name="content">The content as a checkout would write it, or null to take the
    /// path out of the index.</param>
    /// <param name="cancellation">Stops the git process.</param>
    public async Task StageContentAsync(string path, byte[]? content, CancellationToken cancellation = default)
    {
        if (content is null)
        {
            await Run(["update-index", "--force-remove", "--", path], cancellation).ConfigureAwait(false);
            return;
        }

        var blob = await Run(["hash-object", "-w", "--stdin", $"--path={path}"], cancellation, input: content)
            .ConfigureAwait(false);
        await Run(["update-index", "--add", "--cacheinfo",
            $"{await ModeAsync(path, cancellation).ConfigureAwait(false)},{blob.Text.Trim()},{path}"], cancellation)
            .ConfigureAwait(false);
    }

    // The mode the index or the last commit has for the file, or the one a new file gets.
    async Task<string> ModeAsync(string path, CancellationToken cancellation)
    {
        var staged = (await Run(["ls-files", "--stage", "--", path], cancellation).ConfigureAwait(false)).Text;
        var entry = staged.Length > 0 ? staged
            : (await Run(["ls-tree", "HEAD", "--", path], cancellation, acceptExitCodes: 128)
                .ConfigureAwait(false)).Text;
        var space = entry.IndexOf(' ', StringComparison.Ordinal);
        var isExecutable = !OperatingSystem.IsWindows() && File.Exists(Path.Combine(Root, path))
            && (File.GetUnixFileMode(Path.Combine(Root, path)) & UnixFileMode.UserExecute) != 0;
        return space > 0 ? entry[..space] : isExecutable ? "100755" : "100644";
    }

    /// <summary>Lists the files a commit changed against its first parent.</summary>
    /// <param name="commit">The commit id.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>The files in git's order.</returns>
    public async Task<IReadOnlyList<GitCommitFile>> CommitFilesAsync(string commit,
        CancellationToken cancellation = default)
    {
        var result = await Run(["show", "--format=", "--diff-merges=first-parent", "-z", "-M", "--raw", "--numstat",
            .. DiffOptions, CheckedCommit(commit)], cancellation).ConfigureAwait(false);
        return GitFileListParser.CommitFiles(result.Text);
    }

    /// <summary>Lists the tracked files and the untracked ones that are not ignored.</summary>
    /// <param name="folder">The folder to list, relative to the repository root.</param>
    /// <param name="cancellation">Stops the git process.</param>
    /// <returns>Absolute paths; a submodule is listed as its folder.</returns>
    public async Task<IReadOnlyList<string>> FilesAsync(string folder, CancellationToken cancellation = default)
    {
        var result = await Run(["--literal-pathspecs", "ls-files", "--cached", "--others", "--exclude-standard", "-z",
            "--", folder], cancellation).ConfigureAwait(false);
        return result.OutputTruncated ? throw TooLarge()
            : [.. result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)
                .Select(path => Path.GetFullPath(Path.Combine(Root, path)))];
    }

    /// <summary>Makes git ignore untracked paths by adding a line for each to an ignore list.</summary>
    /// <param name="paths">Paths relative to the repository root.</param>
    /// <param name="file">The list to add to.</param>
    /// <param name="cancellation">Stops before the list is written.</param>
    public async Task IgnoreAsync(IReadOnlyList<string> paths, GitIgnoreFile file,
        CancellationToken cancellation = default)
    {
        var target = file == GitIgnoreFile.Shared ? Path.Combine(Root, ".gitignore")
            : Path.GetFullPath(Path.Combine(Root, (await Run(["rev-parse", "--git-path", "info/exclude"], cancellation)
                .ConfigureAwait(false)).Text.TrimEnd('\r', '\n')));
        var text = File.Exists(target) ? await File.ReadAllTextAsync(target, cancellation).ConfigureAwait(false)
            : string.Empty;
        var separator = text.Length > 0 && !text.EndsWith('\n') ? "\n" : string.Empty;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.AppendAllTextAsync(target, separator + string.Concat(Checked(paths).Select(static path =>
            IgnorePattern(path) + "\n")), cancellation).ConfigureAwait(false);
    }

    // Anchored at the root, with every character a pattern would read as special escaped.
    static string IgnorePattern(string path)
    {
        if (path.Contains('\n', StringComparison.Ordinal))
        {
            throw new GitException(L("A name with a line break cannot be ignored."));
        }

        var pattern = new StringBuilder("/");
        for (var index = 0; index < path.Length; index++)
        {
            if (path[index] is '\\' or '*' or '?' or '[' || (path[index] == ' ' && index == path.Length - 1))
            {
                pattern.Append('\\');
            }

            pattern.Append(path[index]);
        }

        return pattern.ToString();
    }

    // Null when the revision or the index does not hold the path.
    async Task<byte[]?> BlobAsync(string spec, CancellationToken cancellation)
    {
        var found = await Run(["rev-parse", "--verify", "--quiet", spec], cancellation, acceptExitCodes: 1)
            .ConfigureAwait(false);
        if (found.ExitCode != 0)
        {
            return null;
        }

        var result = await Run(["cat-file", "--filters", spec], cancellation).ConfigureAwait(false);
        return result.OutputTruncated ? throw TooLarge() : result.Output;
    }

    async Task<byte[]?> DiskAsync(string path, CancellationToken cancellation)
    {
        var info = new FileInfo(Path.Combine(Root, path));
        return !info.Exists ? null
            : info.Length > GitRunner.MaxOutputBytes ? throw TooLarge()
            : await File.ReadAllBytesAsync(info.FullName, cancellation).ConfigureAwait(false);
    }

    static GitException TooLarge() => new(L("The file is too large to compare."));

    // The counts are an extra: a status is still worth showing when one of them cannot be read.
    async Task<GitLineCounts> LineCountsAsync(GitStatus status, CancellationToken cancellation)
    {
        if (status.Changes.Count == 0)
        {
            return GitLineCounts.Empty;
        }

        var tracked = status.Changes.Any(static change => change.Area != GitArea.Untracked);
        var uncommitted = tracked ? NumstatAsync([status.Oid is null ? EmptyTree : "HEAD"], cancellation) : None();
        var staged = status.In(GitArea.Staged).Count > 0 ? NumstatAsync(["--cached"], cancellation) : None();
        var unstaged = status.In(GitArea.Unstaged).Count > 0 ? NumstatAsync([], cancellation) : None();
        var untracked = Task.Run(() => CountUntracked(status, cancellation), cancellation);
        await Task.WhenAll(uncommitted, staged, unstaged, untracked).ConfigureAwait(false);
        var fresh = await untracked.ConfigureAwait(false);
        return new GitLineCounts(With(await uncommitted.ConfigureAwait(false), fresh),
            await staged.ConfigureAwait(false), With(await unstaged.ConfigureAwait(false), fresh));

        static Task<Dictionary<string, GitLines>> None() => Task.FromResult(new Dictionary<string, GitLines>());

        static Dictionary<string, GitLines> With(Dictionary<string, GitLines> counts, List<(string, GitLines)> added)
        {
            foreach (var (path, lines) in added)
            {
                counts[path] = lines;
            }

            return counts;
        }
    }

    async Task<Dictionary<string, GitLines>> NumstatAsync(string[] scope, CancellationToken cancellation)
    {
        try
        {
            var result = await Run(["diff", "--numstat", "-z", "-M", .. DiffOptions, .. scope, "--"], cancellation)
                .ConfigureAwait(false);
            return GitFileListParser.Numstat(result.Text);
        }
        catch (GitException)
        {
            return [];
        }
    }

    // shortcut: files past the limits show no count, raise them if large untracked folders need totals.
    List<(string, GitLines)> CountUntracked(GitStatus status, CancellationToken cancellation)
    {
        List<(string, GitLines)> counts = [];
        foreach (var change in status.In(GitArea.Untracked).Take(MaxCountedFiles))
        {
            cancellation.ThrowIfCancellationRequested();
            if (CountLines(Path.Combine(Root, change.Path)) is { } lines)
            {
                counts.Add((change.Path, new GitLines(lines, 0)));
            }
        }

        return counts;
    }

    static int? CountLines(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= MaxCountedBytes })
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path).AsSpan();
            return bytes[..Math.Min(bytes.Length, BinaryProbe)].Contains((byte)0) ? null
                : bytes.Count((byte)'\n') + (bytes.Length > 0 && bytes[^1] != '\n' ? 1 : 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Parses the NUL-separated file lists of <c>--numstat</c> and <c>--raw</c>, which never quote a path.</summary>
public static class GitFileListParser
{
    /// <summary>Reads <c>git diff --numstat -z</c>.</summary>
    /// <param name="output">The output.</param>
    /// <returns>The counts by new path, without binary files.</returns>
    public static Dictionary<string, GitLines> Numstat(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        Dictionary<string, GitLines> counts = new(StringComparer.Ordinal);
        var fields = output.Split('\0');
        for (var index = 0; index < fields.Length; index++)
        {
            Count(fields, ref index, counts);
        }

        return counts;
    }

    /// <summary>Reads <c>git show --raw --numstat -z</c> of one commit.</summary>
    /// <param name="output">The output.</param>
    /// <returns>The changed files.</returns>
    public static IReadOnlyList<GitCommitFile> CommitFiles(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        List<GitCommitFile> files = [];
        Dictionary<string, GitLines> counts = new(StringComparer.Ordinal);
        var fields = output.Split('\0');
        for (var index = 0; index < fields.Length; index++)
        {
            if (!fields[index].StartsWith(':'))
            {
                Count(fields, ref index, counts);
                continue;
            }

            // ":mode mode id id X[score]", then the path, or the old and the new path of a rename or copy.
            var letter = fields[index].Split(' ')[^1] is { Length: > 0 } status ? status[0] : 'M';
            var original = letter is 'R' or 'C' && index + 1 < fields.Length ? fields[++index] : null;
            if (index + 1 < fields.Length)
            {
                files.Add(new GitCommitFile(fields[++index], original,
                    GitStatusParser.Kind(letter) ?? GitChangeKind.Modified, null));
            }
        }

        return [.. files.Select(file => counts.TryGetValue(file.Path, out var lines) ? file with { Lines = lines } : file)];
    }

    // "added<TAB>removed<TAB>path"; a rename leaves the path empty and gives the old and new one in the next fields.
    static void Count(string[] fields, ref int index, Dictionary<string, GitLines> counts)
    {
        var parts = fields[index].Split('\t', 3);
        if (parts.Length != 3)
        {
            return;
        }

        var path = parts[2];
        if (path.Length == 0)
        {
            index += 2;
            path = index < fields.Length ? fields[index] : string.Empty;
        }

        if (path.Length > 0 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var added)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var removed))
        {
            counts[path] = new GitLines(added, removed);
        }
    }
}
