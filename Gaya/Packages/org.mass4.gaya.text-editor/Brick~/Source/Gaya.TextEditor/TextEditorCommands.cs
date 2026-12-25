using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>The workbench commands that act on the active text document or show the editor's panels, so the command
/// palette reaches what has no key.</summary>
static class TextEditorCommands
{
    internal const string GoToTypeDefinition = "gaya.text.goToTypeDefinition";
    internal const string FormatDocument = "gaya.text.formatDocument";
    internal const string FormatSelection = "gaya.text.formatSelection";
    internal const string RenameSymbol = "gaya.text.renameSymbol";
    internal const string QuickFix = "gaya.text.quickFix";
    internal const string GoToWorkspaceSymbol = "gaya.text.goToWorkspaceSymbol";

    internal const string ToggleWrap = "gaya.text.toggleWrap";
    internal const string FindInFiles = "gaya.text.findInFiles";

    const int LongestSelection = 200;

    internal static void Register(IPluginContext context)
    {
        var commands = context.Commands;
        Editor(commands, GoToTypeDefinition, "Go to Type Definition", "goToTypeDefinition");
        Editor(commands, FormatDocument, "Format Document", "formatDocument");
        Editor(commands, FormatSelection, "Format Selection", "formatSelection");
        Editor(commands, RenameSymbol, "Rename Symbol", "rename");
        Editor(commands, QuickFix, "Quick Fix...", "codeActions");
        Panel(commands, ReferencesPanel.PanelId, "View: References");
        Panel(commands, OutlinePanel.PanelId, "View: Outline");
        Panel(commands, ProblemsPanel.PanelId, "View: Problems");
        commands.Register(new CommandDescriptor(ToggleWrap, "Toggle Line Wrap", static provider =>
        {
            var preferences = provider.GetRequiredService<TextEditorPreferences>();
            preferences.WrapLines = !preferences.WrapLines;
            provider.GetService<IEditorSettings>()?.NotifyChanged(TextEditorPreferences.PageId);
        }));
        commands.Register(new CommandDescriptor(GoToWorkspaceSymbol, "Go to Symbol in Workspace...",
            static provider => provider.GetRequiredService<WorkspaceSymbolPicker>().Open(),
            static provider => provider.GetService<WorkspaceSymbolSearch>() is { IsAvailable: true }));
        commands.Register(new CommandDescriptor(FindInFiles, "Find in Files...", OpenSearch, static provider =>
            provider.GetService<IDocumentTabs>() is not null
            && provider.GetService<IWorkspaceContext>() is { RootPath: not null }));
    }

    // One search tab at a time: asking again returns to it, looking for the text selected in the active editor.
    static void OpenSearch(IServiceProvider provider)
    {
        const string id = SearchDocument.IdPrefix + "files";
        var selected = ActiveState(provider)?.Document is { Primary: { IsEmpty: false, Length: <= LongestSelection } range } text
            ? text.Buffer.GetText(range.Start, range.Length) : string.Empty;
        var documents = provider.GetRequiredService<OpenTextDocuments>();
        provider.GetRequiredService<IDocumentTabs>().OpenTab(id, history => new SearchDocument(id, history,
            provider.GetRequiredService<TextEditorPreferences>(), documents, provider.GetService<IWorkspaceContext>(),
            provider.GetService<IWorkspaceFiles>(),
            (ILogger?)provider.GetService<ILogger<SearchDocument>>() ?? NullLogger.Instance,
            provider.GetService<INotifications>()));
        if (documents.FindSearch(id) is not { } search)
        {
            return;
        }

        search.FocusRequested = true;
        if (selected.Length > 0 && !selected.Contains('\n'))
        {
            search.Query = search.Query with { Text = selected, UseRegex = false };
        }
    }

    /// <summary>The active document when it is a text document, else null.</summary>
    internal static TextWorkspaceDocument? ActiveDocument(IServiceProvider provider) =>
        provider.GetService<IDocumentService>()?.Active is { Kind: TextDocumentKind.KindId } active
            ? provider.GetService<OpenTextDocuments>()?.Find(active.Id)
            : null;

    /// <summary>The editor of the active document, which is the newer version's in a comparison, else null.</summary>
    static TextEditorState? ActiveState(IServiceProvider provider) =>
        ActiveDocument(provider)?.State ?? (provider.GetService<IDocumentService>()?.Active is { } active
            ? provider.GetService<OpenTextDocuments>()?.FindDiff(active.Id)?.After : null);

    static void Panel(ICommandRegistry commands, string panelId, string title) =>
        commands.Register(new CommandDescriptor(panelId, title,
            provider => provider.GetRequiredService<IShellHost>().ShowPanel(panelId)));

    static void Editor(ICommandRegistry commands, string id, string title, string editorCommand) =>
        commands.Register(new CommandDescriptor(id, title,
            provider => ActiveState(provider)?.Execute(editorCommand),
            static provider => ActiveState(provider) is not null));
}
