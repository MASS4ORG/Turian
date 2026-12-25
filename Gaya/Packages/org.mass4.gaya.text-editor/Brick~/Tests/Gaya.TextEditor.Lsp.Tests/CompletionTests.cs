namespace Gaya.TextEditor.Lsp.Tests;

public sealed class CompletionTests
{
    const string Items = """
    {
      "isIncomplete": false,
      "items": [
        {
          "label": "Console", "kind": 7, "detail": "class System.Console",
          "documentation": { "kind": "markdown", "value": "**the console**" },
          "sortText": "0001", "filterText": "console",
          "textEdit": {
            "range": { "start": { "line": 0, "character": 4 }, "end": { "line": 0, "character": 7 } },
            "newText": "Console"
          },
          "additionalTextEdits": [ {
            "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 0 } },
            "newText": "using System;\r\n"
          } ],
          "commitCharacters": [ ".", "(" ],
          "data": { "id": 7 },
          "unknownMember": [ 1, 2 ]
        },
        {
          "label": "foo", "kind": 2, "insertText": "foo(${1:a}, $2)$0", "insertTextFormat": 2,
          "labelDetails": { "detail": "(int a)", "description": "Lib" }
        },
        {
          "label": "snip", "kind": 15, "insertTextFormat": 2,
          "textEdit": {
            "newText": "snip(${1|x,y|})",
            "insert": { "start": { "line": 0, "character": 4 }, "end": { "line": 0, "character": 7 } },
            "replace": { "start": { "line": 0, "character": 4 }, "end": { "line": 0, "character": 9 } }
          }
        },
        {
          "label": "wide", "kind": 14,
          "textEdit": {
            "range": { "start": { "line": 0, "character": 5 }, "end": { "line": 0, "character": 9 } },
            "newText": "wide"
          }
        },
        { "label": "plain", "kind": 99 }
      ]
    }
    """;

    [Fact]
    public async Task ItemsAreMappedWithTheirEditsAndTexts()
    {
        await using var rig = new Rig(script: static (server, _) =>
            server.Handle(LspMethods.Completion, static _ => JsonNode.Parse(Items)));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("use Con12");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;

        var list = await provider.GetCompletionsAsync(Snapshot(state), 7, CancellationToken.None);

        Assert.NotNull(list);
        Assert.Equal(4, list.ReplaceStart);
        Assert.Equal(["Console", "foo", "snip", "wide", "plain"], list.Items.Select(static item => item.Label));
        var console = list.Items[0];
        Assert.Equal(SyntaxKind.Type, console.Kind);
        Assert.Equal("class System.Console", console.Detail);
        Assert.Equal("**the console**", console.Documentation);
        Assert.Equal("0001", console.SortText);
        Assert.Equal("console", console.FilterText);
        Assert.Null(console.InsertText);
        Assert.Null(console.ReplaceStart);
        Assert.Null(console.ReplaceLength);
        Assert.Equal([new TextEdit(0, 0, "using System;\n")], console.AdditionalEdits);
        Assert.Equal(['.', '('], console.CommitCharacters);

        var foo = list.Items[1];
        Assert.Equal(SyntaxKind.Function, foo.Kind);
        Assert.Equal("foo(a, )", foo.InsertText);
        Assert.Equal("(int a)Lib", foo.Detail);

        var snippet = list.Items[2];
        Assert.Equal(SyntaxKind.Preprocessor, snippet.Kind);
        Assert.Equal("snip(x)", snippet.InsertText);
        Assert.Null(snippet.ReplaceLength);

        var wide = list.Items[3];
        Assert.Equal(SyntaxKind.Keyword, wide.Kind);
        Assert.Equal(5, wide.ReplaceStart);
        Assert.Equal(4, wide.ReplaceLength);

        Assert.Equal(SyntaxKind.Plain, list.Items[4].Kind);
        Assert.Null(list.Items[4].InsertText);
    }

    [Theory]
    [InlineData("ab", "Invoked", 1)]
    [InlineData("a.", "TriggerCharacter", 2)]
    public async Task TheRequestSaysWhetherATriggerCharacterWasTyped(string text, string trigger, int kind)
    {
        await using var rig = new Rig(script: static (server, _) =>
            server.Handle(LspMethods.Completion, static _ => new JsonObject { ["items"] = new JsonArray() }));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync(text);
        var provider = document.Apply(LanguageServices.PlainText).Completion!;

        Assert.Null(await provider.GetCompletionsAsync(Snapshot(state), text.Length, CancellationToken.None));
        var request = Assert.Single(rig.Server.Of(LspMethods.Completion));
        Assert.Equal(kind, request.At("context.triggerKind").GetInt32());
        Assert.Equal(trigger == "Invoked", !request.At("context").TryGetProperty("triggerCharacter", out _));
        Assert.Equal(0, request.At("position.line").GetInt32());
        Assert.Equal(text.Length, request.At("position.character").GetInt32());
    }

