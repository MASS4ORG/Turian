namespace Gaya.Host;

public sealed partial class ThemeService
{
    /// <summary>
    /// The file and folder icon associations of the icon theme on screen: the built-in fallback theme's, with the
    /// shown theme's own entries layered above, so a theme that declares none keeps the fallback's.
    /// </summary>
    public FileIconAssociations FileIcons { get; private set; } = FileIconAssociations.Empty;

    FileIconAssociations FileIconsOf(ThemeInfo? iconInfo)
    {
        var associations = Catalog.LoadFileIcons(ThemeCatalog.FallbackIconTheme) ?? FileIconAssociations.Empty;
        if (iconInfo is not null && iconInfo.Id != ThemeCatalog.FallbackIconTheme
            && Catalog.LoadFileIcons(iconInfo.Id) is { } own)
        {
            associations = associations.Overlay(own);
        }
        return associations;
    }
}
