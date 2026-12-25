using System.Threading.Channels;

namespace Gaya.Ai.Tests;

/// <summary>An agent whose sessions the test drives by hand.</summary>
sealed class ScriptedProvider : IAgentProvider
{
    public List<ScriptedSession> Sessions { get; } = [];

    public List<string?> Started { get; } = [];

    public bool ForgetsSessions { get; set; }

    public int QuotaReads;

    public string Id { get; init; } = "fake";

    public string Name { get; init; } = "Fake";

    public AgentStatus Status { get; init; } = new(AgentAvailability.Ready);

    public AgentCatalog Catalog { get; init; } = AgentCatalog.Empty;

    public AgentQuota? Quota { get; init; } = new([new("Week", 1, null)], DateTimeOffset.UnixEpoch);

    public int StatusReads;

    public AgentKind Kind { get; init; } = AgentKind.CommandLine;

    public ScriptedHistory? Kept { get; init; }

    public IAgentHistory? History => Kept;

    public Task<AgentStatus> GetStatusAsync(CancellationToken cancellation = default)
    {
        Interlocked.Increment(ref StatusReads);
        return Task.FromResult(Status);
    }

    public Task<AgentCatalog> GetCatalogAsync(string workingDirectory, CancellationToken cancellation = default) =>
        Task.FromResult(Catalog);

    public Task<AgentQuota?> GetQuotaAsync(CancellationToken cancellation = default)
    {
        Interlocked.Increment(ref QuotaReads);
        return Task.FromResult(Quota);
    }

    public Task<IAgentSession> StartAsync(string workingDirectory, string? sessionId, AgentChoices choices,
        CancellationToken cancellation = default)
    {
        Started.Add(sessionId);
        if (sessionId is not null && ForgetsSessions)
        {
            throw new AgentException("gone") { SessionUnknown = true };
        }

        var session = new ScriptedSession();
        Sessions.Add(session);
        return Task.FromResult<IAgentSession>(session);
    }
}

sealed class ScriptedSession : IAgentSession
{
    readonly Channel<AgentEvent> events = Channel.CreateUnbounded<AgentEvent>();

    public List<string> Sent { get; } = [];

    public bool Disposed { get; private set; }

    public IAsyncEnumerable<AgentEvent> Events => events.Reader.ReadAllAsync();

    public void Emit(params AgentEvent[] all)
    {
        foreach (var one in all)
        {
            events.Writer.TryWrite(one);
        }
    }

    public void Die() => events.Writer.TryComplete();

    public Task SendAsync(AgentPrompt prompt, CancellationToken cancellation = default)
    {
        Sent.Add(prompt.Text);
        return Task.CompletedTask;
    }

    public Task InterruptAsync(CancellationToken cancellation = default)
    {
        Emit(new TurnEnded(TurnOutcome.Interrupted));
        return Task.CompletedTask;
    }

    public Task ConfigureAsync(AgentChoices choices, CancellationToken cancellation = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        events.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Tests of chat service.</summary>
public sealed class ChatServiceTests : IDisposable
{
    readonly TempFolder folder = new();
    readonly FakeClock clock = new();
    readonly ScriptedProvider provider = new();
    readonly AiSettings settings = new();

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose() => folder.Dispose();

    ChatService Service() => new([provider], folder.Path, settings, clock);

    static Task Until(ChatService service, Func<bool> condition) => Eventually.Until(() =>
    {
        service.Update();
        return condition();
    });

    async Task<(ChatThread Thread, ScriptedSession Session)> Turn(ChatService service, string text = "hello")
    {
        var thread = service.Create("fake", "/work");
        service.Send(thread, new(text, []));
        await Until(service, () => provider.Sessions is [.., { Sent.Count: > 0 }]);
        return (thread, provider.Sessions[^1]);
    }

    /// <summary>Queues messages until the answer ends.</summary>
    [Fact]
    public async Task QueuesMessagesUntilTheAnswerEnds()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);

        service.Send(thread, new("second", []));
        service.Send(thread, new("third", []));
        service.Unqueue(thread, 1);
        Assert.Single(thread.Queued);
        session.Emit(new TextAdded("m", "a"), new TextAdded("m", "b"), new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => session.Sent.Count == 2);

        Assert.Equal("second", session.Sent[1]);
        Assert.Equal("ab", thread.Entries.OfType<AnswerEntry>().Single().Text);
        Assert.Equal("hello", thread.Title);
        Assert.Equal(ChatState.Working, thread.State);
        Assert.Single(provider.Sessions);
    }

