namespace Turian.Tests;

/// <summary>Tests that the Studio loads a project's <c>.l10n.json</c> tables from the catalog without the game brick.</summary>
public sealed class ProjectStringTablesTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-project-tables").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    sealed class TableAsset : Asset;

    sealed class FixedPolicy(string? locale) : IProjectLocalePolicy
    {
        public string? DefaultLocale(IAppSettings settings) => locale;
    }

    const string PortugueseTable =
        """{"formatVersion":1,"locale":"pt-BR","entries":[{"key":"play","source":"Play","translation":"Jogar"}]}""";

    AssetDatabase Register(params (string Name, string Json)[] files)
    {
        var database = new AssetDatabase();
        foreach (var (name, json) in files)
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName, name);
            File.WriteAllText(path, json);
            Assert.True(database.RegisterAsset(new TableAsset { RelativePath = path }, path));
        }

        return database;
    }

    static void Load(LocaleService service, AssetDatabase database, params IProjectLocalePolicy[] policies) =>
        ProjectStringTables.Load(service, database, new AppSettings(), policies, NullLogger.Instance);

    /// <summary>Every readable table is added, and with no policy the preview stays in the default locale.</summary>
    [Fact]
    public void Load_AddsEveryLocalizationTableAndIgnoresLegacyExtension()
    {
        var database = Register(("pt-BR.l10n.json", PortugueseTable),
            ("fr.strings", """{"locale":"fr","entries":[{"key":"play","source":"Play","translation":"Jouer"}]}"""),
            ("it.l10n.json", """{"formatVersion":1,"locale":"it","entries":[{"key":"play","source":"Play","translation":"Giocare"}]}"""),
            ("notes.txt", "not a table"));
        var service = new LocaleService("en");
        var warnings = new List<string>();

        ProjectStringTables.Load(service, database, new AppSettings(), [], new WarningCollector(warnings));

        Assert.Empty(warnings);
        Assert.Equal(["it", "pt-BR"], service.AvailableLocales.Order(StringComparer.Ordinal));
        Assert.Equal("en", service.ActiveLocale);
    }

    /// <summary>A project whose policy chooses pt-BR previews in pt-BR.</summary>
    [Fact]
    public void Load_StartsThePreviewInThePolicysDefaultLocale()
    {
        var database = Register(("pt-BR.l10n.json", PortugueseTable));
        var service = new LocaleService("en");

        Load(service, database, new FixedPolicy(null), new FixedPolicy("pt-BR"), new FixedPolicy("fr"));

        Assert.Equal("pt-BR", service.ActiveLocale);
        Assert.Equal("Jogar", service.Translate("play"));
    }

    /// <summary>Reopening a project without a policy returns the preview to the default locale.</summary>
    [Fact]
    public void Load_ResetsThePreviewLocaleWhenNoPolicyChoosesOne()
    {
        var database = Register(("pt-BR.l10n.json", PortugueseTable));
        var service = new LocaleService("en");
        Load(service, database, new FixedPolicy("pt-BR"));

        Load(service, database);

        Assert.Equal("en", service.ActiveLocale);
    }

    /// <summary>A damaged table is skipped, the others still load and earlier tables are replaced.</summary>
    [Fact]
    public void Load_SkipsDamagedTablesAndReplacesPreviousOnes()
    {
        var database = Register(
            ("broken.l10n.json", "{ not json"),
            ("unsupported.l10n.json", """{"formatVersion":99,"locale":"de","entries":[]}"""),
            ("fr.l10n.json", """{"formatVersion":1,"locale":"fr","entries":[{"key":"play","source":"Play","translation":"Jouer"}]}"""));
        var service = new LocaleService("en");
        service.AddTable(new StringTable("de"));

        Load(service, database);

        Assert.Equal(["fr"], service.AvailableLocales);
    }

    sealed class SourcePolicy(LocaleFallbackOptions options) : IProjectLocalePolicy
    {
        public string? DefaultLocale(IAppSettings settings) => null;

        public LocaleFallbackOptions Fallback(IAppSettings settings) => options;
    }

    /// <summary>A policy's source locale and explicit edges decide where a missing locale falls back, and reloading resets them.</summary>
    [Fact]
    public void Load_AppliesThePolicysFallbackGraph()
    {
        var database = Register(("pt-BR.l10n.json", PortugueseTable));
        var service = new LocaleService("en");
        var options = new LocaleFallbackOptions("en")
        {
            InitialLocale = "gl",
            Edges = new Dictionary<string, IReadOnlyList<string>> { ["gl"] = ["pt-BR"] },
        };

        Load(service, database, new SourcePolicy(options));

        Assert.Equal("gl", service.ActiveLocale);
        Assert.Equal("Jogar", service.Translate("play"));

        Load(service, database);

        Assert.Equal("en", service.ActiveLocale);
        Assert.Equal("Play", service.Translate("play", "Play"));
    }

    /// <summary>One invalid message drops only its entry, which then renders its source; the rest of the table loads.</summary>
    [Fact]
    public void Load_DropsOnlyTheInvalidEntry()
    {
        var database = Register(("fr.l10n.json", """
            {"formatVersion":1,"locale":"fr","entries":[
              {"key":"play","source":"Play","translation":"Jouer"},
              {"key":"open","source":"Open {0","translation":"Ouvrir {0"}]}
            """));
        var service = new LocaleService("en");

        Load(service, database);
        service.SetLocale("fr");

        Assert.Equal("Jouer", service.Translate("play"));
        Assert.Equal("Open", service.Translate("open", "Open"));
    }

    /// <summary>A malformed locale from a policy or a fallback graph the service rejects leaves the English source in force.</summary>
    [Fact]
    public void Load_SurvivesBadLocalePolicies()
    {
        var database = Register(("pt-BR.l10n.json", PortugueseTable));
        var service = new LocaleService("en");

        Load(service, database, new FixedPolicy("not a locale!"));
        Assert.Equal("en", service.ActiveLocale);

        Load(service, database, new SourcePolicy(new LocaleFallbackOptions("en") { Preset = LocaleFallbackPreset.Cldr }));
        Assert.Equal("en", service.ActiveLocale);
    }

    /// <summary>A CLDR preset resolves pt-BR through its pt parent and never takes the English fallback warning path.</summary>
    [Fact]
    public void Load_ResolvesCldrParentsWithoutFallingBackToEnglish()
    {
        var database = Register(
            ("en.l10n.json", """{"formatVersion":1,"locale":"en","entries":[]}"""),
            ("pt.l10n.json", """{"formatVersion":1,"locale":"pt","entries":[{"key":"play","source":"Play","translation":"Jogar"}]}"""));
        var service = new LocaleService("en");
        var warnings = new List<string>();
        var options = new LocaleFallbackOptions("en") { Preset = LocaleFallbackPreset.Cldr, InitialLocale = "pt-BR" };

        ProjectStringTables.Load(service, database, new AppSettings(), [new SourcePolicy(options)],
            new WarningCollector(warnings));

        Assert.Equal("pt-BR", service.ActiveLocale);
        Assert.Equal("Jogar", service.Translate("play"));
        Assert.Empty(warnings);
    }

    sealed class WarningCollector(List<string> warnings) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                warnings.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>A malformed tag is reported and the current locale kept.</summary>
    [Theory]
    [InlineData("not a locale!")]
    [InlineData("")]
    public void TrySetLocale_KeepsTheCurrentLocaleOnAMalformedTag(string tag)
    {
        var service = new LocaleService("en");

        Assert.False(ProjectStringTables.TrySetLocale(service, tag, NullLogger.Instance));
        Assert.Equal("en", service.ActiveLocale);
        Assert.True(ProjectStringTables.TrySetLocale(service, "pt-BR", NullLogger.Instance));
    }

    /// <summary>Policy discovery ignores assemblies that do not reference the editor.</summary>
    [Fact]
    public void Discover_IgnoresAssembliesWithoutTheEditorContract() =>
        Assert.Empty(ProjectLocalePolicies.Discover([typeof(string).Assembly], NullLogger.Instance));
}
