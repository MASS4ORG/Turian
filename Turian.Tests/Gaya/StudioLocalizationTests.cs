namespace Turian.Tests;

/// <summary>The studio shell's translations load validated, translate their source and render faithfully.</summary>
public sealed class StudioLocalizationTests
{
    /// <summary>Empty task details and other blank shell strings pass through both translation overloads.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void BlankStringsPassThrough(string source)
    {
        var localization = new StudioLocalization();

        Assert.Equal(source, localization.T(source));
        Assert.Equal(source, localization.T(source, 1));
    }

    const string AssetsPlural = "{0, plural, one {# Asset} other {# Assets}}";
    const string UntranslatedPlural = "{0, plural, one {# Gizmo} other {# Gizmos}}";
    const string WaitingPlural = "{0, plural, one {# change waiting} other {# changes waiting}}";

    // One scan per test run: it parses every C# file of the studio.
    static readonly Lazy<ShellScan?> Scanned = new(static () => RepositoryRoot() is { } root ? ShellStringScanner.Scan(root) : null);

    static readonly Lazy<IReadOnlyList<GapLabel>> Gaps = new(FormLabelGaps.Find);

    /// <summary>Every embedded table, parsed.</summary>
    internal static IReadOnlyList<StringTable> LoadTables()
    {
        var assembly = typeof(StudioLocalization).Assembly;
        return
        [
            .. assembly.GetManifestResourceNames().Where(static name => name.EndsWith(".l10n.json", StringComparison.Ordinal))
                .Select(resource =>
                {
                    using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                    return StringTableJson.Load(reader.ReadToEnd());
                }),
        ];
    }

    /// <summary>One invalid message drops only its entry; a strict check throws instead.</summary>
    [Fact]
    public void Validated_DropsOnlyTheInvalidEntry()
    {
        var table = StringTableJson.Load("""
            {"formatVersion":1,"locale":"fr","entries":[
              {"key":"play","source":"Play","translation":"Jouer"},
              {"key":"open","source":"Open {0","translation":"Ouvrir {0"}]}
            """);

        var valid = StudioLocalization.Validated(table, NullLogger.Instance, strict: false, "fr");

        Assert.Equal(["play"], valid.Entries.Select(static entry => entry.Key));
        Assert.Throws<InvalidDataException>(() => StudioLocalization.Validated(table, NullLogger.Instance, strict: true, "fr"));
    }

    /// <summary>The locale of every embedded table, so each test runs once per language the studio ships.</summary>
    public static TheoryData<string> Locales()
    {
        var data = new TheoryData<string>();
        foreach (var table in LoadTables())
        {
            data.Add(table.Locale);
        }

        return data;
    }

    internal static StringTable LoadTable(string locale) => LoadTables().Single(table => table.Locale == locale);

    /// <summary>The repository root, or <c>null</c> when the test binaries run outside a checkout.</summary>
    internal static string? RepositoryRoot() => ShellStringScanner.FindRoot(AppContext.BaseDirectory);

    /// <summary>The scan of the studio's sources, or <c>null</c> outside a checkout.</summary>
    internal static ShellScan? ScanOrNull() => Scanned.Value;

    /// <summary>The shell-owned form labels without an explicit title.</summary>
    internal static IReadOnlyList<GapLabel> GapLabels() => Gaps.Value;

    /// <summary>Every embedded table loads in strict mode, so each message of it is a valid pattern.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void EmbeddedTablesHaveOnlyValidMessages(string locale)
    {
        var table = LoadTable(locale);

        Assert.Equal(table.Entries.Count,
            StudioLocalization.Validated(table, NullLogger.Instance, strict: true, $"{locale}.l10n.json").Entries.Count);
    }

    /// <summary>Every translated entry of every table translates its source when its locale is active.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void EveryEntryTranslatesItsSourceInItsLocale(string locale)
    {
        var table = LoadTable(locale);
        var lenient = StudioLocalization.Validated(table, NullLogger.Instance, strict: false, $"{locale}.l10n.json");
        var english = new StudioLocalization();
        var localization = new StudioLocalization();
        localization.SetLocale(locale);

        Assert.Equal(table.Entries.Count, lenient.Entries.Count);
        foreach (var entry in table.Entries.Where(static entry => entry.State != ShellStringExport.Unsupported))
        {
            Assert.Equal(entry.Source, entry.Key);
            if (entry.Translation is null)
            {
                if (NamedPlaceholders(entry.Source).Count == 0
                    && !entry.Source.Contains(", plural,", StringComparison.Ordinal))
                {
                    Assert.Equal(entry.Source, localization.T(entry.Source));
                }

                continue;
            }

            if (NamedPlaceholders(entry.Source) is { Count: > 0 } names)
            {
                LogTemplateTranslates(localization, entry, names);
            }
            else if (entry.Source.Contains(", plural,", StringComparison.Ordinal))
            {
                // The count first, then a filler for any further placeholder of the message.
                var shown = localization.T(entry.Source, 3, "x", "y");
                Assert.DoesNotContain(", plural,", shown);
                Assert.Contains("3", shown);
                Assert.NotEqual(english.T(entry.Source, 3, "x", "y"), shown);
            }
            else
            {
                Assert.Equal(entry.Translation, localization.T(entry.Source));
            }
        }
    }

