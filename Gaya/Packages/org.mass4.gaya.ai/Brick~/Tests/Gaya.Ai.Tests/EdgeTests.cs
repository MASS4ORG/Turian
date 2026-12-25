using System.Text.Json.Nodes;

namespace Gaya.Ai.Tests;

/// <summary>What goes wrong around the agents: lost programs, refusals, questions and changed settings.</summary>
[Collection(SerialTests.Name)]
public sealed class EdgeTests : IDisposable
{
    readonly TempFolder folder = new();
    readonly AiSettings settings = new();

    /// <inheritdoc />
    public void Dispose() => folder.Dispose();

    static CancellationToken Cancel => TestContext.Current.CancellationToken;

    static Task Until(ChatService service, Func<bool> condition) => Eventually.Until(() =>
    {
        service.Update();
        return condition();
    });

    // A clock whose timers only fire when the test says so.
    sealed class TickClock : TimeProvider
    {
        public Action? Tick { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Tick = () => callback(state);
            return Substitute.For<ITimer>();
        }
    }

    /// <summary>Changes a running chat, merges plan reports and nudges while there is work.</summary>
    [Fact]
    public async Task ConfiguresRunningChatsAndMergesQuota()
    {
        var provider = new ScriptedProvider();
        var clock = new TickClock();
        using var service = new ChatService([provider], folder.Path, settings, clock);
        service.Refresh("fake", "/work");
        await Until(service, () => provider.QuotaReads > 0 && !service.Providers[0].Refreshing);
        var thread = service.Create("fake", "/work");
        service.Send(thread, new("hi", []));
        await Until(service, () => provider.Sessions is [{ Sent.Count: > 0 }]);
        var nudges = 0;
        service.Changed += () => nudges++;

        service.Configure(thread, new(Effort: "low"));
        provider.Sessions[0].Emit(new ChoicesChanged(new(Model: "m2")));
        provider.Sessions[0].Emit(new QuotaChanged(new([new("Week", 5, null), new("Day", 6, null)],
            DateTimeOffset.UnixEpoch)));
        await Until(service, () => service.Providers[0].Quota?.Windows.Count == 2);
        service.Update();
        nudges = 0;
        clock.Tick!();

        Assert.Equal(("m2", "low"), (thread.Choices.Model, thread.Choices.Effort));
        Assert.Equal(5, service.Providers[0].Quota!.Windows[0].UsedPercent);
        Assert.Equal(1, nudges);
    }

