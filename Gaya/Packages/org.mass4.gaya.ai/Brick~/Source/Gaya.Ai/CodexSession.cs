namespace Gaya.Ai;

/// <summary>One Codex thread on its own app server.</summary>
sealed class CodexSession(RpcPeer peer, string folder, AgentChoices choices) : AgentSession
{
    static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    readonly CodexEvents events = new();
    AgentChoices current = choices with { Mode = choices.Mode ?? "ask" };
    string threadId = string.Empty;
    volatile string? turnId;
    volatile bool busy;
    volatile bool interrupted;

    public async Task StartAsync(string? sessionId, CancellationToken cancellation)
    {
        events.Emit = Forward;
        peer.Notified = events.Handle;
        peer.Requested = Request;
        peer.Ended = Lost;
        peer.Start();
        await CodexProvider.HandshakeAsync(peer, cancellation).ConfigureAwait(false);

        var (approval, sandbox) = Policy(current.Mode);
        var parameters = new JsonObject
        {
            ["cwd"] = folder,
            ["approvalPolicy"] = approval,
            ["sandbox"] = sandbox,
            ["model"] = current.Model,
        };
        if (sessionId is not null)
        {
            parameters["threadId"] = sessionId;
            parameters["excludeTurns"] = true;
        }

        var reply = await peer.CallAsync(sessionId is null ? "thread/start" : "thread/resume", parameters, cancellation)
            .ConfigureAwait(false);
        threadId = reply.Obj("thread").Str("id") ?? sessionId ?? throw new AgentException("Codex named no thread.");
        current = current with
        {
            Model = reply.Str("model") ?? current.Model,
            Effort = current.Effort ?? reply.Str("reasoningEffort")
        };
        events.Model = current.Model;
        Emit(new SessionStarted(threadId));
        Emit(new ChoicesChanged(current));
    }

