namespace Gaya.TextEditor.Lsp.Tests;

public sealed class HoverAndSignatureTests
{
    [Fact]
    public async Task HoverMapsMarkdownAndTheRange()
    {
        await using var rig = Serving(LspMethods.Hover, static () => new JsonObject
        {
            ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = "**int**" },
            ["range"] = Range(0, 2, 0, 5),
        });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a bcd e");
        var hover = document.Apply(LanguageServices.PlainText).Hover!;

        var info = await hover.GetHoverAsync(Snapshot(state), 3, CancellationToken.None);
        Assert.Equal(new HoverInfo(2, 3, "**int**"), info);
        var request = Assert.Single(rig.Server.Of(LspMethods.Hover));
        Assert.Equal(3, request.At("position.character").GetInt32());
    }

    [Fact]
    public async Task HoverWithoutARangeCoversTheWordAndMarkedStringsBecomeCodeBlocks()
    {
        var contents = new JsonArray(
            new JsonObject { ["language"] = "csharp", ["value"] = "int x" },
            "plain doc",
            new JsonObject { ["kind"] = "plaintext", ["value"] = "more" });
        await using var rig = Serving(LspMethods.Hover, () => new JsonObject { ["contents"] = contents.DeepClone() });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a bcd e");
        var hover = document.Apply(LanguageServices.PlainText).Hover!;

        var info = await hover.GetHoverAsync(Snapshot(state), 4, CancellationToken.None);
        Assert.Equal(new HoverInfo(2, 3, "```csharp\nint x\n```\n\nplain doc\n\nmore"), info);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "contents": "" }""")]
    [InlineData("""{ "contents": [] }""")]
    public async Task HoverWithNothingToSayIsNull(string answer)
    {
        await using var rig = Serving(LspMethods.Hover, () => JsonNode.Parse(answer));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var hover = document.Apply(LanguageServices.PlainText).Hover!;

        Assert.Null(await hover.GetHoverAsync(Snapshot(state), 1, CancellationToken.None));
    }

    [Fact]
    public async Task AServerWithoutHoverIsNotAsked()
    {
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 2 });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var services = document.Apply(LanguageServices.PlainText);

        Assert.Null(await services.Hover!.GetHoverAsync(Snapshot(state), 1, CancellationToken.None));
        var signatures = services.SignatureHelp!;
        Assert.Null(await signatures.GetSignatureHelpAsync(
            Snapshot(state), 1, SignatureHelpTrigger.Invoked, CancellationToken.None));
        Assert.Empty(signatures.TriggerCharacters);
        document.Dispose();
        await rig.Server.WaitFor(LspMethods.DidClose);
        Assert.Empty(rig.Server.Of(LspMethods.Hover));
        Assert.Empty(rig.Server.Of(LspMethods.SignatureHelp));
    }

    [Fact]
    public async Task ADocumentTheServerDoesNotHoldAnswersNothing()
    {
        await using var rig = new Rig();
        var state = new TextEditorState("abc");
        using var document = LspDocument.Attach(state, Rig.FilePath, "plaintext", rig.Client, rig.Logger)!;
        var services = document.Apply(LanguageServices.PlainText);

        Assert.Null(await services.Hover!.GetHoverAsync(Snapshot(state), 1, CancellationToken.None));
        var withoutFallback = document.Apply(LanguageServices.PlainText with { Completion = null });
        Assert.Null(await withoutFallback.Completion!.GetCompletionsAsync(Snapshot(state), 1, CancellationToken.None));
        Assert.Empty(await services.Diagnostics!.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None));
    }

    [Fact]
    public async Task SignatureHelpLocatesEachParameterInTheLabel()
    {
        var answer = new JsonObject
        {
            ["signatures"] = new JsonArray(
                new JsonObject
                {
                    ["label"] = "Add(int a, int b)",
                    ["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = "adds" },
                    ["parameters"] = new JsonArray(
                        new JsonObject { ["label"] = new JsonArray(4, 9), ["documentation"] = "the first" },
                        new JsonObject { ["label"] = "int b" }),
                    ["activeParameter"] = 1,
                },
                new JsonObject
                {
                    ["label"] = "Add(a, a)",
                    ["parameters"] = new JsonArray(
                        new JsonObject { ["label"] = "a" },
                        new JsonObject { ["label"] = "a" },
                        new JsonObject { ["label"] = "zzz" }),
                }),
            ["activeSignature"] = 0,
            ["activeParameter"] = 0,
        };
        await using var rig = Serving(LspMethods.SignatureHelp, () => answer.DeepClone());
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("Add(");
        var provider = document.Apply(LanguageServices.PlainText).SignatureHelp!;

        var help = await provider.GetSignatureHelpAsync(
            Snapshot(state), 4, SignatureHelpTrigger.Invoked, CancellationToken.None);

        Assert.NotNull(help);
        Assert.Equal(0, help.ActiveSignature);
        Assert.Equal(1, help.ActiveParameter);
        var first = help.Signatures[0];
        Assert.Equal("adds", first.Documentation);
        Assert.Equal([new ParameterInfo(4, 5, "the first"), new ParameterInfo(11, 5)], first.Parameters);
        var second = help.Signatures[1];
        Assert.Null(second.Documentation);
        Assert.Equal([new ParameterInfo(4, 1), new ParameterInfo(7, 1), new ParameterInfo(0, 0)], second.Parameters);
    }

    [Fact]
    public async Task SignatureHelpTellsTheServerWhyItIsAsked()
    {
        var answer = new JsonObject
        {
            ["signatures"] = new JsonArray(new JsonObject
            {
                ["label"] = "f(a, b)",
                ["parameters"] = new JsonArray(new JsonObject { ["label"] = "a" }),
            }),
        };
        await using var rig = Serving(LspMethods.SignatureHelp, () => answer.DeepClone());
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("f(a, b)");
        var provider = document.Apply(LanguageServices.PlainText).SignatureHelp!;
        Assert.Equal(['('], provider.TriggerCharacters);
        Assert.Equal([','], provider.RetriggerCharacters);

        await AskAsync(provider, state, 2, SignatureHelpTrigger.TriggerCharacter);
        await AskAsync(provider, state, 4, SignatureHelpTrigger.Retrigger);
        await AskAsync(provider, state, 5, SignatureHelpTrigger.Retrigger);
        await AskAsync(provider, state, 3, SignatureHelpTrigger.Invoked);

        var contexts = rig.Server.Of(LspMethods.SignatureHelp).Select(static message => message.At("context")).ToList();
        Assert.Equal(2, contexts[0].GetProperty("triggerKind").GetInt32());
        Assert.Equal("(", contexts[0].GetProperty("triggerCharacter").GetString());
        Assert.False(contexts[0].GetProperty("isRetrigger").GetBoolean());
        Assert.Equal(2, contexts[1].GetProperty("triggerKind").GetInt32());
        Assert.Equal(",", contexts[1].GetProperty("triggerCharacter").GetString());
        Assert.True(contexts[1].GetProperty("isRetrigger").GetBoolean());
        var active = contexts[1].GetProperty("activeSignatureHelp");
        Assert.Equal("f(a, b)", active.GetProperty("signatures")[0].GetProperty("label").GetString());
        Assert.Equal(3, contexts[2].GetProperty("triggerKind").GetInt32());
        Assert.True(contexts[2].GetProperty("isRetrigger").GetBoolean());
        Assert.Equal(1, contexts[3].GetProperty("triggerKind").GetInt32());
    }

    [Fact]
    public async Task SignatureHelpWithoutSignaturesIsNull()
    {
        await using var rig = new Rig(script: static (server, _) =>
            server.Handle(LspMethods.SignatureHelp, static _ => new JsonObject { ["signatures"] = new JsonArray() }));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("f(");
        var provider = document.Apply(LanguageServices.PlainText).SignatureHelp!;

        Assert.Null(await AskAsync(provider, state, 2, SignatureHelpTrigger.Invoked));
    }

    static Rig Serving(string method, Func<JsonNode?> answer) =>
        new(script: (server, _) => server.Handle(method, _ => answer()));

    static Task<EditorSignatureHelp?> AskAsync(
        ISignatureHelpProvider provider, TextEditorState state, int offset, SignatureHelpTrigger trigger) =>
        provider.GetSignatureHelpAsync(Snapshot(state), offset, trigger, CancellationToken.None);

    static JsonObject Range(int startLine, int startCharacter, int endLine, int endCharacter) => new()
    {
        ["start"] = new JsonObject { ["line"] = startLine, ["character"] = startCharacter },
        ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter },
    };

    static TextSnapshot Snapshot(TextEditorState state) => new(state.Document.Buffer, state.Document.Version);
}
