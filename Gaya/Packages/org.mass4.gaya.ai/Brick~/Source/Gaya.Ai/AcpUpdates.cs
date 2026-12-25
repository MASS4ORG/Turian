using System.Collections.Frozen;

namespace Gaya.Ai;

/// <summary>Turns the session updates of an ACP agent into agent events. Used by one reading loop only.</summary>
sealed class AcpUpdates(AcpConfig config)
{
    readonly Dictionary<string, ToolCall> tools = [];
    int segment;
    string? lastChunk;
    decimal? cost;

    public Action<AgentEvent> Emit { get; set; } = static _ => { };

    public string? Model => config.Current.Model;

    /// <summary>Whether the first cost report holds what earlier processes spent.</summary>
    public bool Resumed { get; set; }

    static readonly FrozenDictionary<string, Action<AcpUpdates, JsonObject>> Handlers =
        new Dictionary<string, Action<AcpUpdates, JsonObject>>(StringComparer.Ordinal)
        {
            ["tool_call"] = static (updates, update) => updates.Tool(update),
            ["tool_call_update"] = static (updates, update) => updates.Tool(update),
            ["plan"] = static (updates, update) => updates.Plan(update),
            ["current_mode_update"] = static (updates, update) => updates.ModeChanged(update),
            ["config_option_update"] = static (updates, update) => updates.ConfigChanged(update),
            ["session_info_update"] = static (updates, update) => updates.TitleReported(update),
            ["usage_update"] = static (updates, update) => updates.Usage(update),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    static readonly FrozenDictionary<string, ToolKind> Kinds = new Dictionary<string, ToolKind>(StringComparer.Ordinal)
    {
        ["read"] = ToolKind.Read,
        ["edit"] = ToolKind.Edit,
        ["delete"] = ToolKind.Edit,
        ["move"] = ToolKind.Edit,
        ["search"] = ToolKind.Search,
        ["execute"] = ToolKind.Execute,
        ["fetch"] = ToolKind.Fetch,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public void Handle(JsonObject? update)
    {
        var kind = update.Str("sessionUpdate");
        if (kind is "agent_message_chunk" or "agent_thought_chunk")
        {
            Chunk(update!, kind);
            return;
        }

        if (kind is not null && Handlers.TryGetValue(kind, out var handle))
        {
            handle(this, update!);
        }

        lastChunk = null;
    }

    void Plan(JsonObject update) => Emit(new PlanChanged(
    [
        .. update.Items("entries").Select(static entry => new PlanStep(entry.Text("content"),
            entry.Str("status") switch
            {
                "completed" => PlanStatus.Done,
                "in_progress" => PlanStatus.Active,
                _ => PlanStatus.Pending,
            })),
    ]));

    void ModeChanged(JsonObject update)
    {
        config.SetCurrentMode(update.Text("currentModeId"));
        Emit(new ChoicesChanged(config.Current));
    }

    void ConfigChanged(JsonObject update)
    {
        config.Read(update);
        Emit(new ChoicesChanged(config.Current));
    }

    void TitleReported(JsonObject update)
    {
        if (update.Str("title") is { Length: > 0 } title)
        {
            Emit(new TitleChanged(title));
        }
    }

    public ToolCall Tool(JsonObject update)
    {
        var id = update.Text("toolCallId");
        var call = tools.GetValueOrDefault(id) ?? new ToolCall(id, id, ToolKind.Other, ToolStatus.Running);
        call = WithFiles(WithContent(WithHead(call, update), update), update);
        tools[id] = call;
        Emit(new ToolChanged(call));
        return call;
    }

    static ToolCall WithHead(ToolCall call, JsonObject update) => call with
    {
        Title = update.Str("title") ?? call.Title,
        Kind = update.Str("kind") is { } kind ? Kinds.GetValueOrDefault(kind, ToolKind.Other) : call.Kind,
        Status = update.Str("status") switch
        {
            "completed" => ToolStatus.Completed,
            "failed" => ToolStatus.Failed,
            null => call.Status,
            _ => ToolStatus.Running,
        },
    };

    // The output and changes an update brings; the raw output only stands in while there is nothing else.
    static ToolCall WithContent(ToolCall call, JsonObject update) => WithRaw(WithBlocks(call, update), update);

    static ToolCall WithRaw(ToolCall call, JsonObject update) =>
        call.Output.Length == 0 && (update.Str("rawOutput") ?? update.Obj("rawOutput").Str("output")) is { } raw
            ? call with { Output = ChatLimits.Clip(raw) }
            : call;

    static ToolCall WithBlocks(ToolCall call, JsonObject update)
    {
        if (update.At("content") is JsonArray)
        {
            var content = update.Items("content").ToList();
            var text = string.Join('\n', content.Where(static c => c.Str("type") == "content")
                .Select(static c => c.Obj("content").Str("text")).Where(static t => t is not null));
            call = call with
            {
                Output = text.Length > 0 ? ChatLimits.Clip(text) : call.Output,
                Edits =
                [
                    .. content.Where(static c => c.Str("type") == "diff").Select(static c =>
                        new FileEdit(c.Text("path"), c.Str("oldText"), c.Text("newText"))),
                ],
            };
        }

        return call;
    }

    static ToolCall WithFiles(ToolCall call, JsonObject update)
    {
        var files = update.Items("locations").Select(static l => l.Str("path")).OfType<string>()
            .Concat(call.Edits.Select(static e => e.Path)).Distinct().ToList();
        return files.Count > 0 ? call with { Files = files } : call;
    }

    /// <summary>Fails what still runs when a turn ends.</summary>
    public void EndTurn()
    {
        foreach (var call in tools.Values.Where(static c => c.Status == ToolStatus.Running).ToList())
        {
            tools[call.Id] = call with { Status = ToolStatus.Failed };
            Emit(new ToolChanged(tools[call.Id]));
        }

        lastChunk = null;
    }

    void Chunk(JsonObject update, string kind)
    {
        var text = update.Obj("content").Str("text");
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Without message ids, anything in between starts a new message.
        if (lastChunk != kind)
        {
            segment++;
            lastChunk = kind;
        }

        var id = update.Str("messageId") is { } message ? $"{kind}:{message}" : $"{kind}:{segment}";
        Emit(kind == "agent_thought_chunk" ? new ThoughtAdded(id, text) : new TextAdded(id, text));
    }

    void Usage(JsonObject update)
    {
        if (update.Long("size") is > 0 and var size)
        {
            Emit(new ContextChanged(update.Long("used"), size));
        }

        var total = update.Obj("cost");
        if (total.Str("currency") is not "USD" || total.Money("amount") is not { } amount)
        {
            return;
        }

        // shortcut: a resumed session's first report is only a baseline, so that turn's cost is not counted;
        // revisit if ACP reports cost per turn.
        var before = cost ?? (Resumed ? amount : 0m);
        cost = amount;
        var spent = amount >= before ? amount - before : amount;
        if (spent > 0)
        {
            Emit(new UsageAdded(Model, new TokenUsage(0, 0, 0, spent)));
        }
    }
}
