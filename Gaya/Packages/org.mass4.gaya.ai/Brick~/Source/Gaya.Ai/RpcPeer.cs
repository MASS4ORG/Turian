namespace Gaya.Ai;

/// <summary>An error object a JSON-RPC agent answered with.</summary>
sealed class RpcError(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>A JSON-RPC peer over lines, with or without the <c>jsonrpc</c> member.</summary>
sealed class RpcPeer(IAgentLines lines, bool versioned) : IAsyncDisposable
{
    readonly Dictionary<long, TaskCompletionSource<JsonNode?>> pending = [];
    readonly CancellationTokenSource stop = new();
    Task reader = Task.CompletedTask;
    long nextId;
    bool ended;

    /// <summary>A notification, raised on the reading loop in the order of the lines.</summary>
    public Action<string, JsonObject> Notified { get; set; } = static (_, _) => { };

    /// <summary>A request of the agent: returns false when unknown, else answers through the last argument.</summary>
    public Func<string, JsonObject, JsonNode, Func<JsonNode?, Task>, bool> Requested { get; set; } =
        static (_, _, _, _) => false;

    /// <summary>The output ended; pending requests have failed.</summary>
    public Action Ended { get; set; } = static () => { };

    public string ErrorTail => lines.ErrorTail;

    public void Start() => reader = Task.Run(ReadAsync);

    public async Task<JsonNode?> CallAsync(string method, JsonObject? parameters,
        CancellationToken cancellation = default)
    {
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (pending)
        {
            if (ended)
            {
                throw Closed();
            }

            id = ++nextId;
            pending[id] = completion;
        }

        try
        {
            await SendAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters }, cancellation)
                .ConfigureAwait(false);
            return await completion.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            lock (pending)
            {
                pending.Remove(id);
            }
        }
    }

    public Task NotifyAsync(string method, JsonObject? parameters = null, CancellationToken cancellation = default)
    {
        var message = new JsonObject { ["method"] = method };
        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return SendAsync(message, cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await lines.DisposeAsync().ConfigureAwait(false);
        await reader.ConfigureAwait(false);
        Finish();
    }

    Task SendAsync(JsonObject message, CancellationToken cancellation)
    {
        if (versioned)
        {
            message["jsonrpc"] = "2.0";
        }

        return lines.WriteLineAsync(message.ToJsonString(), cancellation);
    }

    async Task ReadAsync()
    {
        try
        {
            while (await lines.ReadLineAsync(stop.Token).ConfigureAwait(false) is { } line)
            {
                if (Json.Parse(line) is { } message)
                {
                    Handle(message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Finish();
        if (!stop.IsCancellationRequested)
        {
            Ended();
        }
    }

    void Handle(JsonObject message)
    {
        if (message.Str("method") is { } method)
        {
            Asked(method, message.Obj("params") ?? [], message["id"]);
        }
        else
        {
            Answered(message);
        }
    }

    // A notification, or a request that must be answered.
    void Asked(string method, JsonObject parameters, JsonNode? id)
    {
        if (id is null)
        {
            Notified(method, parameters);
        }
        else if (!Requested(method, parameters, id, result => ReplyAsync(id, "result", result)))
        {
            _ = ReplyAsync(id, "error", new JsonObject { ["code"] = -32601, ["message"] = "Method not found" });
        }
    }

    void Answered(JsonObject message)
    {
        TaskCompletionSource<JsonNode?>? completion;
        lock (pending)
        {
            pending.Remove(message.Long("id"), out completion);
        }

        if (message.Obj("error") is { } error)
        {
            completion?.TrySetException(Refusal(error));
        }
        else
        {
            completion?.TrySetResult(message["result"]?.DeepClone());
        }
    }

    static RpcError Refusal(JsonObject error)
    {
        var data = error.Obj("data")?.Str("message") ?? error.Str("data");
        var text = error.Str("message") ?? "The agent refused the request.";
        return new RpcError((int)error.Long("code"), data is null ? text : $"{text}: {data}");
    }

    async Task ReplyAsync(JsonNode id, string member, JsonNode? value)
    {
        try
        {
            await SendAsync(new JsonObject { ["id"] = id.DeepClone(), [member] = value }, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (AgentException)
        {
            // The agent is gone; the reading loop reports that.
        }
    }

    AgentException Closed() => new(ErrorTail is { Length: > 0 } tail
        ? $"The agent ended. {tail}"
        : "The agent ended.");

    void Finish()
    {
        TaskCompletionSource<JsonNode?>[] waiting;
        lock (pending)
        {
            ended = true;
            waiting = [.. pending.Values];
            pending.Clear();
        }

        foreach (var completion in waiting)
        {
            completion.TrySetException(Closed());
        }
    }
}
