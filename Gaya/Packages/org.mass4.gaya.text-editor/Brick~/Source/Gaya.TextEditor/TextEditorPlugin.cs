using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>Contributes the text editor: the text document kind, its panels and its settings page.</summary>
[Plugin("gaya.text-editor", "Text Editor")]
public sealed class TextEditorPlugin : IPlugin
{
    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var preferences = new TextEditorPreferences();
        context.Settings.Register(preferences);

        var services = context.Services;
        services.AddSingleton(preferences);
        services.AddSingleton<OpenTextDocuments>();
        services.AddSingleton(static provider => new TextDocumentKind(
            provider.GetRequiredService<TextEditorPreferences>(), provider.GetRequiredService<OpenTextDocuments>(),
            () => provider.GetServices<ITextDocumentExtension>(), provider.GetService<ICommittedFiles>,
            provider.GetService<IStagedFiles>, provider.GetService<ILogger<TextDocumentKind>>()));
        services.AddSingleton<IWorkspaceDocumentKind>(static provider =>
            provider.GetRequiredService<TextDocumentKind>());

        context.DocumentKinds.Register(new DocumentKind(TextDocumentKind.KindId, TextDocumentKind.KindTitle));
        context.Panels.Register(PanelDescriptor.ForDocuments(TextEditorPanel.PanelId, "Editor",
            PanelPlacement.Center, [TextDocumentKind.KindId],
            CreatePanel) with
        { ViewMenuPath = ["Workspace", "Code"] });

