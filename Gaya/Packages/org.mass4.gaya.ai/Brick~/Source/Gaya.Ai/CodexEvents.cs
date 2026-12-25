using System.Collections.Frozen;

namespace Gaya.Ai;

/// <summary>Turns the notifications of the Codex app server into agent events. Used by one reading loop only.</summary>
sealed class CodexEvents
{
    readonly Dictionary<string, ToolCall> tools = [];
    readonly Dictionary<string, StringBuilder> texts = [];
    TokenUsage? total;
    string? error;

    public Action<AgentEvent> Emit { get; set; } = static _ => { };

    public string? Model { get; set; }

    public string? Title(string? itemId) =>
        itemId is not null && tools.TryGetValue(itemId, out var call) ? call.Title : null;

    static readonly FrozenDictionary<string, Action<CodexEvents, JsonObject>> Handlers =
        new Dictionary<string, Action<CodexEvents, JsonObject>>(StringComparer.Ordinal)
        {
            ["item/started"] = static (events, p) => events.Item(p.Obj("item"), false),
            ["item/completed"] = static (events, p) => events.Item(p.Obj("item"), true),
            ["item/agentMessage/delta"] = static (events, p) => events.Append(p.Text("itemId"), p.Text("delta"), false),
            ["item/reasoning/summaryTextDelta"] = static (events, p) =>
                events.Append(p.Text("itemId"), p.Text("delta"), true),
            ["item/reasoning/textDelta"] = static (events, p) =>
                events.Append(p.Text("itemId"), p.Text("delta"), true),
            ["item/commandExecution/outputDelta"] = static (events, p) => events.Printed(p),
            ["turn/plan/updated"] = static (events, p) => events.Plan(p),
            ["thread/tokenUsage/updated"] = static (events, p) => events.Usage(p.Obj("tokenUsage")),
            ["account/rateLimits/updated"] = static (events, p) => events.Limits(p),
            ["thread/name/updated"] = static (events, p) => events.Named(p),
            ["error"] = static (events, p) => events.Failed(p),
            ["turn/completed"] = static (events, p) => events.Completed(p.Obj("turn")),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    public void Handle(string method, JsonObject p)
    {
        if (Handlers.TryGetValue(method, out var handle))
        {
            handle(this, p);
        }
    }

    void Printed(JsonObject p)
    {
        if (tools.TryGetValue(p.Text("itemId"), out var running))
        {
            Change(running with { Output = ChatLimits.Clip(running.Output + p.Text("delta")) });
        }
    }

    void Plan(JsonObject p) => Emit(new PlanChanged(
    [
        .. p.Items("plan").Select(static step => new PlanStep(step.Text("step"),
            step.Str("status") switch
            {
                "completed" => PlanStatus.Done,
                "inProgress" => PlanStatus.Active,
                _ => PlanStatus.Pending,
            })),
    ]));

    void Limits(JsonObject p)
    {
        if (CodexProvider.Quota(p.Obj("rateLimits"), DateTimeOffset.UtcNow) is { } quota)
        {
            Emit(new QuotaChanged(quota));
        }
    }

    void Named(JsonObject p)
    {
        if (p.Str("threadName") is { Length: > 0 } name)
        {
            Emit(new TitleChanged(name));
        }
    }

    // An error that is retried is only told; one that is not ends the turn with it.
    void Failed(JsonObject p)
    {
        var message = p.Obj("error").Str("message") ?? "Codex reported an error.";
        if (p.Flag("willRetry"))
        {
            Emit(new NoticeAdded(message));
        }
        else
        {
            error = message;
        }
    }

    void Completed(JsonObject? turn)
    {
        foreach (var call in tools.Values.Where(static c => c.Status == ToolStatus.Running).ToList())
        {
            Change(call with { Status = ToolStatus.Failed });
        }

        texts.Clear();
        var message = turn.Obj("error").Str("message") ?? error;
        error = null;
        Emit(turn.Str("status") switch
        {
            "interrupted" => new TurnEnded(TurnOutcome.Interrupted),
            "failed" => new TurnEnded(TurnOutcome.Failed, message ?? "Codex failed."),
            _ => new TurnEnded(TurnOutcome.Completed),
        });
    }

    void Append(string id, string delta, bool thought)
    {
        if (delta.Length == 0)
        {
            return;
        }

        if (!texts.TryGetValue(id, out var text))
        {
            texts[id] = text = new StringBuilder();
        }

        text.Append(delta);
        Emit(thought ? new ThoughtAdded(id, delta) : new TextAdded(id, delta));
    }

    /// <summary>A completed text only fills what the pieces did not bring.</summary>
    void Fill(string id, string full, bool thought)
    {
        var have = texts.TryGetValue(id, out var text) ? text.ToString() : string.Empty;
        if (full.Length > have.Length && full.StartsWith(have, StringComparison.Ordinal))
        {
            Append(id, full[have.Length..], thought);
        }
    }

    // Items that are text rather than tools.
    static readonly FrozenSet<string> Speech =
        new[] { "agentMessage", "plan", "reasoning", "contextCompaction" }.ToFrozenSet();

    void Item(JsonObject? item, bool completed)
    {
        if (item.Str("id") is not { } id)
        {
            return;
        }

        var type = item.Str("type");
        if (type is not null && Speech.Contains(type))
        {
            if (completed)
            {
                Said(id, type, item);
            }
        }
        else if (Describe(id, type, item) is { } call)
        {
            Ran(call, item, completed);
        }
    }

    // A completed item that is no tool: text, thoughts or a compaction.
    void Said(string id, string type, JsonObject? item)
    {
        if (type == "contextCompaction")
        {
            Emit(new NoticeAdded("The conversation was compacted to free context."));
        }
        else if (type != "reasoning")
        {
            Fill(id, item.Text("text"), false);
        }
        else if (!texts.ContainsKey(id))
        {
            Fill(id, string.Join("\n\n", item.Items("summary").Select(static s => s.ToString())), true);
        }
    }

    void Ran(ToolCall call, JsonObject? item, bool completed)
    {
        var earlier = tools.GetValueOrDefault(call.Id);
        var output = item.Str("aggregatedOutput") ?? Result(item) ?? earlier?.Output ?? string.Empty;
        Change(call with { Output = ChatLimits.Clip(output), Status = StatusOf(item, completed) });
    }

    static ToolStatus StatusOf(JsonObject? item, bool completed) =>
        !completed ? ToolStatus.Running
        : item.Str("status") is "failed" or "declined" ? ToolStatus.Failed
        : ToolStatus.Completed;

    static string? Result(JsonObject? item) =>
        item.Obj("error").Str("message")
        ?? (item.Obj("result") is { } result
            ? string.Join('\n', result.Items("content").Select(static c => c.Str("text"))
                .Where(static c => c is not null))
            : null);

    static ToolCall? Describe(string id, string? type, JsonObject? item)
    {
        ToolCall Make(string title, ToolKind kind) => new(id, title, kind, ToolStatus.Running);
        switch (type)
        {
            case "commandExecution":
                return Make(item.Text("command"), ToolKind.Execute);
            case "fileChange":
                var edits = item.Items("changes").Select(Edit).ToList();
                return Make(edits.Count == 1 ? $"Edit {edits[0].Path}" : $"Edit {edits.Count} files", ToolKind.Edit)
                    with
                { Edits = edits, Files = [.. edits.Select(static e => e.Path)] };
            case "mcpToolCall":
                return Make($"{item.Text("server")}: {item.Text("tool")}", ToolKind.Other);
            case "dynamicToolCall":
                return Make(item.Text("tool"), ToolKind.Other);
            case "webSearch":
                return Make($"Search the web {item.Text("query")}", ToolKind.Fetch);
            case "collabAgentToolCall":
                return Make(item.Str("prompt") ?? item.Text("tool"), ToolKind.Delegate);
            case "imageView":
                return Make($"View {item.Text("path")}", ToolKind.Read);
            default:
                return null;
        }
    }

    internal static FileEdit Edit(JsonNode change)
    {
        var path = change.Text("path");
        var diff = change.Text("diff");
        var kind = change.Obj("kind").Str("type") ?? change.Str("kind");
        if (kind == "add")
        {
            return new(path, null, diff);
        }

        if (kind == "delete")
        {
            return new(path, diff, string.Empty);
        }

        var (before, after) = Sides(diff);
        return new(path, before, after);
    }

    // The old and new text of the hunks of a unified diff.
    static (string Before, string After) Sides(string diff)
    {
        var before = new StringBuilder();
        var after = new StringBuilder();
        var inHunk = false;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                inHunk = true;
            }
            else if (inHunk && line.Length > 0)
            {
                Side(before, line, '-');
                Side(after, line, '+');
            }
        }

