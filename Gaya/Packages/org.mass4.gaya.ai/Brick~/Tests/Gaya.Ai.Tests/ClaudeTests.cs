using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>Tests of claude.</summary>
public sealed class ClaudeTests
{
    const string Initialize = """
        {"models":[{"value":"default","displayName":"Default","supportsEffort":true,
          "supportedEffortLevels":["low","high"]},{"value":"haiku","displayName":"Haiku"}],
         "account":{"subscriptionType":"Claude Pro"},"claude_code_version":"2.1.0"}
        """;

    const string Usage = """
        {"session":{"total_cost_usd":0,"model_usage":{}},"rate_limits_available":true,
         "rate_limits":{"five_hour":{"utilization":51,"resets_at":"2026-12-23T20:00:00+00:00"},
         "seven_day":{"utilization":20,"resets_at":null},"seven_day_opus":null}}
        """;

    static void Script(FakeLines lines, JsonObject message, string initialize = Initialize)
    {
        if (message["type"]!.ToString() != "control_request")
        {
            return;
        }

        var response = message["request"]!["subtype"]!.ToString() switch
        {
            "initialize" => initialize,
            "get_usage" => Usage,
            _ => "{}",
        };
        lines.Push(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject
            {
                ["subtype"] = "success",
                ["request_id"] = message["request_id"]!.ToString(),
                ["response"] = JsonNode.Parse(response),
            },
        }.ToJsonString());
    }

    static async Task<(FakeComputer Computer, IAgentSession Session, EventReader Events)> Start(
        AgentChoices? choices = null, string? sessionId = null)
    {
        var computer = new FakeComputer(static (l, m) => Script(l, m));
        var session = await new ClaudeProvider(computer.Host).StartAsync("/work", sessionId, choices ?? new(),
            TestContext.Current.CancellationToken);
        return (computer, session, new EventReader(session));
    }

    static void Stream(FakeLines lines, string raw) =>
        lines.Push($$"""{"type":"stream_event","event":{{raw}},"parent_tool_use_id":null}""");

    static string Result(long input, double cost, string subtype = "success") => $$$$"""
        {"type":"result","subtype":"{{{{subtype}}}}","is_error":false,"total_cost_usd":{{{{cost}}}},
         "modelUsage":{"m":{"inputTokens":{{{{input}}}},"outputTokens":5,"cacheReadInputTokens":2,
         "cacheCreationInputTokens":1,"costUSD":{{{{cost}}}},"contextWindow":1000}}}
        """.ReplaceLineEndings("");

    /// <summary>A change the program refuses is an error with its words.</summary>
    [Fact]
    public async Task ReportsARefusedRequest()
    {
        var computer = new FakeComputer(static (l, m) =>
        {
            if (m["request"]?["subtype"]?.ToString() != "set_model")
            {
                Script(l, m);
                return;
            }

            l.Push($$$"""
                {"type":"control_response","response":{"subtype":"error","error":"no such model",
                "request_id":"{{{m["request_id"]}}}"}}
                """.ReplaceLineEndings(""));
        });
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await new ClaudeProvider(computer.Host).StartAsync("/work", null, new(), cancel);

        var error = await Assert.ThrowsAsync<AgentException>(() => session.ConfigureAsync(new(Model: "x"), cancel));

        Assert.Equal("no such model", error.Message);
    }

    /// <summary>Reads status catalog and quota from one process.</summary>
    [Fact]
    public async Task ReadsStatusCatalogAndQuotaFromOneProcess()
    {
        var computer = new FakeComputer(static (l, m) => Script(l, m));
        var provider = new ClaudeProvider(computer.Host);
        var cancel = TestContext.Current.CancellationToken;

        var status = await provider.GetStatusAsync(cancel);
        var catalog = await provider.GetCatalogAsync("/work", cancel);
        var quota = await provider.GetQuotaAsync(cancel);

        Assert.Equal((AgentAvailability.Ready, "Claude Pro", "2.1.0"),
            (status.Availability, status.Plan, status.Version));
        Assert.Equal(["low", "high"], catalog.Models[0].Efforts);
        Assert.True(catalog.Models[0].IsDefault);
        Assert.Equal(["5 hours", "Week"], quota!.Windows.Select(static w => w.Name));
        Assert.Single(computer.Started);
        Assert.Contains("--no-session-persistence", computer.Last.Launch.Arguments);
        Assert.Contains("--safe-mode", computer.Last.Launch.Arguments);
        Assert.True(computer.Last.Disposed);
    }

    /// <summary>No account means signed out.</summary>
    [Fact]
    public async Task NoAccountMeansSignedOut()
    {
        var computer = new FakeComputer(static (l, m) => Script(l, m, """{"models":[]}"""));

        var status = await new ClaudeProvider(computer.Host).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AgentAvailability.SignedOut, status.Availability);
        Assert.Equal(["auth", "login"], status.SignIn!.Arguments);
    }

    /// <summary>Streams text once and reports tools and usage differences.</summary>
    [Fact]
    public async Task StreamsTextOnceAndReportsToolsAndUsageDifferences()
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        await session.SendAsync(new("hi", ["/work/a.cs"]), TestContext.Current.CancellationToken);
        var lines = computer.Last;
        lines.Push("not json");
        lines.Push("""{"type":"something_new"}""");
        lines.Push("""{"type":"system","subtype":"init","session_id":"s1","model":"m"}""");
        Stream(lines, """{"type":"message_start","message":{"id":"m1"}}""");
        Stream(lines, """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}""");
        lines.Push("""{"type":"assistant","message":{"id":"m1","content":[{"type":"text","text":"Hello"}]}}""");
        lines.Push("""
            {"type":"assistant","message":{"id":"m1","content":[{"type":"tool_use","id":"t1","name":"Edit",
            "input":{"file_path":"/work/a.cs","old_string":"a","new_string":"b"}}]}}
            """.ReplaceLineEndings(""));
        lines.Push("""
            {"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1",
            "content":[{"type":"text","text":"done"}]}]}}
            """.ReplaceLineEndings(""));
        lines.Push(Result(10, 0.5));
        await events.Next<TurnEnded>();
        lines.Push(Result(14, 0.75));
        await events.Next<TurnEnded>();

        Assert.Equal("Hello", string.Concat(events.All.OfType<TextAdded>().Select(static t => t.Text)));
        Assert.Single(events.All.OfType<TextAdded>().Select(static t => t.MessageId).Distinct());
        Assert.Equal("s1", events.All.OfType<SessionStarted>().Single().SessionId);
        var tool = events.All.OfType<ToolChanged>().Last().Call;
        Assert.Equal((ToolKind.Edit, ToolStatus.Completed, "done"), (tool.Kind, tool.Status, tool.Output));
        Assert.Equal(new FileEdit("/work/a.cs", "a", "b"), tool.Edits.Single());
        var used = events.All.OfType<UsageAdded>().Select(static u => u.Usage).ToList();
        Assert.Equal([new TokenUsage(11, 2, 5, 0.5m), new TokenUsage(4, 0, 0, 0.25m)], used);
        var sent = lines.Written.Single(static m => m["type"]!.ToString() == "user");
        var text = sent["message"]!["content"]![0]!["text"];
        Assert.Equal("hi @/work/a.cs", text!.ToString());
    }

    /// <summary>Answers permission requests.</summary>
    [Theory]
    [InlineData("allow", "allow", false)]
    [InlineData("always", "allow", true)]
    [InlineData("deny", "deny", false)]
    [InlineData(null, "deny", false)]
    public async Task AnswersPermissionRequests(string? option, string behavior, bool updates)
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        computer.Last.Push("""
            {"type":"control_request","request_id":"p1","request":{"subtype":"can_use_tool","tool_name":"Bash",
            "input":{"command":"ls"},"tool_use_id":"t1","permission_suggestions":[{"type":"addRules"}]}}
            """.ReplaceLineEndings(""));
        var asked = await events.Next<ApprovalRequested>();

        await asked.Answer(option);
        await asked.Answer("allow");

        var replies = computer.Last.Written.Where(static m => m["type"]!.ToString() == "control_response").ToList();
        var response = Assert.Single(replies)["response"]!["response"]!;
        Assert.Equal(behavior, response["behavior"]!.ToString());
        Assert.Equal(updates, response["updatedPermissions"] is not null);
        Assert.Equal("ls", asked.Detail);
    }

    /// <summary>The lasting answer names what it grants and for how long.</summary>
    [Theory]
    [InlineData("""[{"type":"setMode","mode":"acceptEdits","destination":"session"}]""",
        "Allow all edits for this session")]
    [InlineData("""
        [{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"git push:*"},{"toolName":"WebSearch"}],
        "behavior":"allow","destination":"localSettings"}]
        """, "Allow Bash(git push:*), WebSearch always (saved in Claude's settings)")]
    [InlineData("""[{"type":"addDirectories","directories":["/tmp"],"destination":"session"}]""",
        "Allow /tmp for this session")]
    public void TheLastingAnswerSaysWhatItGrants(string updates, string label) =>
        Assert.Equal(label, ClaudeTools.Grant(JsonNode.Parse(updates)!.AsArray()));

    /// <summary>Asks every question and allows with the answers.</summary>
    [Fact]
    public async Task AsksEveryQuestionAndAllowsWithTheAnswers()
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        computer.Last.Push("""
            {"type":"control_request","request_id":"q","request":{"subtype":"can_use_tool",
            "tool_name":"AskUserQuestion",
            "input":{"questions":[{"question":"A?","options":[{"label":"x"}]},
            {"question":"B?","options":[{"label":"y"}]}]}}}
            """.ReplaceLineEndings(""));
        var first = await events.Next<ApprovalRequested>();
        var second = await events.Next<ApprovalRequested>();

        await first.Answer("x");
        await second.Answer("y");

        var response = computer.Last.Written.Single(static m => m["type"]!.ToString() == "control_response");
        Assert.Equal("y", response["response"]!["response"]!["updatedInput"]!["answers"]!["B?"]!.ToString());
    }

    /// <summary>Cancelled request closes.</summary>
    [Fact]
    public async Task CancelledRequestCloses()
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        computer.Last.Push("""
            {"type":"control_request","request_id":"p1","request":{"subtype":"can_use_tool","tool_name":"Bash"}}
            """);
        computer.Last.Push("""{"type":"control_cancel_request","request_id":"p1"}""");
        var asked = await events.Next<ApprovalRequested>();

        Assert.Equal(asked.Id, (await events.Next<ApprovalClosed>()).Id);
        await asked.Answer("allow");
        Assert.DoesNotContain(computer.Last.Written, static m => m["type"]!.ToString() == "control_response");
    }

    /// <summary>Interrupt ends the turn as interrupted.</summary>
    [Fact]
    public async Task InterruptEndsTheTurnAsInterrupted()
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        var cancel = TestContext.Current.CancellationToken;
        await session.SendAsync(new("go", []), cancel);

        await session.InterruptAsync(cancel);
        computer.Last.Push(Result(1, 0, "error_during_execution"));

        Assert.Equal(TurnOutcome.Interrupted, (await events.Next<TurnEnded>()).Outcome);
    }

    /// <summary>Configures running and restarts for full access.</summary>
    [Fact]
    public async Task ConfiguresRunningAndRestartsForFullAccess()
    {
        var (computer, session, events) = await Start(sessionId: "old");
        await using var _ = session;
        var cancel = TestContext.Current.CancellationToken;
        var first = computer.Last;

        await session.ConfigureAsync(new("haiku", "low", "plan"), cancel);
        Assert.Equal(["initialize", "get_usage", "set_model", "apply_flag_settings", "set_permission_mode"],
            first.Written.Select(static m => m["request"]!["subtype"]!.ToString()));

        await session.ConfigureAsync(new(Mode: "bypassPermissions"), cancel);

        Assert.True(first.Disposed);
        var arguments = computer.Last.Launch.Arguments;
        Assert.Contains("--allow-dangerously-skip-permissions", arguments);
        Assert.Contains("--resume", arguments);
        Assert.Contains("old", arguments);
        Assert.Contains("haiku", arguments);
    }

    /// <summary>Death during a turn fails with the error tail.</summary>
    [Fact]
    public async Task DeathDuringATurnFailsWithTheErrorTail()
    {
        var (computer, session, events) = await Start();
        await using var _ = session;
        await session.SendAsync(new("go", []), TestContext.Current.CancellationToken);

        computer.Last.End("boom");

        var end = await events.Next<TurnEnded>();
        Assert.Equal(TurnOutcome.Failed, end.Outcome);
        Assert.Contains("boom", end.Error);
    }

    /// <summary>Unknown session is reported as such.</summary>
    [Fact]
    public async Task UnknownSessionIsReportedAsSuch()
    {
        var computer = new FakeComputer(static (lines, _) =>
        {
            lines.Push("""
                {"type":"result","is_error":true,"startup_failure_reason":"resume_target_not_found",
                "errors":["No conversation found"]}
                """.ReplaceLineEndings(""));
            lines.End();
        });

        var error = await Assert.ThrowsAsync<AgentException>(() => new ClaudeProvider(computer.Host)
            .StartAsync("/work", "gone", new(), TestContext.Current.CancellationToken));

        Assert.True(error.SessionUnknown);
    }
}
