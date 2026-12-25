namespace Gaya.Sdk;

/// <summary>
/// Chooses the icon id of files and folders from the active icon theme and the user's overrides. Draw the id with the
/// styled icon of the same name, which falls back to the theme's default file icon when the theme lacks it.
/// </summary>
public interface IFileIcons
{
    /// <summary>Changes whenever the icon theme or an override changes, so a cached id can be dropped.</summary>
    int Version { get; }

    /// <summary>Finds the icon id of a file.</summary>
    /// <param name="fileName">The file name; a folder path in front of it is ignored.</param>
    /// <returns>An icon id, never empty.</returns>
    string ForFile(string fileName);

    /// <summary>Finds the icon id of a folder.</summary>
    /// <param name="folderName">The folder's own name, not its path.</param>
    /// <param name="expanded">Whether the folder is open in the tree.</param>
    /// <param name="isRoot">Whether the folder is the workspace root.</param>
    /// <returns>An icon id, never empty.</returns>
    string ForFolder(string folderName, bool expanded = false, bool isRoot = false);
}
