namespace Gaya;

/// <summary>
/// Lists the files worth looking at in a folder, such as those source control does not ignore. Optional: without one, a
/// caller walks the folder itself.
/// </summary>
public interface IWorkspaceFiles
{
    /// <summary>Lists the files at any depth below a folder.</summary>
    /// <param name="folder">Absolute path of the folder.</param>
    /// <param name="cancellation">Stops the listing.</param>
    /// <returns>
    /// Absolute paths, some possibly gone from disk and a nested repository as its folder; or null when this source
    /// does not know the folder.
    /// </returns>
    Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken cancellation);
}
