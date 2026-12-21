using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Host;

/// <summary>The host's tasks: the catalog, the runner, the Tasks panel, the picker and the commands that drive them.</summary>
static class TaskRegistration
{
    const string PickerChromeId = "gaya.tasks.picker";

    /// <summary>Registers the services, the panel, the picker overlay, the commands, their Run menu entries and Ctrl+F5.</summary>
    public static void Register(IServiceCollection services, ILogger logger, PanelRegistry panels, ChromeRegistry chrome,
        CommandRegistry commands, MenuRegistry menus, ShortcutService shortcuts)
    {
        // Replaceable by an application that keeps its tasks elsewhere.
        services.TryAddSingleton<ITaskCatalog>(sp => new TaskCatalog(sp.GetRequiredService<IWorkspaceContext>(), logger));
        services.TryAddSingleton(_ => new TaskRunner(logger));
        services.TryAddSingleton<ITaskExecutor>(sp => sp.GetRequiredService<TaskRunner>());
        services.TryAddSingleton(sp => new TaskLauncher(
            sp.GetRequiredService<ITaskCatalog>(), sp.GetRequiredService<TaskRunner>(), logger));
        services.TryAddSingleton(sp => new TaskPicker(sp.GetRequiredService<TaskLauncher>(),
            sp.GetService<IShellHost>(), sp.GetService<IShellLocalization>()));

        panels.Register(new PanelDescriptor(TaskCommands.PanelId, L("Tasks"), PanelPlacement.Bottom,
            static sp => new TasksPanel(sp.GetRequiredService<TaskRunner>(), sp.GetService<ISourceOpener>(),
                sp.GetRequiredService<ILogger>(), sp.GetService<IShellLocalization>()))
        { OpenByDefault = false });
        chrome.Register(new ChromeDescriptor(PickerChromeId, ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<TaskPicker>()));

        Add(commands, menus, new CommandDescriptor(TaskCommands.RunTask, L("Tasks: Run Task…"),
            static sp => sp.GetRequiredService<TaskLauncher>().Request(null, false))
        { MenuLabel = L("Run Task…") }, 0);
        Add(commands, menus, ForGroup(TaskCommands.RunBuild, L("Tasks: Run Build Task"), L("Run Build Task"),
            WorkspaceTaskGroup.Build), 1);
        Add(commands, menus, ForGroup(TaskCommands.RunApplication, L("Run Without Debugging"), L("Run Without Debugging"),
            WorkspaceTaskGroup.Run), 2);
        Add(commands, menus, ForGroup(TaskCommands.RunTest, L("Tasks: Run Test Task"), L("Run Test Task"),
            WorkspaceTaskGroup.Test), 3);
        Add(commands, menus, new CommandDescriptor(TaskCommands.Terminate, L("Tasks: Terminate Task"),
            static sp => sp.GetRequiredService<TaskRunner>().TerminateAll(),
            static sp => sp.GetRequiredService<TaskRunner>().HasRunning)
        { MenuLabel = L("Terminate Task") }, 4);

        shortcuts.Add(new KeyBinding(TaskCommands.RunApplication, KeyboardKey.F5, KeyModifiers.Ctrl));
    }

    static CommandDescriptor ForGroup(string id, string title, string menuLabel, WorkspaceTaskGroup group) =>
        new(id, title, sp => sp.GetRequiredService<TaskLauncher>().Request(group, true)) { MenuLabel = menuLabel };

    static void Add(CommandRegistry commands, MenuRegistry menus, CommandDescriptor command, int order)
    {
        commands.Register(command);
        menus.Add(new MenuItemDescriptor(MenuIds.Run, command.Id, "tasks", order));
    }
}
