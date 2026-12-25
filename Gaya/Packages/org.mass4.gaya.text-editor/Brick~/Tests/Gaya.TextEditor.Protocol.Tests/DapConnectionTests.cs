namespace Gaya.TextEditor.Protocol.Tests;

public sealed class DapSession : IAsyncDisposable
{
    public Wire Wire { get; } = new();

    public List<string> Log { get; } = [];

    public DapConnection Connection { get; }

    public DapSession(Action<DapConnection>? register = null)
    {
        Connection = new DapConnection(Wire.RemoteToLocal, Wire.LocalToRemote, log: line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        register?.Invoke(Connection);
        Connection.Start();
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}

public sealed class DapConnectionTests
{
    [Fact]
    public async Task RequestsAreNumberedAndMatchedByRequestSeqInAnyOrder()
    {
        await using var session = new DapSession();
        var first = session.Connection.RequestAsync(DapCommands.Threads, cancellation: TestContext.Current.CancellationToken);
        var second = session.Connection.RequestAsync(DapCommands.Scopes, new DapScopesArguments(3), TestContext.Current.CancellationToken);
        var one = await session.Wire.ReceiveAsync();
        var two = await session.Wire.ReceiveAsync();
        Assert.Equal("request", one.GetProperty("type").GetString());
        Assert.Equal("threads", one.GetProperty("command").GetString());
        Assert.False(one.TryGetProperty("arguments", out _));
        Assert.Equal(3, two.GetProperty("arguments").GetProperty("frameId").GetInt32());
        var oneSeq = one.GetProperty("seq").GetInt32();
        var twoSeq = two.GetProperty("seq").GetInt32();
        Assert.True(twoSeq > oneSeq);
        await session.Wire.SendAsync($$$"""{"seq":1,"type":"response","request_seq":{{{twoSeq}}},"success":true,"command":"scopes","body":{"scopes":[]}}""");
        await session.Wire.SendAsync($$$"""{"seq":2,"type":"response","request_seq":{{{oneSeq}}},"success":true,"command":"threads","body":{"threads":[{"id":1,"name":"main"}]}}""");
        Assert.Empty((await second.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken)).GetProperty("scopes").EnumerateArray());
        Assert.Equal("main", (await first.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken)).GetProperty("threads")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task ATypedResponseReadsThroughTheContextAndAnAbsentBodyReadsAsEmpty()
    {
        await using var session = new DapSession();
        var stack = session.Connection.RequestAsync<DapStackTraceResponse>(DapCommands.StackTrace, new DapStackTraceArguments(1, 0, 20), TestContext.Current.CancellationToken);
        var sent = await session.Wire.ReceiveAsync();
        Assert.Equal(20, sent.GetProperty("arguments").GetProperty("levels").GetInt32());
        await session.Wire.SendAsync($$$"""
            {"seq":1,"type":"response","request_seq":{{{sent.GetProperty("seq")}}},"success":true,"command":"stackTrace","body":{"stackFrames":[{"id":1000,"name":"Main","source":{"path":"/a/Program.cs"},"line":12,"column":5}],"totalFrames":1}}
            """);
        var frame = Assert.Single((await stack.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken)).StackFrames);
        Assert.Equal("/a/Program.cs", frame.Source!.Path);
        Assert.Equal(12, frame.Line);

        var configured = session.Connection.RequestAsync(DapCommands.ConfigurationDone, cancellation: TestContext.Current.CancellationToken);
        var done = await session.Wire.ReceiveAsync();
        await session.Wire.SendAsync($$$"""{"seq":2,"type":"response","request_seq":{{{done.GetProperty("seq")}}},"success":true,"command":"configurationDone"}""");
        Assert.Equal(JsonValueKind.Object, (await configured.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken)).ValueKind);
    }

    [Fact]
    public async Task ALaunchRequestCarriesFreeFormArguments()
    {
        await using var session = new DapSession();
        var launch = new JsonObject { ["program"] = "/a/b.dll", ["args"] = new JsonArray("--x"), ["stopAtEntry"] = true };
        _ = session.Connection.RequestAsync(DapCommands.Launch, launch, TestContext.Current.CancellationToken);
        var sent = (await session.Wire.ReceiveAsync()).GetProperty("arguments");
        Assert.Equal("/a/b.dll", sent.GetProperty("program").GetString());
        Assert.True(sent.GetProperty("stopAtEntry").GetBoolean());
    }

