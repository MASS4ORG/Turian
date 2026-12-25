namespace Gaya.Sdk;

/// <summary>
/// Optional service naming the files whose open editors hold edits that are not saved. Version control tools use it to
/// warn before an operation rewrites those files on disk; the editors keep their buffers either way.
/// </summary>
public interface IUnsavedDocuments
{
    /// <summary>The absolute paths of the source files with unsaved edits, at the moment of the call.</summary>
    IReadOnlyCollection<string> UnsavedPaths { get; }
}