    /// <summary>Embedded resource names yield the locale portion of each <c>.l10n.json</c> suffix.</summary>
    [Fact]
    public void AvailableLocalesComeFromVersionedResourceNames()
    {
        var localization = new StudioLocalization();

        Assert.Equal(new[] { "en", "ja", "pt-BR", "zh-Hans" }, localization.AvailableLocales.Order(StringComparer.Ordinal));
    }

    /// <summary>The Japanese and Simplified Chinese choices translate core UI and describe the available languages.</summary>
    [Theory]
    [InlineData("ja", "日本語", "日本語と簡体字中国語の翻訳を利用できます。")]
    [InlineData("zh-Hans", "简体中文", "提供日语和简体中文界面翻译。")]
    public void CjkLocalesTranslateCoreUiAndDescribeAvailability(string locale, string languageName, string coverage)
    {
        var localization = new StudioLocalization();
        localization.SetLocale(locale);

        Assert.Equal(languageName, localization.T(languageName));
        Assert.NotEqual("File", localization.T("File"));
        Assert.Equal("Not in this table", localization.T("Not in this table"));
        Assert.Equal(coverage, localization.T(
            "Japanese and Simplified Chinese interface translations are available."));
    }

    /// <summary>The language dropdown keeps every choice in its own language, regardless of the active locale.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void LanguageChoicesUseTheirOwnNamesInEveryLocale(string locale)
    {
        var localization = new StudioLocalization();
        localization.SetLocale(locale);

        var labels = Enum.GetValues<EditorLanguage>().Select(language =>
            typeof(EditorLanguage).GetField(language.ToString())!
                .GetCustomAttributes(typeof(MASS4.Attributes.EnumLabelAttribute), inherit: false)
                .Cast<MASS4.Attributes.EnumLabelAttribute>().Single().Label);

        Assert.Equal(["English", "Português (Brasil)", "日本語", "简体中文"], labels);
        foreach (var label in labels)
        {
            Assert.Equal(label, localization.T(label));
        }
    }

