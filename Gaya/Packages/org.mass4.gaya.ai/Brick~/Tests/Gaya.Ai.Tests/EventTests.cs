using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>What the agents' messages become, fed to the translators directly.</summary>
public sealed class EventTests
{
    static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;

    static T Last<T>(List<AgentEvent> events) where T : AgentEvent => events.OfType<T>().Last();

    /// <summary>ACP plans, choices, titles, usage and tools.</summary>
    [Fact]
    public void TranslatesAcpUpdates()
    {
        var events = new List<AgentEvent>();
        var updates = new AcpUpdates(new AcpConfig()) { Emit = events.Add };
        string[] messages =
        [
            """
            {"sessionUpdate":"plan","entries":[{"content":"a","status":"completed"},
            {"content":"b","status":"in_progress"},{"content":"c"}]}
            """,
            """{"sessionUpdate":"current_mode_update","currentModeId":"plan"}""",
            """{"sessionUpdate":"config_option_update","configOptions":[]}""",
            """{"sessionUpdate":"session_info_update","title":"Named"}""",
            """{"sessionUpdate":"session_info_update"}""",
            """{"sessionUpdate":"usage_update","size":10,"used":2,"cost":{"currency":"USD","amount":1}}""",
            """{"sessionUpdate":"unknown"}""",
        ];
        foreach (var message in messages)
        {
            updates.Handle(Parse(message));
        }

        updates.Handle(null);

        Assert.Equal([PlanStatus.Done, PlanStatus.Active, PlanStatus.Pending],
            Last<PlanChanged>(events).Steps.Select(static s => s.Status));
        Assert.Equal(2, events.OfType<ChoicesChanged>().Count());
        Assert.Equal("Named", Assert.Single(events.OfType<TitleChanged>()).Title);
        Assert.Equal(2, Last<ContextChanged>(events).Used);

        foreach (var (kind, expected) in new[]
                 {
                     ("read", ToolKind.Read), ("delete", ToolKind.Edit), ("search", ToolKind.Search),
                     ("fetch", ToolKind.Fetch), ("think", ToolKind.Other),
                 })
        {
            updates.Handle(Parse($$"""{"sessionUpdate":"tool_call","toolCallId":"t","kind":"{{kind}}"}"""));
            Assert.Equal(expected, Last<ToolChanged>(events).Call.Kind);
        }

        updates.Handle(Parse("""
            {"sessionUpdate":"tool_call_update","toolCallId":"t","status":"failed","rawOutput":{"output":"raw"},
            "locations":[{"path":"/a"}]}
            """));
        var call = Last<ToolChanged>(events).Call;
        Assert.Equal((ToolStatus.Failed, "raw", "/a"), (call.Status, call.Output, call.Files[0]));
    }

    /// <summary>Claude's tools have a kind, a title, changes and a plan.</summary>
    [Theory]
    [InlineData("Read", """{"file_path":"/a"}""", "Read /a")]
    [InlineData("Bash", """{"command":"ls"}""", "ls")]
    [InlineData("Grep", """{"pattern":"x"}""", "Grep x")]
    [InlineData("WebSearch", """{"query":"q"}""", "WebSearch q")]
    [InlineData("Task", """{"description":"d"}""", "Task d")]
    [InlineData("Edit", """{"file_path":"/a","old_string":"o","new_string":"n"}""", "Edit /a")]
    [InlineData("MultiEdit", """{"file_path":"/a","edits":[{"old_string":"o","new_string":"n"}]}""", "MultiEdit /a")]
    [InlineData("Write", """{"file_path":"/a","content":"c"}""", "Write /a")]
    [InlineData("NotebookEdit", """{"notebook_path":"/a","new_source":"c"}""", "NotebookEdit /a")]
    [InlineData("Unknown", "{}", "Unknown")]
    public void NamesClaudeTools(string name, string input, string title)
    {
        var call = ClaudeTools.Call("1", name, Parse(input));

        Assert.Equal(title, call.Title);
        Assert.Equal(call.Kind == ToolKind.Edit ? 1 : 0, call.Edits.Count);
    }

    /// <summary>Claude's todo list is the plan.</summary>
    [Fact]
    public void ReadsClaudePlans()
    {
        var plan = ClaudeTools.Plan(Parse("""
            {"todos":[{"content":"a","status":"completed"},{"content":"b","status":"in_progress"},{"content":"c"}]}
            """));

        Assert.Equal([PlanStatus.Done, PlanStatus.Active, PlanStatus.Pending], plan!.Select(static s => s.Status));
        Assert.Null(ClaudeTools.Plan([]));
    }

