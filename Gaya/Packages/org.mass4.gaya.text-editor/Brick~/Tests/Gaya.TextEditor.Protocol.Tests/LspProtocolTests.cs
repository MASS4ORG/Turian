namespace Gaya.TextEditor.Protocol.Tests;

public sealed class LspProtocolTests
{
    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void DocumentChangesOfEveryKindRoundTrip()
    {
        var json = """
            {"documentChanges":[
              {"textDocument":{"uri":"file:///a.cs","version":3},"edits":[{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}},"newText":"x"}]},
              {"kind":"create","uri":"file:///new.cs","options":{"overwrite":true}},
              {"kind":"rename","oldUri":"file:///old.cs","newUri":"file:///moved.cs"},
              {"kind":"delete","uri":"file:///gone.cs"}]}
            """;
        var edit = JsonSerializer.Deserialize(json, LspJsonContext.Default.WorkspaceEdit)!;
        var changes = edit.Ordered();
        var text = Assert.IsType<TextDocumentEdit>(changes[0]);
        Assert.Equal(3, text.TextDocument.Version);
        Assert.Equal("x", text.Edits[0].NewText);
        Assert.Equal("file:///new.cs", Assert.IsType<CreateFile>(changes[1]).Uri);
        Assert.Equal("file:///moved.cs", Assert.IsType<RenameFile>(changes[2]).NewUri);
        Assert.Equal("file:///gone.cs", Assert.IsType<DeleteFile>(changes[3]).Uri);

        var written = Json(JsonSerializer.Serialize(edit, LspJsonContext.Default.WorkspaceEdit)).GetProperty("documentChanges");
        Assert.False(written[0].TryGetProperty("kind", out _));
        Assert.Equal("create", written[1].GetProperty("kind").GetString());
        Assert.True(written[1].GetProperty("options").GetProperty("overwrite").GetBoolean());
        Assert.Equal("rename", written[2].GetProperty("kind").GetString());
        Assert.Equal("delete", written[3].GetProperty("kind").GetString());
    }

    [Fact]
    public void TheOlderChangesFormIsOrderedAsDocumentEdits()
    {
        var edit = JsonSerializer.Deserialize("""{"changes":{"file:///a.cs":[{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":0}},"newText":"x"}],"file:///b.cs":[]}}""", LspJsonContext.Default.WorkspaceEdit)!;
        var changes = edit.Ordered().Cast<TextDocumentEdit>().ToList();
        Assert.Equal(["file:///a.cs", "file:///b.cs"], changes.Select(static change => change.TextDocument.Uri));
        Assert.All(changes, static change => Assert.Null(change.TextDocument.Version));
        Assert.Empty(new WorkspaceEdit().Ordered());
    }

    [Fact]
    public void AnUnknownResourceOperationDoesNotRead()
    {
        Assert.Throws<JsonException>(static () =>
            JsonSerializer.Deserialize("""{"documentChanges":[{"kind":"teleport","uri":"x"}]}""", LspJsonContext.Default.WorkspaceEdit));
    }

    [Fact]
    public void AVersionedDocumentWithoutAVersionWritesNull()
    {
        var written = JsonSerializer.Serialize(new OptionalVersionedTextDocumentIdentifier("file:///a", null), LspJsonContext.Default.OptionalVersionedTextDocumentIdentifier);
        Assert.Equal("""{"uri":"file:///a","version":null}""", written);
    }

