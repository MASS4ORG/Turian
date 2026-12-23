using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>The conversations agents keep themselves: read, continued here and deleted for good.</summary>
public sealed class HistoryTests : IDisposable
{
    const string Id = "0f0e0d0c-0b0a-4908-8706-050403020100";
    const string Work = "/work/my.app";
    readonly TempFolder folder = new();
    readonly FakeClock clock = new();
    readonly ScriptedProvider provider = new() { Kept = new() };

    static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose() => folder.Dispose();

    ChatService Service() => new([provider], folder.Path, new AiSettings(), clock);

    static Task Until(ChatService service, Func<bool> condition) => Eventually.Until(() =>
    {
        service.Update();
        return condition();
    });

    async Task<ChatThread> Listed(ChatService service)
    {
        service.Refresh("fake", Work, force: true);
        await Until(service, () => service.History(Work).Count > 0);
        return service.History(Work)[0];
    }

    string ClaudeFile(string id, params string[] lines)
    {
        var project = Directory.CreateDirectory(Path.Combine(folder.Path, "projects", "-work-my-app")).FullName;
        var path = Path.Combine(project, id + ".jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    ClaudeHistory Claude() => new(new AgentHost
    {
        Variable = name => name == "CLAUDE_CONFIG_DIR" ? folder.Path : null,
    });

    /// <summary>Claude's files are listed by title and read without what the program says in the user's name.</summary>
    [Fact]
    public async Task ReadsClaudesFiles()
    {
        ClaudeFile(Id,
            """{"type":"user","cwd":"/work/my.app","timestamp":"2026-12-01T10:00:00Z","message":{"content":"fix"}}""",
            """{"type":"assistant","message":{"id":"m","content":[{"type":"text","text":"On it."}]}}""",
            """
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"t","name":"Bash","input":{"command":"ls"}}]}}
            """.Trim(),
            """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t","content":"a.txt"}]}}""",
            """{"type":"user","isMeta":true,"message":{"content":"hidden"}}""",
            """{"type":"user","isSidechain":true,"message":{"content":"helper"}}""",
            """{"type":"user","message":{"content":"<command-name>/clear</command-name>"}}""",
            """{"type":"user","message":{"content":[{"type":"text","text":"thanks"}]}}""",
            """{"type":"ai-title","aiTitle":"Fix the app"}""",
            "{\"type\":\"user\",\"message\":{\"cont");
        ClaudeFile("0f0e0d0c-0b0a-4908-8706-050403020101", """{"type":"mode"}""");
        ClaudeFile("0f0e0d0c-0b0a-4908-8706-050403020102",
            """{"type":"user","cwd":"/work/my/app","message":{"content":"other project"}}""");
        ClaudeFile("agent-1", """{"type":"user","message":{"content":"helper"}}""");

        var chat = Assert.Single(await Claude().ListAsync(Work, Token));
        Assert.Equal((Id, "Fix the app"), (chat.SessionId, chat.Title));
        var entries = await Claude().ReadAsync(Work, Id, Token);
        Assert.Equal(["fix", "thanks"], entries.OfType<UserEntry>().Select(static e => e.Text));
        Assert.Equal("On it.", Assert.Single(entries.OfType<AnswerEntry>()).Text);
        var tool = Assert.Single(entries.OfType<ToolEntry>()).Call;
        Assert.Equal(("ls", "a.txt", ToolStatus.Completed), (tool.Title, tool.Output, tool.Status));
    }

    /// <summary>Deleting removes the file with its helpers and nothing that is not named by an id.</summary>
    [Fact]
    public async Task DeletesClaudesFiles()
    {
        var path = ClaudeFile(Id, """{"type":"user","message":{"content":"x"}}""");
        var helpers = Directory.CreateDirectory(Path.ChangeExtension(path, null)).FullName;
        var other = ClaudeFile("notes", "{}");

        await Claude().DeleteAsync(Work, "notes", Token);
        await Claude().DeleteAsync(Work, "../-work-my-app/notes", Token);
        await Claude().DeleteAsync(Work, Id, Token);
        await Claude().DeleteAsync(Work, Id, Token);

        Assert.False(File.Exists(path) || Directory.Exists(helpers));
        Assert.True(File.Exists(other));
        await Assert.ThrowsAsync<AgentException>(() => Claude().ReadAsync(Work, Id, Token));
    }

    /// <summary>Codex lists, reads and deletes through its app server.</summary>
    [Fact]
    public async Task AsksCodex()
    {
        var computer = new FakeComputer(static (lines, message) =>
        {
            var result = message["method"]?.ToString() switch
            {
                "thread/list" => """
                    {"data":[{"id":"a","name":"Named","preview":"p","updatedAt":1800000000},
                    {"id":"b","name":null,"preview":"first line\nsecond","updatedAt":1700000000}],"nextCursor":null}
                    """,
                "thread/read" => """
                    {"thread":{"turns":[{"status":"failed","error":{"message":"limit"},"startedAt":1800000000,"items":[
                    {"type":"userMessage","id":"1","content":[{"type":"text","text":"build"}]},
                    {"type":"commandExecution","id":"2","command":"make","status":"completed","aggregatedOutput":"ok"},
                    {"type":"agentMessage","id":"3","text":"Built."}]}]}}
                    """,
                _ => "{}",
            };
            if (message["id"] is { } id)
            {
                lines.Push(new JsonObject { ["id"] = id.DeepClone(), ["result"] = JsonNode.Parse(result) }
                    .ToJsonString());
            }
        });
        var history = new CodexProvider(computer.Host).History;

        Assert.Equal(["Named", "first line"], (await history.ListAsync(Work, Token)).Select(static c => c.Title));
        var entries = await history.ReadAsync(Work, "a", Token);
        Assert.Equal(["build", "ok", "Built.", "limit"], entries.Select(static e => e switch
        {
            UserEntry user => user.Text,
            ToolEntry tool => tool.Call.Output,
            AnswerEntry answer => answer.Text,
            _ => ((NoticeEntry)e).Text,
        }));
        await history.DeleteAsync(Work, "a", Token);
        Assert.Contains(computer.Last.Written, static m => m["method"]?.ToString() == "thread/delete"
            && m["params"]!["threadId"]!.ToString() == "a");
        Assert.All(computer.Started, static lines => Assert.True(lines.Disposed));
    }

    /// <summary>An ACP agent lists page by page and says a conversation again to show it.</summary>
    [Fact]
    public async Task AsksAnAcpAgent()
    {
        static void Say(FakeLines lines, string kind, string text) => lines.Push(new JsonObject
        {
            ["method"] = "session/update",
            ["params"] = new JsonObject
            {
                ["update"] = new JsonObject
                {
                    ["sessionUpdate"] = kind,
                    ["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
                },
            },
        }.ToJsonString());

        var computer = new FakeComputer(static (lines, message) =>
        {
            if (message["method"]?.ToString() == "session/load")
            {
                Say(lines, "user_message_chunk", "Hel");
                Say(lines, "user_message_chunk", "lo");
                Say(lines, "agent_message_chunk", "Hi");
                Say(lines, "user_message_chunk", "Bye");
            }

            var result = message["method"]?.ToString() switch
            {
                "initialize" => """
                    {"agentCapabilities":{"loadSession":true,"sessionCapabilities":{"list":{},"delete":{}}}}
                    """,
                "session/list" when message["params"]!["cursor"] is null => """
                    {"sessions":[{"sessionId":"a","title":"One","updatedAt":"2026-12-01T10:00:00Z"}],"nextCursor":"n"}
                    """,
                "session/list" => """{"sessions":[{"sessionId":"b","title":"New session - 2026-12-01"}]}""",
                _ => "{}",
            };
            lines.Push(new JsonObject { ["id"] = message["id"]!.DeepClone(), ["result"] = JsonNode.Parse(result) }
                .ToJsonString());
        });
        var history = new AcpProvider("x", "X", new ProcessLaunch("x", [], null, null), host: computer.Host).History;

        Assert.Equal("One", Assert.Single(await history.ListAsync(Work, Token)).Title);
        var entries = await history.ReadAsync(Work, "a", Token);
        Assert.Equal(["Hello", "Bye"], entries.OfType<UserEntry>().Select(static e => e.Text));
        Assert.Equal("Hi", Assert.Single(entries.OfType<AnswerEntry>()).Text);
        await history.DeleteAsync(Work, "a", Token);
        Assert.Contains(computer.Last.Written, static m => m["method"]?.ToString() == "session/delete");
    }

    /// <summary>A conversation of an agent is only the studio's once the user goes on with it.</summary>
    [Fact]
    public async Task GoesOnWithAConversationOfTheAgent()
    {
        provider.Kept!.Chats.Add(new("s", "Elsewhere", clock.GetUtcNow()));
        provider.Kept.Entries.AddRange([new UserEntry("before", [], clock.GetUtcNow()), new AnswerEntry("m", "yes")]);
        using (var service = Service())
        {
            var thread = await Listed(service);
            Assert.Empty(service.Active);
            service.Show(thread);
            await Until(service, () => thread.Entries.Count == 2);

            service.Send(thread, new("after", []));
            await Until(service, () => provider.Sessions is [{ Sent.Count: 1 }]);
            Assert.Equal(["s"], provider.Started);
            Assert.Equal([thread], service.Active);
            Assert.Empty(service.History(Work));
        }

        using var again = Service();
        await Until(again, () => again.Active.Count > 0);
        again.Show(again.Active[0]);
        Assert.Equal(["before", "after"], again.Active[0].Entries.OfType<UserEntry>().Select(static e => e.Text));
        again.Refresh("fake", Work, force: true);
        await Until(again, () => again.Provider("fake") is { Refreshing: false, Status: not null });
        Assert.Empty(again.History(Work));
    }

    /// <summary>A conversation of the studio that went on in a terminal shows what was said there.</summary>
    [Fact]
    public async Task TakesOverWhatWasSaidInATerminal()
    {
        using var service = Service();
        var thread = service.Create("fake", Work);
        service.Send(thread, new("one", []));
        await Until(service, () => provider.Sessions is [{ Sent.Count: 1 }]);
        provider.Sessions[0].Emit(new SessionStarted("s"), new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => thread is { SessionId: "s", State: ChatState.Idle });
        clock.Advance(TimeSpan.FromMinutes(11));
        service.Update();

        var at = clock.GetUtcNow();
        provider.Kept!.Chats.Add(new("s", "Title", at));
        provider.Kept.Entries.AddRange([new UserEntry("one", [], at), new UserEntry("two", [], at)]);
        service.Refresh("fake", Work, force: true);
        await Until(service, () => thread.Entries.Count == 2);
        Assert.Empty(service.History(Work));
    }

    /// <summary>Deleting removes the agent's copy too, and says so when the agent keeps it.</summary>
    [Fact]
    public async Task DeletesTheAgentsCopy()
    {
        provider.Kept!.Chats.Add(new("s", "Elsewhere", clock.GetUtcNow()));
        using var service = Service();
        service.Delete(await Listed(service));
        await Until(service, () => provider.Kept.Deleted is ["s"]);
        Assert.Empty(service.History(Work));
        Assert.Null(service.StorageError);

        provider.Kept.Chats.Add(new("t", "Kept", clock.GetUtcNow()));
        var kept = await Listed(service);
        provider.Kept.Refusal = "locked";
        service.Delete(kept);
        await Until(service, () => service.StorageError is not null);
        Assert.Contains("locked", service.StorageError, StringComparison.Ordinal);
        service.Refresh("fake", Work, force: true);
        await Until(service, () => service.Provider("fake")!.HistoryError == "locked");
    }
}