    /// <summary>Claude's whole messages, subagents, limits and the ends of turns.</summary>
    [Fact]
    public void TranslatesClaudeMessages()
    {
        var events = new List<AgentEvent>();
        var stream = new ClaudeStream { Emit = events.Add };
        void Say(string json) => stream.Handle(Parse(json));

        Say("""{"type":"system","subtype":"init","model":"m"}""");
        Say("""{"type":"system","subtype":"compact_boundary"}""");
        Say("""
            {"type":"assistant","message":{"id":"1","content":[{"type":"thinking","thinking":"hm"},
            {"type":"text","text":"hi"},{"type":"tool_use","id":"a","name":"Task","input":{"description":"d"}},
            {"type":"tool_use","id":"p","name":"TodoWrite","input":{"todos":[]}}],"usage":{"input_tokens":3}}}
            """);
        Say("""
            {"type":"assistant","parent_tool_use_id":"a","message":{"content":[
            {"type":"tool_use","id":"b","name":"Bash","input":{"command":"ls"}}]}}
            """);
        Say("""
            {"type":"assistant","parent_tool_use_id":"gone","message":{"content":[
            {"type":"tool_use","id":"c","name":"Bash","input":{}}]}}
            """);
        Say("""
            {"type":"user","message":{"content":[
            {"type":"tool_result","tool_use_id":"a","content":[{"text":"done"}]},
            {"type":"tool_result","tool_use_id":"none","content":"x"}]}}
            """);
        Say("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"five_hour"}}""");
        Say("""
            {"type":"rate_limit_event","rate_limit_info":{"utilization":0.5,"rateLimitType":"five_hour",
            "resetsAt":1800000000}}
            """);
        Say("""{"type":"rate_limit_event","rate_limit_info":{}}""");

        Assert.Equal(("hm", "hi"), (Last<ThoughtAdded>(events).Text, Last<TextAdded>(events).Text));
        Assert.Equal("ls\ndone", Last<ToolChanged>(events).Call.Output);
        Assert.Single(events.OfType<PlanChanged>());
        Assert.Equal([100d, 50d], events.OfType<QuotaChanged>().Select(static q => q.Quota.Windows[0].UsedPercent));

        Say("""
            {"type":"result","is_error":true,"errors":["boom"],"usage":{"input_tokens":1,"output_tokens":2}}
            """);
        Assert.Equal((TurnOutcome.Failed, "boom"), (Last<TurnEnded>(events).Outcome, Last<TurnEnded>(events).Error));
        Assert.Equal(2, Last<UsageAdded>(events).Usage.Output);
        Say("""{"type":"result","subtype":"error_max_turns","result":"too long"}""");
        Assert.Equal("too long", Last<TurnEnded>(events).Error);
        Say("""{"type":"result","terminal_reason":"aborted_streaming"}""");
        Assert.Equal(TurnOutcome.Interrupted, Last<TurnEnded>(events).Outcome);
        Say("""{"type":"result","modelUsage":{"other":{"contextWindow":5},"m":{"contextWindow":9}}}""");
        Assert.Equal(9, Last<ContextChanged>(events).Size);
    }

    /// <summary>Codex's items of every kind, its errors and limits.</summary>
    [Fact]
    public void TranslatesCodexNotifications()
    {
        var events = new List<AgentEvent>();
        var codex = new CodexEvents { Emit = events.Add };
        void Note(string method, string json) => codex.Handle(method, Parse(json));
        void Item(string json) => Note("item/completed", $$"""{"item":{{json}}}""");

        Note("unknown", "{}");
        Note("item/reasoning/textDelta", """{"itemId":"r","delta":""}""");
        Note("item/reasoning/summaryTextDelta", """{"itemId":"r","delta":"a"}""");
        Item("""{"id":"q","type":"reasoning","summary":["one","two"]}""");
        Item("""{"id":"z","type":"contextCompaction"}""");
        Item("""{"id":"w","type":"whatever"}""");
        Item("""{"type":"reasoning"}""");
        Note("item/started", """{"item":{"id":"s","type":"plan"}}""");
        Note("item/commandExecution/outputDelta", """{"itemId":"none","delta":"x"}""");

        foreach (var (item, title) in new[]
                 {
                     ("""{"id":"1","type":"mcpToolCall","server":"s","tool":"t","result":{"content":[{"text":"o"}]}}""",
                         "s: t"),
                     ("""{"id":"2","type":"dynamicToolCall","tool":"d","error":{"message":"bad"}}""", "d"),
                     ("""{"id":"3","type":"webSearch","query":"q","status":"declined"}""", "Search the web q"),
                     ("""{"id":"4","type":"collabAgentToolCall","prompt":"p"}""", "p"),
                     ("""{"id":"5","type":"imageView","path":"/i"}""", "View /i"),
                     ("""
                      {"id":"6","type":"fileChange","changes":[{"path":"/a","kind":{"type":"add"},"diff":"x"},
                      {"path":"/b","kind":"delete","diff":"y"}]}
                      """, "Edit 2 files"),
                     ("""
                      {"id":"7","type":"fileChange","changes":[{"path":"/c","diff":"h\n@@ 1\n a\n-b\n+c\n"}]}
                      """, "Edit /c"),
                 })
        {
            Item(item);
            Assert.Equal(title, Last<ToolChanged>(events).Call.Title);
        }

        Assert.Equal(("a\nb\n", "a\nc\n"),
            (Last<ToolChanged>(events).Call.Edits[0].OldText, Last<ToolChanged>(events).Call.Edits[0].NewText));
        Note("account/rateLimits/updated",
            """{"rateLimits":{"primary":{"usedPercent":1,"windowDurationMins":2880},"secondary":{"usedPercent":2}}}""");
        Note("account/rateLimits/updated", """{"rateLimits":{"primary":{"usedPercent":1,"windowDurationMins":120}}}""");
        Note("account/rateLimits/updated", "{}");
        Assert.Equal(["2 hours"], Last<QuotaChanged>(events).Quota.Windows.Select(static w => w.Name));
        Assert.Equal(["2 days", "secondary"],
            events.OfType<QuotaChanged>().First().Quota.Windows.Select(static w => w.Name));
        Note("thread/name/updated", "{}");
        Note("error", """{"willRetry":true}""");
        Assert.Equal("Codex reported an error.", Last<NoticeAdded>(events).Text);
        Note("error", """{"error":{"message":"down"}}""");
        Note("turn/completed", """{"turn":{"status":"failed"}}""");
        Assert.Equal("down", Last<TurnEnded>(events).Error);
        Note("turn/completed", """{"turn":{"status":"interrupted"}}""");
        Assert.Equal(TurnOutcome.Interrupted, Last<TurnEnded>(events).Outcome);
    }
}
