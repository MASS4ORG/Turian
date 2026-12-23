namespace Gaya.TextEditor.Protocol;

/// <summary>Names the client to the server.</summary>
/// <param name="Name">The client's name.</param>
/// <param name="Version">The client's version.</param>
public sealed record ClientInfo(string Name, string? Version = null);

/// <summary>Names the server to the client.</summary>
/// <param name="Name">The server's name.</param>
/// <param name="Version">The server's version.</param>
public sealed record ServerInfo(string Name, string? Version = null);

/// <summary>The parameters of <c>initialize</c>, the first request of a session.</summary>
/// <param name="ProcessId">The id of the client's process, which the server may watch to exit with it; null if none.</param>
/// <param name="ClientInfo">The client's name and version.</param>
/// <param name="Locale">The language of messages, such as <c>en</c>.</param>
/// <param name="RootPath">The workspace root as a path; deprecated but read by some servers.</param>
/// <param name="RootUri">The workspace root as a URI, or null with no folder open.</param>
/// <param name="InitializationOptions">The options the server defines for itself.</param>
/// <param name="Capabilities">What the client supports, as <see cref="ClientCapabilitiesBuilder"/> builds it.</param>
/// <param name="Trace">The trace level: <c>off</c>, <c>messages</c> or <c>verbose</c>.</param>
/// <param name="WorkspaceFolders">The workspace folders, or null for none.</param>
public sealed record InitializeParams(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? ProcessId,
    ClientInfo? ClientInfo,
    string? Locale,
    string? RootPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? RootUri,
    JsonElement? InitializationOptions,
    JsonObject Capabilities,
    string? Trace = null,
    List<WorkspaceFolder>? WorkspaceFolders = null);

/// <summary>The server's answer to <c>initialize</c>.</summary>
/// <param name="Capabilities">What the server supports.</param>
/// <param name="ServerInfo">The server's name and version.</param>
public sealed record InitializeResult(ServerCapabilities Capabilities, ServerInfo? ServerInfo = null);

/// <summary>The completion options a server declares.</summary>
/// <param name="TriggerCharacters">The characters that start completion.</param>
/// <param name="AllCommitCharacters">The commit characters every item has.</param>
/// <param name="ResolveProvider">Whether the server resolves items (<c>completionItem/resolve</c>).</param>
public sealed record CompletionOptions(List<string>? TriggerCharacters = null, List<string>? AllCommitCharacters = null, bool? ResolveProvider = null);

/// <summary>The signature help options a server declares.</summary>
/// <param name="TriggerCharacters">The characters that open signature help.</param>
/// <param name="RetriggerCharacters">The characters that update it while open.</param>
public sealed record SignatureHelpOptions(List<string>? TriggerCharacters = null, List<string>? RetriggerCharacters = null);

/// <summary>The on-type formatting options a server declares.</summary>
/// <param name="FirstTriggerCharacter">A character that triggers formatting.</param>
/// <param name="MoreTriggerCharacter">More characters that trigger it.</param>
public sealed record DocumentOnTypeFormattingOptions(string FirstTriggerCharacter, List<string>? MoreTriggerCharacter = null);

/// <summary>The commands a server runs for <c>workspace/executeCommand</c>.</summary>
/// <param name="Commands">The command identifiers.</param>
public sealed record ExecuteCommandOptions(List<string> Commands);

/// <summary>The token types and modifiers a server colours with; a token's data refers to them by index.</summary>
/// <param name="TokenTypes">The token types.</param>
/// <param name="TokenModifiers">The token modifiers, which a token's bit set refers to.</param>
public sealed record SemanticTokensLegend(List<string> TokenTypes, List<string> TokenModifiers);

/// <summary>What a server supports. A provider that the protocol lets be a boolean or an options object stays a raw
/// <see cref="JsonElement"/>; read it with <see cref="IsEnabled"/>.</summary>
public sealed class ServerCapabilities
{
    /// <summary>The encoding of positions the server chose, <c>utf-16</c> when absent.</summary>
    public string? PositionEncoding { get; init; }

    /// <summary>How documents are synchronized: a <see cref="TextDocumentSyncKind"/> number or an options object.</summary>
    public JsonElement? TextDocumentSync { get; init; }

    /// <summary>The completion options.</summary>
    public CompletionOptions? CompletionProvider { get; init; }

    /// <summary>Whether hover is supported.</summary>
    public JsonElement? HoverProvider { get; init; }

    /// <summary>The signature help options.</summary>
    public SignatureHelpOptions? SignatureHelpProvider { get; init; }

    /// <summary>Whether go to definition is supported.</summary>
    public JsonElement? DefinitionProvider { get; init; }

