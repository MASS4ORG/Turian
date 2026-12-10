namespace Gaya.Plugin.Turian;

/// <summary>
/// The studio shell's own language service, kept apart from the game's localization: the editor's
/// labels come from its embedded tables and the project's <c>LocaleService</c> translates the UI
/// documents being edited. Its keys are the authored English shell strings themselves, so
/// <see cref="T(string)"/> needs no key catalog.
/// </summary>
sealed class StudioLocalization : IShellLocalization
{
#if DEBUG
    const bool StrictByDefault = true;
#else
    const bool StrictByDefault = false;
#endif

    // Call sites substitute `{0}`..`{9}` themselves with string.Format, so each placeholder is handed back unchanged.
    static readonly IReadOnlyDictionary<string, object?> Placeholders = Enumerable.Range(0, 10)
        .ToDictionary(static index => index.ToString(CultureInfo.InvariantCulture),
            static index => (object?)$"{{{index}}}");

    readonly LocaleService locale = ProjectStringTables.CreateService();
    readonly string[] embeddedLocales;

    /// <summary>Creates the service and loads every embedded <c>.strings</c> table.</summary>
    public StudioLocalization()
    {
        var assembly = typeof(StudioLocalization).Assembly;
        var log = LogBuffer.Provider.CreateLogger("Studio.Localization");
        embeddedLocales = [.. assembly.GetManifestResourceNames().Where(name => name.EndsWith(".strings", StringComparison.Ordinal))];

        locale.LocaleChanged += name => LocaleChanged?.Invoke(name);
        locale.Diagnostic += diagnostic =>
            log.LogWarning("Shell string {Pattern}: {Message}", diagnostic.Pattern, diagnostic.Message);

        foreach (var resource in embeddedLocales)
        {
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"Unable to load localization resource '{resource}'.");
            using var reader = new StreamReader(stream);
            locale.AddTable(ProjectStringTables.Validated(
                StringTableJson.Load(reader.ReadToEnd()), log, StrictByDefault, resource));
        }
    }

    /// <summary>Raised after the active shell language changes.</summary>
    public event Action<string>? LocaleChanged;

    /// <summary>The BCP-47 locale the shell is currently drawn in.</summary>
    public string ActiveLocale => locale.ActiveLocale;

    /// <summary>The locales this shell ships tables for, plus the English source.</summary>
    public IReadOnlyList<string> AvailableLocales =>
        ["en", .. embeddedLocales.Select(LocaleOfResource).Where(static name => !string.Equals(name, "en", StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// Translates a shell string by its English source; the source passes through untranslated. Positional
    /// placeholders such as <c>{0}</c> stay in the result for the caller to fill.
    /// </summary>
    /// <param name="source">The authored English string.</param>
    /// <returns>The shell language's rendering of it.</returns>
    public string T(string source)
    {
        try
        {
            return locale.Format(source, Placeholders, source);
        }
        catch (MessageFormatterException)
        {
            // A source that is not a valid message pattern is shown as authored.
            return source;
        }
    }

    /// <summary>
    /// Translates a shell pattern and fills its numbered arguments through the message formatter, so plural and select
    /// messages follow the active language's rules.
    /// </summary>
    /// <param name="source">The authored English pattern.</param>
    /// <param name="args">The values for <c>{0}</c>, <c>{1}</c> and so on.</param>
    /// <returns>The shell language's rendering with the arguments filled in.</returns>
    public string T(string source, params object?[] args)
    {
        var values = args.Length == 0
            ? Placeholders
            : args.Select(static (value, index) => (Name: index.ToString(CultureInfo.InvariantCulture), Value: value))
                .ToDictionary(static pair => pair.Name, static pair => pair.Value);
        try
        {
            return locale.Format(source, values, source);
        }
        catch (MessageFormatterException)
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, source, args);
            }
            catch (FormatException)
            {
                return source;
            }
        }
    }

    /// <summary>
    /// Translates a command title the way the host's menus and palette do: whole when the language has an entry for it,
    /// else around the <c>Area: Name</c> separator so the shared area names are translated once.
    /// </summary>
    /// <param name="title">The command's authored English title.</param>
    /// <returns>The title in the shell language.</returns>
    public string CommandTitle(string title)
    {
        var whole = T(title);
        if (!string.Equals(whole, title, StringComparison.Ordinal))
        {
            return whole;
        }

        var split = title.IndexOf(": ", StringComparison.Ordinal);
        return split > 0 ? $"{T(title[..split])}: {T(title[(split + 2)..])}" : title;
    }

    /// <summary>Switches the shell language.</summary>
    /// <param name="localeName">A BCP-47 locale the shell ships, or <c>en</c>.</param>
    /// <returns><c>true</c> when the language actually changed.</returns>
    public bool SetLocale(string localeName) => locale.SetLocale(localeName);

    static string LocaleOfResource(string resourceName)
    {
        var segments = resourceName.Split('.');
        return segments[^2].Replace('_', '-');
    }
}
