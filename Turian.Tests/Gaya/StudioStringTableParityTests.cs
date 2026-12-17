namespace Turian.Tests;

/// <summary>
/// Embedded <c>.l10n.json</c> tables keep structural parity with declared shell strings; completeness is opt-in.
/// </summary>
public sealed class StudioStringTableParityTests
{
    internal const string RequireCompleteTranslationsVariable = "TURIAN_REQUIRE_COMPLETE_TRANSLATIONS";

    static string Describe(IEnumerable<string> keys) => string.Join('\n', keys.Select(static key => $"  {key}"));

    /// <summary>The table has every declared key and no stale keys when strict translation checks are enabled.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void KeysMatchTheDeclaredStrings(string locale)
    {
        Assert.SkipWhen(!RequireCompleteTranslations,
            $"Set {RequireCompleteTranslationsVariable}=1 to require table key parity.");
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var expected = scan.Keys.Concat(StudioLocalizationTests.GapLabels().Select(static gap => gap.Label));
        var entries = StudioLocalizationTests.LoadTable(locale).Entries;
        var problems = TranslationIssues(locale, expected, entries, requireComplete: true);
        Assert.True(problems.Count == 0,
            $"{locale}.l10n.json differs from the code; run `dotnet run --project tools/ShellStrings -- {locale} --write-embedded`.\n"
            + Describe(problems));
    }

    /// <summary>The scan keeps finding each kind of declaration, or the parity check would pass on nothing.</summary>
    [Fact]
    public void ScanFindsEveryKindOfDeclaration()
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");

