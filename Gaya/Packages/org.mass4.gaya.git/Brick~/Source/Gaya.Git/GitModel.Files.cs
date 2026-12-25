using System.Globalization;

namespace Gaya.Git;

/// <summary>
/// What the model offers to editors: comparisons of a file's versions, its committed and staged content, and the list of
/// files that are not ignored.
/// </summary>
public sealed partial class GitModel : ICommittedFiles, IStagedFiles, IWorkspaceFiles
{
    /// <summary>Raised from any thread after a status was read, when files and committed content may have changed.</summary>
    public event Action? StatusRead;

    event Action? ICommittedFiles.Changed
    {
        add => StatusRead += value;
        remove => StatusRead -= value;
    }

    /// <summary>The comparison a target stands for, for a host that shows it as a document.</summary>
    /// <param name="target">The versions to compare.</param>
    /// <returns>The comparison, or null when no repository is open or the path leaves it.</returns>
    public IFileComparison? Compare(GitDiffTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        lock (gate)
        {
            return client is { } current && AbsolutePath(target.Path) is { } path
                ? new Comparison(this, current, target, path) : null;
        }
    }

    /// <inheritdoc />
    Task<byte[]?> ICommittedFiles.ReadAsync(string path, CancellationToken cancellation) =>
        ReadAsync(path, (current, relative) => current.CommittedAsync(relative, cancellation));

    /// <inheritdoc />
    public Task<byte[]?> ReadStagedAsync(string path, CancellationToken cancellation = default) =>
        ReadAsync(path, (current, relative) => current.StagedAsync(relative, cancellation));

    /// <inheritdoc />
    public async Task WriteStagedAsync(string path, byte[]? content, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Locate(path) is not { } file)
        {
            throw new GitException(L("The file is not in the open repository."));
        }

        var outcome = await OperateAsync(L("Staging…"), file.Client.Root, async (current, _, token) =>
        {
            await current.StageContentAsync(file.Path, content, token).ConfigureAwait(false);
            return string.Empty;
        }).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            throw new GitException(outcome.Message);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken cancellation = default)
    {
        try
        {
            // An ignored folder has no files as far as git knows, which is no reason to hide them all.
            return Locate(folder) is { } found
                && await found.Client.FilesAsync(found.Path, cancellation).ConfigureAwait(false) is { Count: > 0 } files
                    ? files : null;
        }
        catch (GitException)
        {
            return null;
        }
    }

    async Task<byte[]?> ReadAsync(string path, Func<GitClient, string, Task<byte[]?>> read)
    {
        try
        {
            return Locate(path) is { } file ? await read(file.Client, file.Path).ConfigureAwait(false) : null;
        }
        catch (GitException)
        {
            return null;
        }
    }

    // The open repository and the path relative to it, or null when the file is outside.
    (GitClient Client, string Path)? Locate(string path)
    {
        GitClient? current;
        lock (gate)
        {
            current = client;
        }

        if (current is null)
        {
            return null;
        }

        var relative = Path.GetRelativePath(current.Root, path).Replace('\\', '/');
        return relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null : (current, relative);
    }

    // A tab can outlive the workspace, so it keeps the client of the repository it was opened for.
    sealed class Comparison(GitModel model, GitClient client, GitDiffTarget target, string path) : IFileComparison
    {
        public string Id => $"{client.Root}|{target.Source}|{target.Commit}|{target.Path}";

        public string Path => path;

        public string Title
        {
            get
            {
                var name = System.IO.Path.GetFileName(target.Path);
                return target.Source switch
                {
                    GitDiffSource.Staged => string.Format(CultureInfo.CurrentCulture, L("{0} (staged)"), name),
                    GitDiffSource.Unstaged => string.Format(CultureInfo.CurrentCulture, L("{0} (unstaged)"), name),
                    GitDiffSource.Commit => $"{name} ({target.Commit![..Math.Min(8, target.Commit!.Length)]})",
                    _ => name,
                };
            }
        }

        public ComparedVersion Newer => target.Source switch
        {
            GitDiffSource.Commit => ComparedVersion.Fixed,
            GitDiffSource.Staged => ComparedVersion.Staged,
            _ => ComparedVersion.WorkingFile,
        };

        // The versions a commit holds never change.
        public event Action? Changed
        {
            add
            {
                if (target.Source != GitDiffSource.Commit)
                {
                    model.StatusRead += value;
                }
            }
            remove => model.StatusRead -= value;
        }

        public Task<FileVersions> ReadAsync(CancellationToken cancellation) =>
            client.VersionsAsync(target, cancellation);
    }
}
