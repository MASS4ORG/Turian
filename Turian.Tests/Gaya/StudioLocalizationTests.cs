namespace Turian.Tests;

/// <summary>The studio shell's translations load validated, cover every authored string and render faithfully.</summary>
public sealed partial class StudioLocalizationTests
{
    static StringTable LoadPortuguese()
    {
        var assembly = typeof(StudioLocalization).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(static name => name.EndsWith("pt-BR.strings", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        return StringTableJson.Load(reader.ReadToEnd());
    }

    static string? RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Turian.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName;
    }

    static IEnumerable<string> SourceFiles(string root, params string[] directories) => directories
        .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
        .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                              && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                              && !path.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex(@"(?:\bT|\bLocalized)\(((?:[^()""]|""(?:\\.|[^""\\])*""|\((?:[^()""]|""(?:\\.|[^""\\])*"")*\))*)\)")]
    private static partial Regex TranslationCall();

    [GeneratedRegex(@"EditorSetting\(\s*""((?:\\.|[^""\\])*)""(.*?)\)\]", RegexOptions.Singleline)]
    private static partial Regex SettingAttribute();

    [GeneratedRegex(@"Description\s*=\s*((?:""(?:\\.|[^""\\])*""\s*\+?\s*)+)", RegexOptions.Singleline)]
    private static partial Regex SettingDescription();

    [GeneratedRegex(@"""((?:\\.|[^""\\])*)""")]
    private static partial Regex StringLiteral();

    /// <summary>Every embedded table loads in strict mode, so each message of it is a valid pattern.</summary>
    [Fact]
    public void EmbeddedTablesHaveOnlyValidMessages()
    {
        var table = LoadPortuguese();

        Assert.Equal(table.Entries.Count,
            ProjectStringTables.Validated(table, NullLogger.Instance, strict: true, "pt-BR.strings").Entries.Count);
    }

    /// <summary>Every literal shell string, setting title, path segment and description has a Portuguese entry.</summary>
    [Fact]
    public void EveryAuthoredShellStringHasAPortugueseEntry()
    {
        var root = RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var keys = LoadPortuguese().Entries.Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var authored = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var text in SourceFiles(root, "Turian/Editor", "Gaya/Gaya.Host").Select(File.ReadAllText))
        {
            foreach (Match call in TranslationCall().Matches(text))
            {
                authored.UnionWith(StringLiteral().Matches(call.Groups[1].Value).Select(static l => Regex.Unescape(l.Groups[1].Value)));
            }

            foreach (Match setting in SettingAttribute().Matches(text))
            {
                authored.UnionWith(setting.Groups[1].Value.Split('/'));
                if (SettingDescription().Match(setting.Groups[2].Value) is { Success: true } description)
                {
                    authored.Add(string.Concat(StringLiteral().Matches(description.Groups[1].Value)
                        .Select(static l => Regex.Unescape(l.Groups[1].Value))));
                }
            }
        }

        Assert.DoesNotContain(authored, source => !keys.Contains(source));
    }

    /// <summary>The authored English shell strings are all valid message patterns.</summary>
    [Fact]
    public void AuthoredShellSourcesAreValidPatterns()
    {
        var root = RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var formatter = new MessageFormatter();

        var invalid = LocalizationSourceExtractor.Extract(SourceFiles(root, "Turian/Editor/Gaya.Plugin"))
            .Where(text => formatter.Validate(text).Count != 0).ToArray();

        Assert.Empty(invalid);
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

        Assert.Throws<InvalidDataException>(() => ProjectStringTables.Validated(table, NullLogger.Instance, strict: true, "test"));
        var lenient = ProjectStringTables.Validated(table, NullLogger.Instance, strict: false, "test");

        Assert.Equal(["ok"], lenient.Entries.Select(static entry => entry.Key));
    }
}
