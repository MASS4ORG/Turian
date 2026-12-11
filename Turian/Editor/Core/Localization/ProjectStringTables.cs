namespace Turian.Editor.Core;

/// <summary>Loads a project's <c>.l10n.json</c> tables from its asset catalog into a locale service.</summary>
/// <remarks>
/// Hosts show localized interface documents while editing, so they need the project's tables without the game's
/// localization brick being loaded. A table that cannot be read is skipped so the others still apply.
/// </remarks>
public static class ProjectStringTables
{
    const string extension = ".l10n.json";

    const string englishSource = "en";

    /// <summary>
    /// Creates the editor's locale service: English source text, and an entry without a usable translation renders
    /// its source.
    /// </summary>
    /// <returns>A service with no tables.</returns>
    public static LocaleService CreateService() => new(new LocaleFallbackOptions(englishSource),
        policies: new CatalogPolicies
        {
            Empty = EmptyTranslationPolicy.UseSource,
            Untranslated = UntranslatedEntryPolicy.UseSource,
        });

    /// <summary>
    /// Replaces the service's tables with the ones the catalog indexes, applies the project's fallback graph and selects
    /// its starting locale.
    /// </summary>
    /// <param name="service">The service to populate in place.</param>
    /// <param name="database">The indexed catalog to read tables from.</param>
    /// <param name="settings">The project's settings, which the policies read the locale choices from.</param>
    /// <param name="policies">Choose the starting locale and fallback graph; English source applies when none does.</param>
    /// <param name="log">Where an unreadable table is reported.</param>
    public static void Load(LocaleService service, AssetDatabase database, IAppSettings settings,
        IEnumerable<IProjectLocalePolicy> policies, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(log);

        service.ClearTables();

        foreach (var record in database.GetAssetsSnapshot())
        {
            if (!record.SourceRelativePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                || !database.TryGetAssetProvider(record.AssetId, out var provider) || provider is null)
            {
                continue;
            }

            try
            {
                using var reader = new StreamReader(provider.GetAssetStream());
                var table = StringTableJson.Load(reader.ReadToEnd());
                service.AddTable(Validated(table, log, strict: false, record.SourceRelativePath));
            }
            catch (Exception ex) when (ex is IOException or JsonException or ArgumentException)
            {
                log.LogWarning(ex, "Skipping unreadable string table {Asset} ({RelativePath})",
                    record.AssetId, record.SourceRelativePath);
            }
        }

        ApplyLocales(service, policies, settings, log);
    }

    /// <summary>Switches a locale context, warning and keeping the current locale when the tag is malformed.</summary>
    /// <param name="locale">The context to switch.</param>
    /// <param name="tag">The BCP-47 tag to switch to.</param>
    /// <param name="log">Where a rejected tag is reported.</param>
    /// <returns><c>true</c> when the active locale changed.</returns>
    public static bool TrySetLocale(ILocaleContext locale, string tag, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            return locale.SetLocale(tag);
        }
        catch (ArgumentException ex)
        {
            log.LogWarning(ex, "Ignoring malformed locale {Locale}; keeping {Active}", tag, locale.ActiveLocale);
            return false;
        }
    }

    /// <summary>
    /// Checks every message of a table. A strict check throws on the first invalid entry; otherwise each invalid entry is
    /// logged and dropped, so it renders its source text.
    /// </summary>
    /// <param name="table">The table to check.</param>
    /// <param name="log">Where a dropped entry is reported.</param>
    /// <param name="strict">Whether an invalid message throws instead of being dropped.</param>
    /// <param name="origin">The asset or resource the table came from, named in the report.</param>
    /// <returns>A table holding only the valid entries.</returns>
    public static StringTable Validated(StringTable table, ILogger log, bool strict, string origin)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(log);

        var formatter = new MessageFormatter();
        var valid = new StringTable(table.Locale);
        foreach (var entry in table.Entries)
        {
            var problems = new[] { entry.Source, entry.Translation }
                .OfType<string>()
                .SelectMany(formatter.Validate)
                .Select(static diagnostic => diagnostic.Message)
                .ToArray();
            if (problems.Length == 0)
            {
                valid.Add(entry);
                continue;
            }

            var message = $"Invalid string '{entry.Key}' in {table.Locale} ({origin}): {string.Join("; ", problems)}";
            if (strict)
            {
                throw new InvalidDataException(message);
            }

            log.LogError("{Message}", message);
        }

        return valid;
    }

    // A bad policy must not stop a project opening: the English source applies instead.
    static void ApplyLocales(LocaleService service, IEnumerable<IProjectLocalePolicy> policies, IAppSettings settings,
        ILogger log)
    {
        var fallback = ProjectLocalePolicies.Fallback(policies, settings) ?? new LocaleFallbackOptions(englishSource);
        try
        {
            service.ConfigureFallback(fallback, fallback.Preset == LocaleFallbackPreset.Cldr ? new CldrLocaleData() : null);
        }
        catch (ArgumentException ex)
        {
            log.LogWarning(ex, "Ignoring the project's locale fallback policy; using the English source");
            fallback = new LocaleFallbackOptions(englishSource);
            service.ConfigureFallback(fallback);
        }

        var start = ProjectLocalePolicies.DefaultLocale(policies, settings) ?? fallback.InitialLocale ?? fallback.DefaultLocale;
        try
        {
            service.SetLocale(start);
        }
        catch (ArgumentException ex)
        {
            log.LogWarning(ex, "Ignoring malformed project locale {Locale}; using the English source", start);
            service.SetLocale(englishSource);
        }
    }
}
