using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>Tests of acp.</summary>
public sealed class AcpTests
{
    const string Session = """
        {"sessionId":"s","configOptions":[
        {"id":"model","category":"model","currentValue":"a",
         "options":[{"group":"g","options":[{"value":"a","name":"A"},{"value":"b","name":"B"}]}]},
        {"id":"effort","category":"thought_level","currentValue":"low","options":[{"value":"low"},{"value":"high"}]}],
        "modes":{"currentModeId":"build","availableModes":[{"id":"build","name":"Build"},{"id":"plan","name":"Plan"}]}}
        """;

    static void Reply(FakeLines lines, JsonObject request, string result) =>
        lines.Push(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = request["id"]!.DeepClone(),
            ["result"] = JsonNode.Parse(result),
        }.ToJsonString());

    static Action<FakeLines, JsonObject> Script(string capabilities) => (lines, message) =>
    {
        switch (message["method"]?.ToString())
        {
            case "initialize":
                Reply(lines, message, $$$"""{"agentCapabilities":{{{capabilities}}},"agentInfo":{"version":"1.2"}}""");
                break;
            case "session/new" or "session/resume":
                Reply(lines, message, Session);
                break;
            case "session/load":
                Update(lines, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"old"}}""");
                Reply(lines, message, "{}");
                break;
            case "session/set_config_option":
                Reply(lines, message, "{}");
                break;
            case "session/set_mode" or "session/close":
                Reply(lines, message, "{}");
                break;
        }
    };

    static void Update(FakeLines lines, string update) =>
        lines.Push($$$"""
            {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{{{update}}}}}
            """);

    static AcpProvider Provider(FakeComputer computer) =>
        new("x", "X", new ProcessLaunch("x", ["acp"], null, null), host: computer.Host);

    /// <summary>Reads the catalog once and closes the probe.</summary>
    [Fact]
    public async Task ReadsTheCatalogOnceAndClosesTheProbe()
    {
        var computer = new FakeComputer(Script("""{"sessionCapabilities":{"close":{}}}"""));
        var provider = Provider(computer);
        var cancel = TestContext.Current.CancellationToken;

        var catalog = await provider.GetCatalogAsync("/work", cancel);
        await provider.GetCatalogAsync("/work", cancel);

        Assert.Equal(["a", "b"], catalog.Models.Select(static m => m.Id));
        Assert.All(catalog.Models, static m => Assert.Equal(["low", "high"], m.Efforts));
        Assert.Equal(["build", "plan"], catalog.Modes.Select(static m => m.Id));
        Assert.Single(computer.Started);
        Assert.Contains(computer.Last.Written, static m => m["method"]?.ToString() == "session/close");
    }

    /// <summary>Sign in is detected.</summary>
    [Fact]
    public async Task SignInIsDetected()
    {
        var computer = new FakeComputer(static (lines, message) =>
        {
            if (message["method"]?.ToString() == "initialize")
            {
                Reply(lines, message, "{}");
            }
            else if (message["id"] is { } id)
            {
                lines.Push($$$"""{"id":{{{id}}},"error":{"code":-32000,"message":"Authentication required"}}""");
            }
        });

        var error = await Assert.ThrowsAsync<AgentException>(() =>
            Provider(computer).GetCatalogAsync("/work", TestContext.Current.CancellationToken));

        Assert.True(error.SignInNeeded);
    }

    /// <summary>Runs a prompt with tools permission and cost.</summary>
    [Fact]
    public async Task RunsAPromptWithToolsPermissionAndCost()
    {
        var computer = new FakeComputer(Script("{}"));
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await Provider(computer).StartAsync("/work", null, new("b", "high", "plan"), cancel);
        var events = new EventReader(session);
        var lines = computer.Last;
        await session.SendAsync(new("go", []), cancel);
        var prompt = lines.Written.Single(static m => m["method"]?.ToString() == "session/prompt");

        Update(lines, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"a"}}""");
        Update(lines, """{"sessionUpdate":"tool_call","toolCallId":"t","title":"Edit","kind":"edit"}""");
        Update(lines, """
            {"sessionUpdate":"tool_call_update","toolCallId":"t","status":"completed",
            "content":[{"type":"diff","path":"/f","oldText":"1","newText":"2"}]}
            """.ReplaceLineEndings(""));
        Update(lines, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"b"}}""");
        Update(lines, """{"sessionUpdate":"usage_update","used":5,"size":50,"cost":{"amount":0.5,"currency":"USD"}}""");
        Update(lines, """{"sessionUpdate":"usage_update","used":6,"size":50,"cost":{"amount":0.7,"currency":"USD"}}""");
        Update(lines, """{"sessionUpdate":"brand_new_thing"}""");
        lines.Push("""
            {"id":"p","method":"session/request_permission","params":{"toolCall":{"toolCallId":"t2","title":"Run"},
            "options":[{"optionId":"y","name":"Yes","kind":"allow_once"},{"optionId":"n","kind":"reject_once"}]}}
            """.ReplaceLineEndings(""));
        var asked = await events.Next<ApprovalRequested>();
        await asked.Answer("y");
        Reply(lines, prompt, """{"stopReason":"end_turn"}""");
        Assert.Equal(TurnOutcome.Completed, (await events.Next<TurnEnded>()).Outcome);

        Assert.Equal(2, events.All.OfType<TextAdded>().Select(static t => t.MessageId).Distinct().Count());
        var edit = events.All.OfType<ToolChanged>().Last(static t => t.Call.Id == "t").Call;
        Assert.Equal((ToolStatus.Completed, "Edit"), (edit.Status, edit.Title));
        Assert.Equal(0.7m, events.All.OfType<UsageAdded>().Sum(static u => u.Usage.CostUsd));
        var answer = lines.Written.Single(static m => m["id"]?.ToString() == "p" && m["result"] is not null);
        Assert.Equal("y", answer["result"]!["outcome"]!["optionId"]!.ToString());
        Assert.Equal(["initialize", "session/new", "session/set_config_option", "session/set_config_option",
            "session/set_mode", "session/prompt"],
            lines.Written.Where(static m => m["method"] is not null).Select(static m => m["method"]!.ToString()));
        Assert.All(lines.Written, static m => Assert.Equal("2.0", m["jsonrpc"]!.ToString()));
    }

    /// <summary>Interrupt cancels open permissions.</summary>
    [Fact]
    public async Task InterruptCancelsOpenPermissions()
    {
        var computer = new FakeComputer(Script("{}"));
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await Provider(computer).StartAsync("/work", null, new(), cancel);
        var events = new EventReader(session);
        var lines = computer.Last;
        await session.SendAsync(new("go", []), cancel);
        lines.Push("""{"id":"p","method":"session/request_permission","params":{"options":[]}}""");
        await events.Next<ApprovalRequested>();

        await session.InterruptAsync(cancel);
        Reply(lines, lines.Written.Single(static m => m["method"]?.ToString() == "session/prompt"),
            """{"stopReason":"cancelled"}""");

        Assert.Equal(TurnOutcome.Interrupted, (await events.Next<TurnEnded>()).Outcome);
        var answer = lines.Written.Single(static m => m["result"] is not null);
        Assert.Equal("cancelled", answer["result"]!["outcome"]!["outcome"]!.ToString());
    }

    /// <summary>Continues without replaying history.</summary>
    [Theory]
    [InlineData("""{"sessionCapabilities":{"resume":{}},"loadSession":true}""", "session/resume")]
    [InlineData("""{"loadSession":true}""", "session/load")]
    public async Task ContinuesWithoutReplayingHistory(string capabilities, string method)
    {
        var computer = new FakeComputer(Script(capabilities));
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await Provider(computer).StartAsync("/work", "s", new(), cancel);
        var events = new EventReader(session);

        await events.Next<ChoicesChanged>();

        Assert.Contains(computer.Last.Written, m => m["method"]?.ToString() == method);
        Assert.Empty(events.All.OfType<TextAdded>());
    }

    /// <summary>Process death fails the turn.</summary>
    [Fact]
    public async Task ProcessDeathFailsTheTurn()
    {
        var computer = new FakeComputer(Script("{}"));
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await Provider(computer).StartAsync("/work", null, new(), cancel);
        var events = new EventReader(session);
        await session.SendAsync(new("go", []), cancel);

        computer.Last.End("crashed");

        var end = await events.Next<TurnEnded>();
        Assert.Equal(TurnOutcome.Failed, end.Outcome);
        Assert.Contains("crashed", end.Error);
    }
}
