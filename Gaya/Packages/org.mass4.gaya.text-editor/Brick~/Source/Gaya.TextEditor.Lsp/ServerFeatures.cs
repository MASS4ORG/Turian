namespace Gaya.TextEditor.Lsp;

/// <summary>What one running server supports: the capabilities it announced, adjusted by the capabilities it registers
/// and unregisters while running. Safe to read from any thread.</summary>
public sealed class ServerFeatures
{
    readonly Lock gate = new();
    readonly List<Registration> registrations = [];
    readonly Dictionary<string, List<FileWatcher>> watchers = new(StringComparer.Ordinal);
    ServerCapabilities capabilities = new();

    /// <summary>The capabilities the server announced in its answer to <c>initialize</c>.</summary>
    public ServerCapabilities Capabilities
    {
        get
        {
            lock (gate)
            {
                return capabilities;
            }
        }
    }

    /// <summary>How the server wants text changes: a registration of <c>textDocument/didChange</c> decides, else the
    /// announced kind.</summary>
    public TextDocumentSyncKind SyncKind =>
        RegisteredOption(LspMethods.DidChange, "syncKind") is { } kind && kind.TryGetInt32(out var number)
            ? (TextDocumentSyncKind)number
            : Capabilities.SyncKind;

    /// <summary>Whether the server wants <c>didSave</c> notifications, announced or registered.</summary>
    public bool WantsSave => Capabilities.WantsSave || IsRegistered(LspMethods.DidSave);

    /// <summary>Whether the server wants the whole text in <c>didSave</c>.</summary>
    public bool WantsSaveText =>
        RegisteredOption(LspMethods.DidSave, "includeText") is { ValueKind: JsonValueKind.True }
        || Capabilities.WantsSaveText;

    /// <summary>Whether the server answers completion requests.</summary>
    public bool SupportsCompletion =>
        Capabilities.CompletionProvider is not null || IsRegistered(LspMethods.Completion);

    /// <summary>The characters after which completion starts by itself.</summary>
    public IReadOnlyList<string> CompletionTriggerCharacters =>
        Capabilities.CompletionProvider?.TriggerCharacters is { } announced
            ? [.. announced, .. RegisteredTexts(LspMethods.Completion, "triggerCharacters")]
            : RegisteredTexts(LspMethods.Completion, "triggerCharacters");

    /// <summary>Whether the server resolves completion items (<c>completionItem/resolve</c>).</summary>
    public bool ResolvesCompletion => Capabilities.CompletionProvider?.ResolveProvider == true
        || RegisteredOption(LspMethods.Completion, "resolveProvider") is { ValueKind: JsonValueKind.True };

    /// <summary>Whether the server answers hover requests.</summary>
    public bool SupportsHover =>
        ServerCapabilities.IsEnabled(Capabilities.HoverProvider) || IsRegistered(LspMethods.Hover);

    /// <summary>Whether the server answers go to definition requests.</summary>
    public bool SupportsDefinition => ServerCapabilities.IsEnabled(Capabilities.DefinitionProvider)
        || IsRegistered(LspMethods.Definition);

    /// <summary>Whether the server answers go to type definition requests.</summary>
    public bool SupportsTypeDefinition => ServerCapabilities.IsEnabled(Capabilities.TypeDefinitionProvider)
        || IsRegistered(LspMethods.TypeDefinition);

    /// <summary>Whether the server answers go to implementation requests.</summary>
    public bool SupportsImplementation => ServerCapabilities.IsEnabled(Capabilities.ImplementationProvider)
        || IsRegistered(LspMethods.Implementation);

    /// <summary>Whether the server answers find references requests.</summary>
    public bool SupportsReferences => ServerCapabilities.IsEnabled(Capabilities.ReferencesProvider)
        || IsRegistered(LspMethods.References);

    /// <summary>Whether the server answers the request that a kind of navigation makes.</summary>
    public bool Supports(NavigationKind kind) => kind switch
    {
        NavigationKind.Definition => SupportsDefinition,
        NavigationKind.TypeDefinition => SupportsTypeDefinition,
        NavigationKind.Implementation => SupportsImplementation,
        NavigationKind.References => SupportsReferences,
        _ => false,
    };

    /// <summary>Whether the server formats whole documents.</summary>
    public bool SupportsFormatting => ServerCapabilities.IsEnabled(Capabilities.DocumentFormattingProvider)
        || IsRegistered(LspMethods.Formatting);

    /// <summary>Whether the server formats ranges.</summary>
    public bool SupportsRangeFormatting => ServerCapabilities.IsEnabled(Capabilities.DocumentRangeFormattingProvider)
        || IsRegistered(LspMethods.RangeFormatting);

    /// <summary>Whether the server supplies semantic tokens, whole or by range, and tells their legend.</summary>
    public bool SupportsSemanticTokens => (Capabilities.SemanticTokensFull || Capabilities.SemanticTokensRange)
        && Capabilities.SemanticLegend is not null;

    /// <summary>Whether the server renames symbols.</summary>
    public bool SupportsRename => ServerCapabilities.IsEnabled(Capabilities.RenameProvider)
        || IsRegistered(LspMethods.Rename);

    /// <summary>Whether the server says which range a rename takes (<c>textDocument/prepareRename</c>).</summary>
    public bool PreparesRename => Capabilities.PreparesRename
        || RegisteredOption(LspMethods.Rename, "prepareProvider") is { ValueKind: JsonValueKind.True };