    [Fact]
    public async Task AFailedResponseThrowsWithTheAdaptersWords()
    {
        await using var session = new DapSession();
        var withBody = session.Connection.RequestAsync(DapCommands.Evaluate, new DapEvaluateArguments("x"), TestContext.Current.CancellationToken);
        var seq = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Wire.SendAsync($$$"""
            {"seq":1,"type":"response","request_seq":{{{seq}}},"success":false,"command":"evaluate","message":"failed","body":{"error":{"id":2,"format":"x is not defined"} } }
            """);
        var error = await Assert.ThrowsAsync<DapException>(() => withBody);
        Assert.Equal("evaluate", error.Command);
        Assert.Contains("x is not defined", error.Message);
        Assert.NotNull(error.Body);

        var plain = session.Connection.RequestAsync(DapCommands.Next, new DapStepArguments(1), TestContext.Current.CancellationToken);
        var nextSeq = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Wire.SendAsync($$$"""{"seq":2,"type":"response","request_seq":{{{nextSeq}}},"success":false,"command":"next","message":"not stopped"}""");
        Assert.Contains("not stopped", (await Assert.ThrowsAsync<DapException>(() => plain)).Message);

        var bare = session.Connection.RequestAsync(DapCommands.Pause, new DapPauseArguments(1), TestContext.Current.CancellationToken);
        var bareSeq = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Wire.SendAsync($$$"""{"seq":3,"type":"response","request_seq":{{{bareSeq}}},"success":false}""");
        Assert.Contains("failed", (await Assert.ThrowsAsync<DapException>(() => bare)).Message);
    }

