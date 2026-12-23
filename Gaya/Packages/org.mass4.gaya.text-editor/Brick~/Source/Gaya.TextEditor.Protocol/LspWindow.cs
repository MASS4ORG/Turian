namespace Gaya.TextEditor.Protocol;

/// <summary>A message the server wants shown (<c>window/showMessage</c>) or logged (<c>window/logMessage</c>).</summary>
/// <param name="Type">How serious it is.</param>
/// <param name="Message">The text.</param>
public sealed record ShowMessageParams(MessageType Type, string Message);

/// <summary>A choice offered in a message.</summary>
/// <param name="Title">The button's title.</param>
public sealed record MessageActionItem(string Title);

/// <summary>A message with choices (<c>window/showMessageRequest</c>); the answer is the chosen item or null.</summary>
/// <param name="Type">How serious it is.</param>
/// <param name="Message">The text.</param>
/// <param name="Actions">The choices.</param>
public sealed record ShowMessageRequestParams(MessageType Type, string Message, List<MessageActionItem>? Actions = null);

/// <summary>A request to create a progress token (<c>window/workDoneProgress/create</c>).</summary>
/// <param name="Token">The token, a number or a string.</param>
public sealed record WorkDoneProgressCreateParams(JsonElement Token);

/// <summary>A progress notification (<c>$/progress</c>).</summary>
/// <param name="Token">The progress token it belongs to.</param>
/// <param name="Value">The value: a <see cref="WorkDoneProgress"/> for work done progress, or the partial result of a request.</param>
public sealed record ProgressParams(JsonElement Token, JsonElement Value);

/// <summary>The value of a work done progress notification: <c>begin</c>, <c>report</c> or <c>end</c>.</summary>
/// <param name="Kind">Which of the three it is.</param>
/// <param name="Title">The title, on begin.</param>
/// <param name="Message">What is being done now.</param>
/// <param name="Percentage">How far along it is, from 0 to 100.</param>
/// <param name="Cancellable">Whether the user may cancel it.</param>
public sealed record WorkDoneProgress(string Kind, string? Title = null, string? Message = null, int? Percentage = null, bool? Cancellable = null);

/// <summary>A capability the server registers while running.</summary>
/// <param name="Id">The registration's id, to unregister it by.</param>
/// <param name="Method">The method it enables, such as <c>textDocument/semanticTokens</c>.</param>
/// <param name="RegisterOptions">The options of the capability, as the server sent them.</param>
public sealed record Registration(string Id, string Method, JsonElement? RegisterOptions = null);

/// <summary>A request to register capabilities (<c>client/registerCapability</c>).</summary>
/// <param name="Registrations">The registrations.</param>
public sealed record RegistrationParams(List<Registration> Registrations);

/// <summary>A capability to stop registering.</summary>
/// <param name="Id">The registration's id.</param>
/// <param name="Method">The method it enabled.</param>
public sealed record Unregistration(string Id, string Method);

/// <summary>A request to unregister capabilities (<c>client/unregisterCapability</c>).</summary>
/// <param name="Unregisterations">The capabilities, spelled as the protocol spells it.</param>
public sealed record UnregistrationParams(List<Unregistration> Unregisterations);

/// <summary>The names of the methods of the protocol that the client sends or serves, each written once.</summary>
public static class LspMethods
{
    /// <summary>The first request of a session.</summary>
    public const string Initialize = "initialize";

    /// <summary>The notification that ends the handshake.</summary>
    public const string Initialized = "initialized";

    /// <summary>The request to prepare to exit.</summary>
    public const string Shutdown = "shutdown";

    /// <summary>The notification that the server should exit.</summary>
    public const string Exit = "exit";

    /// <summary>Progress, in either direction.</summary>
    public const string Progress = "$/progress";

    /// <summary>The notification that cancels a request.</summary>
    public const string CancelRequest = "$/cancelRequest";

    /// <summary>A document was opened.</summary>
    public const string DidOpen = "textDocument/didOpen";

    /// <summary>A document was changed.</summary>
    public const string DidChange = "textDocument/didChange";

    /// <summary>A document was closed.</summary>
    public const string DidClose = "textDocument/didClose";

    /// <summary>A document was saved.</summary>
    public const string DidSave = "textDocument/didSave";

    /// <summary>The server pushes diagnostics.</summary>
    public const string PublishDiagnostics = "textDocument/publishDiagnostics";

    /// <summary>The client pulls diagnostics.</summary>
    public const string DocumentDiagnostic = "textDocument/diagnostic";

    /// <summary>The client asks for completions.</summary>
    public const string Completion = "textDocument/completion";