    /// <summary>Whether the server offers code actions.</summary>
    public bool SupportsCodeActions => ServerCapabilities.IsEnabled(Capabilities.CodeActionProvider)
        || IsRegistered(LspMethods.CodeAction);

    /// <summary>Whether the server completes code actions that lack their edit (<c>codeAction/resolve</c>).</summary>
    public bool ResolvesCodeActions => Capabilities.ResolvesCodeActions
        || RegisteredOption(LspMethods.CodeAction, "resolveProvider") is { ValueKind: JsonValueKind.True };

    /// <summary>Whether the server runs commands (<c>workspace/executeCommand</c>).</summary>
    public bool SupportsExecuteCommand =>
        Capabilities.ExecuteCommandProvider is not null || IsRegistered(LspMethods.ExecuteCommand);

    /// <summary>Whether the server lists the symbols of a document.</summary>
    public bool SupportsDocumentSymbols => ServerCapabilities.IsEnabled(Capabilities.DocumentSymbolProvider)
        || IsRegistered(LspMethods.DocumentSymbol);

    /// <summary>Whether the server searches the symbols of the workspace.</summary>
    public bool SupportsWorkspaceSymbols => ServerCapabilities.IsEnabled(Capabilities.WorkspaceSymbolProvider)
        || IsRegistered(LspMethods.WorkspaceSymbol);

    /// <summary>Whether the server supplies folding ranges.</summary>
    public bool SupportsFolding => ServerCapabilities.IsEnabled(Capabilities.FoldingRangeProvider)
        || IsRegistered(LspMethods.FoldingRange);

    /// <summary>Whether the server supplies document highlights.</summary>
    public bool SupportsHighlights => ServerCapabilities.IsEnabled(Capabilities.DocumentHighlightProvider)
        || IsRegistered(LspMethods.DocumentHighlight);

    /// <summary>Whether the server supplies inlay hints.</summary>
    public bool SupportsInlayHints => ServerCapabilities.IsEnabled(Capabilities.InlayHintProvider)
        || IsRegistered(LspMethods.InlayHint);

    /// <summary>Whether the server answers signature help requests.</summary>
    public bool SupportsSignatureHelp =>
        Capabilities.SignatureHelpProvider is not null || IsRegistered(LspMethods.SignatureHelp);

    /// <summary>The characters that open signature help.</summary>
    public IReadOnlyList<string> SignatureTriggerCharacters =>
        [
            .. Capabilities.SignatureHelpProvider?.TriggerCharacters ?? [],
            .. RegisteredTexts(LspMethods.SignatureHelp, "triggerCharacters"),
        ];

    /// <summary>The characters that refresh open signature help.</summary>
    public IReadOnlyList<string> SignatureRetriggerCharacters =>
        [
            .. Capabilities.SignatureHelpProvider?.RetriggerCharacters ?? [],
            .. RegisteredTexts(LspMethods.SignatureHelp, "retriggerCharacters"),
        ];

    /// <summary>Whether the server answers pull diagnostics (<c>textDocument/diagnostic</c>), which replace pushed
    /// ones.</summary>
    public bool SupportsPullDiagnostics =>
        ServerCapabilities.IsEnabled(Capabilities.DiagnosticProvider) || IsRegistered(LspMethods.DocumentDiagnostic);

    /// <summary>The identifier the server gave its pull diagnostics, or null.</summary>
    public string? DiagnosticIdentifier
    {
        get
        {
            var identifier = RegisteredOption(LspMethods.DocumentDiagnostic, "identifier")
                ?? OptionOf(Capabilities.DiagnosticProvider, "identifier");
            return identifier is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
        }
    }

    /// <summary>Whether the server registered a capability for a method and has not unregistered it.</summary>
    public bool IsRegistered(string method)
    {
        lock (gate)
        {
            return registrations.Exists(registration => registration.Method == method);
        }
    }

    internal void SetCapabilities(ServerCapabilities announced)
    {
        lock (gate)
        {
            capabilities = announced;
        }
    }

    /// <summary>Whether a registered watcher wants to hear that a file was created or changed.</summary>
    internal bool Watches(string path, FileChangeType type)
    {
        lock (gate)
        {
            return watchers.Values.Any(list => list.Exists(watcher => watcher.Wants(path, type)));
        }
    }

    internal void Register(Registration registration)
    {
        lock (gate)
        {
            registrations.RemoveAll(existing => existing.Id == registration.Id);
            registrations.Add(registration);
            watchers.Remove(registration.Id);
            if (registration.Method == LspMethods.DidChangeWatchedFiles)
            {
                watchers[registration.Id] = FileWatcher.Parse(registration.RegisterOptions);
            }
        }
    }

    internal void Unregister(string id)
    {
        lock (gate)
        {
            registrations.RemoveAll(existing => existing.Id == id);
            watchers.Remove(id);
        }
    }

    JsonElement? RegisteredOption(string method, string name)
    {
        lock (gate)
        {
            var found = registrations.FindLast(registration => registration.Method == method);
            return OptionOf(found?.RegisterOptions, name);
        }
    }

    List<string> RegisteredTexts(string method, string name) =>
        RegisteredOption(method, name) is { ValueKind: JsonValueKind.Array } array
            ? [.. array.EnumerateArray()
                .Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(static item => item.GetString()!)]
            : [];

    static JsonElement? OptionOf(JsonElement? options, string name) =>
        options is { ValueKind: JsonValueKind.Object } holder && holder.TryGetProperty(name, out var value)
            ? value
            : null;
}
