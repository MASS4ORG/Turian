namespace Gaya.TextEditor.Protocol;

/// <summary>Why code actions were asked for.</summary>
public enum CodeActionTriggerKind
{
    /// <summary>The user asked for them.</summary>
    Invoked = 1,

    /// <summary>The client asked in the background.</summary>
    Automatic = 2,
}

/// <summary>The diagnostics and kinds a code action request is about.</summary>
/// <param name="Diagnostics">The diagnostics at the range.</param>
/// <param name="Only">The kinds wanted, such as <c>quickfix</c>; all when null.</param>
/// <param name="TriggerKind">Why they were asked for.</param>
public sealed record CodeActionContext(List<LspDiagnostic> Diagnostics, List<string>? Only = null, CodeActionTriggerKind? TriggerKind = null);

/// <summary>A code actions request (<c>textDocument/codeAction</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Range">The range to act on.</param>
/// <param name="Context">The diagnostics and kinds.</param>
public sealed record CodeActionParams(TextDocumentIdentifier TextDocument, LspRange Range, CodeActionContext Context);

/// <summary>Says why a code action cannot be used.</summary>
/// <param name="Reason">The reason to show.</param>
public sealed record CodeActionDisabled(string Reason);

/// <summary>A change the user can ask for: an edit, a command, or both. <see cref="LspShapes.CodeActions"/> turns a bare command
/// of the answer into one.</summary>
/// <param name="Title">The title to show.</param>
/// <param name="Kind">The kind, such as <c>quickfix</c> or <c>refactor.extract</c>.</param>
/// <param name="Diagnostics">The diagnostics it fixes.</param>
/// <param name="IsPreferred">Whether it is the best fix for its diagnostics.</param>
/// <param name="Disabled">Set when it cannot be used now.</param>
/// <param name="Edit">The edit to apply; it may be missing until the action is resolved.</param>
/// <param name="Command">A command to run after the edit.</param>
/// <param name="Data">Data the server wants back when it resolves the action.</param>
public sealed record CodeAction(
    string Title,
    string? Kind = null,
    List<LspDiagnostic>? Diagnostics = null,
    bool? IsPreferred = null,
    CodeActionDisabled? Disabled = null,
    WorkspaceEdit? Edit = null,
    LspCommand? Command = null,
    JsonElement? Data = null);

/// <summary>How to format.</summary>
/// <param name="TabSize">The number of spaces a tab takes.</param>
/// <param name="InsertSpaces">Whether to indent with spaces rather than tabs.</param>
/// <param name="TrimTrailingWhitespace">Whether to trim whitespace at the ends of lines.</param>
/// <param name="InsertFinalNewline">Whether to end the file with a newline.</param>
/// <param name="TrimFinalNewlines">Whether to trim extra newlines at the end.</param>
public sealed record FormattingOptions(
    int TabSize,
    bool InsertSpaces,
    bool? TrimTrailingWhitespace = null,
    bool? InsertFinalNewline = null,
    bool? TrimFinalNewlines = null);

/// <summary>A format document request (<c>textDocument/formatting</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Options">How to format.</param>
public sealed record DocumentFormattingParams(TextDocumentIdentifier TextDocument, FormattingOptions Options);

/// <summary>A format range request (<c>textDocument/rangeFormatting</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Range">The range to format.</param>
/// <param name="Options">How to format.</param>
public sealed record DocumentRangeFormattingParams(TextDocumentIdentifier TextDocument, LspRange Range, FormattingOptions Options);

/// <summary>A format on type request (<c>textDocument/onTypeFormatting</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The place after the typed character.</param>
/// <param name="Ch">The typed character.</param>
/// <param name="Options">How to format.</param>
public sealed record DocumentOnTypeFormattingParams(TextDocumentIdentifier TextDocument, LspPosition Position, string Ch, FormattingOptions Options);

/// <summary>A rename request (<c>textDocument/rename</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The symbol's place.</param>
/// <param name="NewName">The name to give it.</param>
public sealed record RenameParams(TextDocumentIdentifier TextDocument, LspPosition Position, string NewName);

/// <summary>A prepare rename request (<c>textDocument/prepareRename</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The symbol's place.</param>
public sealed record PrepareRenameParams(TextDocumentIdentifier TextDocument, LspPosition Position);

/// <summary>The range to rename and the name to start the rename box with.</summary>
/// <param name="Range">The range of the symbol's name.</param>
/// <param name="Placeholder">The text to put in the rename box, when it is not the range's text.</param>
public sealed record PrepareRenameResult(LspRange Range, string? Placeholder = null);

/// <summary>A server's request that the client run a command (<c>workspace/executeCommand</c>).</summary>
/// <param name="Command">The command's identifier.</param>
/// <param name="Arguments">The arguments.</param>
public sealed record ExecuteCommandParams(string Command, List<JsonElement>? Arguments = null);
