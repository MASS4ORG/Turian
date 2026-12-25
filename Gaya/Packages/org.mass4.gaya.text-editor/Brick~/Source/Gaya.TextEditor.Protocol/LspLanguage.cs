namespace Gaya.TextEditor.Protocol;

/// <summary>The answer to <c>textDocument/hover</c>.</summary>
/// <param name="Contents">A <see cref="MarkupContent"/>, a marked string, or an array of marked strings, as the server sent it.</param>
/// <param name="Range">The range the hover is about.</param>
public sealed record Hover(JsonElement Contents, LspRange? Range = null);

/// <summary>Why signature help was asked for.</summary>
public enum SignatureHelpTriggerKind
{
    /// <summary>The user asked for it.</summary>
    Invoked = 1,

    /// <summary>A trigger character was typed.</summary>
    TriggerCharacter = 2,

    /// <summary>The cursor moved or the text changed while it was open.</summary>
    ContentChange = 3,
}

/// <summary>What triggered a signature help request.</summary>
/// <param name="TriggerKind">The kind of trigger.</param>
/// <param name="TriggerCharacter">The typed character, for <see cref="SignatureHelpTriggerKind.TriggerCharacter"/>.</param>
/// <param name="IsRetrigger">Whether signature help was already open.</param>
/// <param name="ActiveSignatureHelp">The help that was open.</param>
public sealed record SignatureHelpContext(SignatureHelpTriggerKind TriggerKind, string? TriggerCharacter = null, bool IsRetrigger = false, SignatureHelp? ActiveSignatureHelp = null);

/// <summary>A signature help request (<c>textDocument/signatureHelp</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The place in it.</param>
/// <param name="Context">What triggered it.</param>
public sealed record SignatureHelpParams(TextDocumentIdentifier TextDocument, LspPosition Position, SignatureHelpContext? Context = null);

/// <summary>One parameter of a signature.</summary>
/// <param name="Label">A string, or a two-number array of offsets into the signature's label, as the server sent it.</param>
/// <param name="Documentation">A string or a <see cref="MarkupContent"/>, as the server sent it.</param>
public sealed record ParameterInformation(JsonElement Label, JsonElement? Documentation = null);

/// <summary>One signature of a callable.</summary>
/// <param name="Label">The signature as text.</param>
/// <param name="Documentation">A string or a <see cref="MarkupContent"/>, as the server sent it.</param>
/// <param name="Parameters">The parameters.</param>
/// <param name="ActiveParameter">The parameter being typed, overriding the help's.</param>
public sealed record SignatureInformation(string Label, JsonElement? Documentation = null, List<ParameterInformation>? Parameters = null, int? ActiveParameter = null);

/// <summary>The answer to <c>textDocument/signatureHelp</c>.</summary>
/// <param name="Signatures">The signatures that may apply.</param>
/// <param name="ActiveSignature">The index of the one that fits best.</param>
/// <param name="ActiveParameter">The index of the parameter being typed.</param>
public sealed record SignatureHelp(List<SignatureInformation> Signatures, int? ActiveSignature = null, int? ActiveParameter = null);

/// <summary>Whether a references request includes the declaration.</summary>
/// <param name="IncludeDeclaration">Whether to include it.</param>
public sealed record ReferenceContext(bool IncludeDeclaration);

/// <summary>A find references request (<c>textDocument/references</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The place in it.</param>
/// <param name="Context">Whether to include the declaration.</param>
public sealed record ReferenceParams(TextDocumentIdentifier TextDocument, LspPosition Position, ReferenceContext Context);

/// <summary>How a highlighted occurrence is used.</summary>
public enum DocumentHighlightKind
{
    /// <summary>A textual occurrence.</summary>
    Text = 1,

    /// <summary>A read of the symbol.</summary>
    Read = 2,

    /// <summary>A write to the symbol.</summary>
    Write = 3,
}

/// <summary>An occurrence of the symbol under the cursor.</summary>
/// <param name="Range">The range it covers.</param>
/// <param name="Kind">How it is used.</param>
public sealed record DocumentHighlight(LspRange Range, DocumentHighlightKind? Kind = null);

/// <summary>A document symbols request (<c>textDocument/documentSymbol</c>).</summary>
/// <param name="TextDocument">The document.</param>
public sealed record DocumentSymbolParams(TextDocumentIdentifier TextDocument);

