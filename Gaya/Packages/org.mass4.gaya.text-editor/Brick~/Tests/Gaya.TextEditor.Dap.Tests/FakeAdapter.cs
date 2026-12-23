namespace Gaya.TextEditor.Dap.Tests;

/// <summary>What a fake adapter's handler throws to answer a request with a failure.</summary>
public sealed class FakeFailure(string message) : Exception(message);

/// <summary>A request the fake adapter received.</summary>
public sealed record ReceivedRequest(int Seq, string Command, JsonElement Arguments);

/// <summary>A scripted debug adapter behind the real message framing: it answers each request with what a handler returns (raw
/// JSON text, any object, or null for no body), runs a hook after the answer, and can push events and reverse requests.</summary>
public sealed class FakeAdapter : IDebugAdapterTransport
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    readonly PipeStream toClient = new();
    readonly PipeStream fromClient = new();
    readonly MessageFraming framing;
    readonly Lock gate = new();
    readonly List<ReceivedRequest> requests = [];
    readonly Dictionary<string, Func<JsonElement, Task<object?>>> handlers = [];
    readonly Dictionary<string, Func<Task>> afterHooks = [];
    readonly Dictionary<int, TaskCompletionSource<JsonElement>> answers = [];
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource configurationDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int seq;
    int disposals;

    public FakeAdapter()
    {
        framing = new MessageFraming(fromClient, toClient);
        _ = Task.Run(ServeAsync);
    }

    public Stream Input => toClient;

    public Stream Output => fromClient;

    public Task Exited => exited.Task;

    /// <summary>How many times the session disposed this adapter, which kills a real one.</summary>
    public int Disposals => Volatile.Read(ref disposals);

    /// <summary>The commands received so far, in order.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (gate)
            {
                return [.. requests.Select(static request => request.Command)];
            }
        }
    }

    /// <summary>The requests of one command received so far.</summary>
    public IReadOnlyList<ReceivedRequest> RequestsOf(string command)
    {
        lock (gate)
        {
            return [.. requests.Where(request => request.Command == command)];
        }
    }

    /// <summary>An adapter that answers like a well-behaved one.</summary>
    /// <param name="configurationDoneSupported">Whether it offers <c>configurationDone</c> (the launch then answers after it).</param>
    /// <param name="terminateSupported">Whether it offers <c>terminate</c>.</param>
    /// <param name="sendInitialized">Whether it sends <c>initialized</c> right after answering <c>initialize</c>.</param>
    /// <param name="extraCapabilities">Further members for the capabilities object, as JSON without braces.</param>
    public static FakeAdapter Create(
        bool configurationDoneSupported = true,
        bool terminateSupported = true,
        bool sendInitialized = true,
        string? extraCapabilities = null)
    {
        var adapter = new FakeAdapter();
        var capabilities = new StringBuilder("{");
        capabilities.Append($"\"supportsConfigurationDoneRequest\":{Json(configurationDoneSupported)},");
        capabilities.Append($"\"supportsTerminateRequest\":{Json(terminateSupported)},");
        capabilities.Append("\"supportsConditionalBreakpoints\":true,\"supportsHitConditionalBreakpoints\":true");
        capabilities.Append(extraCapabilities is null ? "}" : "," + extraCapabilities + "}");
        adapter.On(
            "initialize",
            _ => Task.FromResult<object?>(capabilities.ToString()),
            sendInitialized ? () => adapter.SendEventAsync("initialized") : null);
        adapter.On("configurationDone", _ =>
        {
            adapter.configurationDone.TrySetResult();
            return Task.FromResult<object?>(null);
        });
        foreach (var start in new[] { "launch", "attach" })
        {
            adapter.On(start, async _ =>
            {
                if (configurationDoneSupported)
                {
                    await adapter.configurationDone.Task;
                }
                return null;
            });
        }
        var nextId = 0;
        adapter.On("setBreakpoints", arguments =>
        {
            var breakpoints = arguments.GetProperty("breakpoints").EnumerateArray()
                .Select(b => $$"""{"id":{{++nextId}},"verified":true,"line":{{b.GetProperty("line").GetInt32()}}}""");
            return Task.FromResult<object?>($$"""{"breakpoints":[{{string.Join(",", breakpoints)}}]}""");
        });
        adapter.On("setExceptionBreakpoints", _ => Task.FromResult<object?>(null));
        adapter.On("threads", _ => Task.FromResult<object?>("""{"threads":[{"id":1,"name":"main"}]}"""));
        foreach (var command in new[] { "continue", "next", "stepIn", "stepOut", "pause" })
        {
            adapter.On(command, _ => Task.FromResult<object?>("{}"));
        }
        adapter.On("terminate", _ => Task.FromResult<object?>(null), () => adapter.SendEventAsync("terminated"));
        adapter.On("disconnect", _ => Task.FromResult<object?>(null));
        return adapter;
    }

    /// <summary>Answers requests of a command with what the handler returns; it replaces any earlier handler.</summary>
    public void On(string command, Func<JsonElement, Task<object?>> handler, Func<Task>? after = null)
    {
        lock (gate)
        {
            handlers[command] = handler;
            if (after is null)
            {
                afterHooks.Remove(command);
            }
            else
            {
                afterHooks[command] = after;
            }
        }
    }

    /// <summary>Answers requests of a command with a fixed body (raw JSON).</summary>
    public void Reply(string command, string? bodyJson) => On(command, _ => Task.FromResult<object?>(bodyJson));

    /// <summary>Never answers requests of a command.</summary>
    public void Ignore(string command) => On(command, static _ => new TaskCompletionSource<object?>().Task);

    /// <summary>Pushes an event, its body given as JSON.</summary>
    public async Task SendEventAsync(string name, string? bodyJson = null)
    {
        var message = new JsonObject
        {
            ["seq"] = Interlocked.Increment(ref seq),
            ["type"] = "event",
            ["event"] = name,
        };
        if (bodyJson is not null)
        {
            message["body"] = JsonNode.Parse(bodyJson);
        }
        await Write(message);
    }

    /// <summary>Asks the client something and returns its answer message.</summary>
    public async Task<JsonElement> SendRequestAsync(string command, string? argumentsJson = null)
    {
        var id = Interlocked.Increment(ref seq);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            answers[id] = answer;
        }
        var message = new JsonObject { ["seq"] = id, ["type"] = "request", ["command"] = command };
        if (argumentsJson is not null)
        {
            message["arguments"] = JsonNode.Parse(argumentsJson);
        }
        await Write(message);
        return await answer.Task.WaitAsync(Patience);
    }

    /// <summary>Waits until the adapter has received <paramref name="count"/> requests of a command.</summary>
    public async Task<IReadOnlyList<ReceivedRequest>> WaitForAsync(string command, int count = 1)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            var found = RequestsOf(command);
            if (found.Count >= count)
            {
                return found;
            }
            Assert.True(DateTime.UtcNow < deadline, $"The adapter never received {count} x {command}; got [{string.Join(", ", Commands)}]");
            await Task.Delay(5);
        }
    }

    /// <summary>Ends the adapter as a crash does: the client's reads end and the process is gone.</summary>
    public void Crash()
    {
        toClient.Complete();
        exited.TrySetResult();
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref disposals);
        toClient.Complete();
        fromClient.Complete();
        exited.TrySetResult();
        return ValueTask.CompletedTask;
    }

    static string Json(bool value) => value ? "true" : "false";

    async Task ServeAsync()
    {
        try
        {
            while (await framing.ReadAsync() is { } body)
            {
                var message = JsonDocument.Parse(body).RootElement;
                var type = message.GetProperty("type").GetString();
                if (type == "response")
                {
                    Complete(message);
                }
                else if (type == "request")
                {
                    var request = new ReceivedRequest(
                        message.GetProperty("seq").GetInt32(),
                        message.GetProperty("command").GetString()!,
                        message.TryGetProperty("arguments", out var arguments) ? arguments.Clone() : default);
                    lock (gate)
                    {
                        requests.Add(request);
                    }
                    _ = AnswerAsync(request);
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    void Complete(JsonElement message)
    {
        TaskCompletionSource<JsonElement>? answer;
        lock (gate)
        {
            answers.Remove(message.GetProperty("request_seq").GetInt32(), out answer);
        }
        answer?.TrySetResult(message.Clone());
    }

    async Task AnswerAsync(ReceivedRequest request)
    {
        Func<JsonElement, Task<object?>>? handler;
        Func<Task>? after;
        lock (gate)
        {
            handlers.TryGetValue(request.Command, out handler);
            afterHooks.TryGetValue(request.Command, out after);
        }
        var response = new JsonObject
        {
            ["seq"] = Interlocked.Increment(ref seq),
            ["type"] = "response",
            ["request_seq"] = request.Seq,
            ["command"] = request.Command,
        };
        try
        {
            var body = handler is null
                ? throw new FakeFailure($"Unsupported request {request.Command}")
                : await handler(request.Arguments);
            response["success"] = true;
            if (body is not null)
            {
                response["body"] = body is string text ? JsonNode.Parse(text) : JsonSerializer.SerializeToNode(body);
            }
        }
        catch (FakeFailure failure)
        {
            response["success"] = false;
            response["message"] = failure.Message;
        }
        await Write(response);
        if (after is not null)
        {
            await after();
        }
    }

    async Task Write(JsonObject message)
    {
        try
        {
            await framing.WriteAsync(Encoding.UTF8.GetBytes(message.ToJsonString()));
        }
        catch (IOException)
        {
            // The client is gone.
        }
    }
}
