namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LanguageServerHostTests : IAsyncDisposable
{
    readonly TestCatalog catalog = new();
    readonly TestWorkspace workspace = new();
    readonly ListLogger logger = new();
    readonly TestDefinition definition = new("txt", ".txt");
    readonly FakeTransportFactory transports = new(static _ => new FakeServer(Rig.Full()));
    readonly LanguageServerHost host;
    readonly List<LspDocument> documents = [];

    public LanguageServerHostTests()
    {
        catalog.Register(definition);
        host = new LanguageServerHost(catalog, workspace, logger, transports, Rig.FastOptions());
    }

    public async ValueTask DisposeAsync()
    {
        documents.ForEach(static document => document.Dispose());
        await host.DisposeAsync();
        foreach (var (server, _) in transports.Started)
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public void AFileNoDefinitionServesIsNotAttached()
    {
        Assert.Null(host.Attach(new TextEditorState("x"), Path.Combine(Path.GetTempPath(), "a.unknown"), "x"));
        Assert.Empty(host.Clients);
    }

    [Fact]
    public async Task AttachReturnsAtOnceAndDocumentsOfOneDefinitionShareAClient()
    {
        var first = Attach("one", "a.txt");
        var second = Attach("two", "b.TXT");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Single(host.Clients);
        var client = host.Clients["txt"];
        Assert.True(await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.Equal(1, transports.Launches);
        Assert.Equal(2, client.DocumentCount);
        await transports.Started[0].Server.WaitForNth(LspMethods.DidOpen, 2);
        Assert.Equal(2, transports.Started[0].Server.Of(LspMethods.DidOpen).Count);
    }

    [Fact]
    public async Task TheSameFileCannotBeAttachedTwice()
    {
        Assert.NotNull(Attach("one", "a.txt"));
        Assert.Null(Attach("again", "a.txt"));
        await logger.WaitFor("already attached");
    }

    [Fact]
    public async Task AClientWithoutDocumentsIsShutDownAfterTheIdleTimeAndStartedAgainOnDemand()
    {
        host.IdleTimeout = TimeSpan.FromMilliseconds(30);
        var document = Attach("one", "a.txt")!;
        var client = host.Clients["txt"];
        await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        var server = transports.Started[0].Server;

        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += state =>
        {
            if (state == LanguageClientState.Stopped)
            {
                stopped.TrySetResult();
            }
        };
        document.Dispose();
        await stopped.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        Assert.True(server.Exited.IsCompleted);
        Assert.Empty(host.Clients);

        var again = Attach("two", "a.txt");
        Assert.NotNull(again);
        await host.Clients["txt"].WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(2, transports.Launches);
    }

    [Fact]
    public async Task AClientThatGetsADocumentAgainInTimeStays()
    {
        host.IdleTimeout = TimeSpan.FromMilliseconds(300);
        var document = Attach("one", "a.txt")!;
        var client = host.Clients["txt"];
        await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        document.Dispose();
        await document.Completion.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        Assert.NotNull(Attach("two", "b.txt"));
        await Task.Delay(450, TestContext.Current.CancellationToken);

        Assert.Equal(LanguageClientState.Running, client.State);
        Assert.Equal(1, transports.Launches);
    }

    [Fact]
    public async Task AnUnavailableServerLeavesAnInertDocument()
    {
        definition.Launch = null;
        var document = Attach("one", "a.txt")!;
        var client = host.Clients["txt"];

        Assert.False(await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken));
        Assert.False(document.IsOpen);
        Assert.True(logger.Contains("is unavailable"));
        var hover = document.Apply(LanguageServices.PlainText).Hover!;
        var snapshot = new TextSnapshot(new StringTextBuffer("x"), 0);
        Assert.Null(await hover.GetHoverAsync(snapshot, 0, CancellationToken.None));
        document.NotifySaved();
        document.Dispose();
        await document.Completion.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ADefinitionThatLeavesTheCatalogShutsItsClientDownAndDetachesTheDocuments()
    {
        var other = new TestDefinition("other", ".oth");
        var registration = catalog.Register(other);
        var document = Attach("one", "a.oth")!;
        var client = host.Clients["other"];
        await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        await transports.Started[0].Server.WaitFor(LspMethods.DidOpen);
        Assert.True(document.IsOpen);

        registration.Dispose();
        await host.Settled;

        Assert.Equal(LanguageClientState.Stopped, client.State);
        Assert.False(host.Clients.ContainsKey("other"));
        Assert.False(document.IsOpen);
        Assert.Equal(0, client.DocumentCount);
        Assert.True(transports.Started[0].Server.Exited.IsCompleted);
    }

    [Fact]
    public async Task AReplacedDefinitionRestartsItsServerAndReopensTheDocuments()
    {
        var state = new TextEditorState("abc");
        var document = host.Attach(state, Path.Combine(Path.GetTempPath(), "a.txt"), "plaintext")!;
        documents.Add(document);
        var first = host.Clients["txt"];
        await first.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        catalog.Register(new TestDefinition("txt", ".txt"));
        await host.Settled;
        var second = host.Clients["txt"];
        await second.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        Assert.NotSame(first, second);
        Assert.Equal(LanguageClientState.Stopped, first.State);
        var reopened = await transports.Started[1].Server.WaitFor(LspMethods.DidOpen);
        Assert.Equal("abc", reopened.At("textDocument.text").GetString());
        state.ApplyEdits([new TextEdit(0, 0, "x")]);
        await transports.Started[1].Server.WaitFor(LspMethods.DidChange);
        Assert.Equal(1, second.DocumentCount);
    }

    [Fact]
    public async Task DisposingTheHostShutsEveryClientDown()
    {
        Attach("one", "a.txt");
        await host.Clients["txt"].WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        await host.DisposeAsync();
        await host.DisposeAsync();

        Assert.True(transports.Started[0].Server.Exited.IsCompleted);
        Assert.Empty(host.Clients);
        Assert.Null(host.Attach(new TextEditorState("x"), Path.Combine(Path.GetTempPath(), "c.txt"), "x"));
    }

    [Fact]
    public async Task WhatAServerAsksOfTheHostIsForwardedAndAnswered()
    {
        var shown = new TaskCompletionSource<ShowMessageParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new TaskCompletionSource<ServerProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.MessageShown += message => shown.TrySetResult(message);
        host.ProgressReported += step => progress.TrySetResult(step);
        Attach("one", "a.txt");
        var client = host.Clients["txt"];
        await client.WaitForSessionAsync(cancellation: TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        var server = transports.Started[0].Server;

        await server.NotifyAsync(LspMethods.ShowMessage, new JsonObject { ["type"] = 3, ["message"] = "hello" });
        await server.NotifyAsync(LspMethods.Progress, new JsonObject
        {
            ["token"] = 5,
            ["value"] = new JsonObject { ["kind"] = "begin", ["title"] = "Work" },
        });
        Assert.Equal("hello", (await shown.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken)).Message);
        Assert.Equal("5", (await progress.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken)).Token);

        var request = new JsonObject
        {
            ["type"] = 3,
            ["message"] = "q",
            ["actions"] = new JsonArray(new JsonObject { ["title"] = "Ok" }),
        };
        var unanswered = await server.RequestAsync(LspMethods.ShowMessageRequest, request.DeepClone());
        Assert.Equal(JsonValueKind.Null, unanswered.ValueKind);
        host.ShowMessageRequestHandler = static (asked, _) => Task.FromResult<MessageActionItem?>(asked.Actions![0]);
        var chosen = await server.RequestAsync(LspMethods.ShowMessageRequest, request.DeepClone());
        Assert.Equal("Ok", chosen.GetProperty("title").GetString());

        var edit = new JsonObject { ["edit"] = new JsonObject() };
        var refused = await server.RequestAsync(LspMethods.ApplyEdit, edit.DeepClone());
        Assert.False(refused.GetProperty("applied").GetBoolean());
        host.ApplyEditHandler = static (_, _) => Task.FromResult(new ApplyWorkspaceEditResult(true));
        var applied = await server.RequestAsync(LspMethods.ApplyEdit, edit.DeepClone());
        Assert.True(applied.GetProperty("applied").GetBoolean());
    }

    LspDocument? Attach(string text, string fileName)
    {
        var document = host.Attach(new TextEditorState(text), Path.Combine(Path.GetTempPath(), fileName), "plaintext");
        if (document is not null)
        {
            documents.Add(document);
        }
        return document;
    }
}
