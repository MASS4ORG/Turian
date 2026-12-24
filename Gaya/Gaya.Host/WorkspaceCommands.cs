using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Host;

/// <summary>
/// The host's own way into a workspace: the plain folder kind, the opener and the File menu's Open Folder, Open File
/// and Go to File.
/// </summary>
static class WorkspaceCommands
{
    /// <summary>Registers the services, the dialog chrome, the three commands and their shortcuts.</summary>
    public static void Register(IServiceCollection services, ILogger logger, ChromeRegistry chrome,
        CommandRegistry commands, MenuRegistry menus, ShortcutService shortcuts)
    {
        // Replaceable by an application that knows better which kinds exist or how its dialog looks.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkspaceKind, FolderWorkspaceKind>());
        services.TryAddSingleton<IFileDialogService, FileDialogService>();
        services.TryAddSingleton(sp => new WorkspaceFileTabs(sp.GetRequiredService<IWorkspaceContext>(),
            sp.GetService<IOpenFiles>(), logger));
        services.TryAddSingleton<IWorkspaceOpener>(sp => new WorkspaceOpener(sp.GetServices<IWorkspaceKind>(),
            sp.GetRequiredService<IWorkspaceContext>(), logger, sp.GetService<ISourceOpener>(),
            tabs: sp.GetRequiredService<WorkspaceFileTabs>()));

        chrome.Register(new ChromeDescriptor(ShellChrome.FileDialog, ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<IFileDialogService>() as IChromeItem ?? NoChrome.Instance));

        Add(commands, menus, new CommandDescriptor(ShellCommands.OpenFolder, L("File: Open Folder…"),
            static sp => Ask(sp, FileDialogMode.SelectFolder, L("Open Folder")))
        { MenuLabel = L("Open Folder…") }, 2);
        Add(commands, menus, new CommandDescriptor(ShellCommands.OpenFile, L("File: Open File…"),
            static sp => Ask(sp, FileDialogMode.OpenFile, L("Open File")))
        { MenuLabel = L("Open File…") }, 3);
        shortcuts.Add(new KeyBinding(ShellCommands.OpenFile, KeyboardKey.O, KeyModifiers.Ctrl)
        { WorksInTextInput = true });
        RegisterGoToFile(services, logger, chrome, commands, menus, shortcuts);
    }

    static void RegisterGoToFile(IServiceCollection services, ILogger logger, ChromeRegistry chrome,
        CommandRegistry commands, MenuRegistry menus, ShortcutService shortcuts)
    {
        services.TryAddSingleton(sp => new GoToFile(sp, logger));
        chrome.Register(new ChromeDescriptor("gaya.shell.goToFile", ChromeSlot.Overlay,
            static sp => sp.GetRequiredService<GoToFile>()));
        Add(commands, menus, new CommandDescriptor(ShellCommands.GoToFile, L("File: Go to File…"),
            static sp => sp.GetRequiredService<GoToFile>().Open(),
            static sp => sp.GetRequiredService<IWorkspaceContext>().RootPath is not null)
        { MenuLabel = L("Go to File…") }, 4);
        shortcuts.Add(new KeyBinding(ShellCommands.GoToFile, KeyboardKey.P, KeyModifiers.Ctrl)
        { WorksInTextInput = true });
    }

    static void Add(CommandRegistry commands, MenuRegistry menus, CommandDescriptor command, int order)
    {
        commands.Register(command);
        menus.Add(new MenuItemDescriptor(MenuIds.File, command.Id, "1", order));
    }

    // The dialog checks nothing but that the choice exists: what kind of workspace it is, is the kinds' business.
    static void Ask(IServiceProvider services, FileDialogMode mode, string title)
    {
        var localization = services.GetService<IShellLocalization>();
        var opener = services.GetRequiredService<IWorkspaceOpener>();
        var root = services.GetRequiredService<IWorkspaceContext>().RootPath;

        services.GetRequiredService<IFileDialogService>().Show(new FileDialogRequest
        {
            Mode = mode,
            Title = localization?.T(title) ?? title,
            ConfirmLabel = localization?.T(L("Open")) ?? "Open",
            StartPath = root,
            Validate = path => File.Exists(path) || Directory.Exists(path)
                ? null
                : localization?.T(L("{0} does not exist."), Path.GetFileName(path))
                  ?? $"{Path.GetFileName(path)} does not exist.",
            OnComplete = path =>
            {
                if (path is not null)
                {
                    opener.Open(path);
                }
            },
        });
    }

    sealed class NoChrome : IChromeItem
    {
        public static NoChrome Instance { get; } = new();

        public void Render(Gui gui)
        {
        }
    }
}