/// <summary>A symbol of a document, with its children: the hierarchical answer to a document symbols request.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Detail">More about it, such as its signature.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Tags">Extra properties; <c>1</c> is deprecated.</param>
/// <param name="Deprecated">Whether it is deprecated, in the older flag.</param>
/// <param name="Range">The whole symbol with its body.</param>
/// <param name="SelectionRange">The part to select, such as its name; inside <paramref name="Range"/>.</param>
/// <param name="Children">The symbols inside it.</param>
public sealed record DocumentSymbol(
    string Name,
    string? Detail,
    SymbolKind Kind,
    List<int>? Tags,
    bool? Deprecated,
    LspRange Range,
    LspRange SelectionRange,
    List<DocumentSymbol>? Children = null);

/// <summary>A flat symbol: the older answer to a document symbols request, and the answer to a workspace symbol request.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Tags">Extra properties; <c>1</c> is deprecated.</param>
/// <param name="Deprecated">Whether it is deprecated, in the older flag.</param>
/// <param name="Location">Where it is.</param>
/// <param name="ContainerName">The symbol that holds it.</param>
public sealed record SymbolInformation(string Name, SymbolKind Kind, List<int>? Tags, bool? Deprecated, LspLocation Location, string? ContainerName = null);

/// <summary>A workspace symbol that may lack its range until resolved.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Tags">Extra properties; <c>1</c> is deprecated.</param>
/// <param name="ContainerName">The symbol that holds it.</param>
/// <param name="Location">A location, or only a <c>uri</c> object, as the server sent it.</param>
/// <param name="Data">Data the server wants back when it resolves the symbol.</param>
public sealed record WorkspaceSymbol(string Name, SymbolKind Kind, List<int>? Tags, string? ContainerName, JsonElement Location, JsonElement? Data = null);

/// <summary>A workspace symbol search (<c>workspace/symbol</c>).</summary>
/// <param name="Query">What to search for; empty for everything.</param>
public sealed record WorkspaceSymbolParams(string Query);

/// <summary>A range that can be folded.</summary>
/// <param name="StartLine">The first line, zero-based.</param>
/// <param name="StartCharacter">The character the fold starts at, when it is not the line's end.</param>
/// <param name="EndLine">The last line, zero-based.</param>
/// <param name="EndCharacter">The character the fold ends at.</param>
/// <param name="Kind">What it folds: <c>comment</c>, <c>imports</c> or <c>region</c>.</param>
/// <param name="CollapsedText">The text to show when it is collapsed.</param>
public sealed record FoldingRange(int StartLine, int? StartCharacter, int EndLine, int? EndCharacter, string? Kind = null, string? CollapsedText = null);

/// <summary>A folding ranges request (<c>textDocument/foldingRange</c>).</summary>
/// <param name="TextDocument">The document.</param>
public sealed record FoldingRangeParams(TextDocumentIdentifier TextDocument);

/// <summary>A semantic tokens request for a whole document (<c>textDocument/semanticTokens/full</c>).</summary>
/// <param name="TextDocument">The document.</param>
public sealed record SemanticTokensParams(TextDocumentIdentifier TextDocument);

/// <summary>A semantic tokens request for a range (<c>textDocument/semanticTokens/range</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Range">The range.</param>
public sealed record SemanticTokensRangeParams(TextDocumentIdentifier TextDocument, LspRange Range);

/// <summary>The tokens of a document, five numbers each: line and start deltas, length, type and modifier bits.</summary>
/// <param name="ResultId">The id of this result.</param>
/// <param name="Data">The numbers, relative to the previous token.</param>
public sealed record SemanticTokens(string? ResultId, List<int> Data);

/// <summary>An inlay hints request (<c>textDocument/inlayHint</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Range">The range to show hints in.</param>
public sealed record InlayHintParams(TextDocumentIdentifier TextDocument, LspRange Range);

/// <summary>The kind of an inlay hint.</summary>
public enum InlayHintKind
{
    /// <summary>The type of an expression.</summary>
    Type = 1,

    /// <summary>The name of a parameter.</summary>
    Parameter = 2,
}

/// <summary>Text shown inside the code that is not part of it.</summary>
/// <param name="Position">Where it is shown.</param>
/// <param name="Label">A string, or an array of label parts with a <c>value</c> each, as the server sent it.</param>
/// <param name="Kind">What it hints at.</param>
/// <param name="TextEdits">Edits that make the hint real text.</param>
/// <param name="Tooltip">A string or a <see cref="MarkupContent"/>, as the server sent it.</param>
/// <param name="PaddingLeft">Whether to pad it on the left.</param>
/// <param name="PaddingRight">Whether to pad it on the right.</param>
/// <param name="Data">Data the server wants back when it resolves the hint.</param>
public sealed record InlayHint(
    LspPosition Position,
    JsonElement Label,
    InlayHintKind? Kind = null,
    List<LspTextEdit>? TextEdits = null,
    JsonElement? Tooltip = null,
    bool? PaddingLeft = null,
    bool? PaddingRight = null,
    JsonElement? Data = null);
