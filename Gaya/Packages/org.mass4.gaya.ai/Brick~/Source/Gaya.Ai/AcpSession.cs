namespace Gaya.Ai;

/// <summary>One session of an agent speaking the Agent Client Protocol.</summary>
sealed class AcpSession : AgentSession
{
    static readonly Dictionary<string, string> ImageTypes = new()
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
    };

    readonly RpcPeer peer;
    readonly AcpConfig config = new();
    readonly AcpUpdates updates;
    string session = string.Empty;
    bool images;
    volatile bool replaying;
    volatile bool busy;
    volatile Task turn = Task.CompletedTask;

    public AcpSession(RpcPeer peer)
    {
        this.peer = peer;
        updates = new(config) { Emit = Emit };
        peer.Notified = (method, parameters) =>
        {
            if (method == "session/update" && !replaying)
            {
                updates.Handle(parameters.Obj("update"));
            }
        };
        peer.Requested = Request;
        peer.Ended = Lost;
    }

    public async Task StartAsync(JsonObject capabilities, string folder, string? sessionId, AgentChoices choices,
        CancellationToken cancellation)
    {
        images = capabilities.Obj("promptCapabilities").Flag("image");
        var parameters = new JsonObject { ["cwd"] = folder, ["mcpServers"] = new JsonArray() };
        var method = "session/new";
        if (sessionId is not null)
        {
            parameters["sessionId"] = sessionId;
            method = capabilities.Obj("sessionCapabilities").At("resume") is not null ? "session/resume"
                : capabilities.Flag("loadSession") ? "session/load"
                : throw new AgentException("The agent cannot continue conversations.") { SessionUnknown = true };
        }

        replaying = method == "session/load";
        JsonNode? reply;
        try
        {
            reply = await peer.CallAsync(method, parameters, cancellation).ConfigureAwait(false);
        }
        catch (RpcError ex) when (ex.Code != AcpProvider.AuthRequired && sessionId is not null)
        {
            throw new AgentException(ex.Message, ex) { SessionUnknown = true };
        }
        finally
        {
            replaying = false;
        }

        session = sessionId ?? reply.Str("sessionId") ?? throw new AgentException("The agent named no session.");
        updates.Resumed = sessionId is not null;
        config.Read(reply);
        Emit(new SessionStarted(session));
        try
        {
            await ApplyAsync(choices, cancellation).ConfigureAwait(false);
        }
        catch (AgentException ex)
        {
            // A stored choice the agent no longer offers must not keep the conversation from starting.
            Emit(new NoticeAdded(ex.Message, true));
        }

        Emit(new ChoicesChanged(config.Current));
    }

    public override async Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default)
    {
        var content = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = prompt.Text });
        foreach (var file in prompt.Files)
        {
            if (images && ImageTypes.TryGetValue(Path.GetExtension(file).ToLowerInvariant(), out var type)
                && File.Exists(file))
            {
                content.Add((JsonNode)new JsonObject
                {
                    ["type"] = "image",
                    ["mimeType"] = type,
                    ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(file, cancellation)
                        .ConfigureAwait(false)),
                });
            }
            else
            {
                content.Add((JsonNode)new JsonObject
                {
                    ["type"] = "resource_link",
                    ["uri"] = new Uri(file).AbsoluteUri,
                    ["name"] = Path.GetFileName(file),
                });
            }
        }

        busy = true;
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        turn = told.Task;
        _ = TurnAsync(new JsonObject { ["sessionId"] = session, ["prompt"] = content }, told);
    }

    public override async Task InterruptAsync(CancellationToken cancellation = default)
    {
        if (!busy)
        {
            return;
        }

        await peer.NotifyAsync("session/cancel", new JsonObject { ["sessionId"] = session }, cancellation)
            .ConfigureAwait(false);
        CloseApprovals();
    }

    public override async Task ConfigureAsync(AgentChoices choices, CancellationToken cancellation = default)
    {
        await ApplyAsync(choices, cancellation).ConfigureAwait(false);
        Emit(new ChoicesChanged(config.Current));
    }

    public override async ValueTask DisposeAsync()
    {
        CloseApprovals();
        await peer.DisposeAsync().ConfigureAwait(false);
        Complete();
    }

    async Task ApplyAsync(AgentChoices choices, CancellationToken cancellation)
    {
        try
        {
            // The model goes first: it decides which efforts there are.
            await SetAsync("model", choices.Model, cancellation).ConfigureAwait(false);
            await SetAsync("thought_level", choices.Effort, cancellation).ConfigureAwait(false);
            if (config.OptionId("mode") is not null)
            {
                await SetAsync("mode", choices.Mode, cancellation).ConfigureAwait(false);
            }
            else if (choices.Mode is { } mode && mode != config.Current.Mode)
            {
                await peer.CallAsync("session/set_mode",
                    new JsonObject { ["sessionId"] = session, ["modeId"] = mode }, cancellation).ConfigureAwait(false);
                config.SetCurrentMode(mode);
            }
        }
        catch (RpcError ex)
        {
            throw new AgentException(ex.Message, ex);
        }
    }

    async Task SetAsync(string category, string? value, CancellationToken cancellation)
    {
        var current = category switch
        {
            "model" => config.Current.Model,
            "thought_level" => config.Current.Effort,
            _ => config.Current.Mode,
        };
        if (value is null || value == current || config.OptionId(category) is not { } id)
        {
            return;
        }

        config.Read(await peer.CallAsync("session/set_config_option",
            new JsonObject { ["sessionId"] = session, ["configId"] = id, ["value"] = value }, cancellation)
            .ConfigureAwait(false));
    }

    async Task TurnAsync(JsonObject parameters, TaskCompletionSource told)
    {
        TurnEnded end;
        try
        {
            var reply = await peer.CallAsync("session/prompt", parameters).ConfigureAwait(false);
            if (reply.Obj("usage") is { } usage)
            {
                Emit(new UsageAdded(updates.Model, new TokenUsage(
                    usage.Long("inputTokens") + usage.Long("cachedWriteTokens"), usage.Long("cachedReadTokens"),
                    usage.Long("outputTokens"))));
            }

            var reason = reply.Str("stopReason");
            if (reason is "max_tokens" or "max_turn_requests")
            {
                Emit(new NoticeAdded("The answer stopped at the agent's limit."));
            }

            end = reason switch
            {
                "cancelled" => new(TurnOutcome.Interrupted),
                "refusal" => new(TurnOutcome.Failed, "The model refused to answer."),
                _ => new(TurnOutcome.Completed),
            };
        }
        catch (Exception ex) when (ex is RpcError or AgentException)
        {
            end = new(TurnOutcome.Failed, ex.Message);
        }

        busy = false;
        CloseApprovals();
        updates.EndTurn();
        Emit(end);
        told.SetResult();
    }

    void Lost()
    {
        CloseApprovals();

        // A running turn fails through its pending request, which also reports the error text.
        _ = CompleteAfterTurnAsync();
    }

    async Task CompleteAfterTurnAsync()
    {
        await Task.WhenAny(turn, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        Complete();
    }

    bool Request(string method, JsonObject parameters, JsonNode id, Func<JsonNode?, Task> reply)
    {
        if (method != "session/request_permission")
        {
            return false;
        }

        var call = updates.Tool(parameters.Obj("toolCall") ?? []);
        var options = parameters.Items("options").Select(static o => new ApprovalOption(o.Text("optionId"),
            o.Str("name") ?? o.Text("optionId"), o.Str("kind") switch
            {
                "allow_once" => ApprovalAnswer.Allow,
                "allow_always" => ApprovalAnswer.AllowAlways,
                _ => ApprovalAnswer.Deny,
            })).ToList();
        var deny = options.Find(static o => o.Answer == ApprovalAnswer.Deny)?.Id;

        static JsonObject Outcome(string? option) => new()
        {
            ["outcome"] = option is null
                ? new JsonObject { ["outcome"] = "cancelled" }
                : new JsonObject { ["outcome"] = "selected", ["optionId"] = option },
        };

        Ask(id.ToJsonString(), call.Id, call.Title, string.Join('\n', call.Files), options,
            option => reply(Outcome(option ?? deny)), () => _ = reply(Outcome(null)));
        return true;
    }
}
