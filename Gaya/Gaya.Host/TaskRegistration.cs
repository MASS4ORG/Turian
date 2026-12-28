using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Host;

/// <summary>
/// The host's tasks: the catalog with the workspace's task file as one provider, the runner, the Tasks panel, the picker,
/// the selector at the right of the application bar and the commands that drive them.
/// </summary>
static class TaskRegistration
{
    const string PickerChromeId = "gaya.tasks.picker";

    // After every other application-bar control, so the selector sits at the far right.
    const int SelectorOrder = 1000;

    /// <summary>
    /// Registers the services, the panel, the picker overlay, the selector, the commands, their Run menu entries and
    /// their shortcuts.
    /// </summary>
    public static void Register(IServiceCollection services, ILogger logger, PanelRegistry panels, ChromeRegistry chrome,
        CommandRegistry commands, MenuRegistry menus, ShortcutService shortcuts)
    {
        RegisterServices(services, logger);
        RegisterViews(panels, chrome);
        RegisterCommands(commands, menus);
        shortcuts.Add(new KeyBinding(TaskCommands.RunApplication, KeyboardKey.F5, KeyModifiers.Ctrl));
        RegisterPanelKeys(commands, shortcuts);
    }

    // As in a terminal, Ctrl+C stops the program; the output is copied with Ctrl+Shift+C.
    static void RegisterPanelKeys(CommandRegistry commands, ShortcutService shortcuts)
    {
        commands.Register(new CommandDescriptor(TaskCommands.TerminateShown, L("Tasks: Terminate Shown Task"),
            static sp => sp.GetRequiredService<TaskRunner>().Current?.Terminate(),
            static sp => sp.GetRequiredService<TaskRunner>().Current is { IsRunning: true }));
        shortcuts.Add(new KeyBinding(TaskCommands.TerminateShown, KeyboardKey.C, KeyModifiers.Ctrl,
            TaskCommands.PanelId));

        commands.Register(new CommandDescriptor(TaskCommands.CloseShown, L("Tasks: Close Shown Task"),
            static sp =>
            {
                var runner = sp.GetRequiredService<TaskRunner>();
                if (runner.Current is { } run)
                {
                    runner.Remove(run.Definition.Id);
                }
            },
            static sp => sp.GetRequiredService<TaskRunner>().Current is { IsRunning: false }));
        shortcuts.Add(new KeyBinding(TaskCommands.CloseShown, KeyboardKey.X, KeyModifiers.Ctrl,
            TaskCommands.PanelId));
    }

    static void RegisterServices(IServiceCollection services, ILogger logger)
    {
        // Replaceable by an application that keeps its tasks elsewhere.
        services.TryAddSingleton(sp => new WorkspaceTaskFiles(sp.GetRequiredService<IWorkspaceContext>(), logger));
        services.TryAddSingleton<ITaskCatalog>(sp =>
        {
            var catalog = new TaskCatalog(sp.GetRequiredService<IWorkspaceContext>(), logger);
            catalog.Register(new WorkspaceTaskFileProvider(sp.GetRequiredService<WorkspaceTaskFiles>()));
            return catalog;
        });
        services.TryAddSingleton(_ => new TaskRunner(logger));
        services.TryAddSingleton<ITaskExecutor>(sp => sp.GetRequiredService<TaskRunner>());
        services.TryAddSingleton<ITaskRuns>(sp => sp.GetRequiredService<TaskRunner>());
        services.TryAddSingleton(sp => new TaskLauncher(sp.GetRequiredService<ITaskCatalog>(),
            sp.GetRequiredService<TaskRunner>(), logger, sp.GetRequiredService<IWorkspaceContext>(),
            sp.GetRequiredService<WorkspaceTaskFiles>()));
        services.TryAddSingleton(sp => new TaskPicker(sp.GetRequiredService<TaskLauncher>(),
            sp.GetService<IShellHost>(), sp.GetService<IShellLocalization>()));
        services.TryAddSingleton(sp => new TaskSelector(sp.GetRequiredService<ITaskCatalog>(),
            sp.GetRequiredService<TaskRunner>(), sp.GetRequiredService<IWorkspaceContext>(), logger,
            sp.GetRequiredService<WorkspaceTaskFiles>(), sp.GetService<ISourceOpener>()));
    }

    static void RegisterViews(PanelRegistry panels, ChromeRegistry chrome)
    {
        panels.Register(new PanelDescriptor(TaskCommands.PanelId, L("Tasks"), PanelPlacement.Bottom,
            static sp => new TasksPanel(sp.GetRequiredService<TaskRunner>(), sp.GetService<ISourceOpener>(),
                sp.GetRequiredService<ILogger>(), sp.GetService<IShellLocalization>(),
                sp.GetService<ICommandDispatcher>(), sp.GetService<INotifications>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace"] });
        chrome.Register(new ChromeDescriptor(PickerChromeId, ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<TaskPicker>()));
        chrome.Register(new ChromeDescriptor(TaskSelectorChrome.ChromeId, ChromeSlot.MenuBar,
            static sp => new TaskSelectorChrome(sp.GetRequiredService<TaskSelector>(), sp.GetService<IShellHost>(),
                sp.GetService<IShellLocalization>()), Order: SelectorOrder));
    }

    static void RegisterCommands(CommandRegistry commands, MenuRegistry menus)
    {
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
        Add(commands, menus, new CommandDescriptor(TaskCommands.Edit, L("Tasks: Edit Tasks"),
            static sp => _ = sp.GetRequiredService<TaskSelector>().EditAsync(),
            static sp => sp.GetRequiredService<TaskSelector>().CanEdit)
        { MenuLabel = L("Edit Tasks…") }, 5);
    }

    static CommandDescriptor ForGroup(string id, string title, string menuLabel, WorkspaceTaskGroup group) =>
        new(id, title, sp => sp.GetRequiredService<TaskLauncher>().Request(group, true)) { MenuLabel = menuLabel };

    static void Add(CommandRegistry commands, MenuRegistry menus, CommandDescriptor command, int order)
    {
        commands.Register(command);
        menus.Add(new MenuItemDescriptor(MenuIds.Run, command.Id, "tasks", order));
    }
}
