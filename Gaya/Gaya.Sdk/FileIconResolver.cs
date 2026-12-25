namespace Gaya.Sdk;

/// <summary>The ids the file icon lookup falls back to when a theme assigns nothing.</summary>
public static class FileIconIds
{
    /// <summary>The icon of a closed folder.</summary>
    public const string Folder = Icons.AssetFolder;

    /// <summary>The icon of an open folder.</summary>
    public const string FolderOpen = "asset.folder-open";

    /// <summary>The icon of a file of no known kind.</summary>
    public const string File = Icons.AssetFile;
}

/// <summary>
/// Picks the icon id for a file or folder the way a VS Code file icon theme does. A file tries its exact name, then its
/// extensions from the longest suffix to the shortest, then its language, then the default file icon. A folder tries
/// its name, then the root folder icon when it is the workspace root, then the default folder icon; an open folder
/// prefers the open variant at each step. Names are matched without regard to case.
/// </summary>
/// <param name="associations">The associations to look names up in.</param>
public sealed class FileIconResolver(FileIconAssociations associations)
{
    /// <summary>The associations this resolver reads.</summary>
    public FileIconAssociations Associations { get; } =
        associations ?? throw new ArgumentNullException(nameof(associations));

    /// <summary>Finds the icon id of a file.</summary>
    /// <param name="fileName">The file name; a folder path in front of it is ignored.</param>
    /// <returns>An icon id, never empty.</returns>
    public string ForFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = Path.GetFileName(fileName);
        if (Associations.FileNames.TryGetValue(name, out var byName))
        {
            return byName;
        }

        foreach (var suffix in Suffixes(name))
        {
            if (Associations.FileExtensions.TryGetValue(suffix, out var byExtension))
            {
                return byExtension;
            }
        }

        if (FileLanguages.IdOf(name) is { } language
            && Associations.LanguageIds.TryGetValue(language, out var byLanguage))
        {
            return byLanguage;
        }
        return Associations.File ?? FileIconIds.File;
    }

    /// <summary>Finds the icon id of a folder.</summary>
    /// <param name="folderName">The folder's own name, not its path.</param>
    /// <param name="expanded">Whether the folder is open in the tree.</param>
    /// <param name="isRoot">Whether the folder is the workspace root.</param>
    /// <returns>An icon id, never empty.</returns>
    public string ForFolder(string folderName, bool expanded = false, bool isRoot = false)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        var name = folderName.Trim();
        if (expanded && Associations.FolderNamesExpanded.TryGetValue(name, out var open))
        {
            return open;
        }

        if (Associations.FolderNames.TryGetValue(name, out var closed))
        {
            return closed;
        }

        if (isRoot && (expanded ? Associations.RootFolderExpanded ?? Associations.RootFolder : Associations.RootFolder)
            is { } root)
        {
            return root;
        }

        return expanded
            ? Associations.FolderExpanded ?? Associations.Folder ?? FileIconIds.FolderOpen
            : Associations.Folder ?? FileIconIds.Folder;
    }

    /// <summary>
    /// The extensions of a file name, longest first: <c>a.d.ts</c> gives <c>d.ts</c> and <c>ts</c>, and a leading dot
    /// counts, so <c>.gitignore</c> gives <c>gitignore</c>.
    /// </summary>
    /// <param name="name">A file name without folders.</param>
    internal static IEnumerable<string> Suffixes(string name)
    {
        for (var dot = name.IndexOf('.'); dot >= 0 && dot < name.Length - 1; dot = name.IndexOf('.', dot + 1))
        {
            yield return name[(dot + 1)..];
        }
    }
}