        return (before.ToString(), after.ToString());
    }

    static void Side(StringBuilder side, string line, char own)
    {
        if (line[0] == own || line[0] == ' ')
        {
            side.Append(line.AsSpan(1)).Append('\n');
        }
    }

    void Change(ToolCall call)
    {
        tools[call.Id] = call;
        Emit(new ToolChanged(call));
    }

    void Usage(JsonObject? usage)
    {
        var last = Read(usage.Obj("last"));
        var now = Read(usage.Obj("total"));
        var delta = total is { } before && now.Input >= before.Input && now.CachedInput >= before.CachedInput
                    && now.Output >= before.Output
            ? new TokenUsage(now.Input - before.Input, now.CachedInput - before.CachedInput, now.Output - before.Output)
            : last;
        total = now;
        if (delta.Total > 0)
        {
            Emit(new UsageAdded(Model, delta));
        }

        if (usage.Long("modelContextWindow") is > 0 and var size)
        {
            Emit(new ContextChanged(usage.Obj("last").Long("totalTokens"), size));
        }

        // Cached tokens are part of the input count, and reasoning is part of the output count.
        static TokenUsage Read(JsonObject? part) => new(
            Math.Max(0, part.Long("inputTokens") - part.Long("cachedInputTokens")),
            part.Long("cachedInputTokens"), part.Long("outputTokens"));
    }
}
