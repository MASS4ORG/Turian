namespace Gaya.Host;

/// <summary>
/// The user's own file and folder icons: exact file names, extensions and folder names mapped to icon ids. They apply
/// above the icon theme, so a mapping here beats the theme's entry for the same name.
/// </summary>
[EditorSetting("Appearance/File Icons", Id = PageId,
    Description = "Icon ids for file names, extensions and folder names, applied above the icon theme.")]
public sealed class FileIconSettings
{
    /// <summary>The id of the file icon page in the settings API.</summary>
    public const string PageId = "gaya.file-icons";

    /// <summary>The setting that maps exact file names, such as <c>Jenkinsfile</c>, to icon ids.</summary>
    public const string FileNamesMember = nameof(FileNames);

    /// <summary>The setting that maps extensions, such as <c>cs</c> or <c>d.ts</c>, to icon ids.</summary>
    public const string FileExtensionsMember = nameof(FileExtensions);

    /// <summary>The setting that maps folder names, such as <c>Source</c>, to icon ids.</summary>
    public const string FolderNamesMember = nameof(FolderNames);

    /// <summary>Exact file name to the id of its icon; the name is matched without regard to case.</summary>
    [EditorSetting("File Names", Description = "Icon id for an exact file name, such as Jenkinsfile.")]
    public Dictionary<string, string> FileNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>File extension to the id of its icon; a key may hold dots, such as <c>d.ts</c>.</summary>
    [EditorSetting("File Extensions", Description = "Icon id for an extension, such as cs or d.ts.")]
    public Dictionary<string, string> FileExtensions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folder name to the id of its icon.</summary>
    [EditorSetting("Folder Names", Description = "Icon id for a folder name, such as Source.")]
    public Dictionary<string, string> FolderNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Chooses file and folder icon ids from the icon theme on screen with the user's overrides above it. The overrides of
/// the user, workspace and personal scopes are merged per name, the higher scope winning.
/// </summary>
public sealed class FileIconService : IFileIcons, IDisposable
{
    readonly ThemeService themes;
    readonly IEditorSettings? settings;
    FileIconResolver? resolver;
    int version;

    /// <summary>Registers the override page and follows theme and settings changes.</summary>
    /// <param name="themes">Supplies the active icon theme's associations.</param>
    /// <param name="settings">Stores the overrides; without it there are none.</param>
    public FileIconService(ThemeService themes, IEditorSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(themes);
        this.themes = themes;
        this.settings = settings;
        settings?.Register(new FileIconSettings());
        themes.Changed += Invalidate;
        if (settings is not null)
        {
            settings.Changed += Invalidate;
        }
    }

    /// <inheritdoc />
    public int Version => Volatile.Read(ref version);

    /// <inheritdoc />
    public string ForFile(string fileName) => Current.ForFile(fileName);

    /// <inheritdoc />
    public string ForFolder(string folderName, bool expanded = false, bool isRoot = false) =>
        Current.ForFolder(folderName, expanded, isRoot);

    FileIconResolver Current => resolver ??= Build();

    /// <inheritdoc />
    public void Dispose()
    {
        themes.Changed -= Invalidate;
        if (settings is not null)
        {
            settings.Changed -= Invalidate;
        }
    }

    void Invalidate()
    {
        resolver = null;
        Interlocked.Increment(ref version);
    }

    FileIconResolver Build()
    {
        var overrides = FileIconAssociations.FromMaps(Layered(FileIconSettings.FileNamesMember),
            Layered(FileIconSettings.FileExtensionsMember), Layered(FileIconSettings.FolderNamesMember));
        return new FileIconResolver(themes.FileIcons.Overlay(overrides));
    }

    Dictionary<string, string> Layered(string member)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings is null)
        {
            return merged;
        }

        foreach (var scope in settings.ScopesHolding(FileIconSettings.PageId, member))
        {
            if (settings.TryRead(FileIconSettings.PageId, member, scope, out var value)
                && value is IEnumerable<KeyValuePair<string, string>> entries)
            {
                Add(merged, entries);
            }
        }
        return merged;
    }

    static void Add(Dictionary<string, string> merged, IEnumerable<KeyValuePair<string, string>> entries)
    {
        foreach (var (name, icon) in entries)
        {
            merged[name] = icon;
        }
    }
}
