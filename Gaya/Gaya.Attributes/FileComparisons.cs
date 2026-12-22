namespace Gaya.Sdk;

/// <summary>Two versions of one file that a diff document shows, such as the committed and the current one.</summary>
public interface IFileComparison
{
    /// <summary>Identifies the comparison; opening an equal id shows the tab that is already open.</summary>
    string Id { get; }

    /// <summary>The name shown in the tab.</summary>
    string Title { get; }

    /// <summary>The absolute path of the newer version's file, which need not exist.</summary>
    string Path { get; }

    /// <summary>Where the newer version is, which decides what a diff document lets the user do with it.</summary>
    ComparedVersion Newer => ComparedVersion.Fixed;

    /// <summary>Raised from any thread when either version may have changed.</summary>
    event Action? Changed;

    /// <summary>Reads both versions.</summary>
    /// <param name="cancellation">Stops the read.</param>
    /// <returns>The content of both versions; an unreadable version throws with a message for the user.</returns>
    Task<FileVersions> ReadAsync(CancellationToken cancellation);
}

/// <summary>Where the newer version of an <see cref="IFileComparison"/> is.</summary>
public enum ComparedVersion
{
    /// <summary>In a commit, which cannot change.</summary>
    Fixed,

    /// <summary>In the staging area, so its changes can be unstaged.</summary>
    Staged,

    /// <summary>In the file on disk, so it can be edited and its changes staged.</summary>
    WorkingFile,
}

/// <summary>The raw content of both sides of an <see cref="IFileComparison"/>.</summary>
/// <param name="Before">The older version's bytes, or null when the file did not exist.</param>
/// <param name="After">The newer version's bytes, or null when the file no longer exists.</param>
public sealed record FileVersions(byte[]? Before, byte[]? After);

/// <summary>Optional companion of <see cref="IWorkspaceDocumentKind"/> for a kind that can also show a diff.</summary>
public interface IDiffDocumentKind
{
    /// <summary>Opens a document that compares two versions of a file and may edit the working file.</summary>
    /// <param name="comparison">The versions to compare.</param>
    /// <param name="context">The compared file, the id the document reports and where it records its edits.</param>
    /// <returns>A new document without a source path, as it is not the only editor of its file.</returns>
    IWorkspaceDocument OpenDiff(IFileComparison comparison, DocumentOpenContext context);
}

/// <summary>Opens file comparisons as document tabs of the host.</summary>
public interface IDiffOpener
{
    /// <summary>Shows a comparison in a tab, or activates the tab that already shows it.</summary>
    /// <param name="comparison">The versions to compare.</param>
    /// <param name="keep">Whether the tab stays open when the next comparison opens;
    /// otherwise that one replaces it unless it was edited.</param>
    /// <returns>False when no installed document kind shows diffs or it failed to open.</returns>
    bool OpenDiff(IFileComparison comparison, bool keep = true);
}

/// <summary>Reads the committed content of files, so an editor can mark the lines that differ from it.</summary>
public interface ICommittedFiles
{
    /// <summary>Raised from any thread when committed content may have changed, such as after a commit.</summary>
    event Action? Changed;

    /// <summary>Reads a file as the last commit holds it.</summary>
    /// <param name="path">Absolute path of the file.</param>
    /// <param name="cancellation">Stops the read.</param>
    /// <returns>The bytes, or null when the last commit does not hold the file.</returns>
    Task<byte[]?> ReadAsync(string path, CancellationToken cancellation);
}

/// <summary>Reads and writes the staged content of files, so an editor can stage a part of a file's changes.</summary>
public interface IStagedFiles
{
    /// <summary>Reads a file as the staging area holds it.</summary>
    /// <param name="path">Absolute path of the file.</param>
    /// <param name="cancellation">Stops the read.</param>
    /// <returns>The bytes, or null when the staging area does not hold the file.</returns>
    Task<byte[]?> ReadStagedAsync(string path, CancellationToken cancellation);

    /// <summary>Replaces the staged content of a file without touching the file on disk.</summary>
    /// <param name="path">Absolute path of the file.</param>
    /// <param name="content">The new content, or null to take the file out of the staging area.</param>
    /// <param name="cancellation">Stops the write.</param>
    /// <returns>Completes when the content is staged; a failure throws with a message for the user.</returns>
    Task WriteStagedAsync(string path, byte[]? content, CancellationToken cancellation);
}

/// <summary>The ids of comparison documents.</summary>
public static class DiffDocuments
{
    /// <summary>The prefix of the id of a document that shows a comparison.</summary>
    public const string IdPrefix = "diff:";

    /// <summary>Whether a document compares two versions of a file.</summary>
    /// <param name="documentId">The document's id.</param>
    public static bool IsDiff(string documentId)
    {
        ArgumentNullException.ThrowIfNull(documentId);
        return documentId.StartsWith(IdPrefix, StringComparison.Ordinal);
    }

    /// <summary>The document id of a comparison.</summary>
    /// <param name="comparison">The comparison.</param>
    /// <returns>The prefix and the comparison's id.</returns>
    public static string IdFor(IFileComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        return IdPrefix + comparison.Id;
    }
}
