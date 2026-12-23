namespace Gaya.TextEditor.Protocol;

/// <summary>Why completion was asked for.</summary>
public enum CompletionTriggerKind
{
    /// <summary>The user asked for it, or typed an identifier.</summary>
    Invoked = 1,

    /// <summary>A trigger character was typed.</summary>
    TriggerCharacter = 2,

    /// <summary>The list was incomplete and the typing changed.</summary>
    TriggerForIncompleteCompletions = 3,
}

/// <summary>What an item completes.</summary>
public enum CompletionItemKind
{
    /// <summary>Text.</summary>
    Text = 1,

    /// <summary>A method.</summary>
    Method = 2,

    /// <summary>A function.</summary>
    Function = 3,

    /// <summary>A constructor.</summary>
    Constructor = 4,

    /// <summary>A field.</summary>
    Field = 5,

    /// <summary>A variable.</summary>
    Variable = 6,

    /// <summary>A class.</summary>
    Class = 7,

    /// <summary>An interface.</summary>
    Interface = 8,

    /// <summary>A module.</summary>
    Module = 9,

    /// <summary>A property.</summary>
    Property = 10,

    /// <summary>A unit.</summary>
    Unit = 11,

    /// <summary>A value.</summary>
    Value = 12,

    /// <summary>An enum.</summary>
    Enum = 13,

    /// <summary>A keyword.</summary>
    Keyword = 14,

    /// <summary>A snippet.</summary>
    Snippet = 15,

    /// <summary>A color.</summary>
    Color = 16,

    /// <summary>A file.</summary>
    File = 17,

    /// <summary>A reference.</summary>
    Reference = 18,

    /// <summary>A folder.</summary>
    Folder = 19,

    /// <summary>An enum member.</summary>
    EnumMember = 20,

    /// <summary>A constant.</summary>
    Constant = 21,

    /// <summary>A struct.</summary>
    Struct = 22,

    /// <summary>An event.</summary>
    Event = 23,

    /// <summary>An operator.</summary>
    Operator = 24,

    /// <summary>A type parameter.</summary>
    TypeParameter = 25,
}

/// <summary>How an item's text is read.</summary>
public enum InsertTextFormat
{
    /// <summary>As plain text.</summary>
    PlainText = 1,

    /// <summary>As a snippet with tab stops.</summary>
    Snippet = 2,
}

/// <summary>What triggered a completion request.</summary>
/// <param name="TriggerKind">The kind of trigger.</param>
/// <param name="TriggerCharacter">The typed character, for <see cref="CompletionTriggerKind.TriggerCharacter"/>.</param>
public sealed record CompletionContext(CompletionTriggerKind TriggerKind, string? TriggerCharacter = null);

/// <summary>A completion request (<c>textDocument/completion</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Position">The place in it.</param>
/// <param name="Context">What triggered it.</param>
public sealed record CompletionParams(TextDocumentIdentifier TextDocument, LspPosition Position, CompletionContext? Context = null);

/// <summary>An edit that either inserts or replaces, for the client to choose between.</summary>
/// <param name="NewText">The text to put in.</param>
/// <param name="Insert">The range to replace when inserting.</param>
/// <param name="Replace">The range to replace when replacing.</param>
public sealed record InsertReplaceEdit(string NewText, LspRange Insert, LspRange Replace);

/// <summary>The extra labels beside an item's label.</summary>
/// <param name="Detail">Text right after the label, such as a signature.</param>
/// <param name="Description">Text after that, such as a namespace.</param>
public sealed record CompletionItemLabelDetails(string? Detail = null, string? Description = null);

/// <summary>One completion. The fields that the protocol lets take two shapes stay raw JSON; read them with
/// <see cref="LspShapes"/>, and send the item back unchanged to <c>completionItem/resolve</c>.</summary>
/// <param name="Label">What the list shows.</param>
/// <param name="LabelDetails">The extra labels.</param>
/// <param name="Kind">What the item is.</param>
/// <param name="Tags">Extra properties; <c>1</c> is deprecated.</param>
/// <param name="Detail">A short description, such as a type.</param>
/// <param name="Documentation">A string or a <see cref="MarkupContent"/>, as the server sent it.</param>
/// <param name="Deprecated">Whether the item is deprecated, in the older flag.</param>
/// <param name="Preselect">Whether to choose it first.</param>
/// <param name="SortText">What to sort by instead of the label.</param>
/// <param name="FilterText">What to filter by instead of the label.</param>
/// <param name="InsertText">What to insert instead of the label.</param>
/// <param name="InsertTextFormat">How the inserted text is read.</param>
/// <param name="TextEdit">An <see cref="LspTextEdit"/> or an <see cref="InsertReplaceEdit"/>, as the server sent it.</param>
/// <param name="TextEditText">The new text when the list's defaults give the edit range.</param>
/// <param name="AdditionalTextEdits">Edits to make elsewhere when the item is accepted, such as adding a using.</param>
/// <param name="CommitCharacters">The characters that accept the item.</param>
/// <param name="Command">A command to run after accepting it.</param>
/// <param name="Data">Data the server wants back when it resolves the item.</param>
public sealed record CompletionItem(
    string Label,
    CompletionItemLabelDetails? LabelDetails = null,
    CompletionItemKind? Kind = null,
    List<int>? Tags = null,
    string? Detail = null,
    JsonElement? Documentation = null,
    bool? Deprecated = null,
    bool? Preselect = null,
    string? SortText = null,
    string? FilterText = null,
    string? InsertText = null,
    InsertTextFormat? InsertTextFormat = null,
    JsonElement? TextEdit = null,
    string? TextEditText = null,
    List<LspTextEdit>? AdditionalTextEdits = null,
    List<string>? CommitCharacters = null,
    LspCommand? Command = null,
    JsonElement? Data = null);

/// <summary>The defaults a list gives every item that lacks its own.</summary>
/// <param name="CommitCharacters">The default commit characters.</param>
/// <param name="EditRange">A range, or an object with <c>insert</c> and <c>replace</c> ranges, as the server sent it.</param>
/// <param name="InsertTextFormat">The default text format.</param>
/// <param name="Data">The default data.</param>
public sealed record CompletionItemDefaults(
    List<string>? CommitCharacters = null,
    JsonElement? EditRange = null,
    InsertTextFormat? InsertTextFormat = null,
    JsonElement? Data = null);

/// <summary>A list of completions, as the server sent it or as <see cref="LspShapes.CompletionList"/> made it from a bare array.</summary>
/// <param name="IsIncomplete">Whether asking again after more typing may give more items.</param>
/// <param name="Items">The items.</param>
/// <param name="ItemDefaults">The defaults of the items.</param>
public sealed record CompletionList(bool IsIncomplete, List<CompletionItem> Items, CompletionItemDefaults? ItemDefaults = null);
