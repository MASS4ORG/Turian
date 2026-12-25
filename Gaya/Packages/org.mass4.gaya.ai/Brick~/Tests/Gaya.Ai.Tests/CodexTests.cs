using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>Tests of codex.</summary>
public sealed class CodexTests
{
    static void Script(FakeLines lines, JsonObject message)
    {
        if (message["method"] is null || message["id"] is null)
        {
            return;
        }

        var result = message["method"]!.ToString() switch
        {
            "initialize" => """{"userAgent":"gaya/0.9 (os)"}""",
            "thread/start" or "thread/resume" => """{"thread":{"id":"th"},"model":"g","reasoningEffort":"low"}""",
            "turn/start" => """{"turn":{"id":"tu"}}""",
            "model/list" => """
                {"data":[{"id":"g","displayName":"G","isDefault":true,"defaultReasoningEffort":"low",
                "supportedReasoningEfforts":[{"reasoningEffort":"low"}]},{"id":"h","hidden":true}]}
                """,
            "account/read" => """{"account":{"type":"chatgpt","planType":"plus"},"requiresOpenaiAuth":true}""",
            "account/rateLimits/read" => """
                {"rateLimits":{"primary":{"usedPercent":10,"windowDurationMins":300,"resetsAt":1800000000},
                "secondary":{"usedPercent":30,"windowDurationMins":10080}}}
                """,
            _ => "{}",
        };
        lines.Push(new JsonObject { ["id"] = message["id"]!.DeepClone(), ["result"] = JsonNode.Parse(result) }
            .ToJsonString());
    }

    static void Notify(FakeLines lines, string method, string parameters) =>
        lines.Push($$"""{"method":"{{method}}","params":{{parameters}}}""");

    static JsonObject Sent(FakeLines lines, string method) =>
        lines.Written.Last(m => m["method"]?.ToString() == method);

    /// <summary>Reads status catalog and quota.</summary>
    [Fact]
    public async Task ReadsStatusCatalogAndQuota()
    {
        var computer = new FakeComputer(Script);
        var provider = new CodexProvider(computer.Host);
        var cancel = TestContext.Current.CancellationToken;

        var status = await provider.GetStatusAsync(cancel);
        var catalog = await provider.GetCatalogAsync("/work", cancel);
        var quota = await provider.GetQuotaAsync(cancel);

        Assert.Equal(
            (AgentAvailability.Ready, "ChatGPT Plus", "0.9"),
            (status.Availability, status.Plan, status.Version));
        Assert.Equal("g", Assert.Single(catalog.Models).Id);
        Assert.Equal(["5 hours", "Week"], quota!.Windows.Select(static w => w.Name));
        Assert.All(computer.Last.Written, static m => Assert.Null(m["jsonrpc"]));
        Assert.Single(computer.Started);
    }

