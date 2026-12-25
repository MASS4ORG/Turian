namespace Gaya.Host;

public sealed partial class ThemeCatalog
{
    /// <summary>
    /// The <c>@const</c> an icon theme sets to name a JSON file of file and folder associations, relative to the sheet:
    /// <c>@const icon-associations = "my-icons.json";</c>.
    /// </summary>
    public const string AssociationsConstant = "icon-associations";

    /// <summary>
    /// Reads the file and folder associations an icon theme declares through <see cref="AssociationsConstant"/>. The
    /// file sits beside a user or brick sheet and inside the host for a built-in one; a sheet registered from code
    /// has none.
    /// </summary>
    /// <param name="id">The icon theme's id.</param>
    /// <returns>The associations, or <c>null</c> when the theme declares none or its file cannot be read.</returns>
    public FileIconAssociations? LoadFileIcons(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!byImportId.TryGetValue(Find(id)?.Id ?? id, out var entry) || entry.Info is not { } info)
        {
            return null;
        }

        var (_, constants) = Describe(entry.Text, info.Origin, info.Path);
        if (!constants.TryGetValue(AssociationsConstant, out var name) || name.Length == 0)
        {
            return null;
        }

        try
        {
            return FileIconAssociations.Parse(ReadAssociations(info, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or ArgumentException or InvalidOperationException)
        {
            log.LogWarning(ex, "File icon associations {Name} of icon theme {Id} could not be read", name, info.Id);
            return null;
        }
    }

    static string ReadAssociations(ThemeInfo info, string name)
    {
        if (info.Origin == ThemeOrigin.BuiltIn)
        {
            using var stream = typeof(ThemeCatalog).Assembly.GetManifestResourceStream(ResourcePrefix + name)
                               ?? throw new FileNotFoundException("Embedded associations are missing.", name);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        if (info.Path is null)
        {
            throw new InvalidOperationException("A sheet without a file cannot name an associations file.");
        }

        var folder = Path.GetFullPath(Path.GetDirectoryName(info.Path)!);
        var path = Path.GetFullPath(Path.Combine(folder, name));
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The associations file must be inside the sheet's folder.", nameof(name));
        }

        return File.ReadAllText(path);
    }
}
