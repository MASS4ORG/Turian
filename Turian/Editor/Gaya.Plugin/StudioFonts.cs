namespace Gaya.Plugin.Turian;

/// <summary>
/// The one place Studio adds fallback font families to a GUI. A fallback follows the UI face in the glyph chain, so
/// text the Latin face cannot draw (CJK today, language-pack fonts later) resolves to it instead of a missing-glyph box.
/// </summary>
[PublicAPI]
public sealed class StudioFonts : IDisposable
{
    /// <summary>The family of the Japanese face in the built-in CJK font pack.</summary>
    public const string JapaneseFamily = "Studio CJK Japanese";

    /// <summary>The family of the Simplified Chinese face in the built-in CJK font pack.</summary>
    public const string SimplifiedChineseFamily = "Studio CJK Simplified";

    const string CjkPack = "org.mass4.turian.cjk-fonts";
    const string JapaneseFile = "studio-cjk-ja.otf";
    const string SimplifiedChineseFile = "studio-cjk-zh-Hans.otf";

    readonly Gui gui;
    readonly string baseFamily;
    readonly List<string> families;
    IShellLocalization? localization;

    /// <summary>Starts from the GUI's current UI font, which must already be configured.</summary>
    /// <param name="gui">The GUI whose UI text gains fallbacks.</param>
    public StudioFonts(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        this.gui = gui;
        baseFamily = gui.Fonts.ResolveRole(FontRole.Ui)?.FamilyName
                     ?? throw new InvalidOperationException("The GUI has no UI font to add fallbacks to.");
        families = [baseFamily];
    }

    /// <summary>Registers a font and puts its family after every family already in the UI chain.</summary>
    /// <param name="family">The family name; adding the same name again replaces its font without repeating it.</param>
    /// <param name="font">The font file, read from its current position and left open.</param>
    public void AddFallback(string family, Stream font)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentNullException.ThrowIfNull(font);
        if (family.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("A family name cannot contain a quote.", nameof(family));
        }

        gui.Fonts.RegisterStream(family, font);
        if (!families.Contains(family, StringComparer.OrdinalIgnoreCase))
        {
            families.Add(family);
        }

        gui.Fonts.SetRole(FontRole.Ui, string.Join(", ", families.Select(static name => $"\"{name}\"")));
    }

    /// <summary>Registers both regional faces from Turian's built-in CJK font-pack brick.</summary>
    public void AddBuiltinCjk()
    {
        if (!TryAddBuiltinCjk(out var problem))
        {
            throw new InvalidOperationException(problem);
        }
    }

    /// <summary>Loads the built-in font pack without preventing Studio startup if a face is missing or unreadable.</summary>
    /// <param name="problem">The file or font error, or <c>null</c> when both faces loaded.</param>
    /// <returns><c>true</c> when both regional faces are ready.</returns>
    public bool TryAddBuiltinCjk(out string? problem) => TryAddBuiltinCjk(ProjectPackages.BuiltinDirectory, out problem);

    internal bool TryAddBuiltinCjk(string builtinDirectory, out string? problem)
    {
        try
        {
            using (var japanese = ReadBuiltinCjk(builtinDirectory, "ja"))
            {
                AddFallback(JapaneseFamily, japanese);
            }

            using (var chinese = ReadBuiltinCjk(builtinDirectory, "zh-Hans"))
            {
                AddFallback(SimplifiedChineseFamily, chinese);
            }

            if (localization is not null)
            {
                SetLocale(localization.ActiveLocale);
            }

            problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            problem = ex.Message;
            return false;
        }
    }

    /// <summary>Follows the Studio language so shared Hanzi use that locale's regional glyph forms.</summary>
    /// <param name="shell">The shell localization service.</param>
    public void FollowLocalization(IShellLocalization shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (localization is not null)
        {
            localization.LocaleChanged -= SetLocale;
        }

        localization = shell;
        localization.LocaleChanged += SetLocale;
        SetLocale(localization.ActiveLocale);
    }

    /// <summary>Opens the face for a locale from the built-in font-pack brick.</summary>
    /// <param name="locale">The locale whose CJK face to open.</param>
    internal static FileStream ReadBuiltinCjk(string locale)
        => ReadBuiltinCjk(ProjectPackages.BuiltinDirectory, locale);

    internal static FileStream ReadBuiltinCjk(string builtinDirectory, string locale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(builtinDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        var file = FamilyForLocale(locale) == SimplifiedChineseFamily ? SimplifiedChineseFile : JapaneseFile;
        return File.OpenRead(Path.Combine(builtinDirectory, CjkPack, "Themes", file));
    }

    /// <summary>The registered fallback family for a locale; zh-Hans uses simplified regional forms.</summary>
    /// <param name="locale">A BCP-47 locale.</param>
    public static string FamilyForLocale(string locale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        return locale.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase)
               || locale.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase)
            ? SimplifiedChineseFamily
            : JapaneseFamily;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (localization is not null)
        {
            localization.LocaleChanged -= SetLocale;
            localization = null;
        }
    }

    internal void SetLocale(string locale)
    {
        var regional = FamilyForLocale(locale);
        if (families.Count == 1)
        {
            gui.Fonts.SetRole(FontRole.Ui, $"\"{baseFamily}\"");
            return;
        }

        if (!families.Contains(regional, StringComparer.OrdinalIgnoreCase))
        {
            regional = families.Skip(1).FirstOrDefault() ?? regional;
        }

        var chain = new[] { baseFamily, regional }
            .Concat(families.Skip(1).Where(name => !name.Equals(regional, StringComparison.OrdinalIgnoreCase)));
        gui.Fonts.SetRole(FontRole.Ui, string.Join(", ", chain.Select(static name => $"\"{name}\"")));
    }
}
