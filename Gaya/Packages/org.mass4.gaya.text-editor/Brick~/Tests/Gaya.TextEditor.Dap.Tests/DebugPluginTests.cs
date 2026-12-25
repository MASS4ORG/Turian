using Microsoft.Extensions.Logging.Abstractions;
using KeyModifiers = Gaya.Sdk.KeyModifiers;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>What the plugin contributes: services, commands with their menu entries and keys, and panels.</summary>
public sealed class DebugPluginTests : IDisposable
{
    readonly ServiceCollection services = [];
    readonly List<CommandDescriptor> commands = [];
    readonly List<MenuItemDescriptor> menus = [];
    readonly List<KeyBinding> keys = [];
    readonly List<PanelDescriptor> panels = [];
    readonly List<ChromeDescriptor> chrome = [];
    readonly List<object> settings = [];
    readonly TestProvider provider;
    readonly Catalog catalog = new();
    readonly FakeDefinition definition = new();
    readonly Workspace workspace = new();
    readonly FakeEditorSettings editor = new();
    readonly IDocumentService documents = Substitute.For<IDocumentService>();
    readonly OpenTextDocuments open = new();
    readonly DebugPlugin plugin = new();

    public DebugPluginTests()
    {
        var context = Substitute.For<IPluginContext>();
        context.Services.Returns(services);
        context.Logger.Returns(NullLogger.Instance);
        var commandRegistry = Substitute.For<ICommandRegistry>();
        commandRegistry.When(registry => registry.Register(Arg.Any<CommandDescriptor>()))
            .Do(call => commands.Add(call.Arg<CommandDescriptor>()));
        context.Commands.Returns(commandRegistry);
        var menuRegistry = Substitute.For<IMenuRegistry>();
        menuRegistry.When(registry => registry.Add(Arg.Any<MenuItemDescriptor>())).Do(call => menus.Add(call.Arg<MenuItemDescriptor>()));
        context.Menus.Returns(menuRegistry);
        var shortcutRegistry = Substitute.For<IShortcutRegistry>();
        shortcutRegistry.When(registry => registry.Add(Arg.Any<KeyBinding>())).Do(call => keys.Add(call.Arg<KeyBinding>()));
        context.Shortcuts.Returns(shortcutRegistry);
        var panelRegistry = Substitute.For<IPanelRegistry>();
        panelRegistry.When(registry => registry.Register(Arg.Any<PanelDescriptor>())).Do(call => panels.Add(call.Arg<PanelDescriptor>()));
        context.Panels.Returns(panelRegistry);
        var chromeRegistry = Substitute.For<IChromeRegistry>();
        chromeRegistry.When(registry => registry.Register(Arg.Any<ChromeDescriptor>())).Do(call => chrome.Add(call.Arg<ChromeDescriptor>()));
        context.Chrome.Returns(chromeRegistry);
        var settingsRegistry = Substitute.For<ISettingsRegistry>();
        settingsRegistry.When(registry => registry.Register(Arg.Any<object>())).Do(call => settings.Add(call.Arg<object>()));
        context.Settings.Returns(settingsRegistry);

        catalog.Register(definition);
        services.AddSingleton<IDebugAdapterCatalog>(catalog);
        services.AddSingleton<IWorkspaceContext>(workspace);
        services.AddSingleton<IEditorSettings>(editor);
        services.AddSingleton(documents);
        services.AddSingleton(open);
        services.AddSingleton(Substitute.For<IShellHost>());
        plugin.Configure(context);
        provider = new TestProvider(services);
    }

    public void Dispose() => provider.Dispose();

    CommandDescriptor Command(string id) => commands.Single(command => command.Id == id);

    [Fact]
    public void ThePluginIsAStudioPluginThatFollowsTheTextEditor()
    {
        var attribute = (PluginAttribute)Attribute.GetCustomAttribute(typeof(DebugPlugin), typeof(PluginAttribute))!;
        var dependency = (PluginDependsOnAttribute)Attribute.GetCustomAttribute(typeof(DebugPlugin), typeof(PluginDependsOnAttribute))!;

        Assert.Equal("gaya.text-editor.dap", attribute.Id);
        Assert.Equal("gaya.text-editor", dependency.PluginId);
    }

