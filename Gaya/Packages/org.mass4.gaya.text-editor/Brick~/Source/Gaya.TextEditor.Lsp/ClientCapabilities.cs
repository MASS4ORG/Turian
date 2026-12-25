namespace Gaya.TextEditor.Lsp;

/// <summary>The capabilities this client declares: the standard set narrowed to the features it serves and widened to
/// the registrations it honors.</summary>
static class ClientCapabilities
{
    static readonly string[] Unsupported =
    [
        "workspace.inlayHint",
        "textDocument.publishDiagnostics.relatedInformation", "textDocument.publishDiagnostics.codeDescriptionSupport",
        "textDocument.publishDiagnostics.tagSupport",
        "textDocument.completion.completionItem.deprecatedSupport",
        "textDocument.onTypeFormatting", "textDocument.inlayHint.resolveSupport",
    ];

    static readonly string[] Dynamic =
    [
        "workspace.didChangeConfiguration", "workspace.didChangeWatchedFiles", "textDocument.synchronization",
        "textDocument.completion", "textDocument.hover", "textDocument.signatureHelp", "textDocument.diagnostic",
    ];

    /// <summary>The capabilities to send in <c>initialize</c>.</summary>
    public static JsonObject Create()
    {
        var builder = ClientCapabilitiesBuilder.Standard();
        foreach (var path in Unsupported)
        {
            builder.Remove(path);
        }
        foreach (var path in Dynamic)
        {
            builder.Set($"{path}.dynamicRegistration", true);
        }
        builder.Set("workspace.workspaceEdit.resourceOperations", new JsonArray("create"));
        return builder.Build();
    }
}
