using System.Globalization;

namespace Gaya.Host;

/// <summary>
/// The File, Edit and tab-switching commands over <see cref="WorkspaceDocuments"/>, and the questions they ask first.
/// </summary>
static class DocumentCommands
{
    public static void Register(IPluginContext context)
    {
        Add(context, MenuIds.File, "2-save", 0, new CommandDescriptor(GayaShellPlugin.SaveCommand, L("File: Save"),
            static services => SaveActive(services),
            static services => ActiveDocument(services) is { IsDirty: true, IsReadOnly: false })
        { MenuLabel = L("Save") });
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.SaveCommand, KeyboardKey.S, KeyModifiers.Ctrl)
        { WorksInTextInput = true });

        Add(context, MenuIds.File, "2-save", 1, new CommandDescriptor(GayaShellPlugin.SaveAllCommand,
            L("File: Save All"), static services => Documents(services).SaveAll(),
            static services => Documents(services).Dirty.Count > 0)
        { MenuLabel = L("Save All") });
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.SaveAllCommand, KeyboardKey.S,
            KeyModifiers.Ctrl | KeyModifiers.Shift)
        { WorksInTextInput = true });

        Add(context, MenuIds.File, "2-save", 2, new CommandDescriptor(GayaShellPlugin.CloseDocumentCommand,
            L("File: Close Document"), CloseActive, static services => Documents(services).Active is not null)
        { MenuLabel = L("Close Document") });
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.CloseDocumentCommand, KeyboardKey.W, KeyModifiers.Ctrl)
        { WorksInTextInput = true });

        Add(context, MenuIds.File, "9-exit", 0, new CommandDescriptor(GayaShellPlugin.ExitCommand, L("File: Exit"),
            static services => RequestExit(services))
        { MenuLabel = L("Exit") });

        Add(context, MenuIds.Edit, "1-history", 0, new CommandDescriptor(GayaShellPlugin.UndoCommand,
            L("Edit: Undo"), static services => Documents(services).Undo(),
            static services => Documents(services).Active?.History.CanUndo == true)
        { MenuLabel = L("Undo") });
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.UndoCommand, KeyboardKey.Z, KeyModifiers.Ctrl));

        Add(context, MenuIds.Edit, "1-history", 1, new CommandDescriptor(GayaShellPlugin.RedoCommand,
            L("Edit: Redo"), static services => Documents(services).Redo(),
            static services => Documents(services).Active?.History.CanRedo == true)
        { MenuLabel = L("Redo") });
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.RedoCommand, KeyboardKey.Z,
            KeyModifiers.Ctrl | KeyModifiers.Shift));
        context.Shortcuts.Add(new KeyBinding(GayaShellPlugin.RedoCommand, KeyboardKey.Y, KeyModifiers.Ctrl));

        context.Commands.Register(new CommandDescriptor(ShellCommands.CloseTab, L("View: Close Tab"), CloseActive,
            static services => Documents(services).Active is not null));
        context.Shortcuts.Add(new KeyBinding(ShellCommands.CloseTab, KeyboardKey.X, KeyModifiers.Ctrl)
        { IsFallback = true });
        RegisterTabSwitch(context, ShellCommands.NextDocument, L("View: Next Tab"), KeyModifiers.Ctrl, 1);
        RegisterTabSwitch(context, ShellCommands.PreviousDocument, L("View: Previous Tab"),
            KeyModifiers.Ctrl | KeyModifiers.Shift, -1);
    }

    static void CloseActive(IServiceProvider services)
    {
        if (Documents(services).Active is { } tab)
        {
            RequestClose(services, tab);
        }
    }

    static void RegisterTabSwitch(IPluginContext context, string id, string title, KeyModifiers modifiers, int step)
    {
        context.Commands.Register(new CommandDescriptor(id, title, services =>
            {
                var documents = Documents(services);
                if (DocumentTabs.Neighbour(documents.Tabs, documents.Active, step) is { } tab)
                {
                    services.GetRequiredService<IDocumentService>().Activate(tab.Id);
                }
            },
            static services => Documents(services).Tabs.Count > 1));
        context.Shortcuts.Add(new KeyBinding(id, KeyboardKey.Tab, modifiers)
        { WorksInTextInput = true, WorksInRawInput = true });
    }

    /// <summary>Closes a document, first asking whether to save it when it has unsaved edits.</summary>
    public static void RequestClose(IServiceProvider services, WorkspaceDocumentTab tab)
    {
        var documents = Documents(services);
        if (!tab.Document.IsDirty)
        {
            documents.Close(tab);
            return;
        }

        var dialog = services.GetRequiredService<UnsavedDocumentsDialog>();
        if (dialog.IsOpen)
        {
            return;
        }

        var question = Text(services, L("{0} has unsaved changes. Save them before closing?"), tab.Title);
        dialog.Ask(question, choice =>
        {
            if (choice == UnsavedChoice.Save && !documents.Save(tab).Succeeded)
            {
                return;
            }

            documents.Close(tab);
        });
    }

    /// <summary>Exits once no document would lose its edits: saved, discarded or none; cancelling keeps running.</summary>
    public static void RequestExit(IServiceProvider services)
    {
        var shell = services.GetRequiredService<IShellHost>();
        Settle(services, L("Some documents have unsaved changes. Save them before exiting?"), shell.RequestExit);
    }

    /// <summary>
    /// Runs an action once no document has edits to lose: saved, discarded or none; cancelling skips it.
    /// </summary>
    public static void Settle(IServiceProvider services, string question, Action settled)
    {
        var documents = Documents(services);
        if (documents.Dirty.Count == 0)
        {
            settled();
            return;
        }

        var dialog = services.GetRequiredService<UnsavedDocumentsDialog>();
        if (dialog.IsOpen)
        {
            return;
        }

        dialog.Ask(Text(services, question), choice =>
        {
            if (choice == UnsavedChoice.Save && !documents.SaveAll())
            {
                return;
            }

            settled();
        });
    }

    static void Add(IPluginContext context, string menu, string group, int order, CommandDescriptor command)
    {
        context.Commands.Register(command);
        context.Menus.Add(new MenuItemDescriptor(menu, command.Id, group, order));
    }

    static void SaveActive(IServiceProvider services)
    {
        var documents = Documents(services);
        if (documents.Active is { } tab)
        {
            documents.Save(tab);
        }
    }

    static WorkspaceDocuments Documents(IServiceProvider services) =>
        services.GetRequiredService<WorkspaceDocuments>();

    static IWorkspaceDocument? ActiveDocument(IServiceProvider services) => Documents(services).Active?.Document;

    static string Text(IServiceProvider services, string source, params object?[] arguments)
    {
        var localization = services.GetService<IShellLocalization>();
        return localization is null
            ? string.Format(CultureInfo.CurrentCulture, source, arguments)
            : localization.T(source, arguments);
    }
}
