namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Language-server annotations preserve document versions, positions and cancellation.</summary>
public sealed class AnnotationProviderTests
{
    /// <summary>Valid UTF-16 annotations are mapped and out-of-document ranges are ignored.</summary>
    [Fact]
    public async Task ProvidersMapServerAnnotationsAndSkipInvalidRanges()
    {
        var capabilities = new JsonObject
        {
            ["textDocumentSync"] = 2,
            ["foldingRangeProvider"] = true,
            ["documentHighlightProvider"] = true,
            ["inlayHintProvider"] = true,
        };
        await using var rig = new Rig(capabilities, script: static (server, _) =>
        {
            server.Handle(LspMethods.FoldingRange, static _ => JsonNode.Parse("""
                [{"startLine":0,"endLine":1},{"startLine":0,"endLine":20}]
                """));
            server.Handle(LspMethods.DocumentHighlight, static _ => JsonNode.Parse("""
                [{"range":{"start":{"line":0,"character":1},"end":{"line":0,"character":3}},"kind":3},
                 {"range":{"start":{"line":9,"character":0},"end":{"line":9,"character":1}}}]
                """));
            server.Handle(LspMethods.InlayHint, static _ => JsonNode.Parse("""
                [{"position":{"line":1,"character":1},"label":[{"value":": "},{"value":"int"}],
                  "kind":1,"paddingLeft":true}]
                """));
        });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a😀b\r\nxy");
        var snapshot = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        var services = document.Apply(LanguageServices.PlainText);

        Assert.Equal(new Guinevere.FoldingRange(0, 1), Assert.Single(
            await services.Folding!.GetFoldingRangesAsync(snapshot, CancellationToken.None)));
        Assert.Equal(new Guinevere.DocumentHighlight(1, 2, Guinevere.DocumentHighlightKind.Write), Assert.Single(
            await services.Highlights!.GetHighlightsAsync(snapshot, 3, CancellationToken.None)));
        Assert.Equal(new Guinevere.InlayHint(6, ": int", Guinevere.InlayHintKind.Type, true), Assert.Single(
            await services.InlayHints!.GetInlayHintsAsync(snapshot, 0, snapshot.Buffer.Length, CancellationToken.None)));
        Assert.Equal(3, Assert.Single(rig.Server.Of(LspMethods.DocumentHighlight)).At("position.character").GetInt32());
    }

    /// <summary>Optional annotation kinds, padding and invalid hint positions map correctly.</summary>
    [Fact]
    public async Task ProvidersMapOptionalKindsAndIgnoreInvalidHintPositions()
    {
        await using var rig = new Rig(new JsonObject
        {
            ["textDocumentSync"] = 2,
            ["documentHighlightProvider"] = true,
            ["inlayHintProvider"] = true,
        }, script: static (server, _) =>
        {
            server.Handle(LspMethods.DocumentHighlight, static _ => JsonNode.Parse("""
                [{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}},"kind":2},
                 {"range":{"start":{"line":0,"character":1},"end":{"line":0,"character":2}}}]
                """));
            server.Handle(LspMethods.InlayHint, static _ => JsonNode.Parse("""
                [{"position":{"line":0,"character":0},"label":"arg:","kind":2,"paddingRight":true},
                 {"position":{"line":0,"character":1},"label":"hint"},
                 {"position":{"line":1,"character":0},"label":"invalid"}]
                """));
        });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var snapshot = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        var services = document.Apply(LanguageServices.PlainText);

        var highlights = await services.Highlights!.GetHighlightsAsync(snapshot, 0, CancellationToken.None);
        Assert.Equal(new Guinevere.DocumentHighlight(0, 1, Guinevere.DocumentHighlightKind.Read), highlights[0]);
        Assert.Equal(new Guinevere.DocumentHighlight(1, 1, Guinevere.DocumentHighlightKind.Text), highlights[1]);
        Assert.Equal(2, highlights.Count);
        var hints = await services.InlayHints!.GetInlayHintsAsync(snapshot, 0, 3, CancellationToken.None);
        Assert.Equal(new Guinevere.InlayHint(0, "arg:", Guinevere.InlayHintKind.Parameter, false, true), hints[0]);
        Assert.Equal(new Guinevere.InlayHint(1, "hint", Guinevere.InlayHintKind.Other), hints[1]);
        Assert.Equal(2, hints.Count);
    }

    /// <summary>Unsupported features return no annotations without making protocol requests.</summary>
    [Fact]
    public async Task UnsupportedAnnotationsDoNotSendRequests()
    {
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 2 });
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("text");
        var snapshot = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        var services = document.Apply(LanguageServices.PlainText with { Folding = null });

        Assert.Empty(await services.Folding!.GetFoldingRangesAsync(snapshot, CancellationToken.None));
        Assert.Empty(await services.Highlights!.GetHighlightsAsync(snapshot, 0, CancellationToken.None));
        Assert.Empty(await services.InlayHints!.GetInlayHintsAsync(snapshot, 0, 4, CancellationToken.None));
        Assert.Empty(rig.Server.Of(LspMethods.FoldingRange));
        Assert.Empty(rig.Server.Of(LspMethods.DocumentHighlight));
        Assert.Empty(rig.Server.Of(LspMethods.InlayHint));
    }

    /// <summary>A delayed folding answer is discarded after an edit advances the snapshot.</summary>
    [Fact]
    public async Task StaleFoldingAnswersAreDiscarded()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 2, ["foldingRangeProvider"] = true },
            script: (server, _) => server.HandleAsync(LspMethods.FoldingRange, _ => answer.Task));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("a\nb");
        var snapshot = new TextSnapshot(state.Document.Buffer, state.Document.Version);
        var pending = document.Apply(LanguageServices.PlainText).Folding!
            .GetFoldingRangesAsync(snapshot, TestContext.Current.CancellationToken);
        await rig.Server.WaitFor(LspMethods.FoldingRange);
        state.ApplyEdits([new TextEdit(0, 1, "changed")]);
        answer.SetResult(JsonNode.Parse("""[{"startLine":0,"endLine":1}]"""));
        Assert.Empty(await pending);
    }

    /// <summary>Cancelling an in-flight annotation request completes it without waiting for the server.</summary>
    [Fact]
    public async Task CancellingHighlightsCancelsTheRequest()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 2, ["documentHighlightProvider"] = true },
            script: (server, _) => server.HandleAsync(LspMethods.DocumentHighlight, _ => answer.Task));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("name");
        using var cancellation = new CancellationTokenSource();
        var pending = document.Apply(LanguageServices.PlainText).Highlights!.GetHighlightsAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), 0, cancellation.Token);
        try
        {
            await rig.Server.WaitFor(LspMethods.DocumentHighlight);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            answer.TrySetResult(new JsonArray());
        }
    }

    /// <summary>A server-side annotation error yields an empty result without breaking the editor.</summary>
    [Fact]
    public async Task ServerErrorsProduceNoInlayHints()
    {
        await using var rig = new Rig(new JsonObject { ["textDocumentSync"] = 2, ["inlayHintProvider"] = true },
            script: static (server, _) => server.Handle(LspMethods.InlayHint,
                static _ => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "Cannot provide hints")));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("name");
        var hints = await document.Apply(LanguageServices.PlainText).InlayHints!.GetInlayHintsAsync(
            new TextSnapshot(state.Document.Buffer, state.Document.Version), 0, 4,
            TestContext.Current.CancellationToken);
        Assert.Empty(hints);
    }
}
