namespace Turian.Tests;

/// <summary>
/// Every embedded <c>.strings</c> table lists exactly the English strings the code declares, with a translation for each
/// one the shell can translate; the same scan feeds the export tool, so a new string fails here until it is exported.
/// </summary>
public sealed class StudioStringTableParityTests
{
    static string Describe(IEnumerable<string> keys) => string.Join('\n', keys.Select(static key => $"  {key}"));

    /// <summary>The table's keys are the scanner's sources plus the shell-owned form labels, nothing missing and nothing stale.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void KeysMatchTheDeclaredStrings(string locale)
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var expected = scan.Keys.Concat(StudioLocalizationTests.GapLabels().Select(static gap => gap.Label))
            .ToHashSet(StringComparer.Ordinal);
        var actual = StudioLocalizationTests.LoadTable(locale).Entries.Select(static entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);

        var missing = expected.Except(actual).Order(StringComparer.Ordinal).ToArray();
        var stale = actual.Except(expected).Order(StringComparer.Ordinal).ToArray();
        Assert.True(missing.Length == 0 && stale.Length == 0,
            $"{locale}.strings differs from the code; run `dotnet run --project tools/ShellStrings -- {locale} --write-embedded`.\n"
            + $"Missing:\n{Describe(missing)}\nStale:\n{Describe(stale)}");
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
        Assert.Contains(scan.Sources, static source => source is { Text: "Restored {Count} open document(s)", Kind: ShellStringKind.Log });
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
    /// A table is well formed: no key repeats (a loaded table would silently keep the last one), each key is its source, each
    /// translatable entry has a translation that is empty only when its state says so, and an unsupported entry has none.
    /// </summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void EntriesAreWellFormed(string locale)
    {
        var problems = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in RawEntries(locale))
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
                problems.Add($"missing translation: {entry.Key}");
            }
            else if (entry.Translation.Length == 0 && entry.State != "empty")
            {
                problems.Add($"empty translation without state \"empty\": {entry.Key}");
            }
        }

        Assert.True(problems.Count == 0, $"{locale}.strings:\n{Describe(problems)}");
    }

    /// <summary>An entry is unsupported exactly when it is a form label no source covers and the shell cannot translate.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void UnsupportedEntriesAreTheUntranslatableFormLabels(string locale)
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var table = StudioLocalizationTests.LoadTable(locale);
        var expected = ShellStringExport.Build(locale, scan.Keys, StudioLocalizationTests.GapLabels(), table).Entries
            .Where(static entry => entry.State == ShellStringExport.Unsupported).Select(static entry => entry.Key);
        var actual = table.Entries.Where(static entry => entry.State == ShellStringExport.Unsupported).Select(static entry => entry.Key);

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    /// <summary>Exporting a table over itself changes nothing, so the committed tables stay in the tool's order and layout.</summary>
    [Theory]
    [MemberData(nameof(StudioLocalizationTests.Locales), MemberType = typeof(StudioLocalizationTests))]
    public void TablesAreInExportLayout(string locale)
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(root is null || scan is null, "Test binaries are outside the repository.");
        var path = ShellStringExport.TablePath(root, locale);
        var text = File.ReadAllText(path);
        var exported = ShellStringExport.ToJson(
            ShellStringExport.Build(locale, scan.Keys, StudioLocalizationTests.GapLabels(), StringTableJson.Load(text)));

        Assert.Equal(text.ReplaceLineEndings("\n"), exported);
    }

    /// <summary>The entries of a table as written, so a repeated key still shows up.</summary>
    static IEnumerable<StringTableEntry> RawEntries(string locale)
    {
        var assembly = typeof(StudioLocalization).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith($"{locale}.strings", StringComparison.Ordinal));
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
