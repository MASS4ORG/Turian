using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Host;

/// <summary>
/// What an application without a document model of its own still needs: the documents editor bricks open as tabs,
/// their Save, Undo and Exit commands, and the recent folders with their switcher. An application with its own
/// implementation leaves this assembly out of the plugins it loads; every service here is replaceable.
/// </summary>
[Plugin(PluginId, "Gaya Shell")]
public sealed class GayaShellPlugin : IPlugin
{
    /// <summary>The plugin's id.</summary>
    public const string PluginId = "gaya.shell";

    /// <summary>Saves the active document.</summary>
    public const string SaveCommand = "gaya.file.save";

    /// <summary>Saves every document with unsaved edits.</summary>
    public const string SaveAllCommand = "gaya.file.saveAll";

    /// <summary>Closes the active document, asking first when it has unsaved edits.</summary>
    public const string CloseDocumentCommand = ShellCommands.CloseDocument;

    /// <summary>Exits the application, asking first when documents have unsaved edits.</summary>
    public const string ExitCommand = "gaya.file.exit";

    /// <summary>Reverts the active document's latest step.</summary>
    public const string UndoCommand = "gaya.edit.undo";

    /// <summary>Reapplies the active document's latest undone step.</summary>
    public const string RedoCommand = "gaya.edit.redo";

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var services = context.Services;
        services.TryAddSingleton<IRecentWorkspaces>(static provider =>
            new RecentWorkspaces(provider.GetRequiredService<IEditorSettings>()));
        services.TryAddSingleton<RecentWorkspacesTracker>();
        services.TryAddSingleton(static provider => new WorkspaceDocuments(provider,
            provider.GetRequiredService<IDocumentService>(), provider.GetRequiredService<ILogger>()));
        services.TryAddSingleton<ISourceOpener>(static provider => provider.GetRequiredService<WorkspaceDocuments>());
        services.TryAddSingleton<IDiffOpener>(static provider => provider.GetRequiredService<WorkspaceDocuments>());
        services.TryAddSingleton<IDocumentTabs>(static provider => provider.GetRequiredService<WorkspaceDocuments>());
        services.TryAddSingleton<IUnsavedDocuments>(static provider =>
            provider.GetRequiredService<WorkspaceDocuments>());
        services.TryAddSingleton<IOpenFiles>(static provider => new OpenDocumentFiles(provider));
        services.TryAddSingleton(static provider =>
            new UnsavedDocumentsDialog(provider.GetService<IShellLocalization>()));

        context.Chrome.Register(new ChromeDescriptor("gaya.shell.recentWorkspaces", ChromeSlot.MenuBarStart,
            static provider => new RecentWorkspacesChrome(provider.GetRequiredService<IRecentWorkspaces>(),
                provider.GetRequiredService<IWorkspaceContext>(), provider.GetRequiredService<IWorkspaceOpener>(),
                provider.GetRequiredService<ICommandDispatcher>(), provider.GetService<IShellLocalization>())));
        context.Chrome.Register(new ChromeDescriptor("gaya.shell.documentTabs", ChromeSlot.TopBar,
            static provider => new WorkspaceTabsChrome(provider.GetRequiredService<WorkspaceDocuments>(),
                provider.GetRequiredService<IDocumentService>(), tab => DocumentCommands.RequestClose(provider, tab)),
            WorkspaceTabsChrome.Height));
        context.Chrome.Register(new ChromeDescriptor("gaya.shell.unsavedDialog", ChromeSlot.Overlay,
            static provider => provider.GetRequiredService<UnsavedDocumentsDialog>()));

        DocumentCommands.Register(context);
    }

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetRequiredService<RecentWorkspacesTracker>();
    }
}