    // The simple named placeholders of a log message template; the shell's own strings use positional ones.
    static List<string> NamedPlaceholders(string source) => [.. Regex.Matches(source, @"\{([A-Za-z_]\w*)\}")
        .Select(static match => match.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    // A log template is translated with its named values: a count renders through its plural, anything else is substituted.
    static void LogTemplateTranslates(StudioLocalization localization, StringTableEntry entry, List<string> names)
    {
        var translation = entry.Translation!;
        if (translation.Contains(", plural,", StringComparison.Ordinal))
        {
            var counts = names.ToDictionary(static name => name, static _ => (object?)3, StringComparer.Ordinal);

            Assert.True(localization.TryTranslateLog(entry.Source, counts, out var counted), entry.Source);
            Assert.DoesNotContain(", plural,", counted);
            Assert.Contains("3", counted);
            return;
        }

        var values = names.ToDictionary(static name => name, static name => (object?)$"<{name}>", StringComparer.Ordinal);
        var expected = names.Aggregate(translation, static (text, name) => text.Replace($"{{{name}}}", $"<{name}>", StringComparison.Ordinal))
            .Replace("''", "'", StringComparison.Ordinal);

        Assert.True(localization.TryTranslateLog(entry.Source, values, out var shown), entry.Source);
        if (translation.Contains(", select,", StringComparison.Ordinal))
        {
            // A value the select does not name falls to its other branch, which shows the value.
            Assert.DoesNotContain(", select,", shown);
            return;
        }

        Assert.Equal(expected, shown);
    }

    /// <summary>An entry no runtime can translate yet shows its English source, in every locale.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void UnsupportedEntriesShowTheirSource(string locale)
    {
        var localization = new StudioLocalization();
        localization.SetLocale(locale);

        foreach (var entry in LoadTable(locale).Entries.Where(static entry => entry.State == ShellStringExport.Unsupported))
        {
            Assert.Equal(entry.Source, localization.T(entry.Source));
        }
    }

    /// <summary>The authored English shell sources, command titles included, are all valid message patterns.</summary>
    [Fact]
    public void AuthoredShellSourcesAreValidPatterns()
    {
        var scan = ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var formatter = new MessageFormatter();

        Assert.DoesNotContain(scan.Keys, text => formatter.Validate(text).Count != 0);
    }

    /// <summary>A Portuguese placeholder string renders like the source pattern, with the caller's argument filled in.</summary>
    [Fact]
    public void PlaceholderStringsRenderInPortuguese()
    {
        var localization = new StudioLocalization();

        Assert.Equal("Playing in {0}", localization.T("Playing in {0}"));
        localization.SetLocale("pt-BR");

        Assert.Equal("Executando em Cena", string.Format(CultureInfo.InvariantCulture, localization.T("Playing in {0}"), "Cena"));
        Assert.Equal("\"A\" faz parte da instância de prefab \"B\". Desempacotar a instância para alterá-lo?",
            string.Format(CultureInfo.InvariantCulture,
                localization.T("\"{0}\" is part of the prefab instance \"{1}\". Unpack the instance to change it?"), "A", "B"));
    }

    /// <summary>Numbered arguments are filled by the message formatter, in the active language, with no caller formatting.</summary>
    [Fact]
    public void ArgumentsAreFilledByTheFormatter()
    {
        var localization = new StudioLocalization();

        Assert.Equal("Playing in Scene", localization.T("Playing in {0}", "Scene"));
        Assert.Equal("Broken {pattern", localization.T("Broken {pattern", 1));
        localization.SetLocale("pt-BR");

        Assert.Equal("Executando em Cena", localization.T("Playing in {0}", "Cena"));
        Assert.Equal("{0} tem alterações não salvas. Salvar antes de fechar?", localization.T("{0} has unsaved changes. Save them before closing?"));
        Assert.Equal("A tem alterações não salvas. Salvar antes de fechar?", localization.T("{0} has unsaved changes. Save them before closing?", "A"));
    }

    /// <summary>A plural message picks its branch by the active locale's rules, for sources a table translates or not.</summary>
    [Fact]
    public void PluralMessagesFollowTheActiveLocale()
    {
        var localization = new StudioLocalization();

        Assert.Equal("1 Asset", localization.T(AssetsPlural, 1));
        Assert.Equal("5 Assets", localization.T(AssetsPlural, 5));
        Assert.Equal("1 change waiting", localization.T(WaitingPlural, 1));
        Assert.Equal("2 changes waiting", localization.T(WaitingPlural, 2));

        localization.SetLocale("pt-BR");

        Assert.Equal("1 alteração pendente", localization.T(WaitingPlural, 1));
        Assert.Equal("4 alterações pendentes", localization.T(WaitingPlural, 4));
        // Portuguese counts zero as singular; English does not.
        Assert.Equal("0 alteração pendente", localization.T(WaitingPlural, 0));
        Assert.Equal("1 recurso", localization.T(AssetsPlural, 1));
        Assert.Equal("5 recursos", localization.T(AssetsPlural, 5));
        // A plural the table does not translate keeps its English branches.
        Assert.Equal("1 Gizmo", localization.T(UntranslatedPlural, 1));
        Assert.Equal("5 Gizmos", localization.T(UntranslatedPlural, 5));
    }

    /// <summary>Apostrophes are plain text in sources and translations alike.</summary>
    [Fact]
    public void ApostrophesRenderUnchanged()
    {
        var localization = new StudioLocalization();
        localization.SetLocale("pt-BR");

        Assert.Equal("Não salvar", localization.T("Don't Save"));
        Assert.Equal("Not in the table: it's fine", localization.T("Not in the table: it's fine"));
        Assert.Equal("Broken {pattern", localization.T("Broken {pattern"));
    }

    /// <summary>An invalid message fails a strict load and is dropped, leaving its source, otherwise.</summary>
    [Fact]
    public void InvalidTranslationFailsStrictAndFallsBackToSourceOtherwise()
    {
        var table = new StringTable("pt-BR");
        table.Add(new StringTableEntry { Key = "ok", Source = "Fine", Translation = "Bom" });
        table.Add(new StringTableEntry { Key = "bad", Source = "Open {0", Translation = "Abrir {0" });

        Assert.Throws<InvalidDataException>(() => StudioLocalization.Validated(table, NullLogger.Instance, strict: true, "test"));
        var lenient = StudioLocalization.Validated(table, NullLogger.Instance, strict: false, "test");

        Assert.Equal(["ok"], lenient.Entries.Select(static entry => entry.Key));
    }
}