        Assert.Contains(scan.Sources, static source => source is { Text: "Search bricks", Kind: ShellStringKind.Translate });
        Assert.Contains(scan.Sources, static source => source is { Text: "Open C# Project", Kind: ShellStringKind.Localized });
        Assert.Contains(scan.Sources, static source => source is { Text: "File: Save", Kind: ShellStringKind.Marker });
        Assert.Contains(scan.Sources, static source => source is { Text: "Everything", Kind: ShellStringKind.Marker });
        Assert.Contains(scan.Sources, static source => source.Kind == ShellStringKind.Attribute);
        Assert.Contains(scan.Sources, static source => source is { Text: "Registered {Count}/{Total} user type(s) from manifest", Kind: ShellStringKind.Log });
    }

    // Logged only by the game player or its renderer, so their lines reach Output as plain text from the Play process.
    static readonly string[] PlayerProcessFiles =
    [
        "Turian/Engine/Core/Runtime/GameRuntime.cs",
        "Turian/Engine/Core/Runtime/HeadlessPlayer.cs",
        "Turian/Packages/org.mass4.turian.vulkan/Source~/Turian.Engine.Vulkan/Graphics/TextureMemoryReport.cs",
    ];

    /// <summary>
    /// Only <c>T(variable)</c> calls are unextractable: every <c>L</c>, <c>Localized</c> and attribute text is a literal, and none is built.
    /// A log template Studio can show has only simple named placeholders; one with a format specifier belongs to the Play process.
    /// </summary>
    [Fact]
    public void OnlyTranslatedVariablesAreUnextractable()
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");

        var offending = scan.Unextractable
            .Where(static site => site.Call.StartsWith("Log", StringComparison.Ordinal)
                ? !PlayerProcessFiles.Contains(site.File)
                : !site.Call.StartsWith("T(", StringComparison.Ordinal) || site.Reason != "not a literal")
            .Select(static site => $"{site.File}:{site.Line} {site.Call} ({site.Reason})")
            .ToArray();

        Assert.True(offending.Length == 0, $"Declare these strings with a literal or a template:\n{Describe(offending)}");
    }

    /// <summary>
    /// A table is well formed: no key repeats, each key is its source, null translations are marked new, and unsupported
    /// entries have no translation.
    /// </summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void EntriesAreWellFormed(string locale)
    {
        var problems = ValidateEntries(RawEntries(locale));
        Assert.True(problems.Count == 0, $"{locale}.l10n.json:\n{Describe(problems)}");
    }

    /// <summary>Embedded locale tables declare the current interchange format.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void EmbeddedTablesDeclareFormatVersionOne(string locale)
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var path = ShellStringExport.TablePath(root, locale);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(ShellStringExport.FormatVersion, document.RootElement.GetProperty("formatVersion").GetInt32());
    }

    /// <summary>Missing, stale and untranslated entries are allowed when strict checks are disabled.</summary>
    [Fact]
    public void DefaultModeAllowsSyntheticTranslationDrift()
    {
        StringTableEntry[] entries = [new() { Key = "stale", Source = "stale", State = "new" }];
        foreach (var locale in new[] { "pt-BR", "ja", "zh-Hans" })
        {
            Assert.Empty(TranslationIssues(locale, ["missing"], entries, requireComplete: false));
        }
    }

    /// <summary>Strict checks catch missing keys, stale keys and missing translations for every locale.</summary>
    [Fact]
    public void StrictModeFindsSyntheticTranslationDrift()
    {
        StringTableEntry[] entries = [new() { Key = "stale", Source = "stale", State = "new" }];
        foreach (var locale in new[] { "pt-BR", "ja", "zh-Hans" })
        {
            var problems = TranslationIssues(locale, ["missing"], entries, requireComplete: true);
            Assert.Contains(problems, static problem => problem.Contains("missing key: missing", StringComparison.Ordinal));
            Assert.Contains(problems, static problem => problem.Contains("stale key: stale", StringComparison.Ordinal));
            Assert.Contains(problems, static problem => problem.Contains("untranslated entry: stale", StringComparison.Ordinal));
        }
    }

    /// <summary>Requires completeness and key parity for every locale when explicitly enabled.</summary>
    [Fact]
    public void AllLocaleTranslationsAreCompleteWhenRequested()
    {
        Assert.SkipWhen(!RequireCompleteTranslations,
            $"Set {RequireCompleteTranslationsVariable}=1 to require complete translations.");

        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var expected = scan.Keys.Concat(StudioLocalizationTests.GapLabels().Select(static gap => gap.Label));
        foreach (var table in StudioLocalizationTests.LoadTables())
        {
            var problems = TranslationIssues(table.Locale, expected, table.Entries, requireComplete: true);
            Assert.True(problems.Count == 0, $"{table.Locale}.l10n.json:\n{Describe(problems)}");
        }
    }

    internal static bool RequireCompleteTranslations =>
        Environment.GetEnvironmentVariable(RequireCompleteTranslationsVariable) == "1";

    static List<string> TranslationIssues(string locale, IEnumerable<string> expectedKeys,
        IEnumerable<StringTableEntry> entries, bool requireComplete)
    {
        if (!requireComplete)
        {
            return [];
        }

        var expected = expectedKeys.ToHashSet(StringComparer.Ordinal);
        var materialized = entries.ToArray();
        var actual = materialized.Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var problems = expected.Except(actual).Order(StringComparer.Ordinal).Select(key => $"{locale} missing key: {key}")
            .Concat(actual.Except(expected).Order(StringComparer.Ordinal).Select(key => $"{locale} stale key: {key}"))
            .ToList();
        problems.AddRange(materialized.Where(static entry => entry.State != ShellStringExport.Unsupported && entry.Translation is null)
            .Select(entry => $"{locale} untranslated entry: {entry.Key}"));
        return problems;
    }

    static List<string> ValidateEntries(IEnumerable<StringTableEntry> entries)
    {
        var problems = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!keys.Add(entry.Key))
            {
                problems.Add($"duplicate key: {entry.Key}");
            }

            if (entry.Key != entry.Source)
            {
                problems.Add($"key differs from source: {entry.Key}");
            }

            if (entry.State == ShellStringExport.Unsupported)
            {
                if (entry.Translation is not null)
                {
                    problems.Add($"unsupported entry has a translation: {entry.Key}");
                }
            }
            else if (entry.Translation is null)
            {
                if (entry.State != "new")
                {
                    problems.Add($"untranslated entry has state '{entry.State}': {entry.Key}");
                }
            }
            else if (entry.Translation.Length == 0 && entry.State != "empty")
            {
                problems.Add($"empty translation without state \"empty\": {entry.Key}");
            }
        }

        return problems;
    }

    /// <summary>An entry is unsupported exactly when it is a form label no source covers and the shell cannot translate.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void UnsupportedEntriesAreTheUntranslatableFormLabels(string locale)
    {
        Assert.SkipWhen(!RequireCompleteTranslations,
            $"Set {RequireCompleteTranslationsVariable}=1 to require generated table parity.");
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var table = StudioLocalizationTests.LoadTable(locale);
        var expected = ShellStringExport.Build(locale, scan.Keys, StudioLocalizationTests.GapLabels(), table).Entries
            .Where(static entry => entry.State == ShellStringExport.Unsupported).Select(static entry => entry.Key);
        var actual = table.Entries.Where(static entry => entry.State == ShellStringExport.Unsupported).Select(static entry => entry.Key);

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    /// <summary>Exporting a table over itself preserves every entry while allowing JSON layout to vary.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void TablesMatchExportedContent(string locale)
    {
        Assert.SkipWhen(!RequireCompleteTranslations,
            $"Set {RequireCompleteTranslationsVariable}=1 to require generated table parity.");
        var root = StudioLocalizationTests.RepositoryRoot();
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(root is null || scan is null, "Test binaries are outside the repository.");
        var path = ShellStringExport.TablePath(root, locale);
        var text = File.ReadAllText(path);
        var existing = StringTableJson.Load(text);
        var exported = StringTableJson.Load(ShellStringExport.ToJson(
            ShellStringExport.Build(locale, scan.Keys, StudioLocalizationTests.GapLabels(), existing)));

        Assert.Equal(existing.Locale, exported.Locale);
        Assert.Equal(existing.Entries, exported.Entries);
    }

    /// <summary>The entries of a table as written, so a repeated key still shows up.</summary>
    static IEnumerable<StringTableEntry> RawEntries(string locale)
    {
        var assembly = typeof(StudioLocalization).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith($"{locale}.l10n.json", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        using var document = JsonDocument.Parse(reader.ReadToEnd());
        foreach (var entry in document.RootElement.GetProperty("entries").EnumerateArray())
        {
            yield return new StringTableEntry
            {
                Key = entry.GetProperty("key").GetString()!,
                Source = entry.GetProperty("source").GetString()!,
                Translation = entry.TryGetProperty("translation", out var translation) ? translation.GetString() : null,
                State = entry.TryGetProperty("state", out var state) ? state.GetString()! : "new",
            };
        }
    }
}
