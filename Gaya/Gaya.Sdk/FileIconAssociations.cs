using System.Text.Json;

namespace Gaya.Sdk;

/// <summary>
/// The icon ids a file icon theme assigns to files and folders, in the shape of a VS Code file icon theme: exact file
/// names, extensions, language ids and folder names, plus the default icons. Every map is case-insensitive and its
/// values are ids of the icon theme's own <c>icon#id</c> rules.
/// </summary>
public sealed class FileIconAssociations
{
    static readonly IReadOnlyDictionary<string, string> NoEntries =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Associations that assign nothing, so every lookup falls to the built-in default ids.</summary>
    public static FileIconAssociations Empty { get; } = new();

    /// <summary>The icon of a file no rule matches.</summary>
    public string? File { get; init; }

    /// <summary>The icon of a closed folder no rule matches.</summary>
    public string? Folder { get; init; }

    /// <summary>The icon of an open folder no rule matches; the closed one is used when missing.</summary>
    public string? FolderExpanded { get; init; }

    /// <summary>The icon of a closed workspace root folder, ahead of <see cref="Folder"/>.</summary>
    public string? RootFolder { get; init; }

    /// <summary>The icon of an open workspace root folder, ahead of <see cref="FolderExpanded"/>.</summary>
    public string? RootFolderExpanded { get; init; }

    /// <summary>Exact file name to icon id, such as <c>package.json</c>.</summary>
    public IReadOnlyDictionary<string, string> FileNames { get; init; } = NoEntries;

    /// <summary>File name suffix to icon id; a key has no leading dot and may hold dots, such as <c>d.ts</c>.</summary>
    public IReadOnlyDictionary<string, string> FileExtensions { get; init; } = NoEntries;

    /// <summary>Language id (see <see cref="FileLanguages"/>) to icon id.</summary>
    public IReadOnlyDictionary<string, string> LanguageIds { get; init; } = NoEntries;

    /// <summary>Folder name to the icon id of its closed state.</summary>
    public IReadOnlyDictionary<string, string> FolderNames { get; init; } = NoEntries;

    /// <summary>Folder name to the icon id of its open state; <see cref="FolderNames"/> answers when missing.</summary>
    public IReadOnlyDictionary<string, string> FolderNamesExpanded { get; init; } = NoEntries;

    /// <summary>
    /// Reads associations from the JSON a theme names in its <c>icon-associations</c> constant. The members are the
    /// property names of this class in camel case, and unknown members are ignored.
    /// </summary>
    /// <param name="json">The JSON object text.</param>
    /// <returns>The associations.</returns>
    /// <exception cref="JsonException">The text is not a JSON object of strings and string maps.</exception>
    public static FileIconAssociations Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("File icon associations must be a JSON object.");
        }

        var root = document.RootElement;
        return new FileIconAssociations
        {
            File = Text(root, "file"),
            Folder = Text(root, "folder"),
            FolderExpanded = Text(root, "folderExpanded"),
            RootFolder = Text(root, "rootFolder"),
            RootFolderExpanded = Text(root, "rootFolderExpanded"),
            FileNames = Map(root, "fileNames", Normalize),
            FileExtensions = Map(root, "fileExtensions", NormalizeExtension),
            LanguageIds = Map(root, "languageIds", Normalize),
            FolderNames = Map(root, "folderNames", Normalize),
            FolderNamesExpanded = Map(root, "folderNamesExpanded", Normalize),
        };
    }

    /// <summary>Builds the associations the user's settings describe.</summary>
    /// <param name="fileNames">Exact file names.</param>
    /// <param name="fileExtensions">Extensions, written with or without a leading <c>*.</c> or <c>.</c>.</param>
    /// <param name="folderNames">Folder names.</param>
    /// <returns>Associations holding only those maps.</returns>
    public static FileIconAssociations FromMaps(IReadOnlyDictionary<string, string> fileNames,
        IReadOnlyDictionary<string, string> fileExtensions, IReadOnlyDictionary<string, string> folderNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        ArgumentNullException.ThrowIfNull(fileExtensions);
        ArgumentNullException.ThrowIfNull(folderNames);
        return new FileIconAssociations
        {
            FileNames = Normalized(fileNames, Normalize),
            FileExtensions = Normalized(fileExtensions, NormalizeExtension),
            FolderNames = Normalized(folderNames, Normalize),
        };
    }

    /// <summary>
    /// Layers another set of associations above this one: a default or a map entry the other defines replaces this
    /// one's, and everything it leaves out stays.
    /// </summary>
    /// <param name="above">The associations that win.</param>
    /// <returns>The combined associations.</returns>
    public FileIconAssociations Overlay(FileIconAssociations above)
    {
        ArgumentNullException.ThrowIfNull(above);
        return new FileIconAssociations
        {
            File = above.File ?? File,
            Folder = above.Folder ?? Folder,
            FolderExpanded = above.FolderExpanded ?? FolderExpanded,
            RootFolder = above.RootFolder ?? RootFolder,
            RootFolderExpanded = above.RootFolderExpanded ?? RootFolderExpanded,
            FileNames = Merge(FileNames, above.FileNames),
            FileExtensions = Merge(FileExtensions, above.FileExtensions),
            LanguageIds = Merge(LanguageIds, above.LanguageIds),
            FolderNames = Merge(FolderNames, above.FolderNames),
            FolderNamesExpanded = Merge(Without(FolderNamesExpanded, above.FolderNames),
                above.FolderNamesExpanded),
        };
    }

    static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text ? text : null;

    static IReadOnlyDictionary<string, string> Map(JsonElement root, string name, Func<string, string> key)
    {
        if (!root.TryGetProperty(name, out var map) || map.ValueKind != JsonValueKind.Object)
        {
            return NoEntries;
        }

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in map.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 } icon
                && key(entry.Name) is { Length: > 0 } normalized)
            {
                entries[normalized] = icon;
            }
        }
        return entries;
    }

    static IReadOnlyDictionary<string, string> Normalized(IReadOnlyDictionary<string, string> source,
        Func<string, string> key)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, icon) in source)
        {
            if (!string.IsNullOrWhiteSpace(icon) && key(name) is { Length: > 0 } normalized)
            {
                entries[normalized] = icon.Trim();
            }
        }
        return entries;
    }

    /// <summary>
    /// Open-folder entries a layer above replaced for the same name by a closed one, which must win in both states.
    /// </summary>
    static IReadOnlyDictionary<string, string> Without(IReadOnlyDictionary<string, string> expanded,
        IReadOnlyDictionary<string, string> replaced)
    {
        if (replaced.Count == 0 || expanded.Count == 0)
        {
            return expanded;
        }

        return expanded.Where(entry => !replaced.ContainsKey(entry.Key))
            .ToDictionary(static entry => entry.Key, static entry => entry.Value, StringComparer.OrdinalIgnoreCase);
    }

    static IReadOnlyDictionary<string, string> Merge(IReadOnlyDictionary<string, string> below,
        IReadOnlyDictionary<string, string> above)
    {
        if (above.Count == 0)
        {
            return below;
        }

        var merged = new Dictionary<string, string>(below, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, icon) in above)
        {
            merged[name] = icon;
        }
        return merged;
    }

    static string Normalize(string name) => name.Trim();

    static string NormalizeExtension(string name) => name.Trim().TrimStart('*').TrimStart('.');
}
