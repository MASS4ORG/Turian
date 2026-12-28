using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap;

/// <summary>
/// Contributes debugging to the text editor: breakpoints in the gutter, the launch configurations of the workspace, the debug
/// commands and their keys, and the Run and Debug, Call Stack, Variables, Watch, Breakpoints and Debug Console panels. The debug
/// adapters themselves come from bricks through <see cref="IDebugAdapterCatalog"/>.
/// </summary>
[Plugin("gaya.text-editor.dap", "Debugger")]
[PluginDependsOn("gaya.text-editor")]
public sealed class DebugPlugin : IPlugin
{
    static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(10);

    ILogger? logger;

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var log = logger = context.Logger;
        var settings = new DebugSettings();
        context.Settings.Register(settings);
        var services = context.Services;
        services.AddSingleton(settings);
        services.AddSingleton<BreakpointStore>();
        services.AddSingleton<ExceptionFilterSelection>();
        services.AddSingleton(provider => new LaunchConfigurations(settings, provider.GetService<IEditorSettings>(),
            provider.GetRequiredService<IDebugAdapterCatalog>(), provider.GetRequiredService<IWorkspaceContext>(),
            log));
        services.AddSingleton(provider => new DebugController(provider.GetRequiredService<IDebugAdapterCatalog>(),
            provider.GetRequiredService<IWorkspaceContext>(), provider.GetRequiredService<LaunchConfigurations>(),
            provider.GetRequiredService<BreakpointStore>(), provider.GetRequiredService<ExceptionFilterSelection>(),
            settings, provider.GetService<IEditorSettings>(), log)
        {
            Tasks = provider.GetService<ITaskCatalog>(),
            Executor = provider.GetService<ITaskExecutor>(),
            Opener = provider.GetService<ISourceOpener>(),
            Shell = provider.GetService<IShellHost>(),
        });
        services.AddSingleton(provider => new DebugPersistence(settings, provider.GetService<IEditorSettings>(),
            provider.GetRequiredService<BreakpointStore>(), provider.GetRequiredService<ExceptionFilterSelection>(),
            log));
        services.AddSingleton(static provider => new BreakpointMenu(provider.GetRequiredService<BreakpointStore>()));
        services.AddSingleton(static provider =>
            new ConfigurationPicker(provider.GetRequiredService<LaunchConfigurations>()));
        services.AddSingleton(static provider => new DebugDocumentExtension(
            provider.GetRequiredService<DebugController>(), provider.GetRequiredService<BreakpointMenu>()));
        services.AddSingleton<ITextDocumentExtension>(static provider =>
            provider.GetRequiredService<DebugDocumentExtension>());
        context.Chrome.Register(new ChromeDescriptor("gaya.debug.breakpointMenu", ChromeSlot.Overlay,
            static provider => provider.GetRequiredService<BreakpointMenu>()));
        context.Chrome.Register(new ChromeDescriptor("gaya.debug.configurationPicker", ChromeSlot.Overlay,
            static provider => provider.GetRequiredService<ConfigurationPicker>()));
        RegisterPanels(context.Panels);
        DebugCommands.Register(context);
    }

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetRequiredService<DebugPersistence>();
        services.GetRequiredService<LaunchConfigurations>().Refresh();
    }

    /// <inheritdoc />
    public void Tick(IServiceProvider services, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetService<DebugController>()?.Update();
        services.GetService<DebugPersistence>()?.Update();
        services.GetService<DebugDocumentExtension>()?.Update();
    }

    /// <inheritdoc />
    public void Stop(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<DebugController>() is { } controller
            && !controller.DisposeAsync().AsTask().Wait(ShutdownWait))
        {
            logger?.LogWarning("The debug session did not end in {Seconds} s", ShutdownWait.TotalSeconds);
        }

        services.GetService<DebugPersistence>()?.Dispose();
    }

    static void RegisterPanels(IPanelRegistry panels)
    {
        panels.Register(new PanelDescriptor(DebugPanelIds.RunAndDebug, "Run and Debug", PanelPlacement.Right,
            static provider => new RunDebugPanel(provider.GetRequiredService<DebugController>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace", "Debug"] });
        panels.Register(new PanelDescriptor(DebugPanelIds.CallStack, "Call Stack", PanelPlacement.Right,
            static provider => new CallStackPanel(provider.GetRequiredService<DebugController>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace", "Debug"] });
        panels.Register(new PanelDescriptor(DebugPanelIds.Variables, "Variables", PanelPlacement.Right,
            static provider => new VariablesPanel(provider.GetRequiredService<DebugController>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace", "Debug"] });
        panels.Register(new PanelDescriptor(DebugPanelIds.Watch, "Watch", PanelPlacement.Right,
            static provider => new WatchPanel(provider.GetRequiredService<DebugController>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace", "Debug"] });
        panels.Register(new PanelDescriptor(DebugPanelIds.Breakpoints, "Breakpoints", PanelPlacement.Right,
            static provider => new BreakpointsPanel(provider.GetRequiredService<DebugController>(),
                provider.GetService<ISourceOpener>(),
                (ILogger?)provider.GetService<ILogger<BreakpointsPanel>>() ?? NullLogger.Instance))
        {
            OpenByDefault = false,
            ViewMenuPath = ["Workspace", "Debug"],
        });
        panels.Register(new PanelDescriptor(DebugPanelIds.Console, "Debug Console", PanelPlacement.Bottom,
            static provider => new DebugConsolePanel(provider.GetRequiredService<DebugController>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace", "Debug"] });
    }
}
