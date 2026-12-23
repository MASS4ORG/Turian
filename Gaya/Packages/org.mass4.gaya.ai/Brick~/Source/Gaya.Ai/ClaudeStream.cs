namespace Gaya.Ai;

/// <summary>Turns the messages of Claude Code into agent events. Used by one reading loop only.</summary>
sealed class ClaudeStream
{
    readonly Dictionary<string, ToolCall> tools = [];
    readonly List<Streamed> streamed = [];
    readonly Dictionary<string, Totals> reported = new(StringComparer.Ordinal);
    decimal reportedCost;
    string messageId = string.Empty;
    string? model;
    long contextUsed;
    int extra;

    public Action<AgentEvent> Emit { get; set; } = static _ => { };

    /// <summary>Whether the user asked to stop the current answer.</summary>
    public bool Interrupted { get; set; }

    /// <summary>Forgets the counters of an earlier process.</summary>
    public void Reset()
    {
        reported.Clear();
        reportedCost = 0;
        streamed.Clear();
    }

    /// <summary>Takes what a resumed process already counted as reported.</summary>
    public void Baseline(JsonObject? session)
    {
        reportedCost = session.Money("total_cost_usd") ?? 0m;
        foreach (var (name, usage) in session.Obj("model_usage") ?? [])
        {
            reported[name] = Totals.Read(usage as JsonObject);
        }
    }

    public void Handle(JsonObject message)
    {
        var parent = message.Str("parent_tool_use_id");
        switch (message.Str("type"))
        {
            case "system" when message.Str("subtype") == "compact_boundary":
                Emit(new NoticeAdded("The conversation was compacted to free context."));
                break;
            case "system" when message.Str("subtype") == "init":
                model = message.Str("model") ?? model;
                break;
            case "stream_event" when parent is null:
                Delta(message.Obj("event"));
                break;
            case "assistant":
                Assistant(message.Obj("message"), parent);
                break;
            case "user" when parent is null:
                Results(message.Obj("message"));
                break;
            case "rate_limit_event":
                Limit(message.Obj("rate_limit_info"));
                break;
            case "result":
                Result(message);
                break;
        }
    }

    void Delta(JsonObject? raw)
    {
        switch (raw.Str("type"))
        {
            case "message_start":
                messageId = raw.Obj("message").Text("id");
                break;
            case "content_block_delta":
                var delta = raw.Obj("delta");
                var thought = delta.Str("type") == "thinking_delta";
                var text = thought ? delta.Str("thinking")
                    : delta.Str("type") == "text_delta" ? delta.Str("text") : null;
                if (string.IsNullOrEmpty(text))
                {
                    break;
                }

                var id = $"{messageId}:{raw.Long("index")}";
                if (streamed.Find(s => s.Id == id) is not { } block)
                {
                    streamed.Add(block = new Streamed(id, messageId, thought));
                }

                block.Text.Append(text);
                Add(id, text, thought);
                break;
        }
    }

    void Add(string id, string text, bool thought) =>
        Emit(thought ? new ThoughtAdded(id, text) : new TextAdded(id, text));

    /// <summary>A complete message only fills what the pieces did not bring.</summary>
    void Fill(string message, string full, bool thought)
    {
        var block = streamed.Find(s => !s.Used && s.Message == message && s.Thought == thought
                                       && full.StartsWith(s.Text.ToString(), StringComparison.Ordinal));
        if (block is null)
        {
            if (full.Length > 0)
            {
                Add($"{message}:full{++extra}", full, thought);
            }

            return;
        }

        block.Used = true;
        if (full.Length > block.Text.Length)
        {
            Add(block.Id, full[block.Text.Length..], thought);
        }
    }

    void Assistant(JsonObject? message, string? parent)
    {
        var id = message.Text("id");
        foreach (var block in message.Items("content"))
        {
            Block(block, id, parent);
        }

        if (parent is null && message.Obj("usage") is { } usage)
        {
            model = message.Str("model") ?? model;
            contextUsed = usage.Long("input_tokens") + usage.Long("cache_read_input_tokens")
                          + usage.Long("cache_creation_input_tokens") + usage.Long("output_tokens");
        }
    }

    void Block(JsonNode block, string message, string? parent)
    {
        var type = block.Str("type");
        if (type == "tool_use")
        {
            Use(block, parent);
        }
        else if (parent is null && type == "text")
        {
            Fill(message, block.Text("text"), false);
        }
        else if (parent is null && type == "thinking")
        {
            Fill(message, block.Text("thinking"), true);
        }
    }

    void Use(JsonNode block, string? parent)
    {
        var name = block.Text("name");
        var input = block.Obj("input") ?? [];
        if (parent is not null)
        {
            if (tools.TryGetValue(parent, out var owner))
            {
                Change(owner with { Output = ChatLimits.Clip(owner.Output + ClaudeTools.Title(name, input) + "\n") });
            }

            return;
        }

        if (name == "TodoWrite" && ClaudeTools.Plan(input) is { } plan)
        {
            Emit(new PlanChanged(plan));
            return;
        }

        Change(ClaudeTools.Call(block.Text("id"), name, input));
    }

    void Change(ToolCall call)
    {
        tools[call.Id] = call;
        Emit(new ToolChanged(call));
    }