    [Fact]
    public async Task EventsGoToTheirTypedHandlerOrElseToTheFallback()
    {
        var stopped = new TaskCompletionSource<DapStoppedEvent>();
        var other = new TaskCompletionSource<(string Name, JsonElement Body)>();
        var raw = new TaskCompletionSource<JsonElement>();
        await using var session = new DapSession(connection =>
        {
            connection.OnEvent<DapStoppedEvent>(DapEventNames.Stopped, stopped.SetResult);
            connection.OnEvent(DapEventNames.Thread, raw.SetResult);
            connection.EventReceived += (name, body) => other.TrySetResult((name, body));
        });
        await session.Wire.SendAsync("""{"seq":1,"type":"event","event":"stopped","body":{"reason":"breakpoint","threadId":4,"hitBreakpointIds":[2]}}""");
        await session.Wire.SendAsync("""{"seq":2,"type":"event","event":"thread","body":{"reason":"started","threadId":5}}""");
        await session.Wire.SendAsync("""{"seq":3,"type":"event","event":"initialized"}""");
        var body = await stopped.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Equal("breakpoint", body.Reason);
        Assert.Equal(4, body.ThreadId);
        Assert.Equal(new[] { 2 }, body.HitBreakpointIds);
        Assert.Equal(5, (await raw.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken)).GetProperty("threadId").GetInt32());
        var (name, fallback) = await other.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Equal("initialized", name);
        Assert.Equal(JsonValueKind.Object, fallback.ValueKind);
    }

    [Fact]
    public async Task AReverseRequestIsAnsweredByItsHandler()
    {
        await using var session = new DapSession(static connection =>
            connection.OnRequest<DapRunInTerminalArguments>(DapCommands.RunInTerminal, static arguments =>
                Task.FromResult<object?>(new DapRunInTerminalResponse(ProcessId: arguments.Args.Count))));
        await session.Wire.SendAsync("""{"seq":9,"type":"request","command":"runInTerminal","arguments":{"args":["dotnet","app.dll"],"cwd":"/a"}}""");
        var response = await session.Wire.ReceiveAsync();
        Assert.Equal("response", response.GetProperty("type").GetString());
        Assert.Equal(9, response.GetProperty("request_seq").GetInt32());
        Assert.True(response.GetProperty("success").GetBoolean());
        Assert.Equal("runInTerminal", response.GetProperty("command").GetString());
        Assert.Equal(2, response.GetProperty("body").GetProperty("processId").GetInt32());
    }

    [Fact]
    public async Task AReverseRequestWithoutAHandlerOrWithAFailingOneAnswersUnsuccessfully()
    {
        await using var session = new DapSession(static connection =>
        {
            connection.OnRequest(DapCommands.StartDebugging, static _ => throw new InvalidOperationException("no sessions"));
            connection.OnRequest("odd", static _ => Task.FromResult<object?>(new Unregistered(1)));
        });
        await session.Wire.SendAsync("""{"seq":1,"type":"request","command":"mystery"}""");
        var unsupported = await session.Wire.ReceiveAsync();
        Assert.False(unsupported.GetProperty("success").GetBoolean());
        Assert.Contains("mystery", unsupported.GetProperty("message").GetString());
        await session.Wire.SendAsync("""{"seq":2,"type":"request","command":"startDebugging","arguments":{}}""");
        var failed = await session.Wire.ReceiveAsync();
        Assert.False(failed.GetProperty("success").GetBoolean());
        Assert.Equal("no sessions", failed.GetProperty("message").GetString());
        await session.Wire.SendAsync("""{"seq":3,"type":"request","command":"odd"}""");
        Assert.False((await session.Wire.ReceiveAsync()).GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task EveryMessageTakesTheNextSequenceNumber()
    {
        await using var session = new DapSession(static connection =>
            connection.OnRequest("ping", static _ => Task.FromResult<object?>(null)));
        _ = session.Connection.RequestAsync("one", cancellation: TestContext.Current.CancellationToken);
        var one = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Wire.SendAsync("""{"seq":1,"type":"request","command":"ping"}""");
        var response = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Connection.SendEventAsync(DapEventNames.Output, new DapOutputEvent("hi", "stdout"), TestContext.Current.CancellationToken);
        var sentEvent = await session.Wire.ReceiveAsync();
        Assert.Equal("output", sentEvent.GetProperty("event").GetString());
        Assert.Equal("hi", sentEvent.GetProperty("body").GetProperty("output").GetString());
        Assert.Equal(new[] { one + 1, one + 2 }, new[] { response, sentEvent.GetProperty("seq").GetInt32() });
    }

    [Fact]
    public async Task DisposalAndAClosedInputFailPendingRequests()
    {
        var closed = new TaskCompletionSource<Exception?>();
        var session = new DapSession(connection => connection.Closed += closed.SetResult);
        var pending = session.Connection.RequestAsync(DapCommands.Threads, cancellation: TestContext.Current.CancellationToken);
        await session.Wire.ReceiveAsync();
        session.Wire.CloseRemote();
        Assert.Null(await closed.Task.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken));
        Assert.Null(session.Connection.CloseReason);
        await Assert.ThrowsAsync<DapException>(() => pending);
        await Assert.ThrowsAsync<DapException>(() => session.Connection.RequestAsync(DapCommands.Threads, cancellation: TestContext.Current.CancellationToken));
        await session.DisposeAsync();

        var disposed = new DapSession();
        var waiting = disposed.Connection.RequestAsync(DapCommands.Threads, cancellation: TestContext.Current.CancellationToken);
        await disposed.Wire.ReceiveAsync();
        await disposed.DisposeAsync();
        await Assert.ThrowsAsync<DapException>(() => waiting);
        Assert.True(disposed.Connection.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ACancelledRequestStopsWaitingAndALateResponseIsIgnored()
    {
        await using var session = new DapSession();
        using var source = new CancellationTokenSource();
        var request = session.Connection.RequestAsync(DapCommands.Continue, new DapContinueArguments(1), source.Token);
        var seq = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await session.Wire.SendAsync($$$"""{"seq":1,"type":"response","request_seq":{{{seq}}},"success":true,"command":"continue","body":{}}""");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Connection.RequestAsync("x", null, source.Token));
    }

    [Fact]
    public async Task MalformedMessagesAreDroppedAndLogged()
    {
        await using var session = new DapSession();
        await session.Wire.SendAsync("{broken");
        await session.Wire.SendAsync("""{"seq":1,"type":"mystery"}""");
        await session.Wire.SendAsync("""{"seq":2,"type":"response","success":true}""");
        await session.Wire.SendAsync("""{"type":"request","command":"x"}""");
        var request = session.Connection.RequestAsync("after", cancellation: TestContext.Current.CancellationToken);
        var seq = (await session.Wire.ReceiveAsync()).GetProperty("seq").GetInt32();
        await session.Wire.SendAsync($$$"""{"seq":4,"type":"response","request_seq":{{{seq}}},"success":true,"command":"after"}""");
        await request.WaitAsync(Wire.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(4, session.Log.Count);
    }

    [Fact]
    public async Task ARequestWithAnUnregisteredTypeThrows()
    {
        await using var session = new DapSession();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Connection.RequestAsync("x", new Unregistered(1), TestContext.Current.CancellationToken));
    }
}
