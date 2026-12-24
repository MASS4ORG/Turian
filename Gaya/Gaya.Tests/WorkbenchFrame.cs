namespace Gaya.Tests;

/// <summary>
/// A headless Gaya workbench with isolated settings and layout files, drawn through both GUI passes. Also compiled
/// into the engine test project so its chrome tests share the same harness.
/// </summary>
sealed class WorkbenchFrame : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), $"gaya-chrome-{Guid.NewGuid():N}");
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(800, 600));
    readonly Font font = Font.FromFamilyName("sans-serif", 14);
    readonly GayaApplication application;

    /// <summary>Creates an isolated workbench with temporary settings and layout files.</summary>
    /// <param name="zoom">A font scale to apply, or null for the default.</param>
    /// <param name="identity">The window identity service to register, if any.</param>
    /// <param name="layoutPath">A layout file the caller owns, to restart over; a private temporary one when null.</param>
    /// <param name="configure">Contributes panels and kinds before the workbench is built, as plugins do.</param>
    /// <param name="localization">The shell language service to register, if any.</param>
    /// <param name="register">Registers further services.</param>
    public WorkbenchFrame(float? zoom = null, IWindowIdentity? identity = null, string? layoutPath = null,
        Action<GayaApplication>? configure = null, IShellLocalization? localization = null,
        Action<IServiceCollection>? register = null)
    {
        Directory.CreateDirectory(directory);
        var settings = new EditorSettings(NullLogger.Instance, Path.Combine(directory, "settings.json"));
        var themes = new ThemeService();
        var registrations = new ServiceCollection().AddSingleton<ILogger>(NullLogger.Instance)
            .AddSingleton<IEditorSettings>(settings).AddSingleton<IThemeService>(themes)
            .AddSingleton<ISettingsFieldEditors>(FieldEditors).AddSingleton(Blocker);
        register?.Invoke(registrations);
        if (identity is not null)
        {
            registrations.AddSingleton(identity);
        }

        if (localization is not null)
        {
            registrations.AddSingleton(localization);
        }

        var services = registrations.BuildServiceProvider();
        application = new GayaApplication(services, new PanelRegistry(), new CommandRegistry(),
            new MenuRegistry(), Chrome, Shortcuts,
            new FocusTracker(), [], settings: settings, themes: themes);
        configure?.Invoke(application);
        Workbench = new Workbench(application, null,
            new WorkbenchLayoutStore(NullLogger.Instance, layoutPath ?? Path.Combine(directory, "layout.json")));
        if (zoom is { } scale)
        {
            application.Themes.SetScale(ThemeTokens.Default.FontSize, scale);
        }

        Input.MousePosition.Returns(new Vector2(-1, -1));
        Input.PrevMousePosition.Returns(new Vector2(-1, -1));
        Gui.Input = Input;
    }

    /// <summary>The custom settings editors the Settings panel draws members with.</summary>
    public SettingsFieldEditors FieldEditors { get; } = new();
    /// <summary>The contributions rendered by the workbench.</summary>
    public ChromeRegistry Chrome { get; } = new();
    /// <summary>The key bindings the workbench dispatches.</summary>
    public ShortcutService Shortcuts { get; } = new(NullLogger.Instance);
    /// <summary>The input state supplied to both passes.</summary>
    public IInputHandler Input { get; } = Substitute.For<IInputHandler>();
    /// <summary>The persistent GUI context for the headless frames.</summary>
    public Gui Gui { get; } = new();
    /// <summary>The shell under test.</summary>
    public Workbench Workbench { get; }
    /// <summary>The service controlling the modal input blocker.</summary>
    public IUiBlocker Blocker { get; } = Substitute.For<IUiBlocker>();
    /// <summary>The commands available to menus and the command palette.</summary>
    public CommandRegistry Commands => application.Commands;
    /// <summary>The registered menu entries.</summary>
    public MenuRegistry Menus => application.Menus;
    /// <summary>The page registry and persistence used by the workbench.</summary>
    public EditorSettings Settings => application.Settings;
    /// <summary>The services used by contributed panels.</summary>
    public IServiceProvider Services => application.Services;
    /// <summary>The themes available to menus and the Appearance settings page.</summary>
    public ThemeService Themes => application.Themes;
    /// <summary>The panels rendered by the workbench.</summary>
    public PanelRegistry Panels => application.Panels;
    /// <summary>The open documents the workbench follows.</summary>
    public DocumentService Documents => application.Documents;
    /// <summary>The document kinds the workbench seeds layouts for.</summary>
    public DocumentKindRegistry DocumentKinds => application.DocumentKinds;

    /// <summary>Draws both passes, optionally mutating contributions after layout is calculated.</summary>
    public void Draw(Action? betweenPasses = null)
    {
        Gui.Time.Update(0.016);
        Gui.SetStage(Pass.Pass1Build);
        Gui.BeginFrame(surface.Canvas, font, font);
        Workbench.Render(Gui);
        Gui.CalculateLayout();
        betweenPasses?.Invoke();
        Gui.SetStage(Pass.Pass2Render);
        Workbench.Render(Gui);
        Gui.Render();
        Gui.EndFrame();
    }

    /// <summary>Writes the workbench's offscreen surface for visual inspection.</summary>
    public void Capture(string path)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    /// <summary>Releases the host and drawing surface and deletes its temporary files.</summary>
    public void Dispose()
    {
        Workbench.Dispose();
        application.Dispose();
        surface.Dispose();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Runs one complete two-pass frame of a standalone <paramref name="render"/> callback.</summary>
    public static void Render(Gui gui, SKSurface surface, Font font, Action<Gui> render)
    {
        gui.SetStage(Pass.Pass1Build);
        gui.BeginFrame(surface.Canvas, font, font);
        render(gui);
        gui.CalculateLayout();
        gui.SetStage(Pass.Pass2Render);
        render(gui);
        gui.Render();
        gui.EndFrame();
    }

    /// <summary>Enumerates <paramref name="node"/> and every node beneath it, depth first.</summary>
    public static IEnumerable<LayoutNode> Descendants(LayoutNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }
}
