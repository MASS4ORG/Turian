namespace Gaya.Ai.Api.Tests;

/// <summary>Conversations over both wire formats against a fake server.</summary>
public sealed class SessionTests : IDisposable
{
    readonly Bench bench = new();

    /// <inheritdoc />
    public void Dispose() => bench.Dispose();

    /// <summary>A tool round trip on the Anthropic wire, then the history after a restart.</summary>
    [Fact]
    public async Task AnthropicRunsAToolAndKeepsTheHistory()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = bench.Anthropic();
        await File.WriteAllTextAsync(Path.Combine(bench.Folder, "a.txt"), "content of a", token);
        bench.Api.Answer(Wire.Anthropic(thinking: "hmm", call: ("t1", "read_file", new { path = "a.txt" })));
        bench.Api.Answer(Wire.Anthropic("done"));

        var model = Assert.Single((await provider.GetCatalogAsync(bench.Folder, token)).Models);
        Assert.Equal(["low", "medium", "high"], model.Efforts);
        var session = await provider.StartAsync(bench.Folder, null, new AgentChoices(Effort: "high"), token);
        var events = await Bench.TurnAsync(session, "read it");
        await session.DisposeAsync();

        Assert.Equal(TurnOutcome.Completed, events.OfType<TurnEnded>().Single().Outcome);
        Assert.Equal("done", string.Concat(events.OfType<TextAdded>().Select(static e => e.Text)));
        Assert.Equal("hmm", string.Concat(events.OfType<ThoughtAdded>().Select(static e => e.Text)));
        var tool = events.OfType<ToolChanged>().Last().Call;
        Assert.Equal((ToolStatus.Completed, "content of a", "t1"), (tool.Status, tool.Output, tool.Id));
        Assert.Empty(events.OfType<ApprovalRequested>());
        var usage = events.OfType<UsageAdded>().First().Usage;
        Assert.Null(usage.CostUsd);
        Assert.Equal((13L, 5L, 20L),
            (usage.Input, usage.CachedInput, usage.Output));
        Assert.Equal(200000, events.OfType<ContextChanged>().Last().Size);

        var first = bench.Api.Turns.First();
        Assert.Equal("https://api.anthropic.com/v1/messages", first.Address.ToString());
        Assert.Contains(Bench.Key, first.Headers, StringComparison.Ordinal);
        Assert.Equal("adaptive", first.Json["thinking"]!["type"]!.ToString());
        Assert.Equal("high", first.Json["output_config"]!["effort"]!.ToString());
        Assert.Equal(32000, (int)first.Json["max_tokens"]!);
        var second = bench.Api.Turns.Last().Body;
        Assert.Contains("\"signature\":\"signed\"", second, StringComparison.Ordinal);
        Assert.Contains("tool_result", second, StringComparison.Ordinal);
        Assert.DoesNotContain(Bench.Key, bench.Stored(), StringComparison.Ordinal);

