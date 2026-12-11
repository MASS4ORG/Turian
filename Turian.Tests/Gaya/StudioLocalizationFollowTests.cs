namespace Turian.Tests;

/// <summary>
/// Panels keep text they drew or built earlier. After the language changes, each must show the same pixels a panel
/// built in that language shows, so nothing is left behind in the old one.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class StudioLocalizationFollowTests
{
    /// <summary>One panel on its own surface, drawn frame by frame.</summary>
    sealed class PanelFrame : IDisposable
    {
        readonly SKSurface surface;
        readonly Font font = Font.FromFamilyName("sans-serif", 14);
        readonly Action<Gui> render;

        internal readonly Gui Gui;

        internal PanelFrame(Action<Gui> render, int width = 1200, int height = 600)
        {
            this.render = render;
            var input = Substitute.For<IInputHandler>();
            input.MousePosition.Returns(new Vector2(-1));
            input.GetTypedCharacters().Returns("");
            Gui = new Gui { Input = input };
            surface = SKSurface.Create(new SKImageInfo(width, height));
            Draw();
        }

        /// <summary>Draws frames half a second apart, so layout and animations that depend on earlier frames have settled.</summary>
        internal void Draw()
        {
            for (var frame = 0; frame < 8; frame++)
            {
                // The canvas keeps earlier frames, so text left over from the old language would show through.
                surface.Canvas.Clear(SKColors.Black);
                Gui.Time.Update(0.5);
                InspectorFormsRenderingTests.Frame(Gui, surface, font, render);
            }
        }

        internal LayoutNode Find(string id) => Nodes(Gui.RootNode!).Single(node => node.Id == id);

        /// <summary>A digest of the pixels inside a node, so a different string or none at all shows as a different value.</summary>
        internal string Pixels(string id)
        {
            var rect = Find(id).Rect;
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

        /// <inheritdoc />
        public void Dispose()
        {
            font.Dispose();
            surface.Dispose();
        }

        static IEnumerable<LayoutNode> Nodes(LayoutNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));
    }

    static StudioLocalization Portuguese()
    {
        var localization = new StudioLocalization();
        localization.SetLocale("pt-BR");
        return localization;
    }

    static OutputPanel NewOutput(StudioLocalization localization, out IDisposable disposables)
    {
        LogBuffer.Clear();
        var build = new BuildManager(new AppSettings(), NullLogger.Instance);
        var services = new ServiceCollection().BuildServiceProvider();
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(), services, NullLogger.Instance);
        var settings = new OutputPanelSettings { ClearOnRecompile = false };
        var bridge = new OutputLogBridge(settings, play, build);
        disposables = new Disposables(build, services);
        return new OutputPanel(NullLogger.Instance, settings, bridge, new SettingsService(),
            Substitute.For<IFocusTracker>(), localization);
    }

    sealed class Disposables(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
        }
    }

    /// <summary>
    /// The Output search box draws its placeholder from the language every frame, so switching language repaints it. The
    /// pixels equal those of a box built in Portuguese, which also holds for a box that was already open.
    /// </summary>
    [Fact]
    public void OutputSearchPlaceholderFollowsTheLanguage()
    {
        var localization = new StudioLocalization();
        var panel = NewOutput(localization, out var owned);
        using var shown = owned;
        using var live = new PanelFrame(panel.Render);
        var english = live.Pixels("gaya.turian.output/filter");

        localization.SetLocale("pt-BR");
        live.Draw();
        var switched = live.Pixels("gaya.turian.output/filter");

        var fresh = NewOutput(Portuguese(), out var freshOwned);
        using var freshShown = freshOwned;
        using var rebuilt = new PanelFrame(fresh.Render);

        Assert.NotEqual(english, switched);
        Assert.Equal(rebuilt.Pixels("gaya.turian.output/filter"), switched);
    }

    /// <summary>
    /// The Output detail pane caches the rich text of its row. With the pane open in English, a language switch rebuilds
    /// the Category, Event, Timestamp and Level lines in Portuguese, and switching back restores English.
    /// </summary>
    [Fact]
    public void OutputDetailPaneFollowsTheLanguage()
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var localization = new StudioLocalization();
        var panel = NewOutput(localization, out var owned);
        using var shown = owned;
        LogBuffer.Provider.CreateLogger("Game").Log(LogLevel.Warning, new EventId(7, "Boot"), "hello");
        using var live = new PanelFrame(panel.Render);
        var rows = (IReadOnlyList<LogRow>)typeof(OutputPanel).GetField("rows", fields)!.GetValue(panel)!;
        ((LogSelection)typeof(OutputPanel).GetField("selection", fields)!.GetValue(panel)!).Set(rows, 0);
        typeof(OutputPanel).GetField("selectedIndex", fields)!.SetValue(panel, 0);
        string Detail()
        {
            live.Draw();
            return (string)typeof(OutputPanel).GetField("detailVisibleText", fields)!.GetValue(panel)!;
        }

        var english = Detail();
        localization.SetLocale("pt-BR");
        var portuguese = Detail();
        localization.SetLocale("en");
        var back = Detail();

        Assert.Contains("Category: Game", english);
        Assert.Contains("Event: Boot", english);
        Assert.Contains("Timestamp: ", english);
        Assert.Contains("Level: Warning", english);
        Assert.Contains("Categoria: Game", portuguese);
        Assert.Contains("Evento: Boot", portuguese);
        Assert.Contains("Data e hora: ", portuguese);
        Assert.Contains("Nível: Aviso", portuguese);
        Assert.DoesNotContain("Category:", portuguese);
        Assert.Equal(english.Split("Timestamp:")[0], back.Split("Timestamp:")[0]);
        Assert.Contains("Level: Warning", back);
        LogBuffer.Clear();
    }

    /// <summary>The Asset Browser's search placeholder and filter row repaint in the new language, as the details headers rename.</summary>
    [Fact]
    public void AssetBrowserToolbarAndDetailsHeadersFollowTheLanguage()
    {
        var localization = new StudioLocalization();
        using var browser = new AssetBrowserHarness(AssetBrowserViewMode.Details, localization: localization);
        using var english = browser.Capture();
        var englishSearch = Pixels(browser, english, "assets/searchField");
        var englishTitles = Titles(browser);

        localization.SetLocale("pt-BR");
        browser.Frame();
        using var switched = browser.Capture();
        var switchedSearch = Pixels(browser, switched, "assets/searchField");

        using var fresh = new AssetBrowserHarness(AssetBrowserViewMode.Details, localization: Portuguese());
        using var rebuilt = fresh.Capture();

        Assert.Equal(["Name", "Type", "Size", "Modified"], englishTitles);
        Assert.Equal(["Nome", "Tipo", "Tamanho", "Modificado"], Titles(browser));
        Assert.NotEqual(englishSearch, switchedSearch);
        Assert.Equal(Pixels(fresh, rebuilt, "assets/searchField"), switchedSearch);
    }

    static string[] Titles(AssetBrowserHarness browser) =>
        [.. browser.Field<TableColumns<AssetBrowserTableRow>>("detailsColumns").Select(static column => column.Title)];

    static string Pixels(AssetBrowserHarness browser, SKImage image, string id)
    {
        var rect = browser.Find(id).Rect;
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

    /// <summary>The Inspector's header counts the selection in the new language, through an ICU plural.</summary>
    [Fact]
    public void InspectorHeaderFollowsTheLanguage()
    {
        InspectorHeader(new StudioLocalization(), out var englishPanel, out var englishFrame, out var selection);
        using var panel = englishPanel;
        using var live = englishFrame;
        var english = live.Pixels("inspector/header");

        // A new language needs a fresh frame, not an earlier one, so the header is built again.
        Switch(panel, "pt-BR");
        live.Draw();
        var switched = live.Pixels("inspector/header");

        InspectorHeader(Portuguese(), out var freshPanel, out var freshFrame, out _);
        using var fresh = freshPanel;
        using var rebuilt = freshFrame;

        Assert.NotEqual(english, switched);
        Assert.Equal(rebuilt.Pixels("inspector/header"), switched);
        Assert.Equal(2, selection.SelectedNodes.Count);
    }

    static void Switch(InspectorPanel panel, string locale) =>
        ((StudioLocalization)typeof(InspectorPanel).GetField("text", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(panel)!).SetLocale(locale);

    static void InspectorHeader(StudioLocalization localization, out InspectorPanel panel, out PanelFrame frame,
        out NodeInspectorController selection)
    {
        var assets = new AssetManager();
        selection = new NodeInspectorController(assets);
        var first = new Node { Name = "A" };
        var second = new Node { Name = "B" };
        selection.SelectMany([first, second]);
        panel = new InspectorPanel(selection, assets, new ReferencePicker(null!, null!, null!), null!, null!,
            new InspectorSettings(), null!, null!, null!, null!, null!, null!, new AssetDatabase(),
            localization: localization);
        frame = new PanelFrame(panel.Render, 640, 400);
    }

    /// <summary>
    /// A task keeps its English label, note and status in Core; the panel, the status bar and the loading card show them
    /// in the Studio language, and a failed task reads as failed there.
    /// </summary>
    [Fact]
    public void TaskLabelsNotesAndStatusAreTranslatedWhereDrawn()
    {
        var tasks = new BackgroundTaskManager();
        var text = Portuguese();
        var id = tasks.Submit(new BackgroundTaskSpec { Label = "Starting Play", BlocksUi = true });
        tasks.Start(id);
        using var progress = tasks.ProgressFor(id);
        progress.Report(0, "Generating the projects");
        var blocker = new BackgroundTaskUiBlocker(tasks, text);

        Assert.Equal("Iniciando a execução", blocker.Message);
        Assert.Equal("Gerando os projetos", blocker.Progress!.Detail);

        tasks.Fail(id, "boom");
        var failed = tasks.Snapshot().Single();
        Assert.Equal("Iniciando a execução", TaskText.Label(text, failed));
        Assert.Equal("Falhou", TaskText.Status(text, failed.Status));
        Assert.Equal("Starting Play", TaskText.Label(new StudioLocalization(), failed));
        Assert.Equal("Failed", TaskText.Status(new StudioLocalization(), failed.Status));
    }

    /// <summary>The Background Tasks panel repaints a failed task's row, and its counts line, in the new language.</summary>
    [Fact]
    public void BackgroundTasksPanelFollowsTheLanguage()
    {
        var tasks = new BackgroundTaskManager();
        var id = tasks.Submit(new BackgroundTaskSpec { Label = "Stopping Play" });
        tasks.Start(id);
        tasks.Fail(id, "boom");
        var localization = new StudioLocalization();
        using var live = new PanelFrame(new BackgroundTasksPanel(tasks, localization).Render, 500, 300);
        var english = live.Pixels($"tasks/{id}");

        localization.SetLocale("pt-BR");
        live.Draw();
        var switched = live.Pixels($"tasks/{id}");
        using var rebuilt = new PanelFrame(new BackgroundTasksPanel(tasks, Portuguese()).Render, 500, 300);

        Assert.NotEqual(english, switched);
        Assert.Equal(rebuilt.Pixels($"tasks/{id}"), switched);
        Assert.Equal("2 em execução, 1 concluídas", Portuguese().T("{0} running, {1} finished", 2, 1));
    }

    /// <summary>A count is an ICU plural in both languages, with the language's own forms and zero rule.</summary>
    [Fact]
    public void ObjectAndAssetCountsArePluralsInBothLanguages()
    {
        const string objects = "{0, plural, one {# Object} other {# Objects}}";
        const string assets = "{0, plural, one {# Asset} other {# Assets}}";
        var english = new StudioLocalization();
        var portuguese = Portuguese();

        Assert.Equal(["1 Object", "2 Objects", "1 Asset", "3 Assets"],
            [english.T(objects, 1), english.T(objects, 2), english.T(assets, 1), english.T(assets, 3)]);
        Assert.Equal(["1 objeto", "2 objetos", "0 objeto", "1 recurso", "3 recursos"],
            [portuguese.T(objects, 1), portuguese.T(objects, 2), portuguese.T(objects, 0), portuguese.T(assets, 1),
                portuguese.T(assets, 3)]);
    }
}