    /// <summary>Whether go to type definition is supported.</summary>
    public JsonElement? TypeDefinitionProvider { get; init; }

    /// <summary>Whether go to implementation is supported.</summary>
    public JsonElement? ImplementationProvider { get; init; }

    /// <summary>Whether find references is supported.</summary>
    public JsonElement? ReferencesProvider { get; init; }

    /// <summary>Whether document highlights are supported.</summary>
    public JsonElement? DocumentHighlightProvider { get; init; }

    /// <summary>Whether document symbols are supported.</summary>
    public JsonElement? DocumentSymbolProvider { get; init; }

    /// <summary>Whether code actions are supported, and whether they resolve.</summary>
    public JsonElement? CodeActionProvider { get; init; }

    /// <summary>Whether whole-document formatting is supported.</summary>
    public JsonElement? DocumentFormattingProvider { get; init; }

    /// <summary>Whether range formatting is supported.</summary>
    public JsonElement? DocumentRangeFormattingProvider { get; init; }

    /// <summary>The on-type formatting options.</summary>
    public DocumentOnTypeFormattingOptions? DocumentOnTypeFormattingProvider { get; init; }

    /// <summary>Whether rename is supported, and whether it prepares.</summary>
    public JsonElement? RenameProvider { get; init; }

    /// <summary>Whether folding ranges are supported.</summary>
    public JsonElement? FoldingRangeProvider { get; init; }

    /// <summary>The commands the server executes.</summary>
    public ExecuteCommandOptions? ExecuteCommandProvider { get; init; }

    /// <summary>Whether workspace symbols are supported.</summary>
    public JsonElement? WorkspaceSymbolProvider { get; init; }

    /// <summary>Whether semantic tokens are supported, with their legend.</summary>
    public JsonElement? SemanticTokensProvider { get; init; }

    /// <summary>Whether inlay hints are supported.</summary>
    public JsonElement? InlayHintProvider { get; init; }

    /// <summary>Whether pull diagnostics are supported.</summary>
    public JsonElement? DiagnosticProvider { get; init; }

    /// <summary>The workspace features, as the server sent them.</summary>
    public JsonElement? Workspace { get; init; }

    /// <summary>Whether a provider is on: <c>true</c> or an options object, not <c>false</c> or absent.</summary>
    public static bool IsEnabled(JsonElement? provider) =>
        provider is { ValueKind: JsonValueKind.True or JsonValueKind.Object };

    /// <summary>How the server wants text changes: the number itself, or the <c>change</c> member of the options object.</summary>
    public TextDocumentSyncKind SyncKind => TextDocumentSync switch
    {
        { ValueKind: JsonValueKind.Number } number => (TextDocumentSyncKind)number.GetInt32(),
        { ValueKind: JsonValueKind.Object } options when options.TryGetProperty("change", out var change) && change.TryGetInt32(out var kind)
            => (TextDocumentSyncKind)kind,
        _ => TextDocumentSyncKind.None,
    };

    /// <summary>Whether the server wants <c>didSave</c> notifications.</summary>
    public bool WantsSave => TextDocumentSync is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("save", out var save) && IsEnabled(save);

    /// <summary>Whether the server wants the full text in <c>didSave</c>.</summary>
    public bool WantsSaveText => TextDocumentSync is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("save", out var save) && save.ValueKind == JsonValueKind.Object
        && save.TryGetProperty("includeText", out var include) && include.ValueKind == JsonValueKind.True;

    /// <summary>Whether the server resolves code actions that lack their edit.</summary>
    public bool ResolvesCodeActions => HasResolveProvider(CodeActionProvider);

    /// <summary>Whether the server answers <c>textDocument/prepareRename</c>.</summary>
    public bool PreparesRename => RenameProvider is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("prepareProvider", out var prepare) && prepare.ValueKind == JsonValueKind.True;

    /// <summary>The semantic token legend of the server, or null when it supports none.</summary>
    public SemanticTokensLegend? SemanticLegend => SemanticTokensProvider is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("legend", out var legend)
        ? legend.Deserialize(LspJsonContext.Default.SemanticTokensLegend)
        : null;

    /// <summary>Whether the server answers semantic token requests for ranges.</summary>
    public bool SemanticTokensRange => SemanticTokensProvider is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("range", out var range) && IsEnabled(range);

    /// <summary>Whether the server answers semantic token requests for whole documents.</summary>
    public bool SemanticTokensFull => SemanticTokensProvider is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("full", out var full) && IsEnabled(full);

    static bool HasResolveProvider(JsonElement? provider) => provider is { ValueKind: JsonValueKind.Object } options
        && options.TryGetProperty("resolveProvider", out var resolve) && resolve.ValueKind == JsonValueKind.True;
}
