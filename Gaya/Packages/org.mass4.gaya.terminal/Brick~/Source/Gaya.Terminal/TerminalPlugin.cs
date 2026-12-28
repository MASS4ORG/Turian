using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Terminal;

/// <summary>The studio's terminals: their panel, commands, settings and <see cref="ITerminals"/>.</summary>
[Plugin("gaya.terminal", "Terminal")]
public sealed class TerminalPlugin : IPlugin
{
    const string NewCommand = "gaya.terminal.new";
    const string ToggleCommand = "gaya.terminal.toggle";
    const string ClearCommand = "gaya.terminal.clear";
    const string CloseCommand = "gaya.terminal.close";

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (services, logger) = (context.Services, context.Logger);
        var settings = new TerminalSettings();
        context.Settings.Register(settings);
        services.TryAddSingleton(sp => new TerminalService(settings, logger, sp.GetService<IWorkspaceContext>(),
            sp.GetService<IShellHost>(), sp.GetService<IFocusTracker>(), sp.GetService<INotifications>(),
            localization: sp.GetService<IShellLocalization>()));
        services.TryAddSingleton<ITerminals>(static sp => sp.GetRequiredService<TerminalService>());

        context.Panels.Register(new PanelDescriptor(TerminalService.PanelId, L("Terminal"), PanelPlacement.Bottom,
            sp => new TerminalPanel(sp.GetRequiredService<TerminalService>(), sp.GetService<ISourceOpener>(), logger,
                sp.GetService<IShellLocalization>(), sp.GetService<INotifications>(),
                sp.GetService<IShortcutService>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace"] });

        var commands = context.Commands;
        commands.Register(new CommandDescriptor(NewCommand, L("Terminal: New Terminal"), static sp =>
        {
            var service = Service(sp);
            if (service.OpenShell() is not null)
            {
                service.Show();
            }
        }));
        commands.Register(new CommandDescriptor(ToggleCommand, L("Terminal: Toggle Terminal"),
            static sp => Service(sp).Toggle()));
        commands.Register(new CommandDescriptor(ClearCommand, L("Terminal: Clear"), static sp =>
        {
            var service = Service(sp);
            TerminalView.Clear(null, service.Active!);
            service.Wake?.Invoke();
        }, static sp => Service(sp).Active is not null));
        commands.Register(new CommandDescriptor(CloseCommand, L("Terminal: Close Terminal"), static sp =>
        {
            var service = Service(sp);
            service.Close(service.Active!);
            service.Wake?.Invoke();
        }, static sp => Service(sp).Active is not null));
        context.Shortcuts.Add(new KeyBinding(ToggleCommand, KeyboardKey.GraveAccent, KeyModifiers.Ctrl)
        {
            WorksInTextInput = true,
            WorksInRawInput = true,
        });
    }

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        if (services.GetService<IShortcutService>() is { } shortcuts)
        {
            shortcuts.RawKeyboardFocus = TerminalView.Id;
        }

        services.GetService<ISettingsFieldEditors>()?.Register(TerminalSettings.PageId,
            nameof(TerminalSettings.DefaultShell),
            new ShellFieldEditor(() => Service(services).Shells,
                text => services.GetService<IShellLocalization>()?.T(text) ?? text));
    }

    /// <inheritdoc />
    public void Tick(IServiceProvider services, float deltaTime)
    {
        // A panel that was not drawn cannot have the keyboard.
        var service = Service(services);
        if (!service.Drawn)
        {
            service.Focused = false;
        }

        service.Drawn = false;
    }

    /// <inheritdoc />
    public void Stop(IServiceProvider services) => Service(services).Dispose();

    static TerminalService Service(IServiceProvider services) => services.GetRequiredService<TerminalService>();
}
