namespace Gaya.TextEditor.Protocol;

/// <summary>A zero-based line and UTF-16 character offset in a document.</summary>
/// <param name="Line">The zero-based line.</param>
/// <param name="Character">The zero-based UTF-16 offset in the line.</param>
public sealed record LspPosition(int Line, int Character);

/// <summary>A range between two positions, the end excluded.</summary>
/// <param name="Start">The first position in the range.</param>
/// <param name="End">The position after the range.</param>
public sealed record LspRange(LspPosition Start, LspPosition End);

/// <summary>A range in a document.</summary>
/// <param name="Uri">The document's URI.</param>
/// <param name="Range">The range in it.</param>
public sealed record LspLocation(string Uri, LspRange Range);

/// <summary>A link from a range of the source to a range of its target.</summary>
/// <param name="OriginSelectionRange">The source range the link starts from, when the server gives it.</param>
/// <param name="TargetUri">The target document's URI.</param>
/// <param name="TargetRange">The whole target symbol.</param>
/// <param name="TargetSelectionRange">The part of the target to select, such as its name.</param>
public sealed record LspLocationLink(LspRange? OriginSelectionRange, string TargetUri, LspRange TargetRange, LspRange TargetSelectionRange);

/// <summary>A text replacement in one document.</summary>
/// <param name="Range">The range replaced; empty for an insertion.</param>
/// <param name="NewText">The text put in its place.</param>
public sealed record LspTextEdit(LspRange Range, string NewText);

/// <summary>A command the client runs, by name, with the arguments the server gave it.</summary>
/// <param name="Title">The title to show.</param>
/// <param name="Command">The command's identifier.</param>
/// <param name="Arguments">The arguments to run it with.</param>
public sealed record LspCommand(string Title, string Command, JsonElement? Arguments = null);

/// <summary>Content with a format, as hover and documentation carry it.</summary>
/// <param name="Kind">Either <see cref="MarkupKinds.PlainText"/> or <see cref="MarkupKinds.Markdown"/>.</param>
/// <param name="Value">The content.</param>
public sealed record MarkupContent(string Kind, string Value);

/// <summary>The formats of <see cref="MarkupContent"/>.</summary>
public static class MarkupKinds
{
    /// <summary>Unformatted text.</summary>
    public const string PlainText = "plaintext";

    /// <summary>Markdown text.</summary>
    public const string Markdown = "markdown";
}

/// <summary>Identifies a document by its URI.</summary>
/// <param name="Uri">The document's URI.</param>
public sealed record TextDocumentIdentifier(string Uri);

/// <summary>Identifies a document at one version of its text.</summary>
/// <param name="Uri">The document's URI.</param>
/// <param name="Version">The version the client counts for it.</param>
public sealed record VersionedTextDocumentIdentifier(string Uri, int Version);

/// <summary>Identifies a document at a version the server may not know.</summary>
/// <param name="Uri">The document's URI.</param>
/// <param name="Version">The version of the text the edits were made for, or null.</param>
public sealed record OptionalVersionedTextDocumentIdentifier(string Uri, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Version);

/// <summary>A document with its whole text, as opened.</summary>
/// <param name="Uri">The document's URI.</param>
/// <param name="LanguageId">The language identifier, such as <c>csharp</c>.</param>
/// <param name="Version">The first version of its text.</param>
/// <param name="Text">The whole text.</param>
public sealed record TextDocumentItem(string Uri, string LanguageId, int Version, string Text);

/// <summary>The parameters of a request that is about one place in one document.</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The place in it.</param>
public sealed record TextDocumentPositionParams(TextDocumentIdentifier TextDocument, LspPosition Position);

/// <summary>A folder of the workspace.</summary>
/// <param name="Uri">The folder's URI.</param>
/// <param name="Name">The name to show.</param>
public sealed record WorkspaceFolder(string Uri, string Name);

/// <summary>The cancelled request, as <c>$/cancelRequest</c> names it.</summary>
/// <param name="Id">The request's id, a number or a string.</param>
public sealed record CancelParams(JsonElement Id);

/// <summary>How serious a diagnostic is.</summary>
public enum DiagnosticSeverity
{
    /// <summary>An error.</summary>
    Error = 1,

    /// <summary>A warning.</summary>
    Warning = 2,

    /// <summary>An information.</summary>
    Information = 3,

    /// <summary>A hint.</summary>
    Hint = 4,
}

/// <summary>Extra properties of a diagnostic.</summary>
public enum DiagnosticTag
{
    /// <summary>Unused or unnecessary code.</summary>
    Unnecessary = 1,

    /// <summary>Deprecated code.</summary>
    Deprecated = 2,
}

/// <summary>The kinds of symbol in outlines and symbol searches.</summary>
public enum SymbolKind
{
    /// <summary>A file.</summary>
    File = 1,

    /// <summary>A module.</summary>
    Module = 2,

    /// <summary>A namespace.</summary>
    Namespace = 3,

    /// <summary>A package.</summary>
    Package = 4,

    /// <summary>A class.</summary>
    Class = 5,

    /// <summary>A method.</summary>
    Method = 6,

    /// <summary>A property.</summary>
    Property = 7,

    /// <summary>A field.</summary>
    Field = 8,

    /// <summary>A constructor.</summary>
    Constructor = 9,

    /// <summary>An enum.</summary>
    Enum = 10,

    /// <summary>An interface.</summary>
    Interface = 11,

    /// <summary>A function.</summary>
    Function = 12,

    /// <summary>A variable.</summary>
    Variable = 13,

    /// <summary>A constant.</summary>
    Constant = 14,

    /// <summary>A string.</summary>
    String = 15,

    /// <summary>A number.</summary>
    Number = 16,

    /// <summary>A boolean.</summary>
    Boolean = 17,

    /// <summary>An array.</summary>
    Array = 18,

    /// <summary>An object.</summary>
    Object = 19,

    /// <summary>A key.</summary>
    Key = 20,

    /// <summary>A null.</summary>
    Null = 21,

    /// <summary>An enum member.</summary>
    EnumMember = 22,

    /// <summary>A struct.</summary>
    Struct = 23,

    /// <summary>An event.</summary>
    Event = 24,

    /// <summary>An operator.</summary>
    Operator = 25,

    /// <summary>A type parameter.</summary>
    TypeParameter = 26,
}

/// <summary>The severity of a message the server asks the client to show or log.</summary>
public enum MessageType
{
    /// <summary>An error.</summary>
    Error = 1,

    /// <summary>A warning.</summary>
    Warning = 2,

    /// <summary>An information.</summary>
    Info = 3,

    /// <summary>A log line.</summary>
    Log = 4,

    /// <summary>A debug line.</summary>
    Debug = 5,
}