    void Results(JsonObject? message)
    {
        foreach (var block in message.Items("content").Where(static b => b.Str("type") == "tool_result"))
        {
            if (tools.TryGetValue(block.Text("tool_use_id"), out var call))
            {
                Change(Finished(call, block));
            }
        }
    }

    static ToolCall Finished(ToolCall call, JsonNode block)
    {
        var text = block.At("content") is JsonArray parts
            ? string.Join('\n', parts.Select(static p => p.Str("text")).Where(static p => p is not null))
            : block.Text("content");
        var output = call.Kind == ToolKind.Delegate && call.Output.Length > 0 ? call.Output + text : text;
        return call with
        {
            Output = ChatLimits.Clip(output),
            Status = block.Flag("is_error") ? ToolStatus.Failed : ToolStatus.Completed,
        };
    }

    void Limit(JsonObject? info)
    {
        var used = info.Number("utilization") * 100d;
        if (used is null && info.Str("status") == "rejected")
        {
            used = 100d;
        }

        if (used is null || info.Str("rateLimitType") is not { } type)
        {
            return;
        }

        DateTimeOffset? resets = info.Long("resetsAt") is > 0 and var seconds
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
        Emit(new QuotaChanged(new(
            [new(ClaudeProvider.WindowName(type), used.Value, resets)], DateTimeOffset.UtcNow)));
    }

    void Result(JsonObject result)
    {
        Usage(result);
        foreach (var call in tools.Values.Where(static c => c.Status == ToolStatus.Running).ToList())
        {
            Change(call with { Status = ToolStatus.Failed });
        }

        streamed.Clear();
        Emit(Outcome(result));
    }

    TurnEnded Outcome(JsonObject result)
    {
        if (Interrupted || result.Text("terminal_reason").StartsWith("aborted", StringComparison.Ordinal))
        {
            return new(TurnOutcome.Interrupted);
        }

        return result.Flag("is_error") || result.Str("subtype") is not (null or "success")
            ? new(TurnOutcome.Failed, ErrorOf(result))
            : new(TurnOutcome.Completed);
    }

    static string? ErrorOf(JsonObject result)
    {
        var errors = string.Join('\n', result.Items("errors").Select(static e => e.ToString()));
        return result.Str("result") ?? (errors.Length > 0 ? errors : result.Str("subtype"));
    }

    void Usage(JsonObject result)
    {
        var cost = result.Money("total_cost_usd") ?? reportedCost;
        var costSince = cost >= reportedCost ? cost - reportedCost : cost;
        reportedCost = cost;
        var models = result.Obj("modelUsage");
        var (added, size) = Models(models);
        if (!added && models is not { Count: > 0 })
        {
            Turn(result.Obj("usage"), costSince);
        }

        if (size > 0 && contextUsed > 0)
        {
            Emit(new ContextChanged(contextUsed, size));
        }
    }

    // Counts each model's totals; whether any spent something, and the window to show.
    (bool Added, long Size) Models(JsonObject? models)
    {
        var size = 0L;
        var added = false;
        foreach (var (name, node) in models ?? [])
        {
            added |= Spent(name, Totals.Read(node as JsonObject));

            // The answering model's window counts; any other one only until it is seen.
            if (size == 0 || (model is not null && name.StartsWith(model, StringComparison.Ordinal)))
            {
                size = node.Long("contextWindow");
            }
        }

        return (added, size);
    }

    // Reports what a model spent since its last totals; whether that was anything.
    bool Spent(string name, Totals now)
    {
        var before = reported.GetValueOrDefault(name);
        if (!now.Covers(before))
        {
            before = default;
        }

        reported[name] = now;
        var usage = new TokenUsage(now.Input - before.Input, now.Cached - before.Cached,
            now.Output - before.Output, now.Cost - before.Cost);
        if (usage.Total <= 0 && usage.CostUsd is not > 0)
        {
            return false;
        }

        Emit(new UsageAdded(name, usage));
        return true;
    }

    // Without totals by model, the turn's own count is all there is.
    void Turn(JsonObject? turn, decimal cost)
    {
        if (turn is null)
        {
            return;
        }

        var usage = new TokenUsage(turn.Long("input_tokens") + turn.Long("cache_creation_input_tokens"),
            turn.Long("cache_read_input_tokens"), turn.Long("output_tokens"), cost);
        if (usage.Total > 0)
        {
            Emit(new UsageAdded(model, usage));
        }
    }

    sealed class Streamed(string id, string message, bool thought)
    {
        public string Id { get; } = id;
        public string Message { get; } = message;
        public bool Thought { get; } = thought;
        public StringBuilder Text { get; } = new();
        public bool Used { get; set; }
    }

    readonly record struct Totals(long Input, long Cached, long Output, decimal Cost)
    {
        public static Totals Read(JsonObject? usage) => new(
            usage.Long("inputTokens") + usage.Long("cacheCreationInputTokens"), usage.Long("cacheReadInputTokens"),
            usage.Long("outputTokens"), usage.Money("costUSD") ?? 0m);

        public bool Covers(Totals earlier) => Input >= earlier.Input && Cached >= earlier.Cached
            && Output >= earlier.Output && Cost >= earlier.Cost;
    }
}
