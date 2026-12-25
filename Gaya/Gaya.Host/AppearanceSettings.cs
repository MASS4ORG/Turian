namespace Gaya.Host;

/// <summary>How the tab strip above docked panels is painted.</summary>
public enum PanelTabStyle
{
    /// <summary>A filled strip the color of the panel.</summary>
    Filled,

    /// <summary>The window shows through the strip and the selected tab joins its panel.</summary>
    Transparent,
}

/// <summary>The workbench's look, color theme, icon theme, interface scale and desktop window decorations.</summary>
[EditorSetting("Appearance", Id = PageId, Description = "Look, theme, icons, interface size and window decorations.")]
public sealed class AppearanceSettings
{
    int textSize = 12;

    /// <summary>The id of the appearance page in the settings API.</summary>
    public const string PageId = "gaya.appearance";

    /// <summary>The id of the committed color theme; names stored by older versions are still recognized.</summary>
    [EditorSetting("Theme", Description = "Colors used throughout the workbench.")]
    [ValueDropdown(nameof(ColorThemes))]
    [InlineButton(nameof(BrowseColorThemes), "Browse…", ShowIf = nameof(CanBrowse))]
    public string Theme { get; set; } = ThemeCatalog.DefaultColorTheme;

    /// <summary>The id of the committed look, which shapes every control independently of the colors.</summary>
    [EditorSetting("Look", Description = "Shape, borders and motion of controls. Choosing one applies its suggested theme.")]
    [ValueDropdown(nameof(Looks))]
    [InlineButton(nameof(BrowseLooks), "Browse…", ShowIf = nameof(CanBrowse))]
    [OnValueChanged(nameof(PairTheme))]
    public string Look { get; set; } = ThemeCatalog.DefaultLook;

    /// <summary>The id of the committed icon theme.</summary>
    [EditorSetting("Icons", Description = "The icon set used throughout the workbench.")]
    [ValueDropdown(nameof(IconThemes))]
    [InlineButton(nameof(BrowseIconThemes), "Browse…", ShowIf = nameof(CanBrowse))]
    public string IconTheme { get; set; } = ThemeCatalog.DefaultIconTheme;

    /// <summary>The workbench's base text size in points.</summary>
    [EditorSetting("Text Size", Description = "Base interface text size in points.")]
    [Range(9, 24)]
    public int TextSize
    {
        get => textSize;
        set => textSize = value is < 9 or > 24 ? 12 : value;
    }

    /// <summary>Multiplies the measured sizes of rows, tabs, buttons and toolbars.</summary>
    [EditorSetting("Zoom", Description = "Scales button, row and tab heights.")]
    [Range(0.6f, 2f)]
    public float Zoom { get; set; } = 1f;

    /// <summary>Whether the operating system supplies the title bar and window buttons.</summary>
    [EditorSetting("Native Title Bar",
        Description = "Use operating system decorations. Disable for application window controls and dragging.")]
    public bool NativeTitlebar { get; set; }

    /// <summary>How the tab strip above docked panels is painted.</summary>
    [EditorSetting("Panel tabs", Description = "Filled tab strips, or transparent ones with the tab joined to its panel.")]
    public PanelTabStyle PanelTabs { get; set; } = PanelTabStyle.Transparent;

    /// <summary>The themes the dropdowns offer; set by the panel that draws the page.</summary>
    internal IThemeService? Themes { get; set; }

    /// <summary>Lists the installable bricks of a theme category; null hides the Browse buttons.</summary>
    internal Action<string>? Browse { get; set; }

    bool CanBrowse => Browse is not null;

    IEnumerable<ValueOption<string>> ColorThemes => Options(Themes?.ColorThemes, Theme);

    IEnumerable<ValueOption<string>> Looks => Options(Themes?.Looks, Look);

    IEnumerable<ValueOption<string>> IconThemes => Options(Themes?.IconThemes, IconTheme);

    // Ids stored in another casing still select their theme.
    static IEnumerable<ValueOption<string>> Options(IReadOnlyList<ThemeInfo>? themes, string current) =>
        (themes ?? []).Select(theme => new ValueOption<string>(theme.Name,
            string.Equals(theme.Id, current, StringComparison.OrdinalIgnoreCase) ? current : theme.Id));

    void BrowseColorThemes() => Browse?.Invoke(ThemeCategories.ColorTheme);

    void BrowseLooks() => Browse?.Invoke(ThemeCategories.Look);

    void BrowseIconThemes() => Browse?.Invoke(ThemeCategories.IconTheme);

    void PairTheme()
    {
        if (Themes?.DefaultColorThemeFor(Look) is { } paired)
        {
            Theme = paired;
        }
    }

    /// <summary>Registers the shared page, restoring preferences from an optional application-owned page.</summary>
    /// <param name="settings">The registry and storage used by the workbench.</param>
    /// <param name="previousPageId">The application's former appearance page id, when migrating preferences.</param>
    /// <returns>The shared appearance settings object.</returns>
    public static AppearanceSettings Register(EditorSettings settings, string? previousPageId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Pages.FirstOrDefault(static page => page.Id == PageId)?.Target is AppearanceSettings existing)
        {
            return existing;
        }

        var appearance = new AppearanceSettings();
        var page = new SettingsPageDescriptor(appearance);
        if (previousPageId is not null)
        {
            settings.RestoreUserPage(page, previousPageId);
        }

        settings.RestoreUserPage(page, "gaya.window");
        settings.RegisterPage(page);
        return appearance;
    }
}
