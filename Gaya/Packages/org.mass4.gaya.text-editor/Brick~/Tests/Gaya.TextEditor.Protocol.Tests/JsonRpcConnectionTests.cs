namespace Gaya.TextEditor.Protocol.Tests;

public sealed record Unregistered(int A);

public sealed class RpcSession : IAsyncDisposable
{
    public Wire Wire { get; } = new();

    public List<string> Log { get; } = [];

    public JsonRpcConnection Connection { get; }

    public RpcSession(Action<JsonRpcConnection>? register = null, bool start = true)
    {
        Connection = new JsonRpcConnection(Wire.RemoteToLocal, Wire.LocalToRemote, log: line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        register?.Invoke(Connection);
        if (start)
        {
            Connection.Start();
        }
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}

public sealed class JsonRpcConnectionTests
{
    static Task<T> Soon<T>(Task<T> task) => task.WaitAsync(Wire.Patience);

    [Fact]
    public async Task ARequestGetsItsResultById()
    {
        await using var session = new RpcSession();
        var request = session.Connection.RequestAsync("test/echo", new JsonObject { ["x"] = 1 }, TestContext.Current.CancellationToken);
        var sent = await session.Wire.ReceiveAsync();
        Assert.Equal("2.0", sent.GetProperty("jsonrpc").GetString());
        Assert.Equal("test/echo", sent.GetProperty("method").GetString());
        Assert.Equal(1, sent.GetProperty("params").GetProperty("x").GetInt32());
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{sent.GetProperty("id")}}},"result":{"y":2}}""");
        Assert.Equal(2, (await Soon(request)).GetProperty("y").GetInt32());
    }

    [Fact]
    public async Task AnswersMayComeInAnyOrder()
    {
        await using var session = new RpcSession();
        var first = session.Connection.RequestAsync("a", cancellation: TestContext.Current.CancellationToken);
        var second = session.Connection.RequestAsync("b", cancellation: TestContext.Current.CancellationToken);
        var firstId = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        var secondId = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        Assert.NotEqual(firstId, secondId);
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{secondId}}},"result":"second"}""");
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{firstId}}},"result":"first"}""");
        Assert.Equal("first", (await Soon(first)).GetString());
        Assert.Equal("second", (await Soon(second)).GetString());
    }

    [Fact]
    public async Task ATypedRequestWritesAndReadsThroughTheContext()
    {
        await using var session = new RpcSession();
        var capabilities = ClientCapabilitiesBuilder.Standard().Build();
        var parameters = new InitializeParams(null, new ClientInfo("Gaya"), "en", null, "file:///work", null, capabilities);
        var request = session.Connection.RequestAsync<InitializeResult>(LspMethods.Initialize, parameters, TestContext.Current.CancellationToken);
        var sent = await session.Wire.ReceiveAsync();
        var written = sent.GetProperty("params");
        Assert.Equal(JsonValueKind.Null, written.GetProperty("processId").ValueKind);
        Assert.Equal("file:///work", written.GetProperty("rootUri").GetString());
        Assert.True(written.GetProperty("capabilities").GetProperty("textDocument").TryGetProperty("hover", out _));
        await session.Wire.SendAsync($$$"""
            {"jsonrpc":"2.0","id":{{{sent.GetProperty("id")}}},"result":{"capabilities":{"hoverProvider":true,"textDocumentSync":2},"serverInfo":{"name":"fake"} } }
            """);
        var result = await Soon(request);
        Assert.True(ServerCapabilities.IsEnabled(result.Capabilities.HoverProvider));
        Assert.Equal(TextDocumentSyncKind.Incremental, result.Capabilities.SyncKind);
        Assert.Equal("fake", result.ServerInfo!.Name);
    }

    [Fact]
    public async Task AnErrorResponseThrowsWithCodeMessageAndData()
    {
        await using var session = new RpcSession();
        var request = session.Connection.RequestAsync("test/fail", cancellation: TestContext.Current.CancellationToken);
        var id = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":-32801,"message":"stale","data":{"v":3} } }""");
        var error = await Assert.ThrowsAsync<JsonRpcException>(() => request);
        Assert.Equal(JsonRpcErrorCodes.ContentModified, error.Code);
        Assert.Equal("stale", error.Message);
        Assert.Equal(3, error.ErrorData!.Value.GetProperty("v").GetInt32());
    }

    [Fact]
    public async Task AnErrorWithoutACodeIsUnknown()
    {
        await using var session = new RpcSession();
        var request = session.Connection.RequestAsync("test/fail", cancellation: TestContext.Current.CancellationToken);
        var id = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{}}""");
        var error = await Assert.ThrowsAsync<JsonRpcException>(() => request);
        Assert.Equal(JsonRpcErrorCodes.UnknownErrorCode, error.Code);
        Assert.Null(error.ErrorData);
    }

    [Fact]
    public async Task CancellingSendsCancelRequestAndAbandonsTheAnswer()
    {
        await using var session = new RpcSession();
        using var source = new CancellationTokenSource();
        var request = session.Connection.RequestAsync("test/slow", null, source.Token);
        var id = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        var cancel = await session.Wire.ReceiveAsync();
        Assert.Equal("$/cancelRequest", cancel.GetProperty("method").GetString());
        Assert.False(cancel.TryGetProperty("id", out _));
        Assert.Equal(id, cancel.GetProperty("params").GetProperty("id").GetInt32());
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":"late"}""");
        var next = session.Connection.RequestAsync("test/next", cancellation: TestContext.Current.CancellationToken);
        var nextId = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{nextId}}},"result":1}""");
        Assert.Equal(1, (await Soon(next)).GetInt32());
    }

    [Fact]
    public async Task ATokenCancelledBeforehandSendsNothing()
    {
        await using var session = new RpcSession();
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Connection.RequestAsync("test/never", null, source.Token));
        var next = session.Connection.RequestAsync("test/first", cancellation: TestContext.Current.CancellationToken);
        Assert.Equal("test/first", (await session.Wire.ReceiveAsync()).GetProperty("method").GetString());
        await session.DisposeAsync();
        await Assert.ThrowsAsync<JsonRpcException>(() => next);
    }

    [Fact]
    public async Task ARequestForAnUnknownMethodGetsMethodNotFoundWithTheSameId()
    {
        await using var session = new RpcSession();
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":"abc","method":"no/such","params":{}}""");
        var answer = await session.Wire.ReceiveAsync();
        Assert.Equal("abc", answer.GetProperty("id").GetString());
        Assert.Equal(JsonRpcErrorCodes.MethodNotFound, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(answer.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task ARequestHandlerAnswersWithItsResult()
    {
        await using var session = new RpcSession(static connection =>
        {
            connection.OnRequest(LspMethods.Configuration, static (JsonElement parameters, CancellationToken _) =>
                Task.FromResult<object?>(new JsonArray(parameters.GetProperty("items").GetArrayLength())));
            connection.OnRequest<ApplyWorkspaceEditParams>(LspMethods.ApplyEdit, static (parameters, _) =>
                Task.FromResult<object?>(new ApplyWorkspaceEditResult(parameters.Edit.Ordered().Count == 1)));
            connection.OnRequest("test/nothing", static (_, _) => Task.FromResult<object?>(null));
        });
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":7,"method":"workspace/configuration","params":{"items":[{},{}]}}""");
        var configuration = await session.Wire.ReceiveAsync();
        Assert.Equal(7, configuration.GetProperty("id").GetInt32());
        Assert.Equal(2, configuration.GetProperty("result")[0].GetInt32());
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":8,"method":"workspace/applyEdit","params":{"edit":{"changes":{"file:///a":[]}}}}""");
        Assert.True((await session.Wire.ReceiveAsync()).GetProperty("result").GetProperty("applied").GetBoolean());
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"test/nothing"}""");
        Assert.Equal(JsonValueKind.Null, (await session.Wire.ReceiveAsync()).GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task AHandlerMayFailWithItsOwnErrorOrAnInternalOne()
    {
        await using var session = new RpcSession(static connection =>
        {
            connection.OnRequest("test/refuse", static (_, _) =>
                throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "not now", JsonDocument.Parse("""{"why":"busy"}""").RootElement));
            connection.OnRequest("test/crash", static (_, _) => throw new InvalidOperationException("boom"));
            connection.OnRequest<ConfigurationParams>(LspMethods.Configuration, static (_, _) => Task.FromResult<object?>(null));
        });
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test/refuse"}""");
        var refused = (await session.Wire.ReceiveAsync()).GetProperty("error");
        Assert.Equal(JsonRpcErrorCodes.RequestFailed, refused.GetProperty("code").GetInt32());
        Assert.Equal("busy", refused.GetProperty("data").GetProperty("why").GetString());
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test/crash"}""");
        var crashed = (await session.Wire.ReceiveAsync()).GetProperty("error");
        Assert.Equal(JsonRpcErrorCodes.InternalError, crashed.GetProperty("code").GetInt32());
        Assert.Equal("boom", crashed.GetProperty("message").GetString());
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"workspace/configuration","params":{"items":5}}""");
        Assert.Equal(JsonRpcErrorCodes.InvalidParams, (await session.Wire.ReceiveAsync()).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task AResultThatCannotBeWrittenAnswersWithAnInternalError()
    {
        await using var session = new RpcSession(static connection =>
            connection.OnRequest("test/odd", static (_, _) => Task.FromResult<object?>(new Unregistered(1))));
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":4,"method":"test/odd"}""");
        var answer = await session.Wire.ReceiveAsync();
        Assert.Equal(4, answer.GetProperty("id").GetInt32());
        Assert.Equal(JsonRpcErrorCodes.InternalError, answer.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task TheOtherEndMayCancelARequestItMade()
    {
        var started = new TaskCompletionSource();
        await using var session = new RpcSession(connection =>
            connection.OnRequest("test/wait", async (_, cancellation) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, cancellation);
                return null;
            }));
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":11,"method":"test/wait"}""");
        await started.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":11}}""");
        var answer = await session.Wire.ReceiveAsync();
        Assert.Equal(11, answer.GetProperty("id").GetInt32());
        Assert.Equal(JsonRpcErrorCodes.RequestCancelled, answer.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task NotificationsReachTheirHandlerInArrivalOrder()
    {
        var seen = new List<int>();
        var done = new TaskCompletionSource();
        await using var session = new RpcSession(connection =>
        {
            connection.OnNotification("test/n", parameters => seen.Add(parameters.GetProperty("i").GetInt32()));
            connection.OnNotification("test/done", _ => done.SetResult());
        });
        for (var i = 0; i < 200; i++)
        {
            await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","method":"test/n","params":{"i":{{{i}}}}}""");
        }
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","method":"test/done"}""");
        await done.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(0, 200), seen);
    }

    [Fact]
    public async Task ATypedNotificationIsReadThroughTheContext()
    {
        var received = new TaskCompletionSource<PublishDiagnosticsParams>();
        await using var session = new RpcSession(connection =>
            connection.OnNotification<PublishDiagnosticsParams>(LspMethods.PublishDiagnostics, received.SetResult));
        await session.Wire.SendAsync("""
            {"jsonrpc":"2.0","method":"textDocument/publishDiagnostics","params":{"uri":"file:///a.cs","diagnostics":[{"range":{"start":{"line":1,"character":2},"end":{"line":1,"character":5}},"severity":1,"code":"CS1002","message":"; expected"}]}}
            """);
        var diagnostics = await received.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("CS1002", diagnostic.CodeText);
        Assert.Equal(5, diagnostic.Range.End.Character);
    }

    [Fact]
    public async Task UnknownNotificationsAndFailingHandlersDoNotStopTheLoop()
    {
        var reached = new TaskCompletionSource();
        await using var session = new RpcSession(connection =>
        {
            connection.OnNotification("test/fails", _ => throw new InvalidOperationException("handler broke"));
            connection.OnNotification("test/ok", _ => reached.SetResult());
        });
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","method":"nobody/listens"}""");
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","method":"test/fails"}""");
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","method":"test/ok"}""");
        await reached.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Contains(session.Log, line => line.Contains("handler broke"));
    }

    [Fact]
    public async Task ANotificationHasNoId()
    {
        await using var session = new RpcSession();
        await session.Connection.NotifyAsync(LspMethods.Initialized, new JsonObject(), TestContext.Current.CancellationToken);
        var sent = await session.Wire.ReceiveAsync();
        Assert.Equal("initialized", sent.GetProperty("method").GetString());
        Assert.False(sent.TryGetProperty("id", out _));
        await session.Connection.NotifyAsync(LspMethods.Exit, cancellation: TestContext.Current.CancellationToken);
        Assert.False((await session.Wire.ReceiveAsync()).TryGetProperty("params", out _));
    }

    [Fact]
    public async Task DisposalFailsPendingRequestsAndLaterOnes()
    {
        var session = new RpcSession();
        var pending = session.Connection.RequestAsync("test/pending", cancellation: TestContext.Current.CancellationToken);
        await session.Wire.ReceiveAsync();
        await session.DisposeAsync();
        var error = await Assert.ThrowsAsync<JsonRpcException>(() => pending);
        Assert.Equal(JsonRpcErrorCodes.ConnectionClosed, error.Code);
        Assert.True(session.Connection.Completion.IsCompletedSuccessfully);
        Assert.Null(session.Connection.CloseReason);
        var later = await Assert.ThrowsAsync<JsonRpcException>(() => session.Connection.RequestAsync("test/after", cancellation: TestContext.Current.CancellationToken));
        Assert.Equal(JsonRpcErrorCodes.ConnectionClosed, later.Code);
    }

    [Fact]
    public async Task TheOtherEndClosingCompletesTheConnectionAndRaisesClosed()
    {
        var closed = new TaskCompletionSource<Exception?>();
        await using var session = new RpcSession(connection => connection.Closed += closed.SetResult);
        var pending = session.Connection.RequestAsync("test/pending", cancellation: TestContext.Current.CancellationToken);
        await session.Wire.ReceiveAsync();
        session.Wire.CloseRemote();
        Assert.Null(await closed.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
        await session.Connection.Completion.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<JsonRpcException>(() => pending);
    }

    [Fact]
    public async Task ABrokenHeaderEndsTheConversationWithItsReason()
    {
        var closed = new TaskCompletionSource<Exception?>();
        await using var session = new RpcSession(connection => connection.Closed += closed.SetResult);
        await session.Wire.RemoteToLocal.WriteAsync("Garbage: yes\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
        Assert.IsType<InvalidDataException>(await closed.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
        Assert.IsType<InvalidDataException>(session.Connection.CloseReason);
    }

    [Fact]
    public async Task MessagesThatDoNotReadAreDroppedAndLogged()
    {
        await using var session = new RpcSession();
        await session.Wire.SendAsync("{not json");
        await session.Wire.SendAsync("[1,2]");
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":404,"result":1}""");
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":"str","result":1}""");
        var next = session.Connection.RequestAsync("test/after", cancellation: TestContext.Current.CancellationToken);
        var id = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}}}""");
        Assert.Equal(JsonValueKind.Null, (await Soon(next)).ValueKind);
        Assert.True(session.Log.Count >= 3);
    }

    [Fact]
    public async Task ARequestWithAnUnregisteredTypeThrowsAndLeavesTheConnectionUsable()
    {
        await using var session = new RpcSession();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Connection.RequestAsync("test/odd", new Unregistered(1), TestContext.Current.CancellationToken));
        var next = session.Connection.RequestAsync("test/fine", cancellation: TestContext.Current.CancellationToken);
        var sent = await session.Wire.ReceiveAsync();
        Assert.Equal("test/fine", sent.GetProperty("method").GetString());
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{sent.GetProperty("id")}}},"result":true}""");
        Assert.True((await Soon(next)).GetBoolean());
    }

    [Fact]
    public async Task AResultMayBeReadAsANode()
    {
        await using var session = new RpcSession();
        var request = session.Connection.RequestAsync<JsonNode>("test/node", cancellation: TestContext.Current.CancellationToken);
        var id = (await session.Wire.ReceiveAsync()).GetProperty("id").GetInt32();
        await session.Wire.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":{"k":"v"}}""");
        Assert.Equal("v", (await Soon(request))!["k"]!.GetValue<string>());
    }

    [Fact]
    public async Task ClosingTheConnectionCancelsTheHandlersInFlight()
    {
        var started = new TaskCompletionSource<CancellationToken>();
        await using var session = new RpcSession(connection =>
            connection.OnRequest("test/wait", async (_, cancellation) =>
            {
                started.SetResult(cancellation);
                await Task.Delay(Timeout.Infinite, cancellation);
                return null;
            }));
        await session.Wire.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test/wait"}""");
        var token = await started.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        session.Wire.CloseRemote();
        await session.Connection.Completion.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task AConnectionStartsOnlyOnce()
    {
        await using var session = new RpcSession();
        Assert.Throws<InvalidOperationException>(session.Connection.Start);
    }

    [Fact]
    public async Task DisposingAConnectionThatNeverStartedClosesIt()
    {
        var session = new RpcSession(start: false);
        await session.DisposeAsync();
        Assert.True(session.Connection.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ARequestOnAClosedOutputFailsAsClosed()
    {
        var session = new RpcSession();
        session.Wire.LocalToRemote.Complete();
        var error = await Assert.ThrowsAsync<JsonRpcException>(() => session.Connection.RequestAsync("test/dead", cancellation: TestContext.Current.CancellationToken));
        Assert.Equal(JsonRpcErrorCodes.ConnectionClosed, error.Code);
        await session.DisposeAsync();
    }
}