    [Fact]
    public void ContentChangesWriteARangeOnlyWhenIncremental()
    {
        var full = new TextDocumentContentChangeEvent(null, "all");
        var partial = new TextDocumentContentChangeEvent(new LspRange(new LspPosition(1, 0), new LspPosition(1, 2)), "x");
        var written = JsonSerializer.Serialize(
            new DidChangeTextDocumentParams(new VersionedTextDocumentIdentifier("file:///a", 2), [full, partial]),
            LspJsonContext.Default.DidChangeTextDocumentParams);
        var changes = Json(written).GetProperty("contentChanges");
        Assert.False(changes[0].TryGetProperty("range", out _));
        Assert.Equal(2, changes[1].GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
    }

    [Fact]
    public void ServerCapabilitiesReadBothFormsOfEachProvider()
    {
        var capabilities = JsonSerializer.Deserialize("""
            {"positionEncoding":"utf-16",
             "textDocumentSync":{"openClose":true,"change":2,"save":{"includeText":true}},
             "completionProvider":{"triggerCharacters":["."],"resolveProvider":true},
             "hoverProvider":true,"definitionProvider":{"workDoneProgress":true},"referencesProvider":false,
             "codeActionProvider":{"resolveProvider":true},
             "renameProvider":{"prepareProvider":true},
             "semanticTokensProvider":{"legend":{"tokenTypes":["class","method"],"tokenModifiers":["static"]},"range":true,"full":{"delta":false}},
             "documentOnTypeFormattingProvider":{"firstTriggerCharacter":";"},
             "executeCommandProvider":{"commands":["a.b"]}}
            """, LspJsonContext.Default.ServerCapabilities)!;
        Assert.Equal(TextDocumentSyncKind.Incremental, capabilities.SyncKind);
        Assert.True(capabilities.WantsSave);
        Assert.True(capabilities.WantsSaveText);
        Assert.True(capabilities.CompletionProvider!.ResolveProvider);
        Assert.True(ServerCapabilities.IsEnabled(capabilities.HoverProvider));
        Assert.True(ServerCapabilities.IsEnabled(capabilities.DefinitionProvider));
        Assert.False(ServerCapabilities.IsEnabled(capabilities.ReferencesProvider));
        Assert.False(ServerCapabilities.IsEnabled(Json("null")));
        Assert.False(ServerCapabilities.IsEnabled(null));
        Assert.True(capabilities.ResolvesCodeActions);
        Assert.True(capabilities.PreparesRename);
        Assert.True(capabilities.SemanticTokensRange);
        Assert.True(capabilities.SemanticTokensFull);
        Assert.Equal(["class", "method"], capabilities.SemanticLegend!.TokenTypes);
        Assert.Equal(";", capabilities.DocumentOnTypeFormattingProvider!.FirstTriggerCharacter);
    }

    [Fact]
    public void AServerWithABareSyncNumberOrNothingReadsPlainly()
    {
        var full = JsonSerializer.Deserialize("""{"textDocumentSync":1,"codeActionProvider":true,"renameProvider":true,"semanticTokensProvider":{"legend":{"tokenTypes":[],"tokenModifiers":[]}}}""", LspJsonContext.Default.ServerCapabilities)!;
        Assert.Equal(TextDocumentSyncKind.Full, full.SyncKind);
        Assert.False(full.WantsSave);
        Assert.False(full.WantsSaveText);
        Assert.False(full.ResolvesCodeActions);
        Assert.False(full.PreparesRename);
        Assert.False(full.SemanticTokensRange);
        Assert.False(full.SemanticTokensFull);
        var none = new ServerCapabilities();
        Assert.Equal(TextDocumentSyncKind.None, none.SyncKind);
        Assert.Null(none.SemanticLegend);
        Assert.False(none.ResolvesCodeActions);
        var withoutChange = JsonSerializer.Deserialize("""{"textDocumentSync":{"openClose":true,"save":true}}""", LspJsonContext.Default.ServerCapabilities)!;
        Assert.Equal(TextDocumentSyncKind.None, withoutChange.SyncKind);
        Assert.True(withoutChange.WantsSave);
        Assert.False(withoutChange.WantsSaveText);
    }

    [Fact]
    public void TheStandardClientCapabilitiesDeclareEveryFeatureOfTheEditor()
    {
        var capabilities = ClientCapabilitiesBuilder.Standard().Build();
        string[] features =
        [
            "synchronization", "publishDiagnostics", "diagnostic", "completion", "hover", "signatureHelp", "definition",
            "typeDefinition", "implementation", "references", "documentHighlight", "documentSymbol", "codeAction", "formatting",
            "rangeFormatting", "onTypeFormatting", "rename", "foldingRange", "semanticTokens", "inlayHint",
        ];
        var textDocument = capabilities["textDocument"]!.AsObject();
        Assert.All(features, feature => Assert.True(textDocument.ContainsKey(feature), feature));
        Assert.False(textDocument["completion"]!["completionItem"]!["snippetSupport"]!.GetValue<bool>());
        Assert.True(textDocument["documentSymbol"]!["hierarchicalDocumentSymbolSupport"]!.GetValue<bool>());
        Assert.True(textDocument["rename"]!["prepareSupport"]!.GetValue<bool>());
        Assert.Equal(26, textDocument["documentSymbol"]!["symbolKind"]!["valueSet"]!.AsArray().Count);
        Assert.Equal(ClientCapabilitiesBuilder.StandardTokenTypes, textDocument["semanticTokens"]!["tokenTypes"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(ClientCapabilitiesBuilder.StandardTokenModifiers.Count, textDocument["semanticTokens"]!["tokenModifiers"]!.AsArray().Count);
        Assert.True(capabilities["workspace"]!["configuration"]!.GetValue<bool>());
        Assert.True(capabilities["workspace"]!["workspaceFolders"]!.GetValue<bool>());
        Assert.True(capabilities["window"]!["workDoneProgress"]!.GetValue<bool>());
        Assert.Equal(3, capabilities["workspace"]!["workspaceEdit"]!["resourceOperations"]!.AsArray().Count);
        Assert.True(capabilities["workspace"]!["didChangeWatchedFiles"]!["dynamicRegistration"]!.GetValue<bool>());
    }

    [Fact]
    public void TheBuilderTunesAndRemovesFeaturesWithoutChangingEarlierBuilds()
    {
        var builder = ClientCapabilitiesBuilder.Standard();
        var before = builder.Build();
        builder.WithSnippetSupport(true)
            .Remove("textDocument.inlayHint")
            .Remove("no.such.path")
            .Set("experimental.custom.flag", true)
            .WithSemanticTokenLegend(["a"], ["b", "c"]);
        var after = builder.Build();
        Assert.True(after["textDocument"]!["completion"]!["completionItem"]!["snippetSupport"]!.GetValue<bool>());
        Assert.Null(after["textDocument"]!["inlayHint"]);
        Assert.True(after["experimental"]!["custom"]!["flag"]!.GetValue<bool>());
        Assert.Single(after["textDocument"]!["semanticTokens"]!["tokenTypes"]!.AsArray());
        Assert.Equal(2, after["textDocument"]!["semanticTokens"]!["tokenModifiers"]!.AsArray().Count);
        Assert.False(before["textDocument"]!["completion"]!["completionItem"]!["snippetSupport"]!.GetValue<bool>());
        Assert.NotNull(before["textDocument"]!["inlayHint"]);
        Assert.Null(before["experimental"]);
    }

    [Fact]
    public void InitializeParamsAlwaysNameTheProcessAndRoot()
    {
        var written = JsonSerializer.Serialize(
            new InitializeParams(null, null, null, null, null, null, ClientCapabilitiesBuilder.Standard().Build()),
            LspJsonContext.Default.InitializeParams);
        var parsed = Json(written);
        Assert.Equal(JsonValueKind.Null, parsed.GetProperty("processId").ValueKind);
        Assert.Equal(JsonValueKind.Null, parsed.GetProperty("rootUri").ValueKind);
        Assert.False(parsed.TryGetProperty("clientInfo", out _));
    }

    [Fact]
    public void ADiagnosticCodeMayBeANumberOrAString()
    {
        const string range = "\"range\":{\"start\":{\"line\":0,\"character\":0},\"end\":{\"line\":0,\"character\":1}}";
        var numeric = JsonSerializer.Deserialize($$$"""{{{{range}}},"code":42,"message":"m","tags":[1,2],"relatedInformation":[{"location":{"uri":"u","range":{"start":{"line":0,"character":0},"end":{"line":0,"character":0} } },"message":"r"}]}""", LspJsonContext.Default.LspDiagnostic)!;
        var text = JsonSerializer.Deserialize($$$"""{{{{range}}},"code":"CS8","message":"m","data":{"k":1}}""", LspJsonContext.Default.LspDiagnostic)!;
        var none = JsonSerializer.Deserialize($$$"""{{{{range}}},"message":"m"}""", LspJsonContext.Default.LspDiagnostic)!;
        Assert.Equal("42", numeric.CodeText);
        Assert.Equal("CS8", text.CodeText);
        Assert.Equal(string.Empty, none.CodeText);
        Assert.Equal(new[] { DiagnosticTag.Unnecessary, DiagnosticTag.Deprecated }, numeric.Tags);
        Assert.Equal("r", numeric.RelatedInformation![0].Message);
        Assert.Equal(1, text.Data!.Value.GetProperty("k").GetInt32());
    }

    [Fact]
    public void PullDiagnosticReportsAreFullOrUnchanged()
    {
        var full = JsonSerializer.Deserialize("""{"kind":"full","resultId":"r1","items":[]}""", LspJsonContext.Default.DocumentDiagnosticReport)!;
        var unchanged = JsonSerializer.Deserialize("""{"kind":"unchanged","resultId":"r1"}""", LspJsonContext.Default.DocumentDiagnosticReport)!;
        Assert.True(full.IsFull);
        Assert.False(unchanged.IsFull);
    }

    [Fact]
    public void ProgressAndRegistrationRecordsReadWhatServersSend()
    {
        var progress = JsonSerializer.Deserialize("""{"token":"t","value":{"kind":"report","message":"x","percentage":40}}""", LspJsonContext.Default.ProgressParams)!;
        var value = progress.Value.Deserialize(LspJsonContext.Default.WorkDoneProgress)!;
        Assert.Equal("report", value.Kind);
        Assert.Equal(40, value.Percentage);
        var registration = JsonSerializer.Deserialize("""{"registrations":[{"id":"1","method":"textDocument/semanticTokens","registerOptions":{"full":true}}]}""", LspJsonContext.Default.RegistrationParams)!;
        Assert.Equal("textDocument/semanticTokens", registration.Registrations[0].Method);
        var message = JsonSerializer.Deserialize("""{"type":3,"message":"hi","actions":[{"title":"OK"}]}""", LspJsonContext.Default.ShowMessageRequestParams)!;
        Assert.Equal(MessageType.Info, message.Type);
        Assert.Equal("OK", message.Actions![0].Title);
    }

    [Fact]
    public void DapRecordsUseTheProtocolsOwnNames()
    {
        var initialize = JsonSerializer.Serialize(new DapInitializeArguments("coreclr", "gaya", "Gaya", SupportsRunInTerminalRequest: true), DapJsonContext.Default.DapInitializeArguments);
        var parsed = Json(initialize);
        Assert.Equal("coreclr", parsed.GetProperty("adapterID").GetString());
        Assert.Equal("gaya", parsed.GetProperty("clientID").GetString());
        Assert.True(parsed.GetProperty("linesStartAt1").GetBoolean());
        Assert.Equal("path", parsed.GetProperty("pathFormat").GetString());
        Assert.True(parsed.GetProperty("supportsRunInTerminalRequest").GetBoolean());

        var breakpoints = JsonSerializer.Serialize(
            new DapSetBreakpointsArguments(new DapSource(Path: "/a.cs"), [new DapSourceBreakpoint(3, Condition: "x > 1", HitCondition: "2", LogMessage: "hit")]),
            DapJsonContext.Default.DapSetBreakpointsArguments);
        var breakpoint = Json(breakpoints).GetProperty("breakpoints")[0];
        Assert.Equal("x > 1", breakpoint.GetProperty("condition").GetString());
        Assert.Equal("hit", breakpoint.GetProperty("logMessage").GetString());

        var variables = JsonSerializer.Deserialize("""{"variables":[{"name":"x","value":"1","type":"int","variablesReference":0,"presentationHint":{"kind":"property","attributes":["readOnly"]}}]}""", DapJsonContext.Default.DapVariablesResponse)!;
        Assert.Equal("readOnly", variables.Variables[0].PresentationHint!.Attributes![0]);

        var capabilities = JsonSerializer.Deserialize("""{"supportsConfigurationDoneRequest":true,"exceptionBreakpointFilters":[{"filter":"all","label":"All","default":false}]}""", DapJsonContext.Default.DapCapabilities)!;
        Assert.True(capabilities.SupportsConfigurationDoneRequest);
        Assert.Equal("all", capabilities.ExceptionBreakpointFilters![0].Filter);
    }
}