        var id = Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(bench.History).Single());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(bench.History, $"{id}.json")));
        }

        bench.Api.Answer(Wire.Anthropic("again"));
        var next = await provider.StartAsync(bench.Folder, id, new AgentChoices(), token);
        await Bench.TurnAsync(next, "and now");
        await next.DisposeAsync();
        var sent = bench.Api.Turns.Last().Body;
        Assert.Contains("read it", sent, StringComparison.Ordinal);
        Assert.Contains("content of a", sent, StringComparison.Ordinal);
        Assert.Contains("\"signature\":\"signed\"", sent, StringComparison.Ordinal);
    }

    /// <summary>A write asks with the diff on the OpenAI wire; reasoning and a reported cost come through.</summary>
    [Fact]
    public async Task OpenAiAsksBeforeWritingAndReportsCost()
    {
        var token = TestContext.Current.CancellationToken;
        bench.Api.Answer(Wire.OpenAi(call: ("t1", "write_file", new { path = "new.txt", content = "hello" }),
            reasoning: "let me", cost: 0.5m));
        bench.Api.Answer(Wire.OpenAi("written", cost: 0.25m));
        var session = await bench.OpenAi().StartAsync(bench.Folder, null, new AgentChoices(), token);

        var events = await Bench.TurnAsync(session, "write");
        await session.DisposeAsync();

        var request = events.OfType<ApprovalRequested>().Single();
        Assert.Contains("+hello", request.Detail, StringComparison.Ordinal);
        Assert.Equal("t1", request.ToolCallId);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(bench.Folder, "new.txt"), token));
        Assert.Equal("let me", events.OfType<ThoughtAdded>().Single().Text);
        Assert.Equal("written", events.OfType<TextAdded>().Single().Text);
        var usage = events.OfType<UsageAdded>().Select(static e => e.Usage).Aggregate(static (a, b) => a + b);
        Assert.Equal(0.75m, usage.CostUsd);
        Assert.Equal((120L, 80L, 40L),
            (usage.Input, usage.CachedInput, usage.Output));
        Assert.Contains($"Authorization: Bearer {Bench.Key}", bench.Api.Turns.First().Headers,
            StringComparison.Ordinal);
    }

    /// <summary>The user's prices give the cost when the API reports none; a refusal is told to the model.</summary>
    [Fact]
    public async Task PricesGiveTheCostAndARefusalStopsTheTool()
    {
        var token = TestContext.Current.CancellationToken;
        bench.Api.Answer(Wire.OpenAi(call: ("t1", "run_command", new { command = "touch made" })));
        bench.Api.Answer(Wire.OpenAi("ok"));
        var price = new ModelPrice { Model = "test-model", Input = 10, CachedInput = 1, Output = 100 };
        var session = await bench.OpenAi(price).StartAsync(bench.Folder, null, new AgentChoices(), token);

        var events = await Bench.TurnAsync(session, "run", "deny");
        await session.DisposeAsync();

        Assert.Equal("touch made", events.OfType<ApprovalRequested>().Single().Detail);
        Assert.False(File.Exists(Path.Combine(bench.Folder, "made")));
        Assert.Contains("refused", bench.Api.Turns.Last().Body, StringComparison.Ordinal);
        Assert.Equal(0.00264m, events.OfType<UsageAdded>().First().Usage.CostUsd);
    }

    /// <summary>An interrupt ends the command and leaves a history the API accepts.</summary>
    [Fact]
    public async Task InterruptEndsTheTurnAndKeepsEveryCallAnswered()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a Unix shell.");
        var token = TestContext.Current.CancellationToken;
        bench.Api.Answer(Wire.OpenAi(call: ("t1", "run_command", new { command = "sleep 60" })));
        var session = await bench.OpenAi().StartAsync(bench.Folder, null, new AgentChoices(), token);
        await session.SendAsync(new AgentPrompt("wait", []), token);
        Assert.Throws<AgentException>(() => { _ = session.SendAsync(new AgentPrompt("more", []), token); });

        var outcome = TurnOutcome.Completed;
        await foreach (var agentEvent in session.Events.WithCancellation(token))
        {
            if (agentEvent is ApprovalRequested request)
            {
                await request.Answer("allow");
                await session.InterruptAsync(token);
            }

            if (agentEvent is TurnEnded ended)
            {
                outcome = ended.Outcome;
                break;
            }
        }

        Assert.Equal(TurnOutcome.Interrupted, outcome);
        bench.Api.Answer(Wire.OpenAi("back"));
        await Bench.TurnAsync(session, "go on");
        await session.DisposeAsync();
        var messages = (JsonArray)bench.Api.Turns.Last().Json["messages"]!;
        Assert.Contains(messages, static m => m!["tool_call_id"]?.ToString() == "t1");
    }

    /// <summary>A message sent as soon as a turn ends is accepted, not refused as still answering.</summary>
    [Fact]
    public async Task TheNextMessageIsAcceptedAsSoonAsATurnEnds()
    {
        var token = TestContext.Current.CancellationToken;
        var session = await bench.OpenAi().StartAsync(bench.Folder, null, new AgentChoices(), token);
        for (var turn = 0; turn < 200; turn++)
        {
            bench.Api.Answer(Wire.OpenAi("ok"));
            await Bench.TurnAsync(session, "again");
        }

        await session.DisposeAsync();
    }

    /// <summary>Failures are explained without the key, and a message without an answer is not kept.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "refused the key in OPENAI_API_KEY")]
    [InlineData(HttpStatusCode.TooManyRequests, "limit is reached")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "too long")]
    [InlineData(HttpStatusCode.BadRequest, "bad [key]")]
    public async Task ErrorsAreClearAndKeepTheKeyOut(HttpStatusCode status, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        var error = $$$"""{"error":{"message":"bad {{{Bench.Key}}}"}}""";
        for (var i = 0; i < 5; i++)
        {
            bench.Api.Answer(error, status);
        }

        var provider = new ApiProvider(new("openai-api", "OpenAI API", false, "https://api.openai.com/v1",
            "OPENAI_API_KEY", ["test-model"], []), bench.Host);
        var session = await provider.StartAsync(bench.Folder, null, new AgentChoices("test-model"), token);

        var events = await Bench.TurnAsync(session, "secret question");
        await session.DisposeAsync();

        var ended = events.OfType<TurnEnded>().Single();
        Assert.Equal(TurnOutcome.Failed, ended.Outcome);
        Assert.Contains(expected, ended.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(Bench.Key, ended.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(Bench.Key, bench.Stored(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret question", bench.Stored(), StringComparison.Ordinal);
    }

    /// <summary>A refused key asks to sign in; an unknown conversation is reported as such.</summary>
    [Fact]
    public async Task ListingAndUnknownSessionsFailClearly()
    {
        var token = TestContext.Current.CancellationToken;
        bench.Api.Answer("""{"error":{"message":"no"}}""", HttpStatusCode.Unauthorized);
        var provider = bench.OpenAi();

        var refused = await Assert.ThrowsAsync<AgentException>(() => provider.GetCatalogAsync(bench.Folder, token));
        Assert.True(refused.SignInNeeded);
        foreach (var id in new[] { "../../etc/passwd", Guid.NewGuid().ToString("N") })
        {
            var unknown = await Assert.ThrowsAsync<AgentException>(
                () => provider.StartAsync(bench.Folder, id, new AgentChoices(), token));
            Assert.True(unknown.SessionUnknown);
        }
    }

    /// <summary>Attached images are sent as images; other files by path.</summary>
    [Fact]
    public async Task AttachmentsAreSent()
    {
        var token = TestContext.Current.CancellationToken;
        var picture = Path.Combine(bench.Folder, "p.jpg");
        await File.WriteAllBytesAsync(picture, [1, 2, 3], token);
        bench.Api.Answer(Wire.OpenAi("seen"));
        var session = await bench.OpenAi().StartAsync(bench.Folder, null, new AgentChoices(), token);

        await session.SendAsync(new AgentPrompt("look", [picture, "/some/code.cs"]), token);
        await foreach (var agentEvent in session.Events.WithCancellation(token))
        {
            if (agentEvent is TurnEnded)
            {
                break;
            }
        }

        await session.DisposeAsync();
        var sent = bench.Api.Turns.Single().Body;
        Assert.Contains("data:image/jpeg;base64,AQID", sent, StringComparison.Ordinal);
        Assert.Contains("look @/some/code.cs", sent, StringComparison.Ordinal);
    }

    /// <summary>Choices change between turns; unknown modes are refused.</summary>
    [Fact]
    public async Task ChoicesChangeBetweenTurns()
    {
        var token = TestContext.Current.CancellationToken;
        var session = await bench.OpenAi().StartAsync(bench.Folder, null, new AgentChoices(), token);

        await session.ConfigureAsync(new AgentChoices("other", Mode: "plan"), token);
        Assert.Throws<AgentException>(() => { _ = session.ConfigureAsync(new AgentChoices(Mode: "bypass"), token); });
        bench.Api.Answer(Wire.OpenAi(call: ("t1", "write_file", new { path = "x", content = "y" })));
        bench.Api.Answer(Wire.OpenAi("no"));
        var events = await Bench.TurnAsync(session, "write");
        await session.DisposeAsync();

        Assert.Equal("other", bench.Api.Turns.First().Json["model"]!.ToString());
        Assert.Empty(events.OfType<ApprovalRequested>());
        Assert.False(File.Exists(Path.Combine(bench.Folder, "x")));
    }
}
