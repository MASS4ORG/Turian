namespace Gaya.TextEditor.Protocol;

/// <summary>A link to the documentation of a diagnostic's code.</summary>
/// <param name="Href">The URI of the description.</param>
public sealed record CodeDescription(string Href);

/// <summary>A diagnostic that relates to another place.</summary>
/// <param name="Location">The place.</param>
/// <param name="Message">What it has to do with the diagnostic.</param>
public sealed record DiagnosticRelatedInformation(LspLocation Location, string Message);

/// <summary>A problem the server found in a document.</summary>
/// <param name="Range">The range it applies to.</param>
/// <param name="Severity">How serious it is; the client picks one when absent.</param>
/// <param name="Code">The code, a number or a string, as the server sent it.</param>
/// <param name="CodeDescription">A link to documentation of the code.</param>
/// <param name="Source">The tool that found it, such as <c>csharp</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Tags">Extra properties, such as unnecessary or deprecated code.</param>
/// <param name="RelatedInformation">Other places that matter to it.</param>
/// <param name="Data">Data the server wants back in a code action request.</param>
public sealed record LspDiagnostic(
    LspRange Range,
    DiagnosticSeverity? Severity,
    JsonElement? Code,
    CodeDescription? CodeDescription,
    string? Source,
    string Message,
    List<DiagnosticTag>? Tags = null,
    List<DiagnosticRelatedInformation>? RelatedInformation = null,
    JsonElement? Data = null)
{
    /// <summary>The code as text, whether the server sent a number or a string; empty when it sent none.</summary>
    [JsonIgnore]
    public string CodeText => Code is { } code
        ? code.ValueKind == JsonValueKind.String ? code.GetString() ?? string.Empty : code.GetRawText()
        : string.Empty;
}

/// <summary>The diagnostics a server pushes for a document (<c>textDocument/publishDiagnostics</c>).</summary>
/// <param name="Uri">The document's URI.</param>
/// <param name="Version">The document version they were computed for, when the server says.</param>
/// <param name="Diagnostics">All of them: an empty list clears the document's diagnostics.</param>
public sealed record PublishDiagnosticsParams(string Uri, int? Version, List<LspDiagnostic> Diagnostics);

/// <summary>A pull diagnostics request for one document (<c>textDocument/diagnostic</c>).</summary>
/// <param name="TextDocument">The document.</param>
/// <param name="Identifier">The identifier the server registered, when it did.</param>
/// <param name="PreviousResultId">The id of the last report, so the server can answer that nothing changed.</param>
public sealed record DocumentDiagnosticParams(TextDocumentIdentifier TextDocument, string? Identifier = null, string? PreviousResultId = null);

/// <summary>The answer to a pull diagnostics request, whether the full report or the unchanged one.</summary>
/// <param name="Kind">Either <c>full</c> or <c>unchanged</c>.</param>
/// <param name="ResultId">The id to send back with the next request.</param>
/// <param name="Items">The diagnostics of a full report.</param>
/// <param name="RelatedDocuments">The reports of other documents, as the server sent them.</param>
public sealed record DocumentDiagnosticReport(string Kind, string? ResultId = null, List<LspDiagnostic>? Items = null, JsonElement? RelatedDocuments = null)
{
    /// <summary>Whether the report carries diagnostics, rather than saying the last ones still hold.</summary>
    [JsonIgnore]
    public bool IsFull => Kind == "full";
}
