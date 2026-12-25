namespace Gaya.TextEditor.Protocol;

/// <summary>Builds the <c>capabilities</c> a client sends in <c>initialize</c>, as the JSON of the specification: start from
/// <see cref="Standard"/>, which declares everything the editor supports, and switch features off or tune them by dotted path.</summary>
public sealed class ClientCapabilitiesBuilder
{
    /// <summary>The semantic token types the standard legend declares, in the specification's order.</summary>
    public static readonly IReadOnlyList<string> StandardTokenTypes =
    [
        "namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable", "property",
        "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment", "string", "number", "regexp",
        "operator", "decorator",
    ];

    /// <summary>The semantic token modifiers the standard legend declares, in the specification's order.</summary>
    public static readonly IReadOnlyList<string> StandardTokenModifiers =
    [
        "declaration", "definition", "readonly", "static", "deprecated", "abstract", "async", "modification", "documentation",
        "defaultLibrary",
    ];

    const string StandardJson = """
    {
      "general": { "positionEncodings": ["utf-16"], "markdown": { "parser": "marked" } },
      "window": { "workDoneProgress": true, "showMessage": { "messageActionItem": { "additionalPropertiesSupport": false } } },
      "workspace": {
        "applyEdit": true,
        "workspaceEdit": { "documentChanges": true, "resourceOperations": ["create", "rename", "delete"], "failureHandling": "textOnlyTransactional" },
        "didChangeConfiguration": { "dynamicRegistration": false },
        "didChangeWatchedFiles": { "dynamicRegistration": true, "relativePatternSupport": false },
        "symbol": { "dynamicRegistration": false },
        "configuration": true,
        "workspaceFolders": true,
        "semanticTokens": { "refreshSupport": true },
        "inlayHint": { "refreshSupport": true },
        "diagnostics": { "refreshSupport": true }
      },
      "textDocument": {
        "synchronization": { "dynamicRegistration": false, "willSave": false, "willSaveWaitUntil": false, "didSave": true },
        "publishDiagnostics": {
          "relatedInformation": true, "versionSupport": true, "codeDescriptionSupport": true, "dataSupport": true,
          "tagSupport": { "valueSet": [1, 2] }
        },
        "diagnostic": { "dynamicRegistration": false, "relatedDocumentSupport": false },
        "completion": {
          "dynamicRegistration": false,
          "contextSupport": true,
          "completionItem": {
            "snippetSupport": false,
            "commitCharactersSupport": true,
            "documentationFormat": ["markdown", "plaintext"],
            "deprecatedSupport": true,
            "labelDetailsSupport": true,
            "insertReplaceSupport": true,
            "resolveSupport": { "properties": ["documentation", "detail", "additionalTextEdits"] }
          },
          "completionList": { "itemDefaults": ["commitCharacters", "editRange", "insertTextFormat", "data"] }
        },
        "hover": { "dynamicRegistration": false, "contentFormat": ["markdown", "plaintext"] },
        "signatureHelp": {
          "dynamicRegistration": false,
          "contextSupport": true,
          "signatureInformation": {
            "documentationFormat": ["markdown", "plaintext"],
            "parameterInformation": { "labelOffsetSupport": true },
            "activeParameterSupport": true
          }
        },
        "definition": { "dynamicRegistration": false, "linkSupport": true },
        "typeDefinition": { "dynamicRegistration": false, "linkSupport": true },
        "implementation": { "dynamicRegistration": false, "linkSupport": true },
        "references": { "dynamicRegistration": false },
        "documentHighlight": { "dynamicRegistration": false },
        "documentSymbol": { "dynamicRegistration": false, "hierarchicalDocumentSymbolSupport": true, "labelSupport": false },
        "codeAction": {
          "dynamicRegistration": false,
          "isPreferredSupport": true,
          "dataSupport": true,
          "resolveSupport": { "properties": ["edit"] },
          "codeActionLiteralSupport": {
            "codeActionKind": {
              "valueSet": ["", "quickfix", "refactor", "refactor.extract", "refactor.inline", "refactor.rewrite", "source", "source.organizeImports"]
            }
          }
        },
        "formatting": { "dynamicRegistration": false },
        "rangeFormatting": { "dynamicRegistration": false },
        "onTypeFormatting": { "dynamicRegistration": false },
        "rename": { "dynamicRegistration": false, "prepareSupport": true },
        "foldingRange": { "dynamicRegistration": false, "lineFoldingOnly": true },
        "semanticTokens": {
          "dynamicRegistration": false,
          "requests": { "range": true, "full": { "delta": false } },
          "formats": ["relative"],
          "multilineTokenSupport": false,
          "overlappingTokenSupport": false
        },
        "inlayHint": { "dynamicRegistration": false, "resolveSupport": { "properties": ["tooltip", "textEdits"] } }
      }
    }
    """;

