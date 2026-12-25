namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Semantic tokens: decoding the server's relative numbers with its legend, and asking for them by
/// capability.</summary>
public sealed class SemanticTokenTests
{
    static readonly SemanticTokensLegend Legend = new(["keyword", "class", "variable"], ["declaration", "static"]);

    static ITextBuffer Buffer(string text) => new TextEditorState(text).Document.Buffer;

    static JsonObject Capabilities(string provider) => new()
    {
        ["textDocumentSync"] = 2,
        ["semanticTokensProvider"] = JsonNode.Parse(provider),
    };

    const string LegendJson = """
        "legend":{"tokenTypes":["keyword","class","variable"],"tokenModifiers":["declaration","static"]}
        """;

    /// <summary>Each token is relative to the previous one: the start restarts on a new line.</summary>
    [Fact]
    public void TokensAreDecodedRelativeToThePreviousOne()
    {
        var tokens = new SemanticTokenDecoder(Legend).Decode(Buffer("class A\n  int x;"),
            [0, 0, 5, 0, 0, 0, 6, 1, 1, 1, 1, 2, 3, 0, 0, 0, 4, 1, 2, 3]);

        Assert.Equal(
            [
                new SemanticToken(0, 5, "keyword"),
                new SemanticToken(6, 1, "class", ["declaration"]),
                new SemanticToken(10, 3, "keyword"),
                new SemanticToken(14, 1, "variable", ["declaration", "static"]),
            ],
            tokens,
            new TokenComparer());
    }

    /// <summary>Tokens of an unnamed type, with unknown modifier bits, and ones outside the text are skipped without
    /// losing the position of the next.</summary>
    [Fact]
    public void UnknownTypesAndMisplacedTokensAreSkipped()
    {
        var tokens = new SemanticTokenDecoder(Legend).Decode(Buffer("ab cd\nef"),
            [0, 0, 2, 9, 0, 0, 3, 2, 2, 10, 1, 0, 2, 0, 0, 0, 0, 40, 0, 0, 0, 1, 1, 1, 0, 5, 0, 1, 0, 0, 1, 1, 0, 0]);

        Assert.Equal(
            [
                new SemanticToken(3, 2, "variable", ["static"]),
                new SemanticToken(6, 2, "keyword"),
                new SemanticToken(7, 1, "class"),
            ],
            tokens,
            new TokenComparer());
    }

    /// <summary>Incomplete or negative data ends the decoding with what came before.</summary>
    [Fact]
    public void MalformedDataEndsTheDecoding()
    {
        var decoder = new SemanticTokenDecoder(Legend);
        var buffer = Buffer("abc def");

        Assert.Single(decoder.Decode(buffer, [0, 0, 3, 0, 0, 0, 4, 3]));
        Assert.Single(decoder.Decode(buffer, [0, 0, 3, 0, 0, -1, 4, 3, 0, 0]));
        Assert.Empty(decoder.Decode(buffer, []));
    }

    /// <summary>Tokens with the same modifier bits share one list, which the editor's style cache keys by.</summary>
    [Fact]
    public void EqualModifiersShareOneList()
    {
        var tokens = new SemanticTokenDecoder(Legend).Decode(Buffer("a b"), [0, 0, 1, 1, 3, 0, 2, 1, 1, 3]);

        Assert.Same(tokens[0].Modifiers, tokens[1].Modifiers);
    }

    sealed class TokenComparer : IEqualityComparer<SemanticToken>
    {
        public bool Equals(SemanticToken left, SemanticToken right) => left.Start == right.Start
            && left.Length == right.Length && left.Type == right.Type
            && (left.Modifiers ?? []).SequenceEqual(right.Modifiers ?? []);

        public int GetHashCode(SemanticToken token) => token.Start;
    }

