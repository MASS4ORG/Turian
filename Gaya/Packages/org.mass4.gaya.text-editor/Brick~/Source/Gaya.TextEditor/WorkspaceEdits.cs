namespace Gaya.TextEditor;

/// <summary>A replacement in a file's text: a range of zero-based lines and UTF-16 characters, and what replaces it.
/// A character past the end of its line means the end of the line.</summary>
/// <param name="StartLine">The line the range starts on.</param>
/// <param name="StartCharacter">The character the range starts at.</param>
/// <param name="EndLine">The line the range ends on.</param>
/// <param name="EndCharacter">The character the range ends at, excluded.</param>
/// <param name="NewText">The text put in its place.</param>
public sealed record RangeEdit(int StartLine, int StartCharacter, int EndLine, int EndCharacter, string NewText);

/// <summary>One step of a workspace edit, on one file.</summary>
/// <param name="Path">The absolute path of the file.</param>
public abstract record WorkspaceChange(string Path);

/// <summary>Replacements in the text of one file.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Version">The version of the open document the ranges were made for, or null when the author did not
/// say; a version that is not the open document's makes the whole edit fail.</param>
/// <param name="Edits">The replacements, none overlapping.</param>
public sealed record FileEditsChange(string Path, int? Version, IReadOnlyList<RangeEdit> Edits)
    : WorkspaceChange(Path);

/// <summary>Creates an empty file; edits to the same file may follow.</summary>
/// <param name="Path">The absolute path of the new file.</param>
/// <param name="Overwrite">Whether an existing file may be replaced, which the applier refuses.</param>
/// <param name="IgnoreIfExists">Whether an existing file is left as it is instead of failing the edit.</param>
public sealed record CreateFileChange(string Path, bool Overwrite = false, bool IgnoreIfExists = false)
    : WorkspaceChange(Path);

/// <summary>A change the applier cannot make, such as renaming or deleting a file; it fails the whole edit.</summary>
/// <param name="Path">The path or URI the change names.</param>
/// <param name="Description">What was asked, such as <c>Renaming a file</c>.</param>
public sealed record UnsupportedChange(string Path, string Description) : WorkspaceChange(Path);

/// <summary>Changes to apply together: all of them or none.</summary>
/// <param name="Changes">The steps, in order.</param>
/// <param name="Label">What the undo step of each changed open document is called.</param>
public sealed record WorkspaceEditRequest(IReadOnlyList<WorkspaceChange> Changes, string Label);

/// <summary>A file the applier wrote to disk because no document had it open.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Created">Whether the edit created the file, instead of changing an existing one.</param>
public sealed record WrittenFile(string Path, bool Created);

/// <summary>What became of a workspace edit.</summary>
/// <param name="Applied">Whether every change was made.</param>
/// <param name="FailureReason">Why nothing was changed, when it was not applied.</param>
/// <param name="FailedChange">The index of the change that made it fail, when one did.</param>
/// <param name="FilesChanged">How many files were changed or created.</param>
/// <param name="WrittenFiles">The files that were not open and were written or created, which no open document
/// reports.</param>
public sealed record WorkspaceEditResult(
    bool Applied, string? FailureReason = null, int? FailedChange = null, int FilesChanged = 0,
    IReadOnlyList<WrittenFile>? WrittenFiles = null)
{
    /// <summary>A result for an edit that was refused before anything was written.</summary>
    public static WorkspaceEditResult Failed(string reason, int? change = null) => new(false, reason, change);
}

/// <summary>Applies the edits that a refactoring produces, which may span many files.</summary>
public interface IWorkspaceEditApplier
{
    /// <summary>Applies the changes as a unit: the open documents change as one undo step each, the others are
    /// written back. It completes on the next frame, once the changes were validated and made or refused.</summary>
    /// <param name="request">The changes.</param>
    /// <param name="cancellation">Abandons an edit that was not started yet.</param>
    /// <returns>Whether the edit was applied, and why not.</returns>
    Task<WorkspaceEditResult> ApplyAsync(WorkspaceEditRequest request, CancellationToken cancellation = default);
}
