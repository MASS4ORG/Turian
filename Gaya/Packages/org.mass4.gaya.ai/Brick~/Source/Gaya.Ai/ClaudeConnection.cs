namespace Gaya.Ai;

/// <summary>The control protocol of the Claude Code program over its stream of JSON lines.</summary>
sealed class ClaudeConnection(IAgentLines lines) : IAsyncDisposable
{
    readonly Dictionary<string, TaskCompletionSource<JsonObject>> pending = [];
    readonly CancellationTokenSource stop = new();
    Task reader = Task.CompletedTask;
    AgentException? failure;
    int nextId;
    bool ended;

    /// <summary>Every message that is not an answer to a request, on the reading loop.</summary>
    public Action<JsonObject> Received { get; set; } = static _ => { };

    /// <summary>The program ended on its own.</summary>
    public Action Ended { get; set; } = static () => { };

    public string ErrorTail => lines.ErrorTail;

    public void Start() => reader = Task.Run(ReadAsync);

    /// <summary>Sends a control request and returns the answer's content.</summary>
    public async Task<JsonObject> RequestAsync(JsonObject request, CancellationToken cancellation = default)
    {
        var completion = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        string id;
        lock (pending)
        {
            if (ended)
            {
                throw Closed();
            }

            id = $"r{++nextId}";
            pending[id] = completion;
        }

        try
        {
            try
            {
                await SendAsync(new JsonObject
                {
                    ["type"] = "control_request",
                    ["request_id"] = id,
                    ["request"] = request,
                }, cancellation).ConfigureAwait(false);
            }
            catch (AgentException) when (!cancellation.IsCancellationRequested)
            {
                // A program that already stopped reading explains itself in its output, which fails the request.
                await reader.WaitAsync(TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
            }

            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new AgentException("Claude Code did not answer.", ex);
        }
        finally
        {
            lock (pending)
            {
                pending.Remove(id);
            }
        }
    }

    public Task SendAsync(JsonObject message, CancellationToken cancellation = default) =>
        lines.WriteLineAsync(message.ToJsonString(), cancellation);

    public Task ReplyAsync(string requestId, JsonObject response) => SendAsync(new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response },
    });

    public Task RefuseAsync(string requestId, string error) => SendAsync(new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = error },
    });

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await lines.DisposeAsync().ConfigureAwait(false);
        await reader.ConfigureAwait(false);
        Finish();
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
        if (message.Str("type") == "control_response")
        {
            Answered(message.Obj("response"));
        }
        else if (message.Str("startup_failure_reason") is { } reason)
        {
            // A program that cannot continue a conversation says so in a result before it exits.
            var errors = string.Join(' ', message.Items("errors").Select(static error => error.ToString()));
            failure = new AgentException(errors.Length > 0 ? errors : "Claude Code did not start.")
            {
                SessionUnknown = reason == "resume_target_not_found",
            };
        }
        else
        {
            Received(message);
        }
    }

    void Answered(JsonObject? response)
    {
        TaskCompletionSource<JsonObject>? completion;
        lock (pending)
        {
            pending.Remove(response.Text("request_id"), out completion);
        }

        if (response.Str("subtype") == "success")
        {
            completion?.TrySetResult(response.Obj("response")?.DeepClone().AsObject() ?? []);
        }
        else
        {
            var error = response.Str("error") ?? "Claude Code refused the request.";
            completion?.TrySetException(new AgentException(error));
        }
    }

    AgentException Closed()
    {
        if (failure is not null)
        {
            return failure;
        }

        var tail = ErrorTail;
        return new AgentException(tail.Length > 0 ? $"Claude Code ended. {tail}" : "Claude Code ended.")
        {
            SessionUnknown = tail.Contains("No conversation found", StringComparison.OrdinalIgnoreCase),
        };
    }

    void Finish()
    {
        TaskCompletionSource<JsonObject>[] waiting;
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