    /// <summary>A server with whole-document tokens is asked for those and the answer follows its legend.</summary>
    [Fact]
    public async Task TheWholeDocumentIsRequestedAndMapped()
    {
        await using var rig = new Rig(Capabilities($$"""{ {{LegendJson}}, "full": {"delta": true} }"""),
            static (server, _) => server.Handle(LspMethods.SemanticTokensFull, static _ =>
                JsonNode.Parse("""{"resultId":"1","data":[0,0,3,1,1,0,4,1,2,0]}""")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("int x");

        var tokens = await document.Apply(LanguageServices.PlainText).SemanticTokens!.GetTokensAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), CancellationToken.None);

        Assert.Equal(
            [new SemanticToken(0, 3, "class", ["declaration"]), new SemanticToken(4, 1, "variable")],
            tokens,
            new TokenComparer());
        Assert.Empty(rig.Server.Of(LspMethods.SemanticTokensRange));
    }

    /// <summary>A server with range tokens only is asked for one range over the whole text.</summary>
    [Fact]
    public async Task ARangeOnlyServerIsAskedForTheWholeRange()
    {
        await using var rig = new Rig(Capabilities($$"""{ {{LegendJson}}, "range": true }"""), static (server, _) =>
            server.Handle(LspMethods.SemanticTokensRange, static _ => JsonNode.Parse("""{"data":[1,0,2,0,0]}""")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a\nbc");

        var tokens = await document.Apply(LanguageServices.PlainText).SemanticTokens!.GetTokensAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), CancellationToken.None);

        Assert.Equal([new SemanticToken(2, 2, "keyword")], tokens, new TokenComparer());
        var range = Assert.Single(rig.Server.Of(LspMethods.SemanticTokensRange)).At("range.end");
        Assert.Equal((1, 2), (range.GetProperty("line").GetInt32(), range.GetProperty("character").GetInt32()));
    }

    /// <summary>No provider, no legend, or no request kind means no request.</summary>
    [Theory]
    [InlineData("""{"full":true}""")]
    [InlineData("""{"legend":{"tokenTypes":["keyword"],"tokenModifiers":[]}}""")]
    [InlineData("false")]
    public async Task WithoutAUsableCapabilityNothingIsSent(string provider)
    {
        await using var rig = new Rig(Capabilities(provider));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("text");

        var tokens = await document.Apply(LanguageServices.PlainText).SemanticTokens!.GetTokensAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), CancellationToken.None);

        Assert.Empty(tokens);
        Assert.Empty(rig.Server.Of(LspMethods.SemanticTokensFull));
        Assert.Empty(rig.Server.Of(LspMethods.SemanticTokensRange));
    }

    /// <summary>An answer for changed text gives no tokens, and cancelling stops the wait.</summary>
    [Fact]
    public async Task StaleAndCancelledRequestsGiveNoTokens()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities($$"""{ {{LegendJson}}, "full": true }"""), (server, _) =>
            server.HandleAsync(LspMethods.SemanticTokensFull, _ => answer.Task));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("int x");
        var provider = document.Apply(LanguageServices.PlainText).SemanticTokens!;

        var stale = provider.GetTokensAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), CancellationToken.None);
        await rig.Server.WaitFor(LspMethods.SemanticTokensFull);
        state.ApplyEdits([new TextEdit(0, 3, "long")]);
        answer.SetResult(JsonNode.Parse("""{"data":[0,0,3,0,0]}"""));
        Assert.Empty(await stale);

        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Server.HandleAsync(LspMethods.SemanticTokensFull, _ => pending.Task);
        var cancelled = provider.GetTokensAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), cancellation.Token);
        await rig.Server.WaitForNth(LspMethods.SemanticTokensFull, 2);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        pending.SetResult(null);
    }

    /// <summary>A refresh request from the server makes the editor ask for the tokens again.</summary>
    [Fact]
    public async Task ARefreshRequestAsksForTheTokensAgain()
    {
        await using var rig = new Rig(Capabilities($$"""{ {{LegendJson}}, "full": true }"""), static (server, _) =>
            server.Handle(LspMethods.SemanticTokensFull, static _ => JsonNode.Parse("""{"data":[0,0,3,0,0]}""")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("int x");
        state.Language = document.Apply(state.Language);
        state.Update(0);
        state.Update(0.3);
        await rig.Server.WaitForNth(LspMethods.SemanticTokensFull, 1);

        await rig.Server.RequestAsync(LspMethods.SemanticTokensRefresh, null);
        document.Update();
        state.Update(0.4);
        state.Update(0.7);

        await rig.Server.WaitForNth(LspMethods.SemanticTokensFull, 2);
    }
}