        services.AddSingleton(static provider => new WorkspaceEditApplier(
            provider.GetRequiredService<OpenTextDocuments>(), provider.GetService<ILogger<WorkspaceEditApplier>>()));
        services.AddSingleton<IWorkspaceEditApplier>(static provider =>
            provider.GetRequiredService<WorkspaceEditApplier>());
        RegisterResultPanels(context);
        TextEditorCommands.Register(context);
        context.Shortcuts.Add(new KeyBinding(TextEditorCommands.ToggleWrap, KeyboardKey.Z, Sdk.KeyModifiers.Alt)
        {
            WorksInTextInput = true,
        });
        context.Shortcuts.Add(new KeyBinding(TextEditorCommands.FindInFiles, KeyboardKey.F,
            Sdk.KeyModifiers.Ctrl | Sdk.KeyModifiers.Shift)
        {
            WorksInTextInput = true,
        });
        context.Menus.Add(new MenuItemDescriptor(MenuIds.Edit, TextEditorCommands.FindInFiles, "1-find"));
    }

    static IPanel CreatePanel(IServiceProvider provider, IDocument document)
    {
        var documents = provider.GetRequiredService<OpenTextDocuments>();
        var preferences = provider.GetRequiredService<TextEditorPreferences>();
        if (document.Id.StartsWith(SearchDocument.IdPrefix, StringComparison.Ordinal))
        {
            return new SearchPanel(documents, preferences, provider.GetService<ISourceOpener>(), document.Id);
        }

        return document.Id.StartsWith(DiffDocuments.IdPrefix, StringComparison.Ordinal)
            ? new DiffPanel(documents, preferences, provider.GetService<ISourceOpener>(),
                provider.GetService<IWorkspaceContext>(), document.Id, Logger<DiffPanel>(provider), provider.GetService<INotifications>())
            : new TextEditorPanel(documents, preferences, document.Id, Logger<TextEditorPanel>(provider),
                provider.GetService<INotifications>());
    }

    /// <inheritdoc />
    public void Tick(IServiceProvider services, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetService<WorkspaceEditApplier>()?.Update();
        if (services.GetService<ProblemsSettings>() is { AnalyzeOnOpen: true })
        {
            services.GetService<ProblemAnalysis>()?.StartOnce();
        }
    }

    // The panels and the box that show what a refactoring, a search or the open documents' diagnostics found.
    static void RegisterResultPanels(IPluginContext context)
    {
        var services = context.Services;
        services.AddSingleton<ReferenceResults>();
        services.AddSingleton(static provider => new ReferencesModel(provider.GetRequiredService<ReferenceResults>(),
            provider.GetRequiredService<OpenTextDocuments>(), provider.GetService<IWorkspaceContext>()));
        services.AddSingleton(static provider => new OutlineModel(() => TextEditorCommands.ActiveDocument(provider)));
        var problemSettings = new ProblemsSettings();
        context.Settings.Register(problemSettings);
        services.AddSingleton(problemSettings);
        services.AddSingleton(static provider => new ProblemAnalysis(provider.GetService<IWorkspaceProblemSource>(),
            provider.GetService<IBackgroundTasks>(), provider.GetService<IWorkspaceContext>(),
            provider.GetService<INotifications>(), Logger<ProblemAnalysis>(provider)));
        services.AddSingleton(static provider => new ProblemsModel(provider.GetRequiredService<OpenTextDocuments>(),
            provider.GetService<IWorkspaceContext>(), provider.GetRequiredService<ProblemAnalysis>(),
            () => TextEditorCommands.ActiveDocument(provider)));
        services.AddSingleton(static provider => new BuildProblems(provider.GetService<ITaskRuns>(),
            provider.GetService<IWorkspaceContext>()));
        services.AddSingleton(static provider => new WorkspaceSymbolSearch(
            provider.GetService<IWorkspaceSymbolSource>(), provider.GetService<ISourceOpener>(),
            Logger<WorkspaceSymbolSearch>(provider)));
        services.AddSingleton(static provider => new WorkspaceSymbolPicker(
            provider.GetRequiredService<WorkspaceSymbolSearch>()));

        context.Panels.Register(new PanelDescriptor(ReferencesPanel.PanelId, "References", PanelPlacement.Bottom,
            static provider => new ReferencesPanel(provider.GetRequiredService<ReferencesModel>(),
                provider.GetService<ISourceOpener>(), Logger<ReferencesPanel>(provider)))
        {
            OpenByDefault = false,
            ViewMenuPath = ["Workspace", "Code"],
        });
        context.Panels.Register(new PanelDescriptor(OutlinePanel.PanelId, "Outline", PanelPlacement.Right,
            static provider => new OutlinePanel(provider.GetRequiredService<OutlineModel>()))
        {
            OpenByDefault = false,
            ViewMenuPath = ["Workspace", "Code"],
        });
        context.Panels.Register(new PanelDescriptor(ProblemsPanel.PanelId, "Problems", PanelPlacement.Bottom,
            static provider => new ProblemsPanel(provider.GetRequiredService<ProblemsModel>(),
                provider.GetService<ISourceOpener>(), Logger<ProblemsPanel>(provider),
                provider.GetRequiredService<ProblemsSettings>(), provider.GetService<IEditorSettings>(),
                provider.GetService<INotifications>(), provider.GetRequiredService<OpenTextDocuments>(),
                provider.GetRequiredService<TextEditorPreferences>(),
                compiler: provider.GetRequiredService<BuildProblems>()))
        {
            OpenByDefault = false,
            ViewMenuPath = ["Workspace", "Code"],
        });
        context.Chrome.Register(new ChromeDescriptor("gaya.text.problems", ChromeSlot.StatusBar,
            static provider => new ProblemsStatusItem(provider.GetRequiredService<ProblemsModel>(),
                provider.GetRequiredService<IShellHost>()), Order: 10));
        context.Chrome.Register(new ChromeDescriptor("gaya.text.caret", ChromeSlot.StatusBar,
            static provider => new CaretStatusItem(() => TextEditorCommands.ActiveDocument(provider)), Order: 20,
            Weight: 0f));
        context.Chrome.Register(new ChromeDescriptor("gaya.text.symbols", ChromeSlot.Overlay,
            static provider => provider.GetRequiredService<WorkspaceSymbolPicker>()));
    }

    static ILogger Logger<T>(IServiceProvider provider) =>
        (ILogger?)provider.GetService<ILogger<T>>() ?? NullLogger.Instance;
}