    public override async Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default)
    {
        var parameters = Turn(prompt);
        busy = true;
        interrupted = false;
        turnId = null;
        try
        {
            var reply = await peer.CallAsync("turn/start", parameters, cancellation).ConfigureAwait(false);
            turnId ??= reply.Obj("turn").Str("id");
        }
        catch (RpcError ex)
        {
            busy = false;
            throw new AgentException(ex.Message, ex);
        }

        if (interrupted)
        {
            await InterruptAsync(cancellation).ConfigureAwait(false);
        }
    }

    // Images go along as files; other attachments are mentioned in the text.
    static JsonArray Input(AgentPrompt prompt)
    {
        var text = new StringBuilder(prompt.Text);
        var images = new JsonArray();
        foreach (var file in prompt.Files)
        {
            if (ImageTypes.Contains(Path.GetExtension(file).ToLowerInvariant()))
            {
                images.Add((JsonNode)new JsonObject { ["type"] = "localImage", ["path"] = file });
            }
            else
            {
                text.Append(" @").Append(file);
            }
        }

        images.Insert(0, new JsonObject { ["type"] = "text", ["text"] = text.ToString() });
        return images;
    }

    JsonObject Turn(AgentPrompt prompt)
    {
        var (approval, sandbox) = Policy(current.Mode);
        var policy = new JsonObject
        {
            ["type"] = sandbox switch
            {
                "read-only" => "readOnly",
                "danger-full-access" => "dangerFullAccess",
                _ => "workspaceWrite",
            },
        };
        var parameters = new JsonObject
        {
            ["threadId"] = threadId,
            ["input"] = Input(prompt),
            ["approvalPolicy"] = approval,
            ["sandboxPolicy"] = policy,
        };
        if (current.Model is { } model)
        {
            parameters["model"] = model;
        }

        if (current.Effort is { } effort)
        {
            parameters["effort"] = effort;
        }

        return parameters;
    }

    public override async Task InterruptAsync(CancellationToken cancellation = default)
    {
        if (!busy)
        {
            return;
        }

        interrupted = true;
        CloseApprovals();
        if (turnId is { } turn)
        {
            try
            {
                await peer.CallAsync("turn/interrupt",
                    new JsonObject { ["threadId"] = threadId, ["turnId"] = turn }, cancellation).ConfigureAwait(false);
            }
            catch (RpcError)
            {
                // The turn ended meanwhile.
            }
        }
    }

    public override Task ConfigureAsync(AgentChoices changes, CancellationToken cancellation = default)
    {
        current = new(changes.Model ?? current.Model, changes.Effort ?? current.Effort, changes.Mode ?? current.Mode);
        events.Model = current.Model;
        Emit(new ChoicesChanged(current));
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        CloseApprovals();
        await peer.DisposeAsync().ConfigureAwait(false);
        Complete();
    }

    static (string Approval, string Sandbox) Policy(string? mode) => mode switch
    {
        "read-only" => ("on-request", "read-only"),
        "full" => ("never", "danger-full-access"),
        _ => ("on-request", "workspace-write"),
    };

    void Forward(AgentEvent agentEvent)
    {
        if (agentEvent is TurnEnded ended)
        {
            busy = false;
            turnId = null;
            CloseApprovals();
            if (interrupted && ended.Outcome != TurnOutcome.Interrupted)
            {
                agentEvent = new TurnEnded(TurnOutcome.Interrupted);
            }
        }

        Emit(agentEvent);
    }

    void Lost()
    {
        CloseApprovals();
        if (busy)
        {
            busy = false;
            Emit(new TurnEnded(TurnOutcome.Failed,
                peer.ErrorTail is { Length: > 0 } tail ? $"Codex ended. {tail}" : "Codex ended."));
        }

        Complete();
    }

    bool Request(string method, JsonObject parameters, JsonNode id, Func<JsonNode?, Task> reply)
    {
        var key = id.ToJsonString();
        switch (method)
        {
            case "item/commandExecution/requestApproval" or "item/fileChange/requestApproval":
                Decide(key, parameters, method.Contains("command", StringComparison.Ordinal)
                        ? "Run a command?" : "Change files?",
                    option => new JsonObject
                    {
                        ["decision"] = option switch
                        {
                            "allow" => "accept",
                            "always" => "acceptForSession",
                            _ => "decline",
                        }
                    }, reply);
                return true;
            case "item/permissions/requestApproval":
                var asked = parameters.Obj("permissions")?.DeepClone().AsObject() ?? [];
                Decide(key, parameters, "Grant more permissions?", option => new JsonObject
                {
                    ["permissions"] = option is "allow" or "always" ? asked.DeepClone() : new JsonObject(),
                    ["scope"] = option == "always" ? "session" : "turn",
                }, reply);
                return true;
            case "item/tool/requestUserInput":
                Questions(key, parameters, reply);
                return true;
            default:
                return false;
        }
    }

    void Decide(string key, JsonObject parameters, string title, Func<string?, JsonNode> result,
        Func<JsonNode?, Task> reply)
    {
        var item = parameters.Str("itemId");
        var detail = string.Join('\n', new[] { parameters.Str("command"), parameters.Str("reason") }
            .Where(static part => !string.IsNullOrEmpty(part)));
        if (detail.Length == 0)
        {
            detail = events.Title(item) ?? string.Empty;
        }

        Ask(key, item, title, detail,
        [
            new("allow", "Allow", ApprovalAnswer.Allow),
            new("always", "Allow for this session", ApprovalAnswer.AllowAlways),
            new("deny", "Deny", ApprovalAnswer.Deny),
        ], option => reply(result(option)));
    }

    void Questions(string key, JsonObject parameters, Func<JsonNode?, Task> reply)
    {
        var questions = parameters.Items("questions").ToList();
        var answers = new Dictionary<string, string>();
        if (questions.Count == 0)
        {
            _ = reply(new JsonObject { ["answers"] = new JsonObject() });
        }

        for (var i = 0; i < questions.Count; i++)
        {
            var id = questions[i].Text("id");
            var options = questions[i].Items("options")
                .Select(static o => new ApprovalOption(o.Text("label"), o.Text("label"), ApprovalAnswer.Allow))
                .Append(new("", "Skip", ApprovalAnswer.Deny)).ToList();
            Ask($"{key}#{i}", parameters.Str("itemId"), questions[i].Text("question"), questions[i].Text("header"),
                options, label =>
                {
                    bool complete;
                    lock (answers)
                    {
                        answers[id] = label ?? string.Empty;
                        complete = answers.Count == questions.Count;
                    }

                    return complete
                        ? reply(new JsonObject
                        {
                            ["answers"] = new JsonObject(answers.Select(static pair => KeyValuePair.Create(pair.Key,
                                (JsonNode?)new JsonObject
                                {
                                    ["answers"] = pair.Value.Length > 0
                                        ? new JsonArray((JsonNode)pair.Value)
                                        : new JsonArray(),
                                }))),
                        })
                        : Task.CompletedTask;
                });
        }
    }
}
