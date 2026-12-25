namespace Gaya.TextEditor.Protocol;

/// <summary>One change of a workspace edit: edits to a document, or the creation, rename or deletion of a file.</summary>
[JsonConverter(typeof(DocumentChangeConverter))]
public abstract record DocumentChange;

/// <summary>Edits to one document, valid for one version of its text.</summary>
/// <param name="TextDocument">The document and the version the edits were made for.</param>
/// <param name="Edits">The edits, none overlapping.</param>
public sealed record TextDocumentEdit(OptionalVersionedTextDocumentIdentifier TextDocument, List<LspTextEdit> Edits) : DocumentChange;

/// <summary>Creates a file.</summary>
/// <param name="Uri">The new file's URI.</param>
/// <param name="Options">The overwrite and ignore-if-exists options, as the server sent them.</param>
public sealed record CreateFile(string Uri, JsonElement? Options = null) : DocumentChange
{
    /// <summary>The discriminator, always <c>create</c>.</summary>
    public string Kind { get; init; } = "create";
}

/// <summary>Renames or moves a file or folder.</summary>
/// <param name="OldUri">The URI it has.</param>
/// <param name="NewUri">The URI it gets.</param>
/// <param name="Options">The overwrite and ignore-if-exists options, as the server sent them.</param>
public sealed record RenameFile(string OldUri, string NewUri, JsonElement? Options = null) : DocumentChange
{
    /// <summary>The discriminator, always <c>rename</c>.</summary>
    public string Kind { get; init; } = "rename";
}

/// <summary>Deletes a file or folder.</summary>
/// <param name="Uri">The URI of what to delete.</param>
/// <param name="Options">The recursive and ignore-if-not-exists options, as the server sent them.</param>
public sealed record DeleteFile(string Uri, JsonElement? Options = null) : DocumentChange
{
    /// <summary>The discriminator, always <c>delete</c>.</summary>
    public string Kind { get; init; } = "delete";
}

/// <summary>Changes across documents, in either of the protocol's two forms.</summary>
/// <param name="Changes">The edits of each document by URI, the older form.</param>
/// <param name="DocumentChanges">The ordered changes, which may create, rename and delete files; preferred when present.</param>
/// <param name="ChangeAnnotations">The annotations, as the server sent them.</param>
public sealed record WorkspaceEdit(
    Dictionary<string, List<LspTextEdit>>? Changes = null,
    List<DocumentChange>? DocumentChanges = null,
    JsonElement? ChangeAnnotations = null)
{
    /// <summary>The changes to apply in order, whichever form carried them: the document changes, or one edit group per URI.</summary>
    public IReadOnlyList<DocumentChange> Ordered()
    {
        if (DocumentChanges is not null)
        {
            return DocumentChanges;
        }
        var ordered = new List<DocumentChange>();
        foreach (var (uri, edits) in Changes ?? [])
        {
            ordered.Add(new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(uri, null), edits));
        }
        return ordered;
    }
}

/// <summary>Reads a document change by its <c>kind</c>: absent for text edits, else create, rename or delete.</summary>
sealed class DocumentChangeConverter : JsonConverter<DocumentChange>
{
    public override DocumentChange? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var element = document.RootElement;
        var kind = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("kind", out var found) ? found.GetString() : null;
        return kind switch
        {
            null => element.Deserialize((JsonTypeInfo<TextDocumentEdit>)options.GetTypeInfo(typeof(TextDocumentEdit))),
            "create" => element.Deserialize((JsonTypeInfo<CreateFile>)options.GetTypeInfo(typeof(CreateFile))),
            "rename" => element.Deserialize((JsonTypeInfo<RenameFile>)options.GetTypeInfo(typeof(RenameFile))),
            "delete" => element.Deserialize((JsonTypeInfo<DeleteFile>)options.GetTypeInfo(typeof(DeleteFile))),
            _ => throw new JsonException($"Unknown resource operation '{kind}'"),
        };
    }

    public override void Write(Utf8JsonWriter writer, DocumentChange value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options.GetTypeInfo(value.GetType()));
}

/// <summary>A server's request that the client apply an edit (<c>workspace/applyEdit</c>).</summary>
/// <param name="Edit">The edit to apply.</param>
/// <param name="Label">A label for the edit, such as for an undo entry.</param>
public sealed record ApplyWorkspaceEditParams(WorkspaceEdit Edit, string? Label = null);

