namespace Gaya.Plugin.Turian;

/// <summary>
/// The studio shell's own language service, kept apart from the game's localization: the editor's
/// labels come from its embedded tables. Its keys are the authored English shell strings themselves, so
/// <see cref="T(string)"/> needs no key catalog.
/// </summary>
sealed class StudioLocalization : IShellLocalization
{
    // Invalid messages fall back to their source in every configuration.
    const bool StrictByDefault = false;

    // Call sites substitute `{0}`..`{9}` themselves with string.Format, so each placeholder is handed back unchanged.
    static readonly IReadOnlyDictionary<string, object?> Placeholders = Enumerable.Range(0, 10)
        .ToDictionary(static index => index.ToString(CultureInfo.InvariantCulture),
            static index => (object?)$"{{{index}}}");

    const int logCacheLimit = 4096;

    // True while a log line is translated for drawing: the service's own diagnostics must not feed the buffer then, and
    // one raised (a translation naming a value the event lacks) marks the translation as unusable.
    [ThreadStatic]
    static bool translatingLog;

    [ThreadStatic]
    static bool logDiagnosed;

    readonly LocaleService locale = CreateService();
    readonly string[] embeddedLocales;
    readonly Dictionary<long, string?> logText = [];

    /// <summary>Creates the service and loads every embedded <c>.l10n.json</c> table.</summary>
    public StudioLocalization()
    {
        var assembly = typeof(StudioLocalization).Assembly;
        var log = LogBuffer.Provider.CreateLogger("Studio.Localization");
        embeddedLocales = [.. assembly.GetManifestResourceNames().Where(name => name.EndsWith(".l10n.json", StringComparison.Ordinal))];

        locale.LocaleChanged += name =>
        {
            ForgetLogText();
            LocaleChanged?.Invoke(name);
        };
        locale.Diagnostic += diagnostic =>
        {
            if (translatingLog)
            {
                logDiagnosed = true;
            }
            else
            {
                log.LogWarning("Shell string {Pattern}: {Message}", diagnostic.Pattern, diagnostic.Message);
            }
        };

        foreach (var resource in embeddedLocales)
        {
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"Unable to load localization resource '{resource}'.");
            using var reader = new StreamReader(stream);
            locale.AddTable(Validated(
                StringTableJson.Load(reader.ReadToEnd()), log, StrictByDefault, resource));
        }
    }

    // English source text, and an entry without a usable translation renders its source.
    internal static LocaleService CreateService() => new(new LocaleFallbackOptions("en"),
        policies: new CatalogPolicies
        {
            Empty = EmptyTranslationPolicy.UseSource,
            Untranslated = UntranslatedEntryPolicy.UseSource,
        });

    /// <summary>
    /// Checks every message of a table. A strict check throws on the first invalid entry; otherwise each invalid entry is
    /// logged and dropped, so it renders its source text.
    /// </summary>
    /// <param name="table">The table to check.</param>
    /// <param name="log">Where a dropped entry is reported.</param>
    /// <param name="strict">Whether an invalid message throws instead of being dropped.</param>
    /// <param name="origin">The resource the table came from, named in the report.</param>
    /// <returns>A table holding only the valid entries.</returns>
    internal static StringTable Validated(StringTable table, ILogger log, bool strict, string origin)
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
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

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
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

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

    /// <summary>
    /// Translates a log message template when the active language has an entry for it, filling its named placeholders from
    /// the event's values. It never raises the service's diagnostics or logs, so drawing a log line cannot add one.
    /// </summary>
    /// <param name="template">The English message template, which is the table key.</param>
    /// <param name="values">The event's named values.</param>
    /// <param name="text">The translated message, or the template when there is none.</param>
    /// <returns><c>true</c> when the language has a usable translation; <c>false</c> for English, an untranslated template or a bad translation.</returns>
    public bool TryTranslateLog(string template, IReadOnlyDictionary<string, object?> values, out string text)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        text = template;
        if (IsSourceLocale || string.IsNullOrWhiteSpace(template))
        {
            return false;
        }

        translatingLog = true;
        logDiagnosed = false;
        try
        {
            var shown = locale.Format(template, values, null);
            if (ReferenceEquals(shown, template) || logDiagnosed)
            {
                return false;
            }

            text = shown;
            return true;
        }
        catch (Exception ex) when (ex is MessageFormatterException or FormatterNotFoundException or FormatException
            or ArgumentException or KeyNotFoundException)
        {
            // A translation that cannot be formatted leaves the English message on screen.
            return false;
        }
        finally
        {
            translatingLog = false;
        }
    }

    /// <summary>
    /// The text Output draws for a log line in the active language, formatted once per line and language: its translated
    /// message with any exception text after it, or null when the line stays in English.
    /// </summary>
    /// <param name="line">The buffered line.</param>
    /// <returns>The translated text, or null for the line's own English <see cref="LogLine.Text"/>.</returns>
    public string? TranslatedLog(LogLine line)
    {
        if (line.Template is null || IsSourceLocale)
        {
            return null;
        }

        lock (logText)
        {
            if (line.Id != 0 && logText.TryGetValue(line.Id, out var known))
            {
                return known;
            }
        }

        var shown = TryTranslateLog(line.Template, line.Values, out var message) ? message + line.Suffix : null;
        if (line.Id != 0)
        {
            lock (logText)
            {
                if (logText.Count >= logCacheLimit)
                {
                    logText.Clear();
                }

                logText[line.Id] = shown;
            }
        }

        return shown;
    }

    /// <summary>Adds a table to the shell's own, so a test can supply translations the shipped tables lack.</summary>
    /// <param name="table">The table to add.</param>
    internal void AddTable(StringTable table)
    {
        locale.AddTable(table);
        ForgetLogText();
    }

    // English messages are already the stored text, so nothing is formatted or cached for them.
    bool IsSourceLocale => string.Equals(ActiveLocale, locale.DefaultLocale, StringComparison.OrdinalIgnoreCase);

    void ForgetLogText()
    {
        lock (logText)
        {
            logText.Clear();
        }
    }

    /// <summary>Switches the shell language.</summary>
    /// <param name="localeName">A BCP-47 locale the shell ships, or <c>en</c>.</param>
    /// <returns><c>true</c> when the language actually changed.</returns>
    public bool SetLocale(string localeName) => locale.SetLocale(localeName);

    static string LocaleOfResource(string resourceName)
    {
        const string suffix = ".l10n.json";
        var name = resourceName[..^suffix.Length];
        return name[(name.LastIndexOf('.') + 1)..].Replace('_', '-');
    }
}