    /// <summary>A refused change is taken back and told.</summary>
    [Fact]
    public async Task TakesBackARefusedChange()
    {
        var session = Substitute.For<IAgentSession>();
        session.Events.Returns(Never());
        session.ConfigureAsync(Arg.Any<AgentChoices>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new AgentException("not now")));
        var provider = Substitute.For<IAgentProvider>();
        provider.Id.Returns("x");
        provider.StartAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<AgentChoices>(),
            Arg.Any<CancellationToken>()).Returns(Task.FromResult(session));
        using var service = new ChatService([provider], folder.Path, settings, new FakeClock());
        var thread = service.Create("x", "/work", new(Model: "a"));
        service.Send(thread, new("hi", []));

        service.Configure(thread, new(Model: "b"));
        await Until(service, () => thread.Entries.OfType<NoticeEntry>().Any());

        Assert.Equal("a", thread.Choices.Model);
    }

    static async IAsyncEnumerable<AgentEvent> Never()
    {
        await Task.Delay(Timeout.Infinite, Cancel);
        yield break;
    }

    /// <summary>A catalog that asks to sign in makes the agent signed out.</summary>
    [Fact]
    public async Task ReportsSignInNeededByTheCatalog()
    {
        var provider = Substitute.For<IAgentProvider>();
        provider.Id.Returns("x");
        provider.GetStatusAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentStatus(AgentAvailability.Ready, "1")));
        provider.GetCatalogAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AgentCatalog>(new AgentException("sign in") { SignInNeeded = true }));
        using var service = new ChatService([provider], folder.Path, settings, new FakeClock());

        service.Refresh("x", "/work");
        await Until(service, () => service.Providers[0] is { Status: not null, Refreshing: false });

        Assert.Equal((AgentAvailability.SignedOut, "1"),
            (service.Providers[0].Status!.Availability, service.Providers[0].Status!.Version));
    }

    static void Codex(FakeLines lines, JsonObject message)
    {
        if (message["method"] is null || message["id"] is null)
        {
            return;
        }

        var result = message["method"]!.ToString() switch
        {
            "thread/start" => """{"thread":{"id":"th"}}""",
            "turn/start" => """{"turn":{"id":"tu"}}""",
            _ => "{}",
        };
        lines.Push(new JsonObject { ["id"] = message["id"]!.DeepClone(), ["result"] = JsonNode.Parse(result) }
            .ToJsonString());
    }

    static string Answered(FakeLines lines, string id) => lines.Written
        .Single(m => m["id"]?.ToString() == id && m["result"] is not null)["result"]!.ToJsonString();

    /// <summary>Codex asks to change files, for permissions and questions, and then dies mid-answer.</summary>
    [Fact]
    public async Task AnswersCodexRequestsAndNoticesItsEnd()
    {
        var computer = new FakeComputer(Codex);
        await using var session = await new CodexProvider(computer.Host).StartAsync("/work", null, new(), Cancel);
        var events = new EventReader(session);
        var lines = computer.Last;
        await session.SendAsync(new("go", ["/work/a.cs"]), Cancel);

        lines.Push("""{"id":1,"method":"item/fileChange/requestApproval","params":{"reason":"why"}}""");
        var files = await events.Next<ApprovalRequested>();
        Assert.Equal(("Change files?", "why"), (files.Title, files.Detail));
        await files.Answer("allow");
        lines.Push("""
            {"id":2,"method":"item/permissions/requestApproval","params":{"permissions":{"net":true}}}
            """);
        await (await events.Next<ApprovalRequested>()).Answer("always");
        lines.Push("""{"id":3,"method":"item/tool/requestUserInput","params":{}}""");
        lines.Push("""
            {"id":4,"method":"item/tool/requestUserInput","params":{"questions":[
            {"id":"a","question":"A?","options":[{"label":"yes"}]},{"id":"b","question":"B?"}]}}
            """.ReplaceLineEndings(""));
        var first = await events.Next<ApprovalRequested>();
        var second = await events.Next<ApprovalRequested>();
        await first.Answer("yes");
        await second.Answer(null);
        lines.End("crash");
        var ended = await events.Next<TurnEnded>();

        Assert.Equal("""{"decision":"accept"}""", Answered(lines, "1"));
        Assert.Equal("""{"permissions":{"net":true},"scope":"session"}""", Answered(lines, "2"));
        Assert.Equal("""{"answers":{}}""", Answered(lines, "3"));
        Assert.Equal("""{"answers":{"a":{"answers":["yes"]},"b":{"answers":[]}}}""", Answered(lines, "4"));
        Assert.Equal((TurnOutcome.Failed, "Codex ended. crash"), (ended.Outcome, ended.Error));
    }

    /// <summary>Codex refusing to resume a thread means the session is unknown.</summary>
    [Fact]
    public async Task ReportsAnUnknownCodexThread()
    {
        var computer = new FakeComputer(static (lines, message) =>
        {
            if (message["id"] is { } id)
            {
                lines.Push(message["method"]!.ToString() == "initialize"
                    ? $$$"""{"id":{{{id}}},"result":{}}"""
                    : $$$"""{"id":{{{id}}},"error":{"code":1,"message":"no rollout found"}}""");
            }
        });

        var error = await Assert.ThrowsAsync<AgentException>(() =>
            new CodexProvider(computer.Host).StartAsync("/work", "old", new(), Cancel));

        Assert.True(error.SessionUnknown);
    }

    /// <summary>An ACP program is looked for and gets files and images with the prompt.</summary>
    [Fact]
    public async Task LooksForAcpAgentsAndSendsFiles()
    {
        var image = Path.Combine(folder.Path, "a.png");
        await File.WriteAllBytesAsync(image, [1, 2], Cancel);
        var computer = new FakeComputer(static (lines, message) =>
        {
            if (message["id"] is { } id && message["method"] is { } method)
            {
                var result = method.ToString() switch
                {
                    "initialize" => """{"agentCapabilities":{"promptCapabilities":{"image":true}}}""",
                    "session/new" => """{"sessionId":"s"}""",
                    _ => """{"stopReason":"end_turn"}""",
                };
                lines.Push($$$"""{"jsonrpc":"2.0","id":{{{id.ToJsonString()}}},"result":{{{result}}}}""");
            }
        });
        var provider = new AcpProvider("x", "X", new ProcessLaunch("x", [], null, null), host: computer.Host);

        var status = await provider.GetStatusAsync(Cancel);
        await using var session = await provider.StartAsync("/work", null, new(), Cancel);
        var events = new EventReader(session);
        var code = Path.GetFullPath("/work/b.cs");
        var missing = Path.GetFullPath("/work/missing.png");
        await session.SendAsync(new("go", [image, code, missing]), Cancel);
        await events.Next<TurnEnded>();

        Assert.Equal(AgentAvailability.Ready, status.Availability);
        var prompt = computer.Last.Written.Single(static m => m["method"]?.ToString() == "session/prompt");
        Assert.Contains("image/png", prompt.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("b.cs", prompt.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>A real program that ends, is missing, or prints errors is explained.</summary>
    [Fact]
    public async Task ExplainsARealProcess()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses sh.");
        var shell = ProgramLocator.Find("sh", null)!;
        await using var lines = new ProcessLines(new ProcessLaunch(shell, ["-c", "echo boom >&2; exit 1"], null,
            new Dictionary<string, string> { ["A"] = "1" }));

        Assert.Null(await lines.ReadLineAsync(Cancel));
        await Eventually.Until(() => lines.ErrorTail == "boom");
        var error = await Assert.ThrowsAsync<AgentException>(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                await lines.WriteLineAsync(new string('x', 100_000), Cancel);
            }
        });

        Assert.Contains("boom", error.Message, StringComparison.Ordinal);
        Assert.Throws<AgentException>(() => new ProcessLines(new ProcessLaunch("/none/here", [], null, null)));
    }

    /// <summary>Programs are found by path, and Windows scripts get their interpreter.</summary>
    [Fact]
    public async Task FindsAndStartsPrograms()
    {
        var file = Path.Combine(folder.Path, "tool");
        await File.WriteAllTextAsync(file, "x", Cancel);

        Assert.Equal(file, ProgramLocator.Find("other", file));
        Assert.Null(ProgramLocator.Find("other", file + "no"));
        Assert.Equal(file, ProgramLocator.Find(file, null));
        Assert.Null(ProgramLocator.Find(file + "no", " "));
        Assert.Equal(["x"], ProgramLocator.StartInfo(file, ["x"]).ArgumentList);
        Assert.Equal("cmd.exe", ProgramLocator.CommandScript("a.cmd", ["b"]).FileName);
        Assert.Throws<AgentException>(static () => ProgramLocator.CommandScript("a.cmd", ["&"]));
        Assert.Equal("a.ps1", ProgramLocator.PowerShellScript("a.ps1").ArgumentList[^1]);
    }
}
