namespace Gaya.Plugin.Turian;

/// <summary>The commands that step through and close the workspace's tabs.</summary>
static class TabCommands
{
    /// <summary>Registers Next Tab, Previous Tab and the two ways to close a tab, with their key bindings.</summary>
    /// <param name="context">The registration surface handed to the plugin.</param>
    public static void Register(IPluginContext context)
    {
        Add(context, ShellCommands.NextDocument, L("View: Next Tab"), KeyModifiers.Ctrl, 1);
        Add(context, ShellCommands.PreviousDocument, L("View: Previous Tab"),
            KeyModifiers.Ctrl | KeyModifiers.Shift, -1);

        AddClose(context, ShellCommands.CloseDocument, L("File: Close Document"));
        context.Shortcuts.Add(new KeyBinding(ShellCommands.CloseDocument, KeyboardKey.W, KeyModifiers.Ctrl)
        { WorksInTextInput = true });

        // Ctrl+X cuts in text fields, the scene tree and the asset browser, and closes a tab everywhere else.
        AddClose(context, ShellCommands.CloseTab, L("View: Close Tab"));
        context.Shortcuts.Add(new KeyBinding(ShellCommands.CloseTab, KeyboardKey.X, KeyModifiers.Ctrl)
        { IsFallback = true });
    }

    static void AddClose(IPluginContext context, string id, string title) =>
        context.Commands.Register(new CommandDescriptor(id, title, static services =>
            {
                var workspace = services.GetRequiredService<AssetWorkspace>();
                if (workspace.Active is { } tab)
                {
                    DocumentTabsChrome.RequestClose(workspace, services.GetRequiredService<UnsavedChangesDialogChrome>(),
                        services.GetRequiredService<StudioLocalization>(), tab);
                }
            },
            static services => services.GetRequiredService<AssetWorkspace>().Active is not null));

    static void Add(IPluginContext context, string id, string title, KeyModifiers modifiers, int step)
    {
        context.Commands.Register(new CommandDescriptor(id, title, services =>
            {
                var workspace = services.GetRequiredService<AssetWorkspace>();
                if (DocumentTabs.Neighbour(workspace.Documents, workspace.Active, step) is { } tab)
                {
                    workspace.Activate(tab);
                }
            },
            static services => services.GetRequiredService<AssetWorkspace>().Documents.Count > 1));
        context.Shortcuts.Add(new KeyBinding(id, KeyboardKey.Tab, modifiers)
        { WorksInTextInput = true, WorksInRawInput = true });
    }
}
