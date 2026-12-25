namespace Turian.Tests;

/// <summary>Checks the Turian studio plugin's contributions are consistent with each other.</summary>
public class StudioContributionsTests
{
    /// <summary>The grid settings page and Scene view share one live settings object.</summary>
    [Fact]
    public void SceneGridSettingsPageSharesViewportPreferences()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IShortcutService>());
        services.AddSingleton(Substitute.For<IFocusTracker>());
        services.AddSingleton(Substitute.For<IEditorSettings>());
        var pages = new List<SettingsPageDescriptor>();
        var context = Substitute.For<IPluginContext>();
        context.CommandLineArgs.Returns([]);
        context.Services.Returns(services);
        context.Settings.When(registry => registry.Register(Arg.Any<object>(), Arg.Any<Func<bool>>()))
            .Do(call => pages.Add(new SettingsPageDescriptor(call.Arg<object>())
            { VisibleWhen = call.Arg<Func<bool>>() }));
        new GayaPlugin().Configure(context);
        var page = Assert.Single(pages, item => item.Id == "gaya.turian.sceneGrid");
        var settings = Assert.IsType<SceneGridSettings>(page.Target);
        using var provider = services.BuildServiceProvider();
        var camera = provider.GetRequiredService<EditorCameraSettings>();
        Assert.Same(settings, camera.Grid);
        Assert.Equal("Scene Viewer/Grid", page.Path);
        Assert.False(page.VisibleWhen!());
        Assert.Same(camera.Gizmos, pages.Single(item => item.Id == "gaya.turian.sceneGizmos").Target);
        Assert.Same(camera.Tools, pages.Single(item => item.Id == "gaya.turian.sceneTransform").Target);
        var environment = pages.Single(item => item.Id == "gaya.turian.sceneViewer");
        Assert.Same(camera.View, environment.Target);
        Assert.Equal("Scene Viewer", environment.Path);
        Assert.Equal(new Vector3(0.39f, 0.58f, 0.93f), camera.View.EmptySkyColor);
        Assert.NotNull(camera.Navigation);
        settings.CellSize = 3;
        settings.HalfExtent = 5;
        var drawing = new Gizmos();
        GroundGrid.Draw(drawing, Vector3.Zero, camera.Grid);
        Assert.All(drawing.WorldLines, line => Assert.Equal(0f, line.A.X % 3));
    }

    internal sealed record Contributions(
        List<CommandDescriptor> Commands,
        List<MenuItemDescriptor> Menus,
        List<KeyBinding> Shortcuts,
        List<PanelDescriptor> Panels,
        List<ChromeDescriptor> Chrome);

    internal static Contributions Configure()
    {
        var found = new Contributions([], [], [], [], []);
        var context = Substitute.For<IPluginContext>();
        context.CommandLineArgs.Returns([]);
        context.Commands.When(r => r.Register(Arg.Any<CommandDescriptor>()))
            .Do(call => found.Commands.Add(call.Arg<CommandDescriptor>()));
        context.Menus.When(r => r.Add(Arg.Any<MenuItemDescriptor>()))
            .Do(call => found.Menus.Add(call.Arg<MenuItemDescriptor>()));
        context.Shortcuts.When(r => r.Add(Arg.Any<KeyBinding>()))
            .Do(call => found.Shortcuts.Add(call.Arg<KeyBinding>()));
        context.Panels.When(r => r.Register(Arg.Any<PanelDescriptor>()))
            .Do(call => found.Panels.Add(call.Arg<PanelDescriptor>()));
        context.Chrome.When(r => r.Register(Arg.Any<ChromeDescriptor>()))
            .Do(call => found.Chrome.Add(call.Arg<ChromeDescriptor>()));

        new GayaPlugin().Configure(context);
        return found;
    }

    /// <summary>Command ids are unique, and every menu entry and studio shortcut runs a registered command.</summary>
    [Fact]
    public void MenusAndShortcutsTargetRegisteredCommands()
    {
        var contributions = Configure();
        var ids = contributions.Commands.Select(command => command.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(contributions.Menus, item => Assert.Contains(item.CommandId, ids));
        var studioShortcuts = contributions.Shortcuts
            .Where(binding => binding.CommandId.StartsWith("gaya.turian.", StringComparison.Ordinal));
        Assert.All(studioShortcuts, binding => Assert.Contains(binding.CommandId, ids));
    }

    /// <summary>Ctrl+N opens a temporary scene through the File menu command and is disabled during play.</summary>
    [Fact]
    public void NewSceneCommandCreatesATemporaryTab()
    {
        var contributions = Configure();
        var command = Assert.Single(contributions.Commands, item => item.Id == "gaya.turian.newScene");
        Assert.Contains(contributions.Menus, item => item.CommandId == command.Id && item.MenuId == MenuIds.File);
        var binding = Assert.Single(contributions.Shortcuts, item => item.CommandId == command.Id);
        Assert.Equal(new KeyStroke(GKey.N, KeyModifiers.Ctrl), binding.Stroke);

        var database = new AssetDatabase();
        using var workspace = new AssetWorkspace(new AssetManager(), new SettingsService());
        var host = Substitute.For<IPlaySceneHost>();
        host.CurrentSceneRoot.Returns(new Node());
        using var provider = new ServiceCollection()
            .AddSingleton(workspace)
            .AddSingleton(sp => new PlayModeService(host, database, sp, NullLogger.Instance))
            .BuildServiceProvider();
        Assert.True(command.CanExecute!(provider));
        command.Execute(provider);
        Assert.IsType<TemporaryScene>(workspace.Active!.Asset);
        var play = provider.GetRequiredService<PlayModeService>();
        try
        {
            Assert.True(play.Start());
            Assert.False(command.CanExecute(provider));
        }
        finally
        {
            play.Stop();
        }
    }

    /// <summary>Configuring twice yields the same contributions, so a reloaded plugin registers identically.</summary>
    [Fact]
    public void ConfigureIsRepeatable()
    {
        var first = Configure();
        var second = Configure();

        Assert.Equal(first.Commands.Select(static c => c.Id), second.Commands.Select(static c => c.Id));
        Assert.Equal(first.Panels.Select(static p => p.Id), second.Panels.Select(static p => p.Id));
        Assert.Contains(first.Commands, static command => command.Id == "gaya.turian.save");
    }

    /// <summary>Modal dialogs render independently of the application bar's widgets and drag region.</summary>
    [Fact]
    public void DialogsUseTheOverlaySlot()
    {
        var contributions = Configure();
        Assert.Equal(["gaya.turian.projectSwitcher"],
            contributions.Chrome.Where(static item => item.Slot == ChromeSlot.MenuBarStart).Select(static item => item.Id));
        Assert.Equal(["gaya.turian.openCSharpProjectToolbar", "gaya.turian.playToolbar"],
            contributions.Chrome.Where(static item => item.Slot == ChromeSlot.MenuBar).Select(static item => item.Id));
        Assert.Equal(["gaya.turian.fileDialog", "gaya.turian.unsavedChangesDialog",
                "gaya.turian.confirmDialog", "gaya.turian.aboutDialog", "gaya.turian.notifications"],
            contributions.Chrome.Where(static item => item.Slot == ChromeSlot.Overlay).Select(static item => item.Id));
    }
}