    [Fact]
    public void ThePageTheWorkspaceKeepsIsRegisteredAndTheServicesResolve()
    {
        Assert.IsType<DebugSettings>(Assert.Single(settings));
        Assert.Same(provider.GetRequiredService<DebugController>(), provider.GetRequiredService<DebugController>());
        Assert.Same(provider.GetRequiredService<BreakpointStore>(), provider.GetRequiredService<DebugController>().Breakpoints);
        Assert.IsType<DebugDocumentExtension>(Assert.Single(provider.GetServices<ITextDocumentExtension>()));
        Assert.Equal(["gaya.debug.breakpointMenu", "gaya.debug.configurationPicker"], chrome.Select(static item => item.Id));
        Assert.All(chrome, static item => Assert.Equal(ChromeSlot.Overlay, item.Slot));
    }

    [Fact]
    public void EveryPanelIsRegisteredClosedAndBuilds()
    {
        Assert.Equal(
            [DebugPanelIds.RunAndDebug, DebugPanelIds.CallStack, DebugPanelIds.Variables, DebugPanelIds.Watch,
                DebugPanelIds.Breakpoints, DebugPanelIds.Console],
            panels.Select(static panel => panel.Id));
        Assert.All(panels, panel =>
        {
            Assert.False(panel.OpenByDefault);
            Assert.NotNull(panel.Factory(provider));
        });
        Assert.Equal(PanelPlacement.Bottom, panels.Single(static panel => panel.Id == DebugPanelIds.Console).DefaultPlacement);
        Assert.All(commands.Where(command => panels.Any(panel => panel.Id == command.Id)),
            command => Assert.StartsWith("View: ", command.Title, StringComparison.Ordinal));
        Assert.Equal(panels.Count, commands.Count(command => panels.Any(panel => panel.Id == command.Id)));
    }

    [Fact]
    public void TheRunMenuListsTheDebugCommandsBeforeTheTasks()
    {
        var items = menus.Where(static item => item.MenuId == MenuIds.Run).ToList();

        Assert.Equal(
            [DebugCommandIds.Start, DebugCommandIds.Stop, DebugCommandIds.Restart, DebugCommandIds.Pause, DebugCommandIds.StepOver,
                DebugCommandIds.StepInto, DebugCommandIds.StepOut, DebugCommandIds.SelectConfiguration],
            items.Where(static item => item.Group == "1-debug").OrderBy(static item => item.Order).Select(static item => item.CommandId));
        Assert.Equal(
            [DebugCommandIds.ToggleBreakpoint, DebugCommandIds.RunToCursor, DebugCommandIds.AddConditionalBreakpoint,
                DebugCommandIds.AddLogpoint, DebugCommandIds.RemoveAllBreakpoints],
            items.Where(static item => item.Group == "2-breakpoints").OrderBy(static item => item.Order).Select(static item => item.CommandId));
        Assert.True(string.CompareOrdinal("2-breakpoints", "tasks") < 0);
    }

    [Theory]
    [InlineData(DebugCommandIds.Start, KeyboardKey.F5, KeyModifiers.None, true)]
    [InlineData(DebugCommandIds.Stop, KeyboardKey.F5, KeyModifiers.Shift, false)]
    [InlineData(DebugCommandIds.Restart, KeyboardKey.F5, KeyModifiers.Ctrl | KeyModifiers.Shift, false)]
    [InlineData(DebugCommandIds.Pause, KeyboardKey.F6, KeyModifiers.None, true)]
    [InlineData(DebugCommandIds.StepOver, KeyboardKey.F10, KeyModifiers.None, true)]
    [InlineData(DebugCommandIds.StepInto, KeyboardKey.F11, KeyModifiers.None, false)]
    [InlineData(DebugCommandIds.StepOut, KeyboardKey.F11, KeyModifiers.Shift, false)]
    [InlineData(DebugCommandIds.ToggleBreakpoint, KeyboardKey.F9, KeyModifiers.None, false)]
    [InlineData(DebugCommandIds.RunToCursor, KeyboardKey.F10, KeyModifiers.Ctrl, false)]
    public void TheKeysWorkInTextFieldsAndTheOnesTheStudioSharesGiveWay(string command, KeyboardKey key,
        KeyModifiers modifiers, bool fallback)
    {
        var binding = Assert.Single(keys, binding => binding.CommandId == command);

        Assert.Equal(new KeyStroke(key, modifiers), binding.Stroke);
        Assert.True(binding.WorksInTextInput);
        Assert.Equal(fallback, binding.IsFallback);
    }