    readonly JsonObject root;

    ClientCapabilitiesBuilder(JsonObject root) => this.root = root;

    /// <summary>The capabilities of the editor: synchronization, diagnostics (pushed and pulled), completion with resolve and
    /// markdown, hover, signature help, navigation, symbols, code actions, formatting, rename, folding, semantic tokens with the
    /// standard legend, inlay hints, workspace edits with file operations, configuration, workspace folders and progress.</summary>
    public static ClientCapabilitiesBuilder Standard()
    {
        var builder = new ClientCapabilitiesBuilder((JsonObject)JsonNode.Parse(StandardJson)!);
        var kinds = SymbolKindSet();
        builder.Set("workspace.symbol.symbolKind", new JsonObject { ["valueSet"] = kinds });
        builder.Set("textDocument.documentSymbol.symbolKind", new JsonObject { ["valueSet"] = SymbolKindSet() });
        return builder.WithSemanticTokenLegend(StandardTokenTypes, StandardTokenModifiers);
    }

    /// <summary>Sets whether completion items may be snippets; the standard capabilities say they may not.</summary>
    public ClientCapabilitiesBuilder WithSnippetSupport(bool supported) =>
        Set("textDocument.completion.completionItem.snippetSupport", supported);

    /// <summary>Declares the semantic token types and modifiers the client can colour.</summary>
    public ClientCapabilitiesBuilder WithSemanticTokenLegend(IEnumerable<string> types, IEnumerable<string> modifiers)
    {
        Set("textDocument.semanticTokens.tokenTypes", new JsonArray([.. types.Select(static type => (JsonNode?)type)]));
        return Set("textDocument.semanticTokens.tokenModifiers", new JsonArray([.. modifiers.Select(static modifier => (JsonNode?)modifier)]));
    }

    /// <summary>Sets the value at a dotted path such as <c>textDocument.hover</c>, creating the objects on the way.</summary>
    public ClientCapabilitiesBuilder Set(string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var node = root;
        foreach (var part in parts[..^1])
        {
            if (node[part] is not JsonObject child)
            {
                child = [];
                node[part] = child;
            }
            node = child;
        }
        node[parts[^1]] = value;
        return this;
    }

    /// <summary>Removes the feature at a dotted path, so the client no longer declares it; absent paths are ignored.</summary>
    public ClientCapabilitiesBuilder Remove(string path)
    {
        var parts = path.Split('.');
        JsonNode? node = root;
        foreach (var part in parts[..^1])
        {
            node = (node as JsonObject)?[part];
        }
        (node as JsonObject)?.Remove(parts[^1]);
        return this;
    }

    /// <summary>The capabilities as the JSON object to send, a copy that later changes to the builder leave alone.</summary>
    public JsonObject Build() => (JsonObject)root.DeepClone();

    static JsonArray SymbolKindSet() => new([.. Enumerable.Range(1, 26).Select(static kind => (JsonNode?)kind)]);
}
