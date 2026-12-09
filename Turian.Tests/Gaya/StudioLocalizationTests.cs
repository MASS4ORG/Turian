namespace Turian.Tests;

/// <summary>The studio shell's translations load validated, cover every authored string and render faithfully.</summary>
public sealed partial class StudioLocalizationTests
{
    /// <summary>The roots whose C# files are scanned for shell strings.</summary>
    static readonly string[] ScannedDirectories = ["Turian/Editor", "Gaya/Gaya.Host", "Gaya/Gaya.Packages.Editor"];

    const string AssetsPlural = "{0, plural, one {# Asset} other {# Assets}}";
    const string WaitingPlural = "{0, plural, one {# change waiting} other {# changes waiting}}";

    static IReadOnlyList<StringTable> LoadTables()
    {
        var assembly = typeof(StudioLocalization).Assembly;
        return
        [
            .. assembly.GetManifestResourceNames().Where(static name => name.EndsWith(".strings", StringComparison.Ordinal))
                .Select(resource =>
                {
                    using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                    return StringTableJson.Load(reader.ReadToEnd());
                }),
        ];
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

    static StringTable LoadTable(string locale) => LoadTables().Single(table => table.Locale == locale);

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

    // A label table row such as (BrickFilter.All, "All", 36f): the Bricks panel translates these when it draws them.
    [GeneratedRegex(@"\(\s*\w+\.\w+,\s*""((?:\\.|[^""\\])*)"",\s*\d+f\)")]
    private static partial Regex LabelTableRow();

    [GeneratedRegex(@"MenuLabel\s*=\s*""((?:\\.|[^""\\])*)""")]
    private static partial Regex MenuLabelLiteral();

    // The title is the second argument of a command descriptor; a title built by concatenation or interpolation is skipped.
    [GeneratedRegex(@"new CommandDescriptor\(\s*[^,]+,\s*""((?:\\.|[^""\\])*)""\s*,")]
    private static partial Regex CommandTitle();

    /// <summary>The text of a call's first argument: everything before the first comma outside strings and brackets.</summary>
    static string FirstArgument(string arguments)
    {
        var depth = 0;
        var inString = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            var character = arguments[index];
            if (inString)
            {
                if (character == '\\')
                {
                    index++;
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (character)
            {
                case '"':
                    inString = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    return arguments[..index];
            }
        }

        return arguments;
    }

    static IEnumerable<string> Literals(string text) =>
        StringLiteral().Matches(text).Select(static literal => Regex.Unescape(literal.Groups[1].Value));

    /// <summary>
    /// Every string the shell draws that a source scan can see: the literal first argument of each <c>T(...)</c> and
    /// <c>Localized(...)</c> call, the label rows of the Bricks panel, the <c>MenuLabel</c> literals, and the settings page
    /// paths, titles and descriptions; plus, apart, the literal titles of command descriptors.
    /// </summary>
    static (SortedSet<string> Sources, SortedSet<string> Titles) AuthoredStrings(string root)
    {
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        var titles = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var text in SourceFiles(root, ScannedDirectories).Select(File.ReadAllText))
        {
            foreach (Match call in TranslationCall().Matches(text))
            {
                sources.UnionWith(Literals(FirstArgument(call.Groups[1].Value)));
            }

            foreach (Match row in LabelTableRow().Matches(text))
            {
                sources.Add(Regex.Unescape(row.Groups[1].Value));
            }

            foreach (Match label in MenuLabelLiteral().Matches(text))
            {
                sources.Add(Regex.Unescape(label.Groups[1].Value));
            }

            foreach (Match title in CommandTitle().Matches(text))
            {
                titles.Add(Regex.Unescape(title.Groups[1].Value));
            }

            foreach (Match setting in SettingAttribute().Matches(text))
            {
                sources.UnionWith(setting.Groups[1].Value.Split('/'));
                if (SettingDescription().Match(setting.Groups[2].Value) is { Success: true } description)
                {
                    sources.Add(string.Concat(Literals(description.Groups[1].Value)));
                }
            }
        }

        return (sources, titles);
    }

    /// <summary>A command title is covered when the table translates it whole, or each side of its <c>Area: Name</c> split.</summary>
    static bool TitleIsCovered(string title, HashSet<string> keys) =>
        keys.Contains(title) || title.Split(": ").All(keys.Contains);

    /// <summary>Every embedded table loads in strict mode, so each message of it is a valid pattern.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void EmbeddedTablesHaveOnlyValidMessages(string locale)
    {
        var table = LoadTable(locale);

        Assert.Equal(table.Entries.Count,
            ProjectStringTables.Validated(table, NullLogger.Instance, strict: true, $"{locale}.strings").Entries.Count);
    }

    /// <summary>
    /// Every embedded table has an entry for each shell string a source scan finds: the literal first argument of
    /// <c>T(...)</c> and <c>Localized(...)</c> calls, the Bricks panel's label rows, <c>MenuLabel</c> literals, settings
    /// paths, titles and descriptions, and every literal command title (whole, or both sides of <c>Area: Name</c>), in
    /// <c>Turian/Editor</c>, <c>Gaya.Host</c> and <c>Gaya.Packages.Editor</c>. It cannot see a string built at run time:
    /// interpolated or concatenated titles, a label passed in a variable (<c>T(label)</c>), names read from brick manifests
    /// or user code, and text owned by Guinevere or by <c>MASS4.Bricks</c> attributes; those need their own tests.
    /// </summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void EveryAuthoredShellStringHasAnEntry(string locale)
    {
        var root = RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var keys = LoadTable(locale).Entries.Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var (sources, titles) = AuthoredStrings(root);

        // The scan itself must keep finding each kind of site, or the check below would pass on nothing.
        Assert.Contains("Search bricks", sources);
        Assert.Contains("Everything", sources);
        Assert.Contains("Commands ({0})", sources);
        Assert.Contains("Reset Layout", sources);
        Assert.Contains("File: Save", titles);

        Assert.DoesNotContain(sources, source => !keys.Contains(source));
        Assert.DoesNotContain(titles, title => !TitleIsCovered(title, keys));
    }

    /// <summary>Every entry of every table keeps its key equal to its source and translates that source when its locale is active.</summary>
    [Theory]
    [MemberData(nameof(Locales))]
    public void EveryEntryTranslatesItsSourceInItsLocale(string locale)
    {
        var table = LoadTable(locale);
        var lenient = ProjectStringTables.Validated(table, NullLogger.Instance, strict: false, $"{locale}.strings");
        var english = new StudioLocalization();
        var localization = new StudioLocalization();
        localization.SetLocale(locale);

        Assert.Equal(table.Entries.Count, lenient.Entries.Count);
        foreach (var entry in table.Entries)
        {
            Assert.Equal(entry.Source, entry.Key);
            Assert.False(string.IsNullOrWhiteSpace(entry.Translation), $"{locale}: '{entry.Source}' has no translation.");

            if (entry.Source.Contains(", plural,", StringComparison.Ordinal))
            {
                var shown = localization.T(entry.Source, 3);
                Assert.DoesNotContain(", plural,", shown);
                Assert.Contains("3", shown);
                Assert.NotEqual(english.T(entry.Source, 3), shown);
            }
            else
            {
                Assert.Equal(entry.Translation, localization.T(entry.Source));
            }
        }
    }

    /// <summary>The authored English shell sources, command titles included, are all valid message patterns.</summary>
    [Fact]
    public void AuthoredShellSourcesAreValidPatterns()
    {
        var root = RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var formatter = new MessageFormatter();
        var (sources, titles) = AuthoredStrings(root);

        var invalid = LocalizationSourceExtractor.Extract(SourceFiles(root, ScannedDirectories))
            .Concat(sources).Concat(titles).Where(text => formatter.Validate(text).Count != 0).ToArray();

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
        Assert.Equal("1 Asset", localization.T(AssetsPlural, 1));
        Assert.Equal("5 Assets", localization.T(AssetsPlural, 5));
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