    [Fact]
    public void StartingNeedsAConfigurationOrAStoppedProgramAndStoppingNeedsASession()
    {
        var start = Command(DebugCommandIds.Start);
        Assert.False(start.CanExecute!(provider));
        Assert.Equal("Start Debugging", start.MenuLabelFor(provider));
        Assert.False(Command(DebugCommandIds.Stop).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.Restart).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.Pause).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.StepOver).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.StepInto).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.StepOut).CanExecute!(provider));

        provider.GetRequiredService<DebugSettings>().Configurations = [ControllerRig.Configuration()];

        Assert.True(start.CanExecute!(provider));
    }

    [Fact]
    public async Task StartingDebuggingRunsTheSelectedConfigurationThroughTheController()
    {
        var adapter = FakeAdapter.Create();
        var controller = new DebugController(catalog, workspace, provider.GetRequiredService<LaunchConfigurations>(),
            provider.GetRequiredService<BreakpointStore>(), provider.GetRequiredService<ExceptionFilterSelection>(),
            provider.GetRequiredService<DebugSettings>(), editor, NullLogger.Instance)
        {
            StartAdapter = (_, _) => adapter,
        };
        var local = new ServiceCollection();
        local.AddSingleton(controller);
        local.AddSingleton(provider.GetRequiredService<LaunchConfigurations>());
        using var scoped = new TestProvider(local);
        provider.GetRequiredService<DebugSettings>().Configurations = [ControllerRig.Configuration()];

        Command(DebugCommandIds.Start).Execute(scoped);
        await ControllerRig.Until(() => controller.Phase == DebugPhase.Running);

        Assert.True(Command(DebugCommandIds.Stop).CanExecute!(scoped));
        Assert.True(Command(DebugCommandIds.Pause).CanExecute!(scoped));
        Assert.False(Command(DebugCommandIds.StepOver).CanExecute!(scoped));
        Command(DebugCommandIds.Stop).Execute(scoped);
        await ControllerRig.Until(() => controller.Phase == DebugPhase.Idle);
    }

    [Fact]
    public async Task TheEditorCommandsActOnTheActiveTextDocument()
    {
        using var folder = new TestFolder();
        folder.Write("a.cs", "one\ntwo\nthree\n");
        var document = folder.Open("a.cs", registry: open);
        documents.Active.Returns(new DocumentInfo(document.Id, TextDocumentKind.KindId, "a.cs"));
        document.State.Execute("cursorBottom");
        document.State.Execute("cursorUp");
        var toggle = Command(DebugCommandIds.ToggleBreakpoint);
        Assert.True(toggle.CanExecute!(provider));

        toggle.Execute(provider);

        var breakpoint = Assert.Single(provider.GetRequiredService<BreakpointStore>().All());
        Assert.Equal((document.SourcePath, 3), (breakpoint.Path, breakpoint.Line));
        Assert.False(Command(DebugCommandIds.RunToCursor).CanExecute!(provider));

        Command(DebugCommandIds.AddConditionalBreakpoint).Execute(provider);
        var menu = provider.GetRequiredService<BreakpointMenu>();
        Assert.True(menu.IsEditing);
        Assert.Equal(BreakpointEdit.Condition, menu.EditKind);
        Command(DebugCommandIds.AddLogpoint).Execute(provider);
        Assert.Equal(BreakpointEdit.LogMessage, menu.EditKind);

        Assert.True(Command(DebugCommandIds.RemoveAllBreakpoints).CanExecute!(provider));
        Command(DebugCommandIds.RemoveAllBreakpoints).Execute(provider);
        Assert.Empty(provider.GetRequiredService<BreakpointStore>().All());
        await Task.CompletedTask;
    }

    [Fact]
    public void WithoutATextDocumentTheEditorCommandsCannotRun()
    {
        documents.Active.Returns((IDocument?)null);

        Assert.False(Command(DebugCommandIds.ToggleBreakpoint).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.AddLogpoint).CanExecute!(provider));
        Assert.False(Command(DebugCommandIds.RunToCursor).CanExecute!(provider));
        Command(DebugCommandIds.ToggleBreakpoint).Execute(provider);
        Assert.Empty(provider.GetRequiredService<BreakpointStore>().All());
    }

    [Fact]
    public void SelectConfigurationOpensThePicker()
    {
        Command(DebugCommandIds.SelectConfiguration).Execute(provider);

        Assert.True(provider.GetRequiredService<ConfigurationPicker>().IsOpen);
    }

    [Fact]
    public void StartingThePluginLoadsTheBreakpointsAndTickingUpdatesTheDocuments()
    {
        provider.GetRequiredService<DebugSettings>().Breakpoints = [new PersistedBreakpoint(Path.GetFullPath("x.cs"), 2)];

        plugin.Start(provider);
        plugin.Tick(provider, 0.016f);

        Assert.Single(provider.GetRequiredService<BreakpointStore>().All());
        plugin.Stop(provider);
    }
}
