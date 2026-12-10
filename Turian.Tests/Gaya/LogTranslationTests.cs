namespace Turian.Tests;

/// <summary>
/// Log messages are translated when Output draws them, never when they are logged: the buffered line keeps its English text,
/// template and values, and every cache of drawn text follows the language.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class LogTranslationTests
{
    const string Opened = "Opened {Count} file(s) in {Path}";
    const string Slow = "Slow step {Step}";
    const string Counted = "Counted {Count} thing(s)";
    const string Untranslated = "Nothing translates {This}";
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    static ILogger Game => LogBuffer.Provider.CreateLogger("Game");

    // The shipped Portuguese table plus entries for the messages these tests log.
    static StudioLocalization Localized()
    {
        var text = new StudioLocalization();
        var table = new StringTable("pt-BR");
        foreach (var entry in StudioLocalizationTests.LoadTable("pt-BR").Entries)
        {
            table.Add(entry);
        }

        table.Add(Entry(Opened, "Abriu {Count, plural, one {# arquivo} other {# arquivos}} em {Path}"));
        table.Add(Entry(Slow, "Passo lento\n{Step}\nfim"));
        table.Add(Entry(Counted, "Contou {Count, plural, one {# coisa} other {# coisas}}"));
        text.AddTable(table);
        return text;
    }

    static StringTableEntry Entry(string key, string translation) =>
        new() { Key = key, Source = key, Translation = translation };

    /// <summary>The logger state's template and named values are kept beside the unchanged formatted text.</summary>
    [Fact]
    public void BufferLoggerCapturesTheTemplateAndTypedValues()
    {
        LogBuffer.Clear();
        Game.LogInformation(Opened, 3, "x");
        var line = LogBuffer.Latest!.Value;

        Assert.Equal("Opened 3 file(s) in x", line.Text);
        Assert.Equal(Opened, line.Template);
        Assert.Equal(3, line.Values["Count"]);
        Assert.Equal("x", line.Values["Path"]);
        Assert.Equal("", line.Suffix);
        Assert.Equal(line.Text, line.Message);
        Assert.Equal(new[] { new LogProperty("Count", "3"), new LogProperty("Path", "x") }, line.Properties);
        LogBuffer.Clear();
    }

    /// <summary>Only primitives stay typed: enums, lists and objects are text by the time the event ends.</summary>
    [Fact]
    public void ValuesAreDetachedFromTheirObjects()
    {
        LogBuffer.Clear();
        var failure = new InvalidOperationException("boom");
        Game.LogError(failure, "{Level} {Items} {Address} {Nothing} {When}", LogLevel.Warning, new List<int> { 1, 2 },
            new Uri("http://example.test"), null, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var line = LogBuffer.Latest!.Value;

        Assert.Equal(["Warning", "1, 2", "http://example.test/", "(null)"],
            new[] { "Level", "Items", "Address", "Nothing" }.Select(name => line.Values[name]));
        Assert.IsType<DateTime>(line.Values["When"]);
        Assert.StartsWith(Environment.NewLine, line.Suffix);
        Assert.EndsWith(failure.ToString(), line.Text);
        Assert.Equal(line.Text[..^line.Suffix.Length], line.Message);
        Assert.Contains(failure.ToString(), line.Suffix);
        LogBuffer.Clear();
    }

    /// <summary>An event without a message template keeps only its text.</summary>
    [Fact]
    public void AnEventWithoutATemplateHasNone()
    {
        LogBuffer.Clear();
        Game.Log(LogLevel.Information, new EventId(1), "plain", null, static (state, _) => state);
        var line = LogBuffer.Latest!.Value;

        Assert.Null(line.Template);
        Assert.Empty(line.Values);
        Assert.Equal("plain", line.Text);
        LogBuffer.Clear();
    }

    /// <summary>The shipped table translates counted messages through ICU plurals, one and many alike.</summary>
    [Fact]
    public void CountedMessagesRenderTheirPlurals()
    {
        var english = new StudioLocalization();
        var portuguese = new StudioLocalization();
        portuguese.SetLocale("pt-BR");
        const string restored = "Restored {Count} open document(s)";
        const string registered = "Registered {Count}/{Total} user type(s) from manifest";

        Assert.False(english.TryTranslateLog(restored, Values(("Count", 1)), out var same));
        Assert.Equal(restored, same);
        Assert.Equal(["1 documento aberto restaurado", "5 documentos abertos restaurados", "0 documento aberto restaurado"],
            [Translate(portuguese, restored, ("Count", 1)), Translate(portuguese, restored, ("Count", 5)),
                Translate(portuguese, restored, ("Count", 0))]);
        Assert.Equal("1 de 4 tipo do usuário registrado a partir do manifesto",
            Translate(portuguese, registered, ("Count", 1), ("Total", 4)));
        Assert.Equal("3 de 4 tipos do usuário registrados a partir do manifesto",
            Translate(portuguese, registered, ("Count", 3), ("Total", 4)));
    }

    static Dictionary<string, object?> Values(params (string Name, object? Value)[] values) =>
        values.ToDictionary(static pair => pair.Name, static pair => pair.Value, StringComparer.Ordinal);

    static string Translate(StudioLocalization text, string template, params (string Name, object? Value)[] values)
    {
        Assert.True(text.TryTranslateLog(template, Values(values), out var shown), template);
        return shown;
    }

    /// <summary>
    /// A language without an entry, or a translation that cannot be formatted, leaves the English message, and the attempt
    /// neither throws nor adds a line to the buffer.
    /// </summary>
    [Fact]
    public void UntranslatedAndBadTranslationsFallBackQuietly()
    {
        LogBuffer.Clear();
        var text = Localized();
        text.SetLocale("pt-BR");
        var before = LogBuffer.ReadChanges(0).LastId;

        Assert.False(text.TryTranslateLog(Untranslated, Values(("This", "x")), out var english));
        Assert.Equal(Untranslated, english);
        // A plural cannot count a value that is not a number.
        Assert.False(text.TryTranslateLog(Counted, Values(("Count", "many")), out _));
        // A translation that names a value the event lacks is not shown half filled.
        Assert.False(text.TryTranslateLog(Opened, Values(("Count", 2)), out _));
        Assert.True(text.TryTranslateLog(Opened, Values(("Count", 2), ("Path", "p")), out var shown));

        Assert.Equal("Abriu 2 arquivos em p", shown);
        Assert.Equal(before, LogBuffer.ReadChanges(0).LastId);
    }

    /// <summary>One panel and its language service, drawn frame by frame on its own surface.</summary>
    sealed class Output : IDisposable
    {
        readonly BuildManager build = new(new AppSettings(), NullLogger.Instance);
        readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1200, 600));
        readonly Font font = Font.FromFamilyName("sans-serif", 14);
        readonly Gui gui;

        internal Output(StudioLocalization text)
        {
            var input = Substitute.For<IInputHandler>();
            input.MousePosition.Returns(new Vector2(-1));
            input.GetTypedCharacters().Returns("");
            gui = new Gui { Input = input };
            var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(), services, NullLogger.Instance);
            var settings = new OutputPanelSettings { ClearOnRecompile = false, EntryLines = 3 };
            Text = text;
            Panel = new OutputPanel(NullLogger.Instance, settings, new OutputLogBridge(settings, play, build),
                new SettingsService(), Substitute.For<IFocusTracker>(), text);
            Draw();
        }

        internal StudioLocalization Text { get; }

        internal OutputPanel Panel { get; }

        internal void Draw()
        {
            for (var frame = 0; frame < 4; frame++)
            {
                surface.Canvas.Clear(SKColors.Black);
                gui.Time.Update(0.5);
                InspectorFormsRenderingTests.Frame(gui, surface, font, Panel.Render);
            }
        }

        internal IReadOnlyList<LogRow> Rows => Read<IReadOnlyList<LogRow>>("rows");

        internal string Detail => Read<string>("detailVisibleText");

        internal float Height(int row)
        {
            var offsets = Read<List<float>>("rowOffsets");
            var start = Read<int>("offsetStart");
            return offsets[start + row + 1] - offsets[start + row];
        }

        internal void Select(int row)
        {
            ((LogSelection)typeof(OutputPanel).GetField("selection", Fields)!.GetValue(Panel)!).Set(Rows, row);
            typeof(OutputPanel).GetField("selectedIndex", Fields)!.SetValue(Panel, row);
        }

        // A digest of the pixels of a row, so a different text shows as a different value.
        internal string Pixels(int row)
        {
            var id = $"gaya.turian.output/row/{Rows[row].Id}";
            var rect = Nodes(gui.RootNode!).Single(node => node.Id == id).Rect;
            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);
            var bytes = new List<byte>();
            for (var y = (int)rect.Y; y < (int)(rect.Y + rect.H); y++)
            {
                for (var x = (int)rect.X; x < (int)(rect.X + rect.W); x++)
                {
                    bytes.AddRange(BitConverter.GetBytes((uint)bitmap.GetPixel(x, y)));
                }
            }

            return Convert.ToHexString(SHA256.HashData([.. bytes]));
        }

        T Read<T>(string name) => (T)typeof(OutputPanel).GetField(name, Fields)!.GetValue(Panel)!;

        static IEnumerable<LayoutNode> Nodes(LayoutNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));

        public void Dispose()
        {
            font.Dispose();
            surface.Dispose();
            build.Dispose();
            services.Dispose();
        }
    }

    /// <summary>
    /// A row, its cached height and the detail pane drawn in English follow a language switch and back, an untranslated
    /// message stays English, and drawing adds nothing to the buffer.
    /// </summary>
    [Fact]
    public void DrawnRowsHeightsAndDetailFollowTheLanguage()
    {
        LogBuffer.Clear();
        var text = Localized();
        using var live = new Output(text);
        Game.LogInformation(Opened, 1, "a");
        Game.LogInformation(Slow, 7);
        Game.LogInformation(Untranslated, "z");
        live.Draw();
        live.Select(0);
        live.Draw();
        var buffered = LogBuffer.ReadChanges(0).LastId;
        var englishRow = live.Pixels(0);
        var englishHeight = live.Height(1);
        var englishDetail = live.Detail;

        text.SetLocale("pt-BR");
        live.Draw();
        var portugueseRow = live.Pixels(0);
        var portugueseDetail = live.Detail;
        var slowHeight = live.Height(1);
        var untranslatedHeight = live.Height(2);

        using var fresh = new Output(Localized());
        fresh.Text.SetLocale("pt-BR");
        fresh.Draw();
        fresh.Select(0);
        fresh.Draw();

        Assert.NotEqual(englishRow, portugueseRow);
        Assert.Equal(fresh.Pixels(0), portugueseRow);
        Assert.Contains("Abriu 1 arquivo em a", portugueseDetail);
        Assert.Contains("Original: Opened 1 file(s) in a", portugueseDetail);
        Assert.Contains("Opened 1 file(s) in a", englishDetail);
        Assert.DoesNotContain("Original:", englishDetail);
        Assert.True(slowHeight > englishHeight, "the three translated lines make the row taller");
        Assert.Equal(untranslatedHeight, live.Height(2));
        Assert.Equal("Nothing translates z", live.Rows[2].Line.Text);
        Assert.Null(text.TranslatedLog(live.Rows[2].Line));
        Assert.Equal("Opened 1 file(s) in a", live.Rows[0].Line.Text);
        Assert.Equal(buffered, LogBuffer.ReadChanges(0).LastId);

        text.SetLocale("en");
        live.Draw();

        Assert.Equal(englishRow, live.Pixels(0));
        Assert.Equal(englishHeight, live.Height(1));
        Assert.Equal(englishDetail, live.Detail);
        Assert.Equal(buffered, LogBuffer.ReadChanges(0).LastId);
        LogBuffer.Clear();
    }

    /// <summary>The status bar's latest message is drawn in the language and follows it, once per message and language.</summary>
    [Fact]
    public void TheLatestMessageFollowsTheLanguage()
    {
        LogBuffer.Clear();
        var text = Localized();
        Game.LogInformation(Opened, 2, "a");
        var line = LogBuffer.Latest!.Value;
        var chrome = typeof(LastLogChrome).GetMethod("FirstLine", Fields)!;
        var latest = new LastLogChrome(new OutputRevealService(), Substitute.For<IShellHost>(), text);
        string Shown() => (string)chrome.Invoke(latest, [text.TranslatedLog(line) ?? line.Text])!;

        var english = Shown();
        text.SetLocale("pt-BR");
        var portuguese = Shown();
        text.SetLocale("en");

        Assert.Equal("Opened 2 file(s) in a", english);
        Assert.Equal("Abriu 2 arquivos em a", portuguese);
        Assert.Equal(english, Shown());
        Assert.Same(text.TranslatedLog(line), text.TranslatedLog(line));
        LogBuffer.Clear();
    }

    /// <summary>
    /// A search finds a message by its English text and by its translation; collapse and the stored text stay English, so an
    /// export reads the same in any language.
    /// </summary>
    [Fact]
    public void SearchMatchesBothLanguagesWhileCollapseAndExportStayEnglish()
    {
        LogBuffer.Clear();
        var text = Localized();
        // One call site twice, since collapse also compares where a message was logged.
        foreach (var path in new[] { "a", "a", "b" })
        {
            Game.LogInformation(Opened, 1, path);
        }

        var changes = LogBuffer.ReadChanges(0);

        IReadOnlyList<LogRow> Project(string filter, bool collapse)
        {
            var projection = new LogProjection();
            projection.Update(changes, new LogProjectionOptions(filter, true, true, true, collapse, true, true,
                text.ActiveLocale, text.TranslatedLog));
            return projection.Rows;
        }

        Assert.Equal([3, 0], [Project("Opened", false).Count, Project("arquivo", false).Count]);
        text.SetLocale("pt-BR");
        var portuguese = Project("arquivo em a", false);
        var collapsed = Project("", true);

        Assert.Equal([3, 3, 2], [Project("Opened", false).Count, Project("arquivo", false).Count, portuguese.Count]);
        Assert.Equal([2, 1], collapsed.Select(static row => row.Count));
        Assert.All(collapsed, static row => Assert.StartsWith("Opened 1 file(s) in ", row.Line.Text));
        Assert.Equal(["Opened 1 file(s) in a", "Opened 1 file(s) in a", "Opened 1 file(s) in b"],
            Project("", false).Select(static row => row.Line.Text));
        LogBuffer.Clear();
    }
}
