namespace Gaya.Ai;

/// <summary>One Claude Code conversation: a process that stays while the conversation is used.</summary>
sealed class ClaudeSession(AgentHost host, string program, string folder, string? sessionId, AgentChoices choices)
    : AgentSession
{
    const string Bypass = "bypassPermissions";

    public static readonly string[] StreamArguments =
        ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose"];

    static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    readonly ClaudeStream stream = new();
    ClaudeConnection? connection;
    AgentChoices current = choices;
    string? session = sessionId;
    bool mayBypass;
    volatile bool busy;
    volatile bool interrupted;

    public static JsonObject Initialize() => new() { ["subtype"] = "initialize", ["hooks"] = null };

    public async Task StartAsync(CancellationToken cancellation)
    {
        stream.Emit = Forward;
        await OpenAsync(cancellation).ConfigureAwait(false);
    }

    public override async Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default)
    {
        var content = new JsonArray();
        var text = new StringBuilder(prompt.Text);
        foreach (var file in prompt.Files)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (ImageTypes.Contains(extension) && File.Exists(file))
            {
                var type = extension is ".jpg" ? "jpeg" : extension[1..];
                content.Add((JsonNode)new JsonObject
                {
                    ["type"] = "image",
                    ["source"] = new JsonObject
                    {
                        ["type"] = "base64",
                        ["media_type"] = $"image/{type}",
                        ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(file, cancellation)
                            .ConfigureAwait(false)),
                    },
                });
            }
            else
            {
                text.Append(" @").Append(file);
            }
        }

        content.Insert(0, new JsonObject { ["type"] = "text", ["text"] = text.ToString() });
        busy = true;
        interrupted = false;
        await Current().SendAsync(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
            ["parent_tool_use_id"] = null,
            ["session_id"] = string.Empty,
        }, cancellation).ConfigureAwait(false);
    }

    public override async Task InterruptAsync(CancellationToken cancellation = default)
    {
        if (!busy)
        {
            return;
        }

        interrupted = true;
        CloseApprovals();
        await Current().RequestAsync(new JsonObject { ["subtype"] = "interrupt" }, cancellation).ConfigureAwait(false);
    }

    public override async Task ConfigureAsync(AgentChoices changes, CancellationToken cancellation = default)
    {
        var next = new AgentChoices(changes.Model ?? current.Model, changes.Effort ?? current.Effort,
            changes.Mode ?? current.Mode);
        if (next.Mode == Bypass && !mayBypass)
        {
            await RestartAsync(next, cancellation).ConfigureAwait(false);
        }
        else
        {
            await ApplyAsync(changes, cancellation).ConfigureAwait(false);
            current = next;
        }

        Emit(new ChoicesChanged(current));
    }

    // The program allows full access only when started for it.
    async Task RestartAsync(AgentChoices next, CancellationToken cancellation)
    {
        if (busy)
        {
            throw new AgentException("Full access can be turned on once the answer ended.");
        }

        current = next;
        var old = Current();
        connection = null;
        await old.DisposeAsync().ConfigureAwait(false);
        await OpenAsync(cancellation).ConfigureAwait(false);
    }

    async Task ApplyAsync(AgentChoices changes, CancellationToken cancellation)
    {
        var link = Current();
        if (changes.Model is { } model && model != current.Model)
        {
            await link.RequestAsync(new JsonObject { ["subtype"] = "set_model", ["model"] = model }, cancellation)
                .ConfigureAwait(false);
        }

        if (changes.Effort is { } effort && effort != current.Effort)
        {
            await link.RequestAsync(new JsonObject
            {
                ["subtype"] = "apply_flag_settings",
                ["settings"] = new JsonObject { ["effortLevel"] = effort },
            }, cancellation).ConfigureAwait(false);
        }

        if (changes.Mode is { } mode && mode != current.Mode)
        {
            await link.RequestAsync(new JsonObject { ["subtype"] = "set_permission_mode", ["mode"] = mode },
                cancellation).ConfigureAwait(false);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        CloseApprovals();
        var link = connection;
        connection = null;
        if (link is not null)
        {
            await link.DisposeAsync().ConfigureAwait(false);
        }

        Complete();
    }

    ClaudeConnection Current() => connection ?? throw new AgentException("Claude Code is not running.");

    async Task OpenAsync(CancellationToken cancellation)
    {
        var arguments = new List<string>(StreamArguments)
        {
            "--include-partial-messages", "--permission-prompt-tool", "stdio",
        };
        Add("--resume", session);
        Add("--model", current.Model);
        Add("--effort", current.Effort);
        Add("--permission-mode", current.Mode);
        mayBypass = current.Mode == Bypass;
        if (mayBypass)
        {
            arguments.Add("--allow-dangerously-skip-permissions");
        }

        var link = new ClaudeConnection(host.Start(new ProcessLaunch(program, arguments, folder, null)));
        link.Received = message => Receive(link, message);
        link.Ended = () => Lost(link);
        connection = link;
        stream.Reset();
        link.Start();
        await link.RequestAsync(Initialize(), cancellation).ConfigureAwait(false);
        if (session is not null)
        {
            try
            {
                var usage = await link.RequestAsync(new JsonObject { ["subtype"] = "get_usage" }, cancellation)
                    .ConfigureAwait(false);
                stream.Baseline(usage.Obj("session"));
            }
            catch (AgentException)
            {
                // Without a report the totals start at zero.
            }
        }

        void Add(string flag, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                arguments.AddRange([flag, value]);
            }
        }
    }

    void Receive(ClaudeConnection link, JsonObject message)
    {
        switch (message.Str("type"))
        {
            case "control_request":
                Request(link, message);
                break;
            case "control_cancel_request":
                var closed = message.Text("request_id");
                CloseApprovals(id => id == closed || id.StartsWith(closed + "#", StringComparison.Ordinal));
                break;
            default:
                if (message.Str("session_id") is { Length: > 0 } id && message.Str("type") != "result"
                    && message.Str("subtype") is not ("hook_started" or "hook_response") && id != session)
                {
                    session = id;
                    Emit(new SessionStarted(id));
                }

                stream.Interrupted = interrupted;
                stream.Handle(message);
                break;
        }
    }

    void Forward(AgentEvent agentEvent)
    {
        if (agentEvent is TurnEnded)
        {
            busy = false;
            CloseApprovals();
        }

        Emit(agentEvent);
    }

    void Lost(ClaudeConnection link)
    {
        CloseApprovals();
        if (busy)
        {
            busy = false;
            Emit(new TurnEnded(TurnOutcome.Failed,
                link.ErrorTail is { Length: > 0 } tail ? $"Claude Code ended. {tail}" : "Claude Code ended."));
        }

        Complete();
    }

    void Request(ClaudeConnection link, JsonObject message)
    {
        var requestId = message.Text("request_id");
        var request = message.Obj("request");
        if (request.Str("subtype") != "can_use_tool")
        {
            _ = link.RefuseAsync(requestId, "This request is not supported.");
            return;
        }

        var tool = request.Text("tool_name");
        var input = request.Obj("input")?.DeepClone().AsObject() ?? [];
        var toolUse = request.Str("tool_use_id");
        if (tool == "AskUserQuestion" && input.Items("questions").Any())
        {
            Questions(link, requestId, toolUse, input);
            return;
        }

        Permission(link, requestId, request, tool, input);
    }

    void Permission(ClaudeConnection link, string requestId, JsonObject? request, string tool, JsonObject input)
    {
        var suggestions = request.At("permission_suggestions") as JsonArray;
        var options = new List<ApprovalOption> { new("allow", "Allow", ApprovalAnswer.Allow) };
        if (suggestions is { Count: > 0 })
        {
            options.Add(new("always", ClaudeTools.Grant(suggestions), ApprovalAnswer.AllowAlways));
        }

        options.Add(new("deny", "Deny", ApprovalAnswer.Deny));
        Ask(requestId, request.Str("tool_use_id"), request.Str("title") ?? $"Allow {tool}?", Detail(request, input),
            options, option => option is "allow" or "always"
                ? link.ReplyAsync(requestId, Allow(input, option == "always" ? suggestions : null))
                : link.ReplyAsync(requestId, Deny()));
    }

    static string Detail(JsonObject? request, JsonObject input) => string.Join('\n', new[]
    {
        input.Str("command") ?? input.Str("file_path") ?? input.Str("url") ?? request.Str("blocked_path"),
        request.Str("description"), request.Str("decision_reason"),
    }.Where(static part => !string.IsNullOrEmpty(part)));

    static JsonObject Allow(JsonObject input, JsonArray? always)
    {
        var response = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() };
        if (always is not null)
        {
            response["updatedPermissions"] = always.DeepClone();
        }

        return response;
    }

    static JsonObject Deny() => new() { ["behavior"] = "deny", ["message"] = "The user refused this." };

    void Questions(ClaudeConnection link, string requestId, string? toolUse, JsonObject input)
    {
        var questions = input.Items("questions").ToList();
        var answers = new Dictionary<string, string>();
        var refused = 0;
        for (var i = 0; i < questions.Count; i++)
        {
            var question = questions[i].Text("question");
            var options = questions[i].Items("options")
                .Select(static o => new ApprovalOption(o.Text("label"), o.Text("label"), ApprovalAnswer.Allow))
                .Append(new("", "Skip", ApprovalAnswer.Deny)).ToList();
            Ask($"{requestId}#{i}", toolUse, question, questions[i].Text("header"), options, label =>
            {
                if (string.IsNullOrEmpty(label))
                {
                    var first = Interlocked.Exchange(ref refused, 1) == 0;
                    CloseApprovals(id => id.StartsWith(requestId + "#", StringComparison.Ordinal));
                    return first ? link.ReplyAsync(requestId, Deny()) : Task.CompletedTask;
                }

                bool complete;
                lock (answers)
                {
                    answers[question] = label;
                    complete = answers.Count == questions.Count;
                }

                if (!complete)
                {
                    return Task.CompletedTask;
                }

                var updated = input.DeepClone().AsObject();
                updated["answers"] = new JsonObject(answers.Select(static pair =>
                    KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));
                return link.ReplyAsync(requestId,
                    new JsonObject { ["behavior"] = "allow", ["updatedInput"] = updated });
            });
        }
    }
}