    /// <summary>Tracks approvals and interrupt.</summary>
    [Fact]
    public async Task TracksApprovalsAndInterrupt()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);
        string? answered = null;
        session.Emit(new ApprovalRequested("1", null, "Run?", "", [], option =>
        {
            answered = option;
            return Task.CompletedTask;
        }));
        await Until(service, () => thread.State == ChatState.NeedsApproval);
        Assert.True(thread.Unread);

        service.Answer(thread, thread.Approvals[0], "yes");
        Assert.Equal(ChatState.Working, thread.State);
        await Eventually.Until(() => answered == "yes");
        service.Interrupt(thread);
        await Until(service, () => thread.State == ChatState.Idle);

        Assert.Equal(TurnOutcome.Interrupted, thread.Entries.OfType<TurnEntry>().Single().Outcome);
    }

    /// <summary>Settle ends the session and send reopens.</summary>
    [Fact]
    public async Task SettleEndsTheSessionAndSendReopens()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);
        session.Emit(new SessionStarted("s1"), new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => thread.State == ChatState.Idle);

        service.Settle(thread);
        Assert.Equal([thread], service.Settled);
        Assert.Empty(service.Active);
        await Eventually.Until(() => session.Disposed);

        service.Send(thread, new("again", []));
        await Until(service, () => provider.Sessions is [_, { Sent.Count: 1 }]);
        Assert.Equal([thread], service.Active);
        Assert.Equal([null, "s1"], provider.Started);
    }

    /// <summary>Persists and restores a thread.</summary>
    [Fact]
    public async Task PersistsAndRestoresAThread()
    {
        Guid id;
        using (var service = Service())
        {
            var (thread, session) = await Turn(service);
            id = thread.Id;
            session.Emit(new SessionStarted("s1"), new ThoughtAdded("t", "hm"),
                new ToolChanged(new ToolCall("c", "ls", ToolKind.Execute, ToolStatus.Completed)
                {
                    Output = new string('x', 70_000),
                    Edits = [new("/a", null, "n")],
                }),
                new PlanChanged([new("step", PlanStatus.Done)]), new TextAdded("m", "ok"),
                new UsageAdded("m1", new(1, 2, 3, 0.5m)), new ContextChanged(5, 10),
                new TitleChanged("Agent title"), new TurnEnded(TurnOutcome.Completed));
            await Until(service, () => thread.State == ChatState.Idle);
        }

        using var again = Service();
        await again.Loaded;
        again.Update();
        var restored = again.Active.Single();
        Assert.False(restored.IsLoaded);
        again.Show(restored);

        Assert.Equal((id, "s1", "Agent title", 5L),
            (restored.Id, restored.SessionId, restored.Title, restored.ContextUsed));
        Assert.Equal(new TokenUsage(1, 2, 3, 0.5m), restored.Usage);
        Assert.Equal([typeof(UserEntry), typeof(ThoughtEntry), typeof(ToolEntry), typeof(PlanEntry),
            typeof(AnswerEntry), typeof(TurnEntry)], restored.Entries.Select(e => e.GetType()));
        var tool = restored.Entries.OfType<ToolEntry>().Single().Call;
        Assert.Equal(ChatLimits.ToolOutput, tool.Output.Length);
        Assert.Equal("n", tool.Edits.Single().NewText);
        Assert.Equal("ok", restored.Entries.OfType<AnswerEntry>().Single().Text);
        Assert.Equal(new TokenUsage(1, 2, 3, 0.5m),
            again.Usage.Query(UsageRange.Today, UsageGroup.Model).Single().Usage);
    }

    /// <summary>Keeps files it cannot read.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("""{"Header":{"Version":99},"Entries":[]}""")]
    public async Task KeepsFilesItCannotRead(string content)
    {
        var path = Path.Combine(folder.Path, "threads", $"{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);

        using (var service = Service())
        {
            await service.Loaded;
            service.Update();
            Assert.Empty(service.Active);
        }

        Assert.Equal(content, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    /// <summary>Starts a new session when the old one is forgotten.</summary>
    [Fact]
    public async Task StartsANewSessionWhenTheOldOneIsForgotten()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);
        session.Emit(new SessionStarted("s1"), new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => thread.State == ChatState.Idle);
        service.Settle(thread);
        provider.ForgetsSessions = true;

        service.Send(thread, new("again", []));
        await Until(service, () => provider.Sessions.Count == 2 && provider.Sessions[1].Sent.Count == 1
            && thread.Entries.OfType<NoticeEntry>().Any());

        Assert.Equal([null, "s1", null], provider.Started);
        Assert.Contains(thread.Entries.OfType<NoticeEntry>(), n => n.Text.Contains("no longer knows"));
    }

    /// <summary>Fails the turn when the agent dies and resumes next time.</summary>
    [Fact]
    public async Task FailsTheTurnWhenTheAgentDiesAndResumesNextTime()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);
        session.Emit(new SessionStarted("s1"), new TurnEnded(TurnOutcome.Failed, "stderr tail"));
        session.Die();
        await Until(service, () => session.Disposed);

        Assert.Equal(ChatState.Failed, thread.State);
        Assert.Equal("stderr tail", thread.Entries.OfType<TurnEntry>().Single().Error);
        service.Send(thread, new("again", []));
        await Until(service, () => provider.Sessions.Count == 2 && provider.Sessions[1].Sent.Count == 1);
        Assert.Equal("s1", provider.Started[^1]);
    }

    /// <summary>Ends idle sessions after ten minutes and throttles quota.</summary>
    [Fact]
    public async Task EndsIdleSessionsAfterTenMinutesAndThrottlesQuota()
    {
        using var service = Service();
        var (thread, session) = await Turn(service);
        session.Emit(new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => thread.State == ChatState.Idle);
        await Eventually.Until(() => provider.QuotaReads == 1);

        clock.Advance(TimeSpan.FromMinutes(9));
        service.Update();
        Assert.False(session.Disposed);
        clock.Advance(TimeSpan.FromMinutes(2));
        service.Update();

        await Eventually.Until(() => session.Disposed);
    }

    /// <summary>Dispose ends sessions and marks the turn interrupted.</summary>
    [Fact]
    public async Task DisposeEndsSessionsAndMarksTheTurnInterrupted()
    {
        var service = Service();
        var (thread, session) = await Turn(service);

        service.Dispose();

        Assert.True(session.Disposed);
        Assert.Equal(TurnOutcome.Interrupted, thread.Entries.OfType<TurnEntry>().Single().Outcome);
        Assert.Single(Directory.GetFiles(Path.Combine(folder.Path, "threads")));
    }

    /// <summary>Refresh fills the provider state and delete removes the file.</summary>
    [Fact]
    public async Task RefreshFillsTheProviderStateAndDeleteRemovesTheFile()
    {
        using var service = Service();
        service.Refresh("fake", "/work");
        await Until(service, () => service.Provider("fake")!.Status is not null);
        Assert.Equal("Week", service.Provider("fake")!.Quota!.Windows.Single().Name);

        var (thread, session) = await Turn(service);
        session.Emit(new TurnEnded(TurnOutcome.Completed));
        await Until(service, () => thread.State == ChatState.Idle);
        service.Rename(thread, " Mine ");
        session.Emit(new TitleChanged("theirs"));
        service.Delete(thread);
        service.Dispose();

        Assert.Equal("Mine", thread.Title);
        Assert.Empty(Directory.GetFiles(Path.Combine(folder.Path, "threads")));
    }

    /// <summary>Ledger adds up by range and group.</summary>
    [Fact]
    public void LedgerAddsUpByRangeAndGroup()
    {
        var ledger = new UsageLedger(folder.Path, clock);
        ledger.Add("p", "a", new(1, 0, 0, 1m));
        clock.Advance(TimeSpan.FromDays(10));
        ledger.Add("p", "a", new(2, 0, 0));
        ledger.Add("p", "b", new(4, 0, 0));
        ledger.Save();

        var read = new UsageLedger(folder.Path, clock);

        Assert.Equal(6, read.Query(UsageRange.SevenDays, UsageGroup.Provider).Single().Usage.Total);
        Assert.Equal(new TokenUsage(7, 0, 0, 1m), read.Query(UsageRange.All, UsageGroup.Provider).Single().Usage);
        Assert.Equal(["p/b", "p/a"], read.Query(UsageRange.Today, UsageGroup.Model).Select(static s => s.Key));
        Assert.Equal(2, read.Query(UsageRange.ThirtyDays, UsageGroup.Day).Count);
    }

    /// <summary>Favorites come first.</summary>
    [Fact]
    public void FavoritesComeFirst()
    {
        settings.ToggleFavoriteModel("p", "b");
        settings.ToggleFavoriteProvider("z");
        settings.SetEnabled("z", false);

        Assert.Equal(["z", "a"], settings.FavoriteProvidersFirst(["a", "z"], static s => s));
        Assert.False(settings.IsEnabled("z"));
        settings.ToggleFavoriteModel("p", "b");
        Assert.False(settings.IsFavoriteModel("p", "b"));
    }
}