/// <summary>The client's answer to <see cref="ApplyWorkspaceEditParams"/>.</summary>
/// <param name="Applied">Whether the edit was applied.</param>
/// <param name="FailureReason">Why not, when it was not.</param>
/// <param name="FailedChange">The index of the change that failed, when the edit was partly applied.</param>
public sealed record ApplyWorkspaceEditResult(bool Applied, string? FailureReason = null, int? FailedChange = null);

/// <summary>One change to a document's text: the replacement of a range, or of the whole text when the range is absent.</summary>
/// <param name="Range">The range replaced, or null to replace the whole text.</param>
/// <param name="Text">The new text.</param>
public sealed record TextDocumentContentChangeEvent(LspRange? Range, string Text);

/// <summary>How a server wants to be told of text changes.</summary>
public enum TextDocumentSyncKind
{
    /// <summary>Documents are not synchronized.</summary>
    None = 0,

    /// <summary>Each change carries the whole text.</summary>
    Full = 1,

    /// <summary>Each change carries the edited ranges.</summary>
    Incremental = 2,
}

/// <summary>A document the client opened (<c>textDocument/didOpen</c>).</summary>
/// <param name="TextDocument">The document with its text.</param>
public sealed record DidOpenTextDocumentParams(TextDocumentItem TextDocument);

/// <summary>A document the client changed (<c>textDocument/didChange</c>).</summary>
/// <param name="TextDocument">The document with its new version.</param>
/// <param name="ContentChanges">The changes, applied in order.</param>
public sealed record DidChangeTextDocumentParams(VersionedTextDocumentIdentifier TextDocument, List<TextDocumentContentChangeEvent> ContentChanges);

/// <summary>A document the client closed (<c>textDocument/didClose</c>).</summary>
/// <param name="TextDocument">The document.</param>
public sealed record DidCloseTextDocumentParams(TextDocumentIdentifier TextDocument);

/// <summary>A document the client saved (<c>textDocument/didSave</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Text">The saved text, when the server asked for it.</param>
public sealed record DidSaveTextDocumentParams(TextDocumentIdentifier TextDocument, string? Text = null);

/// <summary>What happened to a watched file.</summary>
public enum FileChangeType
{
    /// <summary>The file was created.</summary>
    Created = 1,

    /// <summary>The file was changed.</summary>
    Changed = 2,

    /// <summary>The file was deleted.</summary>
    Deleted = 3,
}

/// <summary>A change to a file on disk.</summary>
/// <param name="Uri">The file's URI.</param>
/// <param name="Type">What happened to it.</param>
public sealed record FileEvent(string Uri, FileChangeType Type);

/// <summary>Files that changed on disk (<c>workspace/didChangeWatchedFiles</c>).</summary>
/// <param name="Changes">The changes.</param>
public sealed record DidChangeWatchedFilesParams(List<FileEvent> Changes);

/// <summary>New settings (<c>workspace/didChangeConfiguration</c>).</summary>
/// <param name="Settings">The settings, in the server's own shape.</param>
public sealed record DidChangeConfigurationParams(JsonElement Settings);

/// <summary>One setting a server asks for.</summary>
/// <param name="ScopeUri">The resource the setting is for, when it is per resource.</param>
/// <param name="Section">The setting's section, such as <c>csharp.format</c>.</param>
public sealed record ConfigurationItem(string? ScopeUri = null, string? Section = null);

/// <summary>A server's request for settings (<c>workspace/configuration</c>), answered with one value per item.</summary>
/// <param name="Items">The settings asked for.</param>
public sealed record ConfigurationParams(List<ConfigurationItem> Items);

/// <summary>The workspace folders that were added or removed (<c>workspace/didChangeWorkspaceFolders</c>).</summary>
/// <param name="Event">What changed.</param>
public sealed record DidChangeWorkspaceFoldersParams(WorkspaceFoldersChangeEvent Event);

/// <summary>The folders added and removed.</summary>
/// <param name="Added">The folders that were added.</param>
/// <param name="Removed">The folders that were removed.</param>
public sealed record WorkspaceFoldersChangeEvent(List<WorkspaceFolder> Added, List<WorkspaceFolder> Removed);