    [Fact]
    public async Task ResolvingSendsTheServerBackExactlyWhatItSentAndTakesWhatItResolved()
    {
        await using var rig = new Rig(script: static (server, _) => server
            .Handle(LspMethods.Completion, static _ => JsonNode.Parse(Items))
            .Handle(LspMethods.CompletionResolve, static _ => new JsonObject
            {
                ["label"] = "Console",
                ["detail"] = "resolved detail",
                ["documentation"] = "resolved docs",
                ["additionalTextEdits"] = new JsonArray(new JsonObject
                {
                    ["range"] = new JsonObject
                    {
                        ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                        ["end"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                    },
                    ["newText"] = "using Other;\n",
                }),
            }));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("use Con12");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;
        var list = await provider.GetCompletionsAsync(Snapshot(state), 7, CancellationToken.None);

        var resolved = await provider.ResolveAsync(list!.Items[0], CancellationToken.None);

        var request = Assert.Single(rig.Server.Of(LspMethods.CompletionResolve));
        var original = JsonNode.Parse(Items)!["items"]![0];
        Assert.True(JsonNode.DeepEquals(original, JsonNode.Parse(request.Params.GetRawText())));
        Assert.Equal("resolved detail", resolved.Detail);
        Assert.Equal("resolved docs", resolved.Documentation);
        Assert.Equal([new TextEdit(0, 0, "using Other;\n")], resolved.AdditionalEdits);
        Assert.Equal("console", resolved.FilterText);
        Assert.Equal(['.', '('], resolved.CommitCharacters);
    }

    [Fact]
    public async Task AnItemThatWasNotListedResolvesToItself()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (_, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;
        var item = new EditorCompletionItem("x");

        Assert.Same(item, await provider.ResolveAsync(item, CancellationToken.None));
        Assert.Empty(rig.Server.Of(LspMethods.CompletionResolve));
    }

    [Fact]
    public async Task ListDefaultsApplyToItemsWithoutTheirOwn()
    {
        const string list = """
        {
          "isIncomplete": true,
          "itemDefaults": {
            "commitCharacters": [ ";" ],
            "insertTextFormat": 2,
            "editRange": { "start": { "line": 0, "character": 2 }, "end": { "line": 0, "character": 3 } },
            "data": { "from": "defaults" }
          },
          "items": [ { "label": "go", "textEditText": "go($1)" } ]
        }
        """;
        await using var rig = new Rig(script: static (server, _) =>
            server.Handle(LspMethods.Completion, static _ => JsonNode.Parse(list))
                .Handle(LspMethods.CompletionResolve, static _ => new JsonObject { ["label"] = "go" }));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a b");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;

        var result = await provider.GetCompletionsAsync(Snapshot(state), 3, CancellationToken.None);

        Assert.Equal(2, result!.ReplaceStart);
        Assert.Equal("go()", result.Items[0].InsertText);
        Assert.Equal([';'], result.Items[0].CommitCharacters);
        await provider.ResolveAsync(result.Items[0], CancellationToken.None);
        var request = Assert.Single(rig.Server.Of(LspMethods.CompletionResolve));
        Assert.Equal("defaults", request.At("data.from").GetString());
    }

    [Fact]
    public async Task AServerWithoutCompletionLeavesTheProviderItReplacedToAnswer()
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = 2 };
        await using var rig = new Rig(capabilities);
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("alpha alp");
        var fallback = new FixedCompletion(new EditorCompletionList(6, [new EditorCompletionItem("alpha")]));
        var provider = document.Apply(LanguageServices.PlainText with { Completion = fallback }).Completion!;

        var list = await provider.GetCompletionsAsync(Snapshot(state), 9, CancellationToken.None);
        Assert.Same(fallback.List, list);
        Assert.Empty(rig.Server.Of(LspMethods.Completion));
        Assert.Null(await document.Apply(LanguageServices.PlainText with { Completion = null }).Completion!
            .GetCompletionsAsync(Snapshot(state), 9, CancellationToken.None));
    }

    [Fact]
    public async Task ACancelledRequestTellsTheServerToStop()
    {
        var release = new TaskCompletionSource<JsonNode?>();
        await using var rig = new Rig(script: (server, _) =>
            server.HandleAsync(LspMethods.Completion, _ => release.Task));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;
        using var cancellation = new CancellationTokenSource();

        var pending = provider.GetCompletionsAsync(Snapshot(state), 3, cancellation.Token);
        var request = await rig.Server.WaitFor(LspMethods.Completion);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        var cancel = await rig.Server.WaitFor(LspMethods.CancelRequest);
        Assert.Equal(request.Id!.Value.GetInt32(), cancel.At("id").GetInt32());
        release.TrySetResult(null);
    }

    [Fact]
    public async Task ARequestCancelledBeforeItIsSentNeverReachesTheServer()
    {
        await using var rig = new Rig();
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetCompletionsAsync(Snapshot(state), 3, cancellation.Token));
        document.Dispose();
        await rig.Server.WaitFor(LspMethods.DidClose);
        Assert.Empty(rig.Server.Of(LspMethods.Completion));
    }

    [Fact]
    public async Task AServerErrorIsAnEmptyAnswer()
    {
        await using var rig = new Rig(script: static (server, _) => server.Handle(LspMethods.Completion,
            static _ => throw new JsonRpcException(JsonRpcErrorCodes.ContentModified, "modified")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Completion!;

        Assert.Null(await provider.GetCompletionsAsync(Snapshot(state), 3, CancellationToken.None));
    }

    static TextSnapshot Snapshot(TextEditorState state) => new(state.Document.Buffer, state.Document.Version);

    sealed class FixedCompletion(EditorCompletionList list) : ICompletionProvider
    {
        public EditorCompletionList List => list;

        public Task<EditorCompletionList?> GetCompletionsAsync(
            TextSnapshot snapshot, int offset, CancellationToken cancellation) =>
            Task.FromResult<EditorCompletionList?>(list);
    }
}