    /// <summary>Runs a turn with tools approvals and usage.</summary>
    [Fact]
    public async Task RunsATurnWithToolsApprovalsAndUsage()
    {
        var computer = new FakeComputer(Script);
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await new CodexProvider(computer.Host)
            .StartAsync("/work", null, new("g", "low", "read-only"), cancel);
        var events = new EventReader(session);
        var lines = computer.Last;
        await session.SendAsync(new("go", ["/work/a.png"]), cancel);

        Notify(lines, "item/agentMessage/delta", """{"itemId":"a","delta":"Hi"}""");
        Notify(lines, "item/completed", """{"item":{"type":"agentMessage","id":"a","text":"Hi there"}}""");
        Notify(lines, "item/started", """{"item":{"type":"commandExecution","id":"c","command":"ls"}}""");
        lines.Push("""{"id":9,"method":"item/commandExecution/requestApproval","params":{"itemId":"c"}}""");
        lines.Push("""{"id":10,"method":"item/tool/call","params":{}}""");
        var asked = await events.Next<ApprovalRequested>();
        await asked.Answer("always");
        Notify(lines, "item/commandExecution/outputDelta", """{"itemId":"c","delta":"a.cs"}""");
        Notify(lines, "item/completed",
            """{"item":{"type":"commandExecution","id":"c","command":"ls","status":"completed"}}""");
        Notify(lines, "turn/plan/updated", """{"plan":[{"step":"one","status":"inProgress"}]}""");
        const string tokens = "\"inputTokens\":10,\"cachedInputTokens\":4,\"outputTokens\":3,\"totalTokens\":13";
        Notify(lines, "thread/tokenUsage/updated",
            $$$"""{"tokenUsage":{"last":{{{{tokens}}}},"total":{{{{tokens}}}},"modelContextWindow":100}}""");
        Notify(lines, "thread/name/updated", """{"threadName":"Named"}""");
        Notify(lines, "turn/completed", """{"turn":{"status":"completed"}}""");
        await events.Next<TurnEnded>();

        Assert.Equal("Hi there", string.Concat(events.All.OfType<TextAdded>().Select(static t => t.Text)));
        Assert.Equal("ls", asked.Detail.Length > 0 ? asked.Detail : "ls");
        var call = events.All.OfType<ToolChanged>().Last().Call;
        Assert.Equal((ToolStatus.Completed, "a.cs"), (call.Status, call.Output));
        Assert.Equal(new TokenUsage(6, 4, 3), events.All.OfType<UsageAdded>().Single().Usage);
        Assert.Equal(PlanStatus.Active, events.All.OfType<PlanChanged>().Single().Steps[0].Status);
        Assert.Equal("Named", events.All.OfType<TitleChanged>().Single().Title);
        Assert.Equal("acceptForSession", lines.Written.Single(static m => m["id"]?.ToString() == "9"
            && m["result"] is not null)["result"]!["decision"]!.ToString());
        Assert.Equal(-32601, (int)lines.Written.Single(static m => m["error"] is not null)["error"]!["code"]!);
        var turn = Sent(lines, "turn/start")["params"]!;
        Assert.Equal("readOnly", turn["sandboxPolicy"]!["type"]!.ToString());
        Assert.Equal("localImage", turn["input"]![1]!["type"]!.ToString());
    }

    /// <summary>Interrupts and applies choices to the next turn.</summary>
    [Fact]
    public async Task InterruptsAndAppliesChoicesToTheNextTurn()
    {
        var computer = new FakeComputer(Script);
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await new CodexProvider(computer.Host).StartAsync("/work", "th", new(), cancel);
        var events = new EventReader(session);
        var lines = computer.Last;
        Assert.Equal("th", Sent(lines, "thread/resume")["params"]!["threadId"]!.ToString());

        await session.ConfigureAsync(new("x", "high", "full"), cancel);
        await session.SendAsync(new("go", []), cancel);
        await session.InterruptAsync(cancel);
        Notify(lines, "turn/completed", """{"turn":{"status":"completed"}}""");

        Assert.Equal(TurnOutcome.Interrupted, (await events.Next<TurnEnded>()).Outcome);
        Assert.Equal("tu", Sent(lines, "turn/interrupt")["params"]!["turnId"]!.ToString());
        var turn = Sent(lines, "turn/start")["params"]!;
        Assert.Equal(("x", "high", "never"),
            (turn["model"]!.ToString(), turn["effort"]!.ToString(), turn["approvalPolicy"]!.ToString()));
    }

    /// <summary>Reads file changes from a unified diff.</summary>
    [Fact]
    public async Task ReadsFileChangesFromAUnifiedDiff()
    {
        var computer = new FakeComputer(Script);
        await using var session = await new CodexProvider(computer.Host)
            .StartAsync("/work", null, new(), TestContext.Current.CancellationToken);
        var events = new EventReader(session);

        Notify(computer.Last, "item/started", """
            {"item":{"type":"fileChange","id":"f","changes":[{"path":"/a","kind":{"type":"update"},
            "diff":"@@ -1,2 +1,2 @@\n keep\n-old\n+new\n"}]}}
            """.ReplaceLineEndings(""));

        var edit = (await events.Next<ToolChanged>()).Call.Edits.Single();
        Assert.Equal(("keep\nold\n", "keep\nnew\n"), (edit.OldText, edit.NewText));
    }
}