    /// <summary>The client asks the server to resolve a completion item.</summary>
    public const string CompletionResolve = "completionItem/resolve";

    /// <summary>The client asks for hover content.</summary>
    public const string Hover = "textDocument/hover";

    /// <summary>The client asks for signature help.</summary>
    public const string SignatureHelp = "textDocument/signatureHelp";

    /// <summary>The client asks for a definition.</summary>
    public const string Definition = "textDocument/definition";

    /// <summary>The client asks for a type definition.</summary>
    public const string TypeDefinition = "textDocument/typeDefinition";

    /// <summary>The client asks for implementations.</summary>
    public const string Implementation = "textDocument/implementation";

    /// <summary>The client asks for references.</summary>
    public const string References = "textDocument/references";

    /// <summary>The client asks for document highlights.</summary>
    public const string DocumentHighlight = "textDocument/documentHighlight";

    /// <summary>The client asks for document symbols.</summary>
    public const string DocumentSymbol = "textDocument/documentSymbol";

    /// <summary>The client asks for code actions.</summary>
    public const string CodeAction = "textDocument/codeAction";

    /// <summary>The client asks the server to resolve a code action.</summary>
    public const string CodeActionResolve = "codeAction/resolve";

    /// <summary>The client asks to format a document.</summary>
    public const string Formatting = "textDocument/formatting";

    /// <summary>The client asks to format a range.</summary>
    public const string RangeFormatting = "textDocument/rangeFormatting";

    /// <summary>The client asks to format after a typed character.</summary>
    public const string OnTypeFormatting = "textDocument/onTypeFormatting";

    /// <summary>The client asks to rename a symbol.</summary>
    public const string Rename = "textDocument/rename";

    /// <summary>The client asks what a rename would rename.</summary>
    public const string PrepareRename = "textDocument/prepareRename";

    /// <summary>The client asks for folding ranges.</summary>
    public const string FoldingRange = "textDocument/foldingRange";

    /// <summary>The client asks for the semantic tokens of a document.</summary>
    public const string SemanticTokensFull = "textDocument/semanticTokens/full";

    /// <summary>The client asks for the semantic tokens of a range.</summary>
    public const string SemanticTokensRange = "textDocument/semanticTokens/range";

    /// <summary>The client asks for inlay hints.</summary>
    public const string InlayHint = "textDocument/inlayHint";

    /// <summary>The client asks the server to resolve an inlay hint.</summary>
    public const string InlayHintResolve = "inlayHint/resolve";

    /// <summary>The client searches symbols of the workspace.</summary>
    public const string WorkspaceSymbol = "workspace/symbol";

    /// <summary>The client asks the server to run a command.</summary>
    public const string ExecuteCommand = "workspace/executeCommand";

    /// <summary>The server asks the client to apply an edit.</summary>
    public const string ApplyEdit = "workspace/applyEdit";

    /// <summary>The server asks the client for settings.</summary>
    public const string Configuration = "workspace/configuration";

    /// <summary>The client tells the server its settings changed.</summary>
    public const string DidChangeConfiguration = "workspace/didChangeConfiguration";

    /// <summary>The client tells the server that files changed on disk.</summary>
    public const string DidChangeWatchedFiles = "workspace/didChangeWatchedFiles";

    /// <summary>The client tells the server that workspace folders changed.</summary>
    public const string DidChangeWorkspaceFolders = "workspace/didChangeWorkspaceFolders";

    /// <summary>The server asks the client to ask again for diagnostics.</summary>
    public const string DiagnosticRefresh = "workspace/diagnostic/refresh";

    /// <summary>The server asks the client to ask again for semantic tokens.</summary>
    public const string SemanticTokensRefresh = "workspace/semanticTokens/refresh";

    /// <summary>The server asks the client to ask again for inlay hints.</summary>
    public const string InlayHintRefresh = "workspace/inlayHint/refresh";

    /// <summary>The server asks the client to create a progress token.</summary>
    public const string WorkDoneProgressCreate = "window/workDoneProgress/create";

    /// <summary>The server asks the client to show a message.</summary>
    public const string ShowMessage = "window/showMessage";

    /// <summary>The server asks the client to show a message with choices.</summary>
    public const string ShowMessageRequest = "window/showMessageRequest";

    /// <summary>The server asks the client to log a message.</summary>
    public const string LogMessage = "window/logMessage";

    /// <summary>The server registers capabilities.</summary>
    public const string RegisterCapability = "client/registerCapability";

    /// <summary>The server unregisters capabilities.</summary>
    public const string UnregisterCapability = "client/unregisterCapability";
}
